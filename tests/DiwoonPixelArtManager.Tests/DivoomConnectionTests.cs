using DiwoonPixelArtManager.Services;

namespace DiwoonPixelArtManager.Tests;

public class DivoomConnectionTests
{
    private static readonly DeviceEntry A = new(DeviceKind.Wifi, "A", "test-a");
    private static readonly DeviceEntry B = new(DeviceKind.Wifi, "B", "test-b");

    private readonly List<FakeTransport> _created = [];

    public DivoomConnectionTests() => SettingsService.Instance.Settings.AutoConnect = true;

    private DivoomConnection Create(Func<DeviceEntry, int, FakeTransport> make, int intervalMs = 10) =>
        new(SettingsService.Instance, device =>
        {
            FakeTransport transport;
            lock (_created)
            {
                transport = make(device, _created.Count);
                _created.Add(transport);
            }
            return transport;
        }, TimeSpan.FromMilliseconds(intervalMs));

    private static Task Lose(DivoomConnection connection) =>
        Assert.ThrowsAsync<DeviceLostException>(() => connection.RunAsync(_ => throw new DeviceLostException("gone")));

    private static string Log() => TestLog.Read();

    [Fact]
    public void Data_goes_to_a_temporary_folder() =>
        Assert.StartsWith(Path.GetTempPath(), AppPaths.DataFolder, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task Keeps_retrying_until_the_display_answers()
    {
        var connection = Create((d, n) => new FakeTransport(d)
        {
            OnConnect = () => n is 1 or 2 or 3 ? throw new InvalidOperationException("off") : Task.CompletedTask
        });
        // A name of its own: other tests write to the same log.
        var device = A with { Name = $"Display {Guid.NewGuid():N}" };
        await connection.ConnectAsync(device);
        var states = new List<string>();
        connection.ConnectionChanged += () => states.Add($"{connection.IsConnected}/{connection.Reconnecting?.Name}");

        await Lose(connection);
        Assert.Equal("False/" + device.Name, states[0]);
        // The last thing an attempt does.
        await Wait.Until(() => Log().Contains($"Reconnected to {device.Name}"), "the fourth attempt");

        Assert.Equal(5, _created.Count);
        Assert.Null(connection.Reconnecting);
        Assert.Equal(["False/" + device.Name, "True/"], states);
        Assert.All(_created[..4], t => Assert.True(t.Disposed));
        // The connection, the loss, the first failure and the return, however many attempts there were.
        Assert.Equal(4, Log().Split('\n').Count(line => line.Contains(device.Name)));
    }

    [Fact] // 1.8
    public async Task A_display_that_goes_away_while_nothing_is_sent_is_reconnected()
    {
        var connection = Create((d, _) => new FakeTransport(d));
        await connection.ConnectAsync(A);
        _created[0].Drop();
        await Wait.Until(() => _created.Count == 2 && connection.IsConnected, "the new connection");
        Assert.True(_created[0].Disposed);
        Assert.Empty(_created[0].Sent);
    }

    [Fact]
    public async Task Stopping_the_retries_stops_them_and_says_so()
    {
        var connection = Create((d, n) => new FakeTransport(d)
        {
            OnConnect = () => n > 0 ? throw new InvalidOperationException("off") : Task.CompletedTask
        });
        await connection.ConnectAsync(A);
        await Lose(connection);
        await Wait.Until(() => _created.Count >= 4, "several attempts");

        bool told = false;
        connection.ConnectionChanged += () => told = connection.Reconnecting is null;
        connection.Disconnect();
        Assert.True(told);
        await Task.Delay(50);
        int attempts = _created.Count;
        await Task.Delay(150);
        Assert.Equal(attempts, _created.Count);
    }

    [Fact]
    public async Task Disconnecting_during_an_attempt_leaves_nothing_connected()
    {
        var gate = new TaskCompletionSource();
        var connection = Create((d, _) => new FakeTransport(d) { OnConnect = () => gate.Task });
        var attempt = connection.ConnectAsync(A);
        connection.Disconnect();
        gate.SetResult();

        Assert.False(await attempt);
        Assert.False(connection.IsConnected);
        Assert.True(_created[0].Disposed);
    }

    [Fact]
    public async Task The_last_display_asked_for_wins_and_attempts_do_not_overlap()
    {
        var gate = new TaskCompletionSource();
        int running = 0, most = 0;
        var connection = Create((d, _) => new FakeTransport(d)
        {
            OnConnect = async () =>
            {
                most = Math.Max(most, Interlocked.Increment(ref running));
                if (d == A) await gate.Task;
                Interlocked.Decrement(ref running);
            }
        });
        var first = connection.ConnectAsync(A);
        var second = connection.ConnectAsync(B);
        gate.SetResult();

        Assert.False(await first);
        Assert.True(await second);
        Assert.Equal(B, connection.Device);
        Assert.Equal(1, most);
        Assert.True(_created.Single(t => t.Device == A).Disposed);
        Assert.False(_created.Single(t => t.Device == B).Disposed);
    }

    [Fact]
    public async Task A_failed_first_connection_at_start_keeps_retrying()
    {
        var s = SettingsService.Instance.Settings;
        (s.LastDeviceKind, s.LastDeviceName, s.LastDeviceAddress) = (DeviceKind.Wifi, "A", "test-a");
        var connection = Create((d, n) => new FakeTransport(d)
        {
            OnConnect = () => n < 3 ? throw new InvalidOperationException("off") : Task.CompletedTask
        });
        await connection.ConnectToLastDeviceAsync();
        Assert.Equal("A", connection.Reconnecting?.Name);
        await Wait.Until(() => connection.IsConnected, "the fourth attempt");
    }
}
