using System.Net;
using System.Net.Sockets;
using DiwoonPixelArtManager.Services;

namespace DiwoonPixelArtManager.Tests;

/// <summary>
/// The Bluetooth transport over a local TCP connection: the Bluetooth library also gives a NetworkStream over a Windows
/// socket. No Bluetooth is used.
/// </summary>
public sealed class BluetoothTransportTests : IDisposable
{
    private readonly BluetoothTransport _transport = new(new DeviceEntry(DeviceKind.Bluetooth, "Test", "test"), () => s_compact);
    private static bool s_compact;
    private readonly Socket _display;

    public BluetoothTransportTests()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var app = new Socket(SocketType.Stream, ProtocolType.Tcp);
        app.Connect(listener.LocalEndpoint);
        _display = listener.AcceptSocket();
        _transport.Attach(new NetworkStream(app, ownsSocket: true));
    }

    public void Dispose()
    {
        _transport.Dispose();
        _display.Dispose();
    }

    [Fact]
    public async Task A_display_that_closes_is_noticed_without_sending_anything()
    {
        await Task.Delay(100);
        Assert.False(_transport.Closed.IsCompleted);
        Assert.Equal(0, _display.Available);
        _display.Shutdown(SocketShutdown.Both);
        await _transport.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_link_that_breaks_is_noticed()
    {
        _display.LingerState = new LingerOption(true, 0);
        _display.Close();
        await _transport.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task What_the_display_says_is_read_and_does_not_get_in_the_way_of_sending()
    {
        _display.Send(new byte[5000]);
        var packet = DivoomProtocol.Brightness(50);
        await _transport.SendAsync(packet).WaitAsync(TimeSpan.FromSeconds(5));
        var received = new byte[packet.Length];
        Assert.Equal(packet.Length, await _display.ReceiveAsync(received).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(packet, received);
        Assert.False(_transport.Closed.IsCompleted);
    }

    [Fact] // 4.2
    public async Task The_setting_decides_how_animations_are_sent()
    {
        var art = new DisplayArt(16, [new byte[768], Enumerable.Repeat((byte)9, 768).ToArray()], [100, 100]);
        foreach (bool compact in new[] { false, true, false })
        {
            s_compact = compact;
            var expected = DivoomProtocol.Animation(art, compact).SelectMany(p => p).ToArray();
            Assert.True(await _transport.ShowArtAsync(art));
            var received = new byte[expected.Length];
            for (int read = 0; read < received.Length;)
                read += await _display.ReceiveAsync(received.AsMemory(read)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expected, received);
            Assert.Equal(0, _display.Available);
        }
    }

    [Fact]
    public async Task Closing_from_this_side_also_ends_it()
    {
        _transport.Dispose();
        await _transport.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<DeviceLostException>(() => _transport.SendAsync([1]));
    }
}
