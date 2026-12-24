using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using DiwoonPixelArtManager.Services;
using Windows.Graphics.Imaging;

namespace DiwoonPixelArtManager.Tests;

public class ServiceTests
{
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Theory] // 1.3
    [InlineData("localhost:59999/data.json")]
    [InlineData("http://localhost:99999/data.json")]
    [InlineData("http://")]
    [InlineData("data.json")]
    [InlineData("ftp://localhost/data.json")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_bad_monitor_address_reads_as_no_sensors(string? address)
    {
        Assert.False(SystemMonitorService.TryParseAddress(address, out _));
        Assert.Null(await new SystemMonitorService().ReadLibreHardwareMonitorAsync(address));
    }

    [Fact] // 1.3
    public async Task A_sensor_without_a_name_does_not_stop_the_monitor()
    {
        int port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var answer = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(
                """{"Children":[{"SensorId":"/intelcpu/0/temperature/0","Value":"51.5 °C"}]}"""));
            context.Response.Close();
        });
        var reading = await new SystemMonitorService().ReadLibreHardwareMonitorAsync($" http://127.0.0.1:{port}/data.json ");
        await answer;
        Assert.Equal(51.5, reading?.Cpu);
    }

    [Fact] // 1.5
    public async Task Damaged_images_are_reported_as_unreadable()
    {
        int failedAfterOpening = 0;
        foreach (var encoder in new[] { BitmapEncoder.JpegEncoderId, BitmapEncoder.PngEncoderId, BitmapEncoder.GifEncoderId, BitmapEncoder.BmpEncoderId })
        {
            var good = await TestImages.NoiseAsync(encoder);
            Assert.Equal(16, (await PixelImageService.LoadForDisplayAsync(good, 16, ScalingMode.Pixel, FitMode.Fit)).Size);
            var random = new Random(7);
            for (int i = 0; i < 150; i++)
            {
                var bad = (byte[])good.Clone();
                for (int j = 0; j < 30; j++) bad[random.Next(bad.Length)] = (byte)random.Next(256);
                var path = Path.Combine(AppPaths.DataFolder, "damaged.img");
                await File.WriteAllBytesAsync(path, bad);
                bool opens = true;
                try { await PixelImageService.ReadInfoAsync(path); }
                catch (InvalidDataException) { opens = false; }
                try { await PixelImageService.LoadForDisplayAsync(path, 16, ScalingMode.Pixel, FitMode.Fit); }
                catch (InvalidDataException) { if (opens) failedAfterOpening++; }
            }
        }
        // Otherwise the case this test is for did not come up.
        Assert.True(failedAfterOpening > 0);
    }

    [Fact] // 1.6
    public async Task The_api_answers_after_a_caller_hangs_up_halfway()
    {
        var s = SettingsService.Instance.Settings;
        (s.HttpBridgeEnabled, s.HttpBridgePort) = (true, FreePort());
        HttpBridgeService.Instance.ApplySettings();
        try
        {
            using (var caller = new TcpClient())
            {
                await caller.ConnectAsync(IPAddress.Loopback, s.HttpBridgePort);
                await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    $"POST /notify HTTP/1.1\r\nHost: 127.0.0.1:{s.HttpBridgePort}\r\nContent-Length: 100000\r\n\r\nhalf"));
                await Task.Delay(200);
                caller.LingerState = new LingerOption(true, 0);
            }
            Assert.Equal(HttpStatusCode.NotFound, await PostAsync(new StringContent("x")));
        }
        finally
        {
            HttpBridgeService.Instance.Stop();
        }
    }

    /// <summary>A path that does not exist: 404 means the request was accepted and read whole.</summary>
    private static async Task<HttpStatusCode> PostAsync(HttpContent body, string? origin = null, bool chunked = false)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{SettingsService.Instance.Settings.HttpBridgePort}/other") { Content = body };
        request.Headers.ExpectContinue = true;
        request.Headers.TransferEncodingChunked = chunked;
        if (origin is not null) request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    [Fact] // 4.7
    public async Task The_api_refuses_web_pages_and_huge_bodies()
    {
        var s = SettingsService.Instance.Settings;
        (s.HttpBridgeEnabled, s.HttpBridgePort) = (true, FreePort());
        HttpBridgeService.Instance.ApplySettings();
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(new StringContent("x"), "https://example.com"));
            Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(new StringContent("x"), "null"));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await PostAsync(new ByteArrayContent(new byte[HttpBridgeService.MaxBodyBytes + 1])));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await PostAsync(new ByteArrayContent(new byte[HttpBridgeService.MaxBodyBytes + 1]), chunked: true));
            Assert.Equal(HttpStatusCode.NotFound, await PostAsync(new ByteArrayContent(new byte[HttpBridgeService.MaxBodyBytes])));
        }
        finally
        {
            HttpBridgeService.Instance.Stop();
        }
    }

    private static DisplayArt Animation(int frames) => new(16,
        Enumerable.Range(0, frames).Select(i => Enumerable.Repeat((byte)i, 768).ToArray()).ToList(), Enumerable.Repeat(100, frames).ToList());

    [Theory] // 1.12
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(64)]
    [InlineData(300)]
    public void Long_animations_fit_the_packet_counter(int frames)
    {
        var packets = DivoomProtocol.Animation(Animation(frames));
        Assert.InRange(packets.Count, 1, 256);
        // The total length says what is really sent.
        int Payload(byte[] single) => single.Length - DivoomProtocol.BuildPacket(0, []).Length - 3;
        int total = packets.Sum(Payload);
        Assert.InRange(total, 1, ushort.MaxValue);
        Assert.Equal(Math.Min(frames, DivoomProtocol.MaxAnimationFrames) * 1028, total);
    }

    [Fact] // 1.12
    public void Sampling_frames_keeps_the_length()
    {
        var limited = Animation(98).LimitFrames(49);
        Assert.Equal(49, limited.Frames.Count);
        Assert.Equal(9800, limited.DelaysMs.Sum());
        Assert.Equal(96, limited.Frames[48][0]);
    }

    private sealed class Transcripts : IDisposable
    {
        public string File { get; } = Path.Combine(AppPaths.DataFolder, $"{Guid.NewGuid():N}.jsonl");
        public Transcripts() => System.IO.File.WriteAllText(File, "{}\n");
        public IEnumerable<(string, AgentKind, string)> Discover(DateTime now) =>
            AgentSources.IsRecent(File, now) ? [("test:1", AgentKind.Codex, File)] : [];
        public void Dispose() => System.IO.File.Delete(File);
    }

    [Fact] // 1.13
    public void Old_conversations_are_dropped()
    {
        using var transcripts = new Transcripts();
        var watcher = new AgentWatcher(() => true, transcripts.Discover);
        var now = DateTime.UtcNow;
        watcher.Tick(now);
        Assert.Equal(1, watcher.Following);
        watcher.Tick(now.AddHours(23));
        Assert.Equal(1, watcher.Following);
        watcher.Tick(now.AddHours(25));
        Assert.Equal(0, watcher.Following);
    }

    [Fact] // 1.13
    public void Transcripts_are_not_read_while_nobody_uses_them()
    {
        using var transcripts = new Transcripts();
        bool alerts = true;
        int looks = 0;
        var watcher = new AgentWatcher(() => alerts, now => { looks++; return transcripts.Discover(now); });
        var now = DateTime.UtcNow;
        watcher.Tick(now);
        alerts = false;
        watcher.Tick(now.AddSeconds(10));
        Assert.Equal((0, 1), (watcher.Following, looks));

        watcher.ShownInPage = true;
        watcher.Tick(now.AddSeconds(20));
        Assert.Equal((1, 2), (watcher.Following, looks));
    }

    [Theory] // 1.14
    [InlineData(16, 1)]
    [InlineData(32, 2)]
    [InlineData(64, 4)]
    public void The_timer_shows_three_digit_minutes_whole(int size, int scale)
    {
        Assert.InRange(PixelFont.Measure("600", scale), 1, size);
        var pixels = Screens.Timer(TimeSpan.FromMinutes(600), 0, TimerPhase.Timer, paused: false, size);

        // The same digits drawn on their own: all their pixels are there, none cut.
        var alone = new PixelCanvas(size);
        int top = size >= 32 ? 2 * scale : 1;
        alone.DrawText("600", (size - PixelFont.Measure("600", scale)) / 2, top, Screens.PhaseColor(TimerPhase.Timer), scale);
        int rows = (top + PixelFont.Height * scale) * size * 3;
        Assert.Equal(alone.Pixels[..rows], pixels[..rows]);
        Assert.Equal("600".Sum(c => PixelFont.Glyph(c).Sum(r => r.Count(p => p == '#'))) * scale * scale,
            pixels[..rows].Chunk(3).Count(p => p.Any(b => b != 0)));
    }
}
