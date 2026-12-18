using System.Globalization;
using System.Threading.Channels;
using LaserIA.Core.GCode;

namespace LaserIA.Machine.Transports;

public sealed class VirtualGrblEmulatorTransport : IMachineTransport
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly Queue<string> _motionQueue = new();
    private readonly object _stateLock = new();
    private readonly Dictionary<int, double> _grblSettings = new()
    {
        [0] = 10, [1] = 25, [2] = 0, [3] = 0, [4] = 0, [5] = 0, [6] = 0,
        [10] = 1, [11] = 0.01, [12] = 0.002, [13] = 0,
        [20] = 0, [21] = 0, [22] = 1, [23] = 3, [24] = 100, [25] = 2000, [26] = 250, [27] = 2,
        [30] = 1000, [31] = 0, [32] = 1,
        [100] = 80, [101] = 80, [102] = 80,
        [110] = 6000, [111] = 6000, [112] = 1000,
        [120] = 500, [121] = 500, [122] = 200,
        [130] = 400, [131] = 400, [132] = 100
    };

    private CancellationTokenSource? _simCts;
    private Task? _simTask;

    private bool _connected;
    private string _state = "Idle";
    private double _mPosX, _mPosY, _mPosZ;
    private double _wcoX, _wcoY, _wcoZ;
    private double _targetX, _targetY, _targetZ;
    private bool _hasActiveMove;
    private double _currentF = 1500;
    private double _currentS = 0;
    private int _ovFeed = 100, _ovRapid = 100, _ovSpindle = 100;
    private bool _absolute = true;
    private int _modalG = 0;
    private bool _holdRequested;

    public string TransportName => "Emulador GRBL 1.1 Virtual";
    public bool IsConnected => _connected;
    public ChannelReader<string> IncomingLines => _incoming.Reader;

    public double CurrentX { get { lock (_stateLock) return _mPosX - _wcoX; } }
    public double CurrentY { get { lock (_stateLock) return _mPosY - _wcoY; } }
    public double CurrentZ { get { lock (_stateLock) return _mPosZ - _wcoZ; } }
    public string CurrentState { get { lock (_stateLock) return _state; } }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_connected) return;
        _connected = true;
        lock (_stateLock)
        {
            _state = "Idle";
            _holdRequested = false;
            _hasActiveMove = false;
            _motionQueue.Clear();
        }
        _simCts = new CancellationTokenSource();
        _simTask = Task.Run(() => SimulationLoopAsync(_simCts.Token), ct);

        await _incoming.Writer.WriteAsync("Grbl 1.1h ['$' for help]", ct);
    }

    private async Task SimulationLoopAsync(CancellationToken ct)
    {
        var lastTick = DateTime.UtcNow;
        while (!ct.IsCancellationRequested && _connected)
        {
            try
            {
                await Task.Delay(15, ct);
                var now = DateTime.UtcNow;
                var dtMin = (now - lastTick).TotalMinutes;
                lastTick = now;

                var acks = new List<string>();
                lock (_stateLock)
                {
                    if (_holdRequested)
                    {
                        _state = "Hold:0";
                        continue;
                    }

                    while (!_hasActiveMove && _motionQueue.Count > 0)
                    {
                        var nextLine = _motionQueue.Dequeue();
                        PrepareNextCommandLocked(nextLine);
                        acks.Add("ok");
                    }

                    if (_hasActiveMove)
                    {
                        var effSpeed = _modalG == 0
                            ? 6000.0 * (_ovRapid / 100.0)
                            : Math.Max(60.0, _currentF * (_ovFeed / 100.0));

                        var stepDist = effSpeed * Math.Max(0.0001, dtMin);
                        var dx = _targetX - _mPosX;
                        var dy = _targetY - _mPosY;
                        var dz = _targetZ - _mPosZ;
                        var rem = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                        if (rem <= stepDist || rem < 1e-4)
                        {
                            _mPosX = _targetX;
                            _mPosY = _targetY;
                            _mPosZ = _targetZ;
                            _hasActiveMove = false;
                            if (_motionQueue.Count == 0)
                                _state = "Idle";
                        }
                        else
                        {
                            var ratio = stepDist / rem;
                            _mPosX += dx * ratio;
                            _mPosY += dy * ratio;
                            _mPosZ += dz * ratio;
                        }
                    }
                    else if (_motionQueue.Count == 0 && _state is "Run" or "Jog")
                    {
                        _state = "Idle";
                    }
                }

                foreach (var ack in acks)
                    await _incoming.Writer.WriteAsync(ack, ct);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private void PrepareNextCommandLocked(string line)
    {
        if (line.StartsWith(';'))
            return;

        if (line.StartsWith("$J=", StringComparison.OrdinalIgnoreCase))
        {
            var sub = GCodeParser.ParseLine(line[3..]);
            if (sub != null)
            {
                bool rel = sub.G == 91 || (!_absolute && sub.G != 90);
                double wx = _mPosX - _wcoX, wy = _mPosY - _wcoY, wz = _mPosZ - _wcoZ;
                _targetX = (sub.X.HasValue ? (rel ? wx + sub.X.Value : sub.X.Value) : wx) + _wcoX;
                _targetY = (sub.Y.HasValue ? (rel ? wy + sub.Y.Value : sub.Y.Value) : wy) + _wcoY;
                _targetZ = (sub.Z.HasValue ? (rel ? wz + sub.Z.Value : sub.Z.Value) : wz) + _wcoZ;
                if (sub.F.HasValue && sub.F.Value > 0) _currentF = sub.F.Value;
                _modalG = 1;
                _hasActiveMove = true;
                _state = "Jog";
            }
            return;
        }

        var cmd = GCodeParser.ParseLine(line);
        if (cmd == null) return;

        if (cmd.G == 90) _absolute = true;
        else if (cmd.G == 91) _absolute = false;

        if (cmd.G == 92)
        {
            if (cmd.X.HasValue) _wcoX = _mPosX - cmd.X.Value;
            if (cmd.Y.HasValue) _wcoY = _mPosY - cmd.Y.Value;
            if (cmd.Z.HasValue) _wcoZ = _mPosZ - cmd.Z.Value;
            return;
        }

        if (cmd.M == 5) _currentS = 0;
        if (cmd.S.HasValue) _currentS = cmd.S.Value;
        if (cmd.F.HasValue && cmd.F.Value > 0) _currentF = cmd.F.Value;
        if (cmd.G is 0 or 1 or 2 or 3) _modalG = cmd.G.Value;

        if (cmd.IsMovement)
        {
            double wx = _mPosX - _wcoX, wy = _mPosY - _wcoY, wz = _mPosZ - _wcoZ;
            _targetX = (cmd.X.HasValue ? (_absolute ? cmd.X.Value : wx + cmd.X.Value) : wx) + _wcoX;
            _targetY = (cmd.Y.HasValue ? (_absolute ? cmd.Y.Value : wy + cmd.Y.Value) : wy) + _wcoY;
            _targetZ = (cmd.Z.HasValue ? (_absolute ? cmd.Z.Value : wz + cmd.Z.Value) : wz) + _wcoZ;
            _hasActiveMove = true;
            _state = "Run";
        }
    }

    public async Task SendLineAsync(string line, CancellationToken ct = default)
    {
        if (!_connected)
            throw new InvalidOperationException("Emulador não conectado.");

        var trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            await _incoming.Writer.WriteAsync("ok", ct);
            return;
        }

        if (trimmed == "?")
        {
            await _incoming.Writer.WriteAsync(BuildStatusReport(), ct);
            return;
        }

        if (trimmed == "$$")
        {
            List<string> lines;
            lock (_stateLock)
                lines = _grblSettings.OrderBy(kv => kv.Key).Select(kv => $"${kv.Key}={kv.Value.ToString("0.###", CultureInfo.InvariantCulture)}").ToList();
            foreach (var l in lines)
                await _incoming.Writer.WriteAsync(l, ct);
            await _incoming.Writer.WriteAsync("ok", ct);
            return;
        }

        if (trimmed.StartsWith("$") && trimmed.Contains('='))
        {
            if (!trimmed.StartsWith("$J=", StringComparison.OrdinalIgnoreCase))
            {
                var eq = trimmed.IndexOf('=');
                if (int.TryParse(trimmed[1..eq], out int key) &&
                    double.TryParse(trimmed[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                {
                    lock (_stateLock) _grblSettings[key] = val;
                    await _incoming.Writer.WriteAsync("ok", ct);
                    return;
                }
            }
        }

        if (string.Equals(trimmed, "$H", StringComparison.OrdinalIgnoreCase))
        {
            lock (_stateLock)
            {
                _motionQueue.Clear();
                _hasActiveMove = false;
                _mPosX = 0; _mPosY = 0; _mPosZ = 0;
                _state = "Idle";
            }
            await _incoming.Writer.WriteAsync("ok", ct);
            return;
        }

        if (string.Equals(trimmed, "$X", StringComparison.OrdinalIgnoreCase))
        {
            lock (_stateLock)
            {
                if (_state.StartsWith("Alarm", StringComparison.OrdinalIgnoreCase))
                    _state = "Idle";
            }
            await _incoming.Writer.WriteAsync("ok", ct);
            return;
        }

        lock (_stateLock)
        {
            _motionQueue.Enqueue(trimmed);
        }
    }

    public async Task SendRealtimeByteAsync(byte b, CancellationToken ct = default)
    {
        if (!_connected) return;
        string? extraMsg = null;

        switch (b)
        {
            case (byte)'?':
                extraMsg = BuildStatusReport();
                break;
            case (byte)'!':
                lock (_stateLock) { _holdRequested = true; _state = "Hold:0"; }
                break;
            case (byte)'~':
                lock (_stateLock) { _holdRequested = false; _state = _hasActiveMove || _motionQueue.Count > 0 ? "Run" : "Idle"; }
                break;
            case 0x18: // Ctrl-X Soft-Reset
                lock (_stateLock)
                {
                    _motionQueue.Clear();
                    _hasActiveMove = false;
                    _holdRequested = false;
                    _currentS = 0;
                    _state = "Idle";
                }
                extraMsg = "Grbl 1.1h ['$' for help]";
                break;
            case 0x85: // Jog cancel
                lock (_stateLock)
                {
                    _motionQueue.Clear();
                    _hasActiveMove = false;
                    if (_state == "Jog") _state = "Idle";
                }
                break;
            case 0x90: lock (_stateLock) _ovFeed = 100; break;
            case 0x91: lock (_stateLock) _ovFeed = Math.Min(200, _ovFeed + 10); break;
            case 0x92: lock (_stateLock) _ovFeed = Math.Max(10, _ovFeed - 10); break;
            case 0x99: lock (_stateLock) _ovSpindle = 100; break;
            case 0x9A: lock (_stateLock) _ovSpindle = Math.Min(200, _ovSpindle + 10); break;
            case 0x9B: lock (_stateLock) _ovSpindle = Math.Max(10, _ovSpindle - 10); break;
            case 0x95: lock (_stateLock) _ovRapid = 100; break;
            case 0x96: lock (_stateLock) _ovRapid = 50; break;
            case 0x97: lock (_stateLock) _ovRapid = 25; break;
        }

        if (extraMsg != null)
            await _incoming.Writer.WriteAsync(extraMsg, ct);
    }

    private string BuildStatusReport()
    {
        lock (_stateLock)
        {
            double effS = _currentS * (_ovSpindle / 100.0);
            return string.Format(
                CultureInfo.InvariantCulture,
                "<{0}|MPos:{1:0.000},{2:0.000},{3:0.000}|WCO:{4:0.000},{5:0.000},{6:0.000}|FS:{7:0},{8:0}|Ov:{9},{10},{11}>",
                _state, _mPosX, _mPosY, _mPosZ, _wcoX, _wcoY, _wcoZ, _currentF, effS, _ovFeed, _ovRapid, _ovSpindle);
        }
    }

    public async Task DisconnectAsync()
    {
        _connected = false;
        try { _simCts?.Cancel(); } catch { }
        if (_simTask != null)
        {
            try { await _simTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        _simCts?.Dispose();
        _simCts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _incoming.Writer.TryComplete();
    }
}
