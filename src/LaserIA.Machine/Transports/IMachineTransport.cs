using System.Threading.Channels;

namespace LaserIA.Machine.Transports;

public interface IMachineTransport : IAsyncDisposable
{
    string TransportName { get; }
    bool IsConnected { get; }
    ChannelReader<string> IncomingLines { get; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();
    Task SendLineAsync(string line, CancellationToken ct = default);
    Task SendRealtimeByteAsync(byte b, CancellationToken ct = default);
}

public sealed record SerialPortDescriptor(string PortName, string Description);
