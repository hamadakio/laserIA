using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace LaserIA.Machine.Transports;

public sealed class TelnetTransport : IMachineTransport
{
    private readonly string _host;
    private readonly int _port;
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private Task? _readTask;

    public string TransportName => $"Wi-Fi Telnet ({_host}:{_port})";
    public bool IsConnected => _client is { Connected: true } && _stream != null;
    public ChannelReader<string> IncomingLines => _incoming.Reader;

    public TelnetTransport(string host, int port = 23)
    {
        _host = host.Trim();
        _port = port > 0 ? port : 23;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(_host, _port, ct);
        _stream = _client.GetStream();
        _cts = new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoopAsync(_cts.Token));
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        if (_stream == null) return;
        using var reader = new StreamReader(_stream, Encoding.ASCII, leaveOpen: true);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                    await _incoming.Writer.WriteAsync(trimmed, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _incoming.Writer.TryWrite($"[TELNET_ERROR] {ex.Message}");
                break;
            }
        }
    }

    public async Task SendLineAsync(string line, CancellationToken ct = default)
    {
        if (_stream == null || !IsConnected)
            throw new InvalidOperationException("Conexão Telnet não está ativa.");

        await _writeLock.WaitAsync(ct);
        try
        {
            var bytes = Encoding.ASCII.GetBytes(line.TrimEnd('\r', '\n') + "\n");
            await _stream.WriteAsync(bytes, ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendRealtimeByteAsync(byte b, CancellationToken ct = default)
    {
        if (_stream == null || !IsConnected) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            await _stream.WriteAsync(new[] { b }, ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        try { _cts?.Cancel(); } catch { }
        if (_readTask != null)
        {
            try { await _readTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        try { _stream?.Dispose(); } catch { }
        try { _client?.Close(); _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
        _cts?.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _incoming.Writer.TryComplete();
        _writeLock.Dispose();
    }
}
