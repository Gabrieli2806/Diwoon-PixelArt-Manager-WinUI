using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using DiwoonPixelArtManager.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DiwoonPixelArtManager.Tests;

public class StabilityTests
{
    private static string Log() => TestLog.Read();

    // ---------------------------------------------------------------- Loops

    [Fact]
    public async Task A_loop_goes_on_after_a_failure_and_logs_it_once()
    {
        using var stop = new CancellationTokenSource();
        var name = $"Loop {Guid.NewGuid():N}";
        int rounds = 0;
        var loop = BackgroundLoop.Start(name, () => TimeSpan.FromMilliseconds(5), () =>
            ++rounds <= 5 ? throw new FormatException("boom") : Task.CompletedTask, stop.Token);
        await Wait.Until(() => rounds > 8, "rounds after the failures");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);

        Assert.Single(Log().Split(name + " failed").Skip(1));
        Assert.Single(Log().Split(name + " works again").Skip(1));
        Assert.Contains(nameof(A_loop_goes_on_after_a_failure_and_logs_it_once), Log()); // The stack.
    }

    [Fact]
    public async Task The_sensors_go_on_after_an_unexpected_error()
    {
        var s = SettingsService.Instance.Settings;
        (s.MonitorIntervalSeconds, s.LibreHardwareMonitorUrl) = (1, "");
        var monitor = new SystemMonitorService();
        int samples = 0;
        monitor.SampleUpdated += _ => { if (++samples == 1) throw new FormatException("boom"); };
        monitor.Start();
        await Wait.Until(() => samples >= 2, "a second sample");
    }

    // ---------------------------------------------------------------- Log

    [Fact]
    public void Lines_written_while_the_log_is_in_use_are_not_lost()
    {
        var id = Guid.NewGuid().ToString("N");
        AppLog.Write($"{id} before");
        using (new FileStream(TestLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            AppLog.Write($"{id} during");
        AppLog.Write($"{id} after");
        Assert.Equal(["before", "during", "after"], Log().Split('\n').Where(l => l.Contains(id)).Select(l => l.TrimEnd().Split(' ')[^1]));
    }

    [Theory]
    [InlineData("No answer (192.168.1.50:80)", "No answer ([address]:80)")]
    [InlineData("refused 11:75:58:AB:cd:01", "refused [address]")]
    [InlineData("refused 117558ABCD01:00001101", "refused [address]:00001101")]
    [InlineData("http://127.0.0.1:10119/ Version=4.0.0.0, Windows 10.0.26300.0", "http://127.0.0.1:10119/ Version=4.0.0.0, Windows 10.0.26300.0")]
    public void Addresses_do_not_reach_the_log(string text, string expected) => Assert.Equal(expected, AppLog.Redact(text));

    [Fact]
    public void The_user_folder_does_not_reach_the_log() => Assert.Equal(@"%USERPROFILE%\a.png",
        AppLog.Redact(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\a.png"));

    // ---------------------------------------------------------------- Compact animations

    private static DisplayArt Colors(int count, int frames = 1) => new(16, Enumerable.Range(0, frames).Select(_ =>
        Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)(i % count), (byte)(255 - i % count), (byte)7 }).ToArray()).ToList(),
        Enumerable.Repeat(120, frames).ToList());

    /// <summary>The animation data without the packets around it, checking the packets on the way.</summary>
    private static byte[] Payload(IReadOnlyList<byte[]> packets)
    {
        var data = new List<byte>();
        for (int i = 0; i < packets.Count; i++)
        {
            var packet = packets[i];
            Assert.Equal((0x01, 0x49, 0x02), (packet[0], packet[3], packet[^1]));
            Assert.Equal(i, packet[6]);
            data.AddRange(packet[7..^3]);
        }
        Assert.All(packets, p => Assert.Equal(data.Count, p[4] | p[5] << 8));
        return data.ToArray();
    }

    /// <summary>Reads frames back the way RomRider's PROTOCOL.md describes them.</summary>
    private static List<byte[]> ReadFrames(byte[] data)
    {
        var frames = new List<byte[]>();
        for (int at = 0; at < data.Length;)
        {
            Assert.Equal(0xAA, data[at]);
            int size = data[at + 1] | data[at + 2] << 8;
            Assert.Equal(120, data[at + 3] | data[at + 4] << 8);
            Assert.Equal(0, data[at + 5]);
            int colors = data[at + 6] == 0 ? 256 : data[at + 6];
            int bits = 1;
            while (1 << bits < colors) bits++;
            int pixels = at + 7 + colors * 3;
            var rgb = new byte[768];
            for (int i = 0; i < 256; i++)
            {
                int index = 0;
                for (int b = 0; b < bits; b++)
                    index |= (data[pixels + (i * bits + b) / 8] >> ((i * bits + b) % 8) & 1) << b;
                Array.Copy(data, at + 7 + index * 3, rgb, i * 3, 3);
            }
            frames.Add(rgb);
            Assert.Equal(7 + colors * 3 + 256 * bits / 8, size);
            at += size;
        }
        return frames;
    }

    [Theory] // 4.2
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(255)]
    public void Compact_animations_carry_the_same_picture(int colors)
    {
        var art = Colors(colors, frames: 3);
        var frames = ReadFrames(Payload(DivoomProtocol.Animation(art, compact: true)));
        Assert.Equal(art.Frames, frames);
    }

    /// <summary>Hashes of what the code published in PROTOCOL.md gives for the pixels i % colors.</summary>
    [Theory] // 4.2
    [InlineData(1, 32, "66687aadf862bd77")]
    [InlineData(2, 32, "e0e77a507412b120")]
    [InlineData(3, 64, "b4e161405c43eeab")]
    [InlineData(5, 96, "15e5274d3c22f018")]
    [InlineData(16, 128, "f2ccabb7e6059b71")]
    [InlineData(17, 160, "4494d27c08725f21")]
    [InlineData(100, 224, "783c313de7931941")]
    public void Compact_pixels_match_the_published_code(int colors, int length, string hash)
    {
        var pixels = Payload(DivoomProtocol.Animation(Colors(colors), compact: true))[(7 + colors * 3)..];
        Assert.Equal(length, pixels.Length);
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(pixels))[..16]);
    }

    [Fact] // 4.2
    public void Animations_are_sent_as_always_unless_the_setting_is_on()
    {
        Assert.False(new Models.AppSettings().CompactAnimations);
        var data = Payload(DivoomProtocol.Animation(Colors(4, frames: 48)));
        Assert.Equal(48 * 1028, data.Length);
        Assert.Equal(255, data[6]);
        Assert.Equal(48 * (7 + 4 * 3 + 64), Payload(DivoomProtocol.Animation(Colors(4, frames: 48), compact: true)).Length);
    }

    // ---------------------------------------------------------------- GIF

    private static async Task<InMemoryRandomAccessStream> GifAsync(int size, params (uint Bgra, int Left, int FrameSize, byte Disposal)[] frames)
    {
        var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.GifEncoderId, stream);
        for (int i = 0; i < frames.Length; i++)
        {
            var (color, left, frameSize, disposal) = frames[i];
            var pixels = new byte[frameSize * frameSize * 4];
            for (int p = 0; p < pixels.Length; p += 4) BitConverter.TryWriteBytes(pixels.AsSpan(p), color);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)frameSize, (uint)frameSize, 96, 96, pixels);
            await encoder.BitmapProperties.SetPropertiesAsync(new Dictionary<string, BitmapTypedValue>
            {
                ["/grctlext/Delay"] = new((ushort)(10 + i), Windows.Foundation.PropertyType.UInt16),
                ["/grctlext/Disposal"] = new(disposal, Windows.Foundation.PropertyType.UInt8),
                ["/imgdesc/Left"] = new((ushort)left, Windows.Foundation.PropertyType.UInt16)
            });
            if (i < frames.Length - 1) await encoder.GoToNextFrameAsync();
        }
        await encoder.FlushAsync();
        stream.Seek(0);
        return stream;
    }

    [Fact] // 4.5
    public async Task Gif_frames_are_composed_as_before()
    {
        const uint red = 0xFFFF0000, green = 0xFF00FF00, blue = 0xFF0000FF;
        // A full red frame that stays, green on the left that is undone, blue on the right that is cleared, green on the left again.
        using var stream = await GifAsync(32, (red, 0, 32, 1), (green, 0, 16, 3), (blue, 16, 16, 2), (green, 0, 16, 1));
        var frames = await PixelImageService.DecodeAsync(stream, firstOnly: false, (pixels, width, _) =>
            string.Join(' ', new[] { 0, 16 }.Select(x => BitConverter.ToUInt32(pixels, (width + x) * 4).ToString("X8"))));
        Assert.Equal(["FFFF0000 FFFF0000", "FF00FF00 FFFF0000", "FFFF0000 FF0000FF", "FF00FF00 00000000"], frames.Select(f => f.Image));
        Assert.Equal([100, 110, 120, 130], frames.Select(f => f.DelayMs));
    }

    [Fact] // 4.5
    public async Task A_long_gif_does_not_hold_every_frame_at_full_size()
    {
        const int size = 400, count = 60;
        using var stream = await GifAsync(size, Enumerable.Range(0, count).Select(i => (0xFF000000u | (uint)i * 1000, 0, size, (byte)1)).ToArray());
        long before = GC.GetTotalMemory(forceFullCollection: true), most = 0;
        await PixelImageService.DecodeAsync(stream, firstOnly: false, (_, _, _) =>
        {
            most = Math.Max(most, GC.GetTotalMemory(forceFullCollection: true) - before);
            return 0;
        });
        // Every frame is 640 kB: all of them, 38 MB.
        Assert.InRange(most, 0, 5 * size * size * 4);
    }
}
