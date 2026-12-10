using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace TillerApp
{
    /// <summary>
    /// Timeular cube (ZEI / Tracker) over Bluetooth Low Energy, on a background task, with automatic reconnection.
    /// Protocol (tools/timeular_sniff.py, see the project notes): service c7e70010-…, characteristic c7e70012-…
    /// (read + indicate), one byte: 0 = on the dock, 1..8 = face on top.
    /// The cube drops the connection now and then (20 s to a minute, often soon after being put on its dock):
    /// it reconnects by itself and the face is read again on each connection, so a flip during a gap is caught up.
    /// Nothing is ever written to the cube but the subscription: its other characteristics are unknown, one of
    /// them probably updates the firmware.
    /// </summary>
    public sealed class TimeularDevice : IDisposable
    {
        static readonly Guid ServiceUuid = new Guid("c7e70010-c847-11e6-8175-8c89a55d403c");
        static readonly Guid OrientationUuid = new Guid("c7e70012-c847-11e6-8175-8c89a55d403c");
        const string NamePart = "Timeular";
        const int OpTimeoutMs = 15000;
        /// <summary>The status says "searching" only after that long without connection: the cube's short
        /// drops do not make it flicker.</summary>
        static readonly TimeSpan DisconnectedAfter = TimeSpan.FromSeconds(20);

        /// <summary>Face on top (0 = dock). fromConnect: read when (re)connecting, not a flip just seen.</summary>
        public event Action<int, bool> FaceChanged;
        public event Action<bool> ConnectionChanged;
        /// <summary>Address of the cube found by its name, to remember it (connects directly next time).</summary>
        public event Action<ulong> AddressFound;

        readonly CancellationTokenSource cts = new CancellationTokenSource();
        ulong? address;
        Task loop;

        BluetoothLEDevice device;
        GattSession session;
        GattDeviceService service;
        GattCharacteristic orientation;
        TaskCompletionSource<bool> lost;
        bool reportedConnected;

        public TimeularDevice(ulong? knownAddress)
        {
            address = knownAddress;
        }

        public void Start()
        {
            loop = Task.Run(() => Loop(cts.Token));
        }

        async Task Loop(CancellationToken ct)
        {
            DateTime lastConnected = DateTime.UtcNow;
            ConnectionChanged?.Invoke(false);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (address == null)
                    {
                        var found = await Scan(TimeSpan.FromSeconds(10), ct);
                        if (found == null) { await Delay(2000, ct); continue; }
                        address = found;
                        AddressFound?.Invoke(found.Value);
                    }

                    if (await Connect(address.Value, ct))
                    {
                        if (!reportedConnected) { reportedConnected = true; ConnectionChanged?.Invoke(true); }
                        // until the cube drops the connection (or the app closes)
                        using (ct.Register(() => lost?.TrySetResult(false)))
                            await lost.Task;
                        lastConnected = DateTime.UtcNow;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception)
                {
                    // Bluetooth off, cube asleep or out of range, GATT error: retry below
                }

                TearDown();
                try { await Delay(reportedConnected ? 500 : 2500, ct); }
                catch (OperationCanceledException) { break; }
                if (reportedConnected && DateTime.UtcNow - lastConnected > DisconnectedAfter)
                {
                    reportedConnected = false;
                    ConnectionChanged?.Invoke(false);
                }
            }
            TearDown();
        }

        static Task Delay(int ms, CancellationToken ct) => Task.Delay(ms, ct);

        /// <summary>Looks for an advertising device whose name contains "Timeular".</summary>
        static async Task<ulong?> Scan(TimeSpan timeout, CancellationToken ct)
        {
            var found = new TaskCompletionSource<ulong?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            watcher.Received += (s, a) =>
            {
                var name = a.Advertisement?.LocalName ?? "";
                if (name.IndexOf(NamePart, StringComparison.OrdinalIgnoreCase) >= 0)
                    found.TrySetResult(a.BluetoothAddress);
            };
            watcher.Stopped += (s, a) => found.TrySetResult(null); // Bluetooth off or missing
            try
            {
                watcher.Start();
                using (ct.Register(() => found.TrySetCanceled()))
                {
                    var done = await Task.WhenAny(found.Task, Task.Delay(timeout, ct));
                    return done == found.Task ? await found.Task : null;
                }
            }
            finally
            {
                try { watcher.Stop(); } catch { }
            }
        }

        /// <summary>Connects, subscribes to the face and reads it. False when the cube does not answer.</summary>
        async Task<bool> Connect(ulong addr, CancellationToken ct)
        {
            device = await Op(BluetoothLEDevice.FromBluetoothAddressAsync(addr), ct);
            if (device == null) return false;

            lost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            device.ConnectionStatusChanged += OnConnectionStatusChanged;

            // keeps the link up while we listen (Windows otherwise closes idle connections)
            session = await Op(GattSession.FromDeviceIdAsync(device.BluetoothDeviceId), ct);
            if (session != null) session.MaintainConnection = true;

            // Cached first: an uncached discovery of all characteristics hung on the ZEI in the tests
            service = await FindService(BluetoothCacheMode.Cached, ct) ?? await FindService(BluetoothCacheMode.Uncached, ct);
            if (service == null) return false;
            orientation = await FindOrientation(BluetoothCacheMode.Cached, ct) ?? await FindOrientation(BluetoothCacheMode.Uncached, ct);
            if (orientation == null) return false;

            orientation.ValueChanged += OnValueChanged;
            var status = await Op(orientation.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Indicate), ct);
            if (status != GattCommunicationStatus.Success) return false;

            var read = await Op(orientation.ReadValueAsync(BluetoothCacheMode.Uncached), ct);
            if (read.Status != GattCommunicationStatus.Success) return false;
            var bytes = Bytes(read.Value);
            if (bytes.Length >= 1) FaceChanged?.Invoke(bytes[0], true);
            return true;
        }

        async Task<GattDeviceService> FindService(BluetoothCacheMode mode, CancellationToken ct)
        {
            var r = await Op(device.GetGattServicesForUuidAsync(ServiceUuid, mode), ct);
            return r.Status == GattCommunicationStatus.Success && r.Services.Count > 0 ? r.Services[0] : null;
        }

        async Task<GattCharacteristic> FindOrientation(BluetoothCacheMode mode, CancellationToken ct)
        {
            var r = await Op(service.GetCharacteristicsForUuidAsync(OrientationUuid, mode), ct);
            return r.Status == GattCommunicationStatus.Success && r.Characteristics.Count > 0 ? r.Characteristics[0] : null;
        }

        void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            var bytes = Bytes(args.CharacteristicValue);
            if (bytes.Length >= 1) FaceChanged?.Invoke(bytes[0], false);
        }

        void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                lost?.TrySetResult(true);
        }

        /// <summary>Awaits a WinRT operation with a timeout (a sleeping cube can leave it hanging).</summary>
        static async Task<T> Op<T>(IAsyncOperation<T> op, CancellationToken ct)
        {
            var task = op.AsTask(ct);
            var done = await Task.WhenAny(task, Task.Delay(OpTimeoutMs, ct));
            if (done != task)
            {
                try { op.Cancel(); } catch { }
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException();
            }
            return await task;
        }

        static byte[] Bytes(IBuffer buffer)
        {
            if (buffer == null || buffer.Length == 0) return Array.Empty<byte>();
            var bytes = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
            return bytes;
        }

        void TearDown()
        {
            if (orientation != null) { try { orientation.ValueChanged -= OnValueChanged; } catch { } }
            orientation = null;
            try { service?.Dispose(); } catch { }
            service = null;
            try { session?.Dispose(); } catch { }
            session = null;
            if (device != null)
            {
                try { device.ConnectionStatusChanged -= OnConnectionStatusChanged; } catch { }
                try { device.Dispose(); } catch { }
            }
            device = null;
        }

        public void Dispose()
        {
            try { cts.Cancel(); } catch { }
            try { loop?.Wait(2000); } catch { }
        }
    }
}
