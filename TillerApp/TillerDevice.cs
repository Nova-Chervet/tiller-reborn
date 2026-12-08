using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HidSharp;

namespace TillerApp
{
    public enum GestureKind { RotateNext, RotatePrev, Tap }

    /// <summary>
    /// Turns raw Tiller reports into gestures.
    /// Report (10 bytes): [0] finger touching (0/1), [1] signed rotation delta, [6] finger proximity.
    /// One full turn ≈ 640 units.
    /// </summary>
    public class GestureDetector
    {
        public const int UnitsPerTurn = 640;  // measured: one full turn of the dial
        public int StepUnits = 64;          // rotation units per virtual detent (~36°)
        public double TapMinMs = 100;       // a shorter contact is a brush, not a tap: a tap must be a deliberate press
        public double TapMaxMs = 600;       // a longer contact is not a tap
        public int TapRotTolerance = 16;    // rotation tolerated during a tap

        bool touching;
        DateTime touchStart;
        int rotInTouch;
        int acc;

        public void Reset()
        {
            touching = false;
            rotInTouch = 0;
            acc = 0;
        }

        public List<GestureKind> Feed(byte[] d, DateTime now)
        {
            var ev = new List<GestureKind>();
            if (d.Length < 2) return ev;

            bool touch = d[0] != 0;
            int delta = (sbyte)d[1];

            if (touch && !touching)
            {
                touchStart = now;
                rotInTouch = 0;
                acc = 0;
            }

            if (delta != 0)
            {
                acc += delta;
                rotInTouch += Math.Abs(delta);
                while (acc >= StepUnits) { ev.Add(GestureKind.RotateNext); acc -= StepUnits; }
                while (acc <= -StepUnits) { ev.Add(GestureKind.RotatePrev); acc += StepUnits; }
            }

            if (!touch && touching)
            {
                double ms = (now - touchStart).TotalMilliseconds;
                if (ms >= TapMinMs && ms <= TapMaxMs && rotInTouch < TapRotTolerance)
                    ev.Add(GestureKind.Tap);
            }

            touching = touch;
            return ev;
        }
    }

    /// <summary>USB connection to the Tiller on a background thread, with automatic reconnection.</summary>
    public sealed class TillerDevice : IDisposable
    {
        const int Vid = 0x16D0, Pid = 0x0DE0;

        public event Action<GestureKind> Gesture;
        public event Action<bool> ConnectionChanged;

        readonly GestureDetector detector = new GestureDetector();
        volatile bool running = true;
        volatile bool ledOn;
        volatile bool ledDirty = true;
        Thread thread;

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "Tiller USB" };
            thread.Start();
        }

        /// <summary>Tap sensitivity: minimum contact duration (ms) for a tap.</summary>
        public void SetTapMinMs(int ms)
        {
            detector.TapMinMs = ms;
        }

        /// <summary>Rotation sensitivity: number of virtual detents per full turn.</summary>
        public void SetStepsPerTurn(int steps)
        {
            detector.StepUnits = Math.Max(1, (int)Math.Round((double)GestureDetector.UnitsPerTurn / steps));
        }

        public void SetLed(bool on)
        {
            ledOn = on;
            ledDirty = true;
        }

        static void WriteLed(HidStream s, int outLen, bool on)
        {
            var o = new byte[Math.Max(outLen, 9)];
            o[0] = 0x00;            // no report ID
            o[1] = 0x30;            // LED command
            o[2] = (byte)(on ? 1 : 0);
            s.Write(o, 0, outLen > 0 ? outLen : 9);
        }

        void Loop()
        {
            while (running)
            {
                HidDevice dev = null;
                try { dev = DeviceList.Local.GetHidDevices(Vid, Pid).FirstOrDefault(); } catch { }

                HidStream s;
                if (dev == null || !dev.TryOpen(out s))
                {
                    Thread.Sleep(1500);
                    continue;
                }

                using (s)
                {
                    int inLen = dev.GetMaxInputReportLength();
                    int outLen = dev.GetMaxOutputReportLength();
                    var buf = new byte[Math.Max(inLen, 11)];
                    s.ReadTimeout = 100;
                    ledDirty = true;
                    ConnectionChanged?.Invoke(true);

                    try
                    {
                        while (running)
                        {
                            if (ledDirty)
                            {
                                ledDirty = false;
                                WriteLed(s, outLen, ledOn);
                            }

                            int n;
                            try { n = s.Read(buf, 0, inLen > 0 ? inLen : buf.Length); }
                            catch (TimeoutException) { continue; }
                            if (n < 2) continue;

                            // HidSharp puts the report ID (0) in the first byte: strip it
                            int offset = n >= 11 ? 1 : 0;
                            var data = new byte[n - offset];
                            Array.Copy(buf, offset, data, 0, data.Length);

                            foreach (var g in detector.Feed(data, DateTime.UtcNow))
                                Gesture?.Invoke(g);
                        }
                        try { WriteLed(s, outLen, false); } catch { }
                    }
                    catch (Exception)
                    {
                        // unplugged or USB error: retry below
                    }
                }

                detector.Reset();
                ConnectionChanged?.Invoke(false);
                if (running) Thread.Sleep(1000);
            }
        }

        public void Dispose()
        {
            running = false;
            thread?.Join(1500);
        }
    }
}
