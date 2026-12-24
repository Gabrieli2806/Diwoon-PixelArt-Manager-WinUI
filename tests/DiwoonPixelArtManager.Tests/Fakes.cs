using DiwoonPixelArtManager.Services;

namespace DiwoonPixelArtManager.Tests;

/// <summary>A display that only records what it is told. No Bluetooth and no network.</summary>
internal sealed class FakeTransport(DeviceEntry device, int size = 16) : IDisplayTransport
{
    public DeviceEntry Device { get; } = device;
    public int NativeSize => size;
    public bool Disposed { get; private set; }

    /// <summary>What connecting does; by default it works at once.</summary>
    public Func<Task> OnConnect { get; init; } = () => Task.CompletedTask;

    /// <summary>What a send does before it is recorded.</summary>
    public Action OnSend { get; set; } = () => { };

    public List<string> Sent { get; } = [];
    public List<DisplayArt> Art { get; } = [];

    public Task ConnectAsync() => OnConnect();

    public Task<bool> ShowArtAsync(DisplayArt art)
    {
        Record("art");
        Art.Add(art);
        return Task.FromResult(true);
    }

    public Task SetBrightnessAsync(int percent) => Record($"brightness {percent}");
    public Task SetScreenAsync(bool on) => Record(on ? "screen on" : "screen off");
    public Task ShowClockAsync() => Record("clock");
    public Task ShowScoreboardAsync(int red, int blue) => Record($"score {red}-{blue}");

    public Task Record(string command)
    {
        OnSend();
        Sent.Add(command);
        return Task.CompletedTask;
    }

    private readonly TaskCompletionSource _closed = new();
    public Task Closed => _closed.Task;

    /// <summary>The display goes away by itself.</summary>
    public void Drop() => _closed.TrySetResult();

    public void Dispose()
    {
        Disposed = true;
        _closed.TrySetResult();
    }
}

internal sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(double seconds) => _now = _now.AddSeconds(seconds);
}

internal static class TestLog
{
    public static string FilePath => Path.Combine(AppPaths.DataFolder, "app.log");

    /// <summary>Reads without getting in the way of the app writing at the same moment.</summary>
    public static string Read()
    {
        if (!File.Exists(FilePath)) return "";
        using var reader = new StreamReader(new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }
}

internal static class Wait
{
    public static async Task Until(Func<bool> condition, string what)
    {
        for (int i = 0; i < 500; i++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.Fail($"Timed out waiting for: {what}");
    }
}
