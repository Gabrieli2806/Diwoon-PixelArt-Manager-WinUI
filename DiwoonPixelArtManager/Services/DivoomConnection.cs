using DiwoonPixelArtManager.Models;

namespace DiwoonPixelArtManager.Services;

/// <summary>
/// The display the app is connected to, whatever its transport. Remembers the last device, connects to it at start
/// and keeps retrying in the background when the connection drops.
/// </summary>
/// <remarks>
/// Every decision about the connection (connect, disconnect, connection lost) starts a new session and ends the
/// previous one. A connection attempt belongs to a session: when it finishes and its session is over, its transport
/// is closed and never becomes the current one. Attempts run one at a time, because two of them could reach the same display.
/// </remarks>
public sealed class DivoomConnection
{
    public static DivoomConnection Instance { get; } = new(SettingsService.Instance, CreateTransport, TimeSpan.FromSeconds(15));

    private readonly SettingsService _settings;
    private readonly Func<DeviceEntry, IDisplayTransport> _createTransport;
    private readonly TimeSpan _reconnectInterval;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _attempts = new(1, 1);
    private CancellationTokenSource _session = new();

    internal DivoomConnection(SettingsService settings, Func<DeviceEntry, IDisplayTransport> createTransport, TimeSpan reconnectInterval)
    {
        _settings = settings;
        _createTransport = createTransport;
        _reconnectInterval = reconnectInterval;
    }

    private static IDisplayTransport CreateTransport(DeviceEntry device) =>
        device.Kind == DeviceKind.Wifi ? new WifiTransport(device) : new BluetoothTransport(device, () => SettingsService.Instance.Settings.CompactAnimations);

    public IDisplayTransport? Transport { get; private set; }
    public DeviceEntry? Device => Transport?.Device;
    public bool IsConnected => Transport is not null;

    /// <summary>The device being reconnected after the connection dropped, if any. Stays set until it connects or the user stops it.</summary>
    public DeviceEntry? Reconnecting { get; private set; }

    /// <summary>Raised on any thread when the device connects, disconnects or starts reconnecting.</summary>
    public event Action? ConnectionChanged;

    /// <summary>Display size in LEDs: the size chosen in Settings, or the one of the connected model.</summary>
    public int DisplaySize
    {
        get
        {
            int chosen = _settings.Settings.DisplaySize;
            return chosen > 0 ? chosen : Transport?.NativeSize ?? 16;
        }
    }

    /// <summary>
    /// Connects on the user's request, in place of the current display or of an attempt still running.
    /// Returns false when a later connect or disconnect replaced this one before it finished.
    /// </summary>
    public async Task<bool> ConnectAsync(DeviceEntry device)
    {
        if (!await TryConnectAsync(device, StartSession())) return false;
        AppLog.Write($"Connected to {device.Name}");
        return true;
    }

    /// <summary>Disconnects on the user's request; no reconnection is attempted.</summary>
    public void Disconnect() => StartSession(alwaysNotify: true);

    /// <summary>Connects to the last used display, if the setting is on. Failures start the background retries.</summary>
    public async Task ConnectToLastDeviceAsync()
    {
        var s = _settings.Settings;
        if (!s.AutoConnect || string.IsNullOrEmpty(s.LastDeviceAddress)) return;
        var kind = s.LastDeviceKind;
        string name = s.LastDeviceName ?? "Divoom", address = s.LastDeviceAddress;

        // Before the lookup, so a display the user picks meanwhile wins over this one.
        var session = StartSession();
        DeviceEntry device;
        try
        {
            // Looking a Bluetooth device up by address blocks on Windows APIs that must not run on the UI thread.
            device = kind == DeviceKind.Wifi
                ? new DeviceEntry(DeviceKind.Wifi, name, address)
                : await Task.Run(() => BluetoothTransport.FromAddress(name, address));
        }
        catch (Exception ex)
        {
            AppLog.Write($"Could not look up {name}", ex);
            return;
        }

        try
        {
            if (await TryConnectAsync(device, session))
                AppLog.Write($"Connected to {device.Name} at start");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_session != session) return;
                Reconnecting = device;
            }
            AppLog.Write($"Connecting to {device.Name} at start failed, retrying", ex);
            ConnectionChanged?.Invoke();
            _ = Task.Run(() => ReconnectAsync(device, session, failureLogged: true));
        }
    }

    /// <summary>Runs a command on the connected display. A lost connection is closed and retried in the background.</summary>
    public async Task<T> RunAsync<T>(Func<IDisplayTransport, Task<T>> command)
    {
        var transport = Transport ?? throw new DeviceLostException("No display is connected.");
        try
        {
            return await command(transport);
        }
        catch (DeviceLostException)
        {
            OnConnectionLost(transport);
            throw;
        }
    }

    public Task RunAsync(Func<IDisplayTransport, Task> command) =>
        RunAsync(async t => { await command(t); return true; });

    public Task<bool> ShowArtAsync(DisplayArt art) => RunAsync(t => t.ShowArtAsync(art));

    public static bool IsConnectionFailure(Exception ex) =>
        ex is InvalidOperationException or IOException or System.Net.Sockets.SocketException or PlatformNotSupportedException;

    /// <summary>Ends the current session: its attempts and retries stop and its display is closed.</summary>
    private CancellationTokenSource StartSession(bool alwaysNotify = false)
    {
        CancellationTokenSource previous, session = new();
        IDisplayTransport? closed;
        bool changed;
        lock (_gate)
        {
            changed = Transport is not null || Reconnecting is not null;
            (previous, _session) = (_session, session);
            (closed, Transport) = (Transport, null);
            Reconnecting = null;
        }
        // Outside the lock: cancelling runs the waiting code of the previous session.
        previous.Cancel();
        closed?.Dispose();
        if (changed || alwaysNotify) ConnectionChanged?.Invoke();
        return session;
    }

    private void OnConnectionLost(IDisplayTransport transport)
    {
        CancellationTokenSource previous, session = new();
        var device = transport.Device;
        bool retry = _settings.Settings.AutoConnect;
        lock (_gate)
        {
            // Already replaced or closed by someone else.
            if (Transport != transport) return;
            (previous, _session) = (_session, session);
            Transport = null;
            Reconnecting = retry ? device : null;
        }
        previous.Cancel();
        transport.Dispose();
        AppLog.Write($"Lost the connection to {device.Name}{(retry ? ", retrying" : "")}");
        ConnectionChanged?.Invoke();
        if (retry) _ = Task.Run(() => ReconnectAsync(device, session, failureLogged: false));
    }

    /// <summary>One connection attempt. Returns false, with nothing left open, when the session ended meanwhile.</summary>
    private async Task<bool> TryConnectAsync(DeviceEntry device, CancellationTokenSource session)
    {
        try
        {
            await _attempts.WaitAsync(session.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        IDisplayTransport transport;
        try
        {
            transport = _createTransport(device);
            try
            {
                await transport.ConnectAsync();
            }
            catch
            {
                transport.Dispose();
                if (session.IsCancellationRequested) return false;
                throw;
            }

            bool current;
            lock (_gate)
            {
                current = _session == session;
                if (current)
                {
                    Transport = transport;
                    Reconnecting = null;
                }
            }
            if (!current)
            {
                transport.Dispose();
                return false;
            }
        }
        finally
        {
            _attempts.Release();
        }

        Remember(device);
        ConnectionChanged?.Invoke();
        _ = WatchAsync();
        return true;

        async Task WatchAsync()
        {
            await transport.Closed;
            OnConnectionLost(transport);
        }
    }

    /// <summary>Retries until the display answers or the session ends. Only the first failure and the return are logged.</summary>
    private async Task ReconnectAsync(DeviceEntry device, CancellationTokenSource session, bool failureLogged)
    {
        while (true)
        {
            try
            {
                await Task.Delay(_reconnectInterval, session.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (await TryConnectAsync(device, session))
                    AppLog.Write($"Reconnected to {device.Name}");
                return;
            }
            catch (Exception ex)
            {
                // The display is still off or out of range; try again on the next round.
                if (!failureLogged) AppLog.Write($"Reconnecting to {device.Name} failed, retrying", ex);
                failureLogged = true;
            }
        }
    }

    private void Remember(DeviceEntry device)
    {
        var s = _settings.Settings;
        s.LastDeviceKind = device.Kind;
        s.LastDeviceAddress = device.Address;
        s.LastDeviceName = device.Name;
        if (device.Kind == DeviceKind.Wifi && !s.WifiDevices.Any(w => w.Address == device.Address))
            s.WifiDevices.Add(new WifiDeviceSetting { Name = device.Name, Address = device.Address });
        _settings.Save();
    }
}
