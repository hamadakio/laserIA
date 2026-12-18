using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace LaserIA.Machine.Transports;

public sealed class Esp8266WebSocketTransport : IMachineTransport
{
    private readonly Uri _uri;
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _readTask;

    public string TransportName => $"ESP8266/FluidNC WS ({_uri})";
    public bool IsConnected => _ws is { State: WebSocketState.Open };
    public ChannelReader<string> IncomingLines => _incoming.Reader;

    public Esp8266WebSocketTransport(string url)
    {
        if (!url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
        {
            url = $"ws://{url.Trim()}:81/";
        }
        _uri = new Uri(url);
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        _ws = new ClientWebSocket();
        await _ws.ConnectAsync(_uri, ct);
        _cts = new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoopAsync(_cts.Token));
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        if (_ws == null) return;
        var buffer = new byte[4096];
        var sb = new StringBuilder();

        while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
        {
            try
            {
                var res = await _ws.ReceiveAsync(buffer, ct);
                if (res.MessageType == WebSocketMessageType.Close) break;

                var chunk = Encoding.UTF8.GetString(buffer, 0, res.Count);
                sb.Append(chunk);
                if (res.EndOfMessage)
                {
                    var lines = sb.ToString().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    sb.Clear();
                    foreach (var line in lines)
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            await _incoming.Writer.WriteAsync(trimmed, ct);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _incoming.Writer.TryWrite($"[WS_ERROR] {ex.Message}");
                break;
            }
        }
    }

    public async Task SendLineAsync(string line, CancellationToken ct = default)
    {
        if (_ws is not { State: WebSocketState.Open })
            throw new InvalidOperationException("WebSocket da máquina não está conectado.");

        await _writeLock.WaitAsync(ct);
        try
        {
            var payload = Encoding.UTF8.GetBytes(line.TrimEnd('\r', '\n') + "\n");
            await _ws.SendAsync(payload, WebSocketMessageType.Text, true, ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendRealtimeByteAsync(byte b, CancellationToken ct = default)
    {
        if (_ws is not { State: WebSocketState.Open }) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            await _ws.SendAsync(new[] { b }, WebSocketMessageType.Binary, true, ct);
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
        try
        {
            if (_ws is { State: WebSocketState.Open })
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Bye", CancellationToken.None);
            _ws?.Dispose();
        }
        catch { }
        _ws = null;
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
