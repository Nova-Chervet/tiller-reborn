using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TillerApp
{
    /// <summary>
    /// Sign-in through the browser (RFC 8252 + PKCE): the app listens a moment on 127.0.0.1 (random port),
    /// opens the site's /authorize-app page; signed in there, the user clicks "Allow" and the browser comes back
    /// to http://127.0.0.1:port/callback with a one-time code, exchanged here (with the secret verifier that
    /// only this app knows) for an app session. The password never goes through the app.
    /// </summary>
    public static class BrowserSignIn
    {
        /// <summary>How long the app waits for the browser.</summary>
        public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

        /// <summary>The site that goes with an API address: https://x/api → https://x (else the same address).</summary>
        public static string SiteFor(string server)
        {
            if (server == SyncClient.DefaultServer) return SyncClient.SiteUrl;
            return server.EndsWith("/api", StringComparison.OrdinalIgnoreCase) ? server.Substring(0, server.Length - 4) : server;
        }

        static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Opens the browser and waits for the answer. Throws ApiException: "denied" (refused on the site),
        /// "bad_state", "timeout" (also on cancel), or the API's error when exchanging the code.</summary>
        public static async Task<(string Token, AccountInfo User)> RunAsync(string server, CancellationToken cancel)
        {
            if (!SyncClient.IsSecure(server)) throw new ApiException(0, "insecure_server");
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                App.OpenUrl(SiteFor(server) + "/authorize-app?port=" + port
                    + "&state=" + state + "&challenge=" + challenge
                    + "&name=" + Uri.EscapeDataString(Environment.MachineName));

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(Timeout);
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(timeout.Token); }
                    catch (OperationCanceledException) { throw new ApiException(0, "timeout"); }
                    using (client)
                    {
                        // browsers also open spare connections that send nothing: give each one a few seconds
                        Dictionary<string, string> query;
                        using (var read = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
                        {
                            read.CancelAfter(TimeSpan.FromSeconds(5));
                            try { query = await ReadRequestAsync(client, read.Token); }
                            catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { continue; }
                            catch (OperationCanceledException) { throw new ApiException(0, "timeout"); }
                            catch (IOException) { continue; }
                        }
                        if (query == null)
                        {
                            await RespondAsync(client, 404, "");  // e.g. /favicon.ico: keep waiting
                            continue;
                        }
                        query.TryGetValue("state", out var gotState);
                        if (gotState != state)
                        {
                            // not the answer to this request (another tab, an old link): ignored
                            await RespondAsync(client, 400, Page(Loc.T("BrowserSignInFailed")));
                            continue;
                        }
                        if (query.TryGetValue("error", out _))
                        {
                            await RespondAsync(client, 200, Page(Loc.T("BrowserSignInDenied")));
                            throw new ApiException(0, "denied");
                        }
                        if (!query.TryGetValue("code", out var code) || code.Length == 0)
                        {
                            await RespondAsync(client, 400, Page(Loc.T("BrowserSignInFailed")));
                            throw new ApiException(0, "bad_code");
                        }
                        try
                        {
                            var result = await SyncClient.AppTokenAsync(server, code, verifier);
                            await RespondAsync(client, 200, Page(Loc.T("BrowserSignInDone")));
                            return result;
                        }
                        catch
                        {
                            await RespondAsync(client, 200, Page(Loc.T("BrowserSignInFailed")));
                            throw;
                        }
                    }
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        /// <summary>Query of a "GET /callback?…" request, or null for any other path.</summary>
        static async Task<Dictionary<string, string>> ReadRequestAsync(TcpClient client, CancellationToken cancel)
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
            var line = await reader.ReadLineAsync(cancel) ?? "";
            // headers: read and ignored, up to the empty line
            for (int i = 0; i < 100; i++)
            {
                var h = await reader.ReadLineAsync(cancel);
                if (string.IsNullOrEmpty(h)) break;
            }
            var parts = line.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET") return null;
            var target = parts[1];
            int q = target.IndexOf('?');
            var path = q < 0 ? target : target.Substring(0, q);
            if (path != "/callback") return null;
            var result = new Dictionary<string, string>();
            if (q >= 0)
                foreach (var pair in target.Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    var key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                    var value = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                    result[key] = value;
                }
            return result;
        }

        static async Task RespondAsync(TcpClient client, int status, string html)
        {
            var body = Encoding.UTF8.GetBytes(html);
            var reason = status == 200 ? "OK" : status == 404 ? "Not Found" : "Bad Request";
            var head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n"
                + "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
            try
            {
                var stream = client.GetStream();
                await stream.WriteAsync(head);
                await stream.WriteAsync(body);
                await stream.FlushAsync();
            }
            catch (IOException) { } // the browser went away: nothing to tell it
        }

        /// <summary>Small page shown in the browser at the end.</summary>
        static string Page(string message) =>
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Tiller Reborn</title>"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"></head>"
            + "<body style=\"margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;"
            + "background:#202020;color:#fff;font-family:'Segoe UI',system-ui,sans-serif\">"
            + "<div style=\"text-align:center;padding:24px\"><div style=\"font-size:20px;font-weight:600;margin-bottom:8px\">Tiller Reborn</div>"
            + "<div style=\"font-size:15px;opacity:.85\">" + WebUtility.HtmlEncode(message) + "</div></div></body></html>";
    }
}
