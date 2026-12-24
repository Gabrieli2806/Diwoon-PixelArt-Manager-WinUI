using DiwoonPixelArtManager.Models;
using DiwoonPixelArtManager.Services;

namespace DiwoonPixelArtManager.Tests;

public class DisplayPlayerTests
{
    private static readonly DeviceEntry Device = new(DeviceKind.Wifi, "A", "test-a");

    private readonly FakeTime _time = new();
    private readonly DivoomConnection _connection;
    private readonly DisplayPlayer _player;
    private FakeTransport _display = null!;
    private int _size = 16;

    public DisplayPlayerTests()
    {
        var s = SettingsService.Instance.Settings;
        (s.AutoConnect, s.DisplaySize, s.AlertSeconds) = (false, 0, 6);
        _connection = new DivoomConnection(SettingsService.Instance, d => _display = new FakeTransport(d, _size), TimeSpan.FromSeconds(1));
        _player = new DisplayPlayer(_connection, SettingsService.Instance, _time);
    }

    private static DisplayArt Picture(int size, byte value = 200) =>
        new(size, [Enumerable.Repeat(value, size * size * 3).ToArray()], [100]);

    private Task Connect() => _connection.ConnectAsync(Device);

    private async Task PlayAlertToTheEnd()
    {
        await _player.ShowAlertArtAsync(Picture(16, 1));
        _time.Advance(7);
        await _player.TickAsync();
    }

    [Fact] // 1.2
    public async Task Unlocking_while_disconnected_brings_the_content_back()
    {
        await Connect();
        await _player.ShowImageAsync(Picture(16), null);
        await _player.SetScreenAsync(false);
        _connection.Disconnect();
        await _player.SetScreenAsync(true);

        await Connect();
        await _player.TickAsync();
        Assert.Equal(["screen on", "art"], _display.Sent);
        await _player.ShowAlertArtAsync(Picture(16, 1));
        Assert.Equal(2, _display.Art.Count);
    }

    [Fact] // 1.2
    public async Task Locking_while_disconnected_turns_the_display_off_when_it_returns()
    {
        await Connect();
        await _player.ShowImageAsync(Picture(16), null);
        _connection.Disconnect();
        await _player.SetScreenAsync(false);

        await Connect();
        await _player.TickAsync();
        await _player.TickAsync();
        Assert.Equal(["screen off"], _display.Sent);
    }

    [Fact] // 1.9
    public async Task An_active_profile_returns_after_reconnecting()
    {
        await Connect();
        _player.SetProfile(new AppProfile { Screen = ProfileScreen.Clock });
        await _player.TickAsync();
        _connection.Disconnect();

        await Connect();
        await _player.TickAsync();
        Assert.Equal(["clock"], _display.Sent);
    }

    [Fact] // 1.10
    public async Task The_channel_chosen_in_the_app_returns_after_an_alert()
    {
        await Connect();
        await _player.ShowChannelAsync(t => ((FakeTransport)t).Record("visualizer 3"));
        await PlayAlertToTheEnd();
        Assert.Equal(["visualizer 3", "art", "visualizer 3"], _display.Sent);
    }

    [Fact] // 1.10
    public async Task The_clock_returns_after_an_alert_when_the_app_sent_no_channel()
    {
        await Connect();
        await PlayAlertToTheEnd();
        Assert.Equal(["art", "clock"], _display.Sent);
    }

    [Fact] // 1.10
    public async Task Stopping_shows_the_clock_and_keeps_it_after_an_alert()
    {
        await Connect();
        await _player.ShowChannelAsync(t => ((FakeTransport)t).Record("light"));
        await _player.ShowImageAsync(Picture(16), null);
        await _player.StopAsync();
        await PlayAlertToTheEnd();
        Assert.Equal(["light", "art", "clock", "art", "clock"], _display.Sent);
    }

    [Fact] // 1.10
    public async Task A_channel_is_not_repeated_on_another_display()
    {
        await Connect();
        await _player.ShowChannelAsync(t => ((FakeTransport)t).Record("light"));
        await _connection.ConnectAsync(Device with { Address = "test-b" });
        await PlayAlertToTheEnd();
        Assert.Equal(["art", "clock"], _display.Sent);
    }

    [Fact] // 1.10
    public async Task Editing_a_profile_that_is_not_active_changes_nothing()
    {
        await Connect();
        await _player.TickAsync();
        _player.ProfileEdited();
        await _player.TickAsync();
        Assert.Empty(_display.Sent);
    }

    [Fact] // 1.8
    public async Task The_picture_returns_after_the_display_went_away_by_itself()
    {
        await Connect();
        await _player.ShowImageAsync(Picture(16), null);
        _display.Drop();
        await Wait.Until(() => !_connection.IsConnected, "the loss to be noticed");
        await Connect();
        await _player.TickAsync();
        Assert.Equal(["art"], _display.Sent);
    }

    [Fact]
    public async Task An_unexpected_error_does_not_stop_the_display()
    {
        await Connect();
        _player.Start();
        int failures = 0;
        _display.OnSend = () => { failures++; throw new FormatException("unexpected"); };
        _player.SetProfile(new AppProfile { Screen = ProfileScreen.Clock });
        await Wait.Until(() => failures == 1, "the failing round");

        _display.OnSend = () => { };
        _player.ProfileEdited();
        await Wait.Until(() => _display.Sent.Contains("clock"), "a later round");
        _connection.Disconnect();
    }

    [Fact] // 1.4
    public async Task An_alert_stays_its_time_after_a_slow_send()
    {
        await Connect();
        await _player.ShowImageAsync(Picture(16), null);
        _display.OnSend = () => _time.Advance(10);
        await _player.ShowAlertArtAsync(Picture(16, 1));
        _display.OnSend = () => { };

        _time.Advance(5.5);
        await _player.TickAsync();
        Assert.Equal(2, _display.Art.Count);
        _time.Advance(1);
        await _player.TickAsync();
        Assert.Equal(3, _display.Art.Count);
    }

    [Fact] // 1.11
    public async Task A_picture_is_converted_again_for_a_display_of_another_size()
    {
        _size = 64;
        await Connect();
        await _player.ShowImageAsync(Picture(64), null);
        _connection.Disconnect();

        _size = 16;
        await Connect();
        await _player.TickAsync();
        var art = Assert.Single(_display.Art);
        Assert.Equal(16, art.Size);
        Assert.Equal(16 * 16 * 3, art.Frames[0].Length);
        Assert.All(art.Frames[0], b => Assert.Equal(200, b));
    }

    [Fact] // 1.11
    public async Task A_picture_with_a_file_is_read_again_from_it()
    {
        var path = Path.Combine(AppPaths.DataFolder, "red.bmp");
        await File.WriteAllBytesAsync(path, TestImages.SolidBmp(32, 32, 255, 0, 0));
        _size = 64;
        await Connect();
        await _player.ShowImageAsync(Picture(64), path);
        _connection.Disconnect();

        _size = 16;
        await Connect();
        await _player.TickAsync();
        Assert.Equal([255, 0, 0], Assert.Single(_display.Art).Frames[0][..3]);
    }
}
