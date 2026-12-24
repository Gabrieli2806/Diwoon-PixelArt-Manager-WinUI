using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DiwoonPixelArtManager.Tests;

internal static class TestImages
{
    public static byte[] SolidBmp(int width, int height, byte r, byte g, byte b)
    {
        int stride = (width * 3 + 3) / 4 * 4;
        var file = new byte[54 + stride * height];
        using var writer = new BinaryWriter(new MemoryStream(file));
        writer.Write((byte)'B'); writer.Write((byte)'M');
        writer.Write(file.Length); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(width); writer.Write(height);
        writer.Write((short)1); writer.Write((short)24);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = 54 + y * stride + x * 3;
                (file[i], file[i + 1], file[i + 2]) = (b, g, r);
            }
        return file;
    }

    /// <summary>64×64 noise from a fixed seed, encoded by Windows.</summary>
    public static async Task<byte[]> NoiseAsync(Guid encoderId)
    {
        var pixels = new byte[64 * 64 * 4];
        new Random(1).NextBytes(pixels);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(encoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 64, 64, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
