using System.IO.Ports;
using System.Text;
using System.Threading.Channels;

namespace LaserIA.Machine.Transports;

public sealed class SerialTransport : IMachineTransport
{
    private readonly string _portName;
    private readonly int _baudRate;
    private readonly bool _dtrEnable;
    private readonly bool _rtsEnable;
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private SerialPort? _port;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;

    public string TransportName => $"Serial ({_portName} @ {_baudRate})";
    public bool IsConnected => _port is { IsOpen: true };
    public ChannelReader<string> IncomingLines => _incoming.Reader;

    public SerialTransport(string portName, int baudRate = 115200, bool dtrEnable = true, bool rtsEnable = false)
    {
        _portName = portName;
        _baudRate = baudRate > 0 ? baudRate : 115200;
        _dtrEnable = dtrEnable;
        _rtsEnable = rtsEnable;
    }

    public static List<SerialPortDescriptor> ListAvailablePorts()
    {
        var names = SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return names.Select(n => new SerialPortDescriptor(n, $"Porta Serial {n}")).ToList();
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return Task.CompletedTask;

        _port = new SerialPort(_portName, _baudRate, Parity.None, 8, StopBits.One)
        {
            NewLine = "\n",
            ReadTimeout = 500,
            WriteTimeout = 2000,
            DtrEnable = _dtrEnable,
            RtsEnable = _rtsEnable,
            Encoding = Encoding.ASCII
        };
        _port.Open();

        _readCts = new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoopAsync(_readCts.Token));
        return Task.CompletedTask;
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new byte[1024];

        while (!ct.IsCancellationRequested && _port is { IsOpen: true })
        {
            try
            {
                if (_port.BytesToRead > 0)
                {
                    int read = _port.BaseStream.Read(buffer, 0, Math.Min(buffer.Length, _port.BytesToRead));
                    for (int i = 0; i < read; i++)
                    {
                        char c = (char)buffer[i];
                        if (c == '\r') continue;
                        if (c == '\n')
                        {
                            var line = sb.ToString().Trim();
                            sb.Clear();
                            if (line.Length > 0)
                                await _incoming.Writer.WriteAsync(line, ct);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                    }
                }
                else
                {
                    await Task.Delay(8, ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (TimeoutException) { }
            catch (Exception ex)
            {
                _incoming.Writer.TryWrite($"[SERIAL_ERROR] {ex.Message}");
                break;
            }
        }
    }

    public async Task SendLineAsync(string line, CancellationToken ct = default)
    {
        if (_port is not { IsOpen: true })
            throw new InvalidOperationException("Porta serial não está aberta.");

        await _writeLock.WaitAsync(ct);
        try
        {
            var payload = Encoding.ASCII.GetBytes(line.TrimEnd('\r', '\n') + "\n");
            await _port.BaseStream.WriteAsync(payload, ct);
            await _port.BaseStream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendRealtimeByteAsync(byte b, CancellationToken ct = default)
    {
        if (_port is not { IsOpen: true }) return;
        await _writeLock.WaitAsync(ct);
        try
        {
            await _port.BaseStream.WriteAsync(new[] { b }, ct);
            await _port.BaseStream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        try { _readCts?.Cancel(); } catch { }
        if (_readTask != null)
        {
            try { await _readTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        try
        {
            if (_port is { IsOpen: true })
                _port.Close();
            _port?.Dispose();
        }
        catch { }
        _port = null;
        _readCts?.Dispose();
        _readCts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _incoming.Writer.TryComplete();
        _writeLock.Dispose();
    }
}
