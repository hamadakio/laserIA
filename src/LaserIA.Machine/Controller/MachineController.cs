using System.Collections.Concurrent;
using System.Globalization;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using LaserIA.Machine.Drivers;
using LaserIA.Machine.Transports;

namespace LaserIA.Machine.Controller;

public enum StreamingMode
{
    Buffered = 0,
    Synchronous = 1,
    RepeatOnError = 2
}

public sealed record JobProgress(
    bool IsRunning,
    bool IsPaused,
    int SentLines,
    int CompletedLines,
    int TotalLines,
    double Percent,
    TimeSpan Elapsed,
    TimeSpan EstimatedRemaining,
    int CurrentLineNumber = 0,
    string CurrentLineText = "",
    string JobName = "",
    string Status = "Idle",
    string? StatusMessage = null);

public sealed record JobCompletionEvent(
    string JobName,
    string Status,
    TimeSpan Elapsed,
    int CompletedLines,
    int TotalLines,
    bool ReturnedToOrigin,
    string? ErrorMessage = null);

public sealed record ManualFocusPrompt(
    string Instruction,
    double DeltaMm,
    string PassLabel,
    DateTime TimestampUtc);

public sealed class MachineController : IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _framingLock = new(1, 1);
    private readonly ConcurrentDictionary<int, double> _grblSettings = new();
    private readonly ConcurrentQueue<string> _consoleHistory = new();
    private readonly Queue<TaskCompletionSource<bool>> _syncAckWaiters = new();
    private readonly object _ackLock = new();

    private IMachineTransport? _transport;
    private IFirmwareDriver _driver = new GrblDriver();
    private CancellationTokenSource? _sessionCts;
    private Task? _rxTask;
    private Task? _pollTask;
    private CancellationTokenSource? _jobCts;
    private Task? _jobTask;
    private CancellationTokenSource? _framingCts;
    private Task? _framingTask;

    private MachineTelemetry _telemetry = new(false, MachineState.Disconnected, "Disconnected", 0, 0, 0, 0, 0, 0, 0, 0, 100, 100, 100);
    private JobProgress _jobProgress = new(false, false, 0, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero);

    // Buffered streaming accounting
    private readonly Queue<int> _inFlightLineLengths = new();
    private readonly ConcurrentQueue<string> _recentJobLines = new();
    private List<string> _activeJobLines = new();
    private string _currentJobName = string.Empty;
    private TimeSpan? _estimatedJobDuration;
    private TimeSpan _pausedAccumulated = TimeSpan.Zero;
    private DateTime? _pauseStartedUtc;
    private int _inFlightBytes = 0;
    private int _completedLines = 0;
    private int _totalJobLines = 0;
    private DateTime _jobStartUtc;
    private bool _isPaused;
    private TaskCompletionSource<bool>? _manualFocusTcs;
    private ManualFocusPrompt? _currentManualFocusPrompt;

    public bool IsConnected => _transport is { IsConnected: true };
    public bool IsJobRunning => _jobProgress.IsRunning;
    public bool IsFraming => _framingTask is { IsCompleted: false };
    public bool CanStartJob => IsConnected && !IsJobRunning && _telemetry.State is MachineState.Idle or MachineState.Check;
    public string ActiveTransportName => _transport?.TransportName ?? "Desconectado";
    public MachineTelemetry Telemetry => _telemetry;
    public JobProgress CurrentJobProgress => _jobProgress;
    public ManualFocusPrompt? CurrentManualFocusPrompt => _currentManualFocusPrompt;

    public event Action<MachineTelemetry>? TelemetryUpdated;
    public event Action<JobProgress>? JobProgressUpdated;
    public event Action<JobCompletionEvent>? JobFinished;
    public event Action<string>? ConsoleLineLogged;
    public event Action<string>? AlarmRaised;
    public event Action<ManualFocusPrompt>? ManualFocusRequired;

    public bool ConfirmManualFocusStep()
    {
        var tcs = _manualFocusTcs;
        _currentManualFocusPrompt = null;
        if (tcs == null) return false;
        return tcs.TrySetResult(true);
    }

    public IReadOnlyList<string> GetConsoleSnapshot() => _consoleHistory.ToArray();
    public IReadOnlyList<string> GetRecentJobLinesSnapshot() => _recentJobLines.ToArray();
    public IReadOnlyList<string> GetActiveJobLinesSnapshot() => _activeJobLines.ToArray();
    public IReadOnlyDictionary<int, double> GetGrblSettingsSnapshot() => new Dictionary<int, double>(_grblSettings);

    public async Task ConnectAsync(IMachineTransport transport, FirmwareKind firmware = FirmwareKind.Grbl, CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            await DisconnectUnsafeAsync();

            _driver = FirmwareDriverFactory.Create(firmware);
            _transport = transport;
            UpdateTelemetry(_telemetry with { IsConnected = false, State = MachineState.Connecting, RawState = "Connecting" });

            await _transport.ConnectAsync(ct);
            LogConsole($"[INFO] Conectado via {_transport.TransportName} ({firmware})");

            _sessionCts = new CancellationTokenSource();
            _rxTask = Task.Run(() => RxLoopAsync(_sessionCts.Token), CancellationToken.None);
            _pollTask = Task.Run(() => PollLoopAsync(_sessionCts.Token), CancellationToken.None);

            UpdateTelemetry(_telemetry with { IsConnected = true, State = MachineState.Idle, RawState = "Idle" });
            await QueryStatusAsync(ct);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await DisconnectUnsafeAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task DisconnectUnsafeAsync()
    {
        try { _framingCts?.Cancel(); } catch { }
        if (_framingTask != null) { try { await _framingTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { } }

        try { _jobCts?.Cancel(); } catch { }
        if (_jobTask != null) { try { await _jobTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }

        try { _sessionCts?.Cancel(); } catch { }
        if (_pollTask != null) { try { await _pollTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { } }
        if (_rxTask != null) { try { await _rxTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { } }

        if (_transport != null)
        {
            await _transport.DisposeAsync();
            _transport = null;
        }

        lock (_ackLock)
        {
            while (_syncAckWaiters.Count > 0)
                _syncAckWaiters.Dequeue().TrySetCanceled();
            _inFlightLineLengths.Clear();
            _inFlightBytes = 0;
        }

        _framingCts?.Dispose(); _framingCts = null; _framingTask = null;
        _jobCts?.Dispose(); _jobCts = null; _jobTask = null;
        _sessionCts?.Dispose(); _sessionCts = null; _rxTask = null; _pollTask = null;

        _jobProgress = new(false, false, 0, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero);
        UpdateTelemetry(new(false, MachineState.Disconnected, "Disconnected", 0, 0, 0, 0, 0, 0, 0, 0, 100, 100, 100));
        JobProgressUpdated?.Invoke(_jobProgress);
    }

    public async Task EmergencyStopAsync()
    {
        try { _framingCts?.Cancel(); } catch { }
        try { _jobCts?.Cancel(); } catch { }
        _manualFocusTcs?.TrySetCanceled();
        _currentManualFocusPrompt = null;
        _isPaused = false;
        if (_transport is { IsConnected: true })
        {
            try
            {
                if (_driver.SoftResetRealtimeByte.HasValue)
                    await _transport.SendRealtimeByteAsync(_driver.SoftResetRealtimeByte.Value);
                await _transport.SendLineAsync(_driver.BuildLaserOffCommand());
            }
            catch { }
        }
        lock (_ackLock)
        {
            while (_syncAckWaiters.Count > 0)
                _syncAckWaiters.Dequeue().TrySetCanceled();
            _inFlightLineLengths.Clear();
            _inFlightBytes = 0;
        }
        LogConsole("[EMERGENCY STOP] Laser desligado (M5) e Soft-Reset enviado.");
        _jobProgress = _jobProgress with { IsRunning = false, IsPaused = false };
        JobProgressUpdated?.Invoke(_jobProgress);
    }

    public async Task EmergencySafeShutdownAsync()
    {
        await EmergencyStopAsync();
        await DisconnectAsync();
    }

    public async Task QueryStatusAsync(CancellationToken ct = default)
    {
        if (_transport is not { IsConnected: true }) return;
        if (_driver.SupportsRealtimeStatusByte && _driver.StatusQueryRealtimeByte.HasValue)
            await _transport.SendRealtimeByteAsync(_driver.StatusQueryRealtimeByte.Value, ct);
        else
            await _transport.SendLineAsync(_driver.BuildStatusQueryCommand(), ct);
    }

    public async Task SendImmediateCommandAsync(string command, CancellationToken ct = default)
    {
        if (_transport is not { IsConnected: true })
            throw new InvalidOperationException("Máquina não conectada.");

        foreach (var raw in command.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            LogConsole($"> {line}");
            await _transport.SendLineAsync(line, ct);
        }
    }

    public async Task HomeAsync(CancellationToken ct = default) => await SendImmediateCommandAsync(_driver.BuildHomeCommand(), ct);
    public async Task UnlockAsync(CancellationToken ct = default) => await SendImmediateCommandAsync(_driver.BuildUnlockCommand(), ct);
    public async Task SetOriginZeroAsync(CancellationToken ct = default) => await SendImmediateCommandAsync(_driver.BuildSetOriginCommand(), ct);
    public async Task JogAsync(double dx, double dy, double dz, int feedMmMin, CancellationToken ct = default) =>
        await SendImmediateCommandAsync(_driver.BuildJogCommand(dx, dy, dz, feedMmMin), ct);

    public async Task JogCancelAsync(CancellationToken ct = default)
    {
        if (_transport is { IsConnected: true } && _driver.JogCancelRealtimeByte.HasValue)
            await _transport.SendRealtimeByteAsync(_driver.JogCancelRealtimeByte.Value, ct);
    }

    public async Task PauseJobAsync()
    {
        if (!_isPaused)
        {
            _isPaused = true;
            _pauseStartedUtc = DateTime.UtcNow;
        }
        if (_transport is { IsConnected: true } && _driver.PauseRealtimeByte.HasValue)
            await _transport.SendRealtimeByteAsync(_driver.PauseRealtimeByte.Value);
        _jobProgress = _jobProgress with { IsPaused = true, Status = "Paused" };
        JobProgressUpdated?.Invoke(_jobProgress);
    }

    public async Task ResumeJobAsync()
    {
        if (_isPaused)
        {
            _isPaused = false;
            if (_pauseStartedUtc.HasValue)
            {
                _pausedAccumulated += DateTime.UtcNow - _pauseStartedUtc.Value;
                _pauseStartedUtc = null;
            }
        }
        if (_transport is { IsConnected: true } && _driver.ResumeRealtimeByte.HasValue)
            await _transport.SendRealtimeByteAsync(_driver.ResumeRealtimeByte.Value);
        _jobProgress = _jobProgress with { IsPaused = false, Status = "Running" };
        JobProgressUpdated?.Invoke(_jobProgress);
    }

    public async Task SendOverrideAsync(string target, int deltaOrReset, CancellationToken ct = default)
    {
        if (_transport is not { IsConnected: true }) return;
        var b = _driver.GetOverrideByte(target, deltaOrReset);
        if (b.HasValue)
            await _transport.SendRealtimeByteAsync(b.Value, ct);
    }

    public async Task<IReadOnlyDictionary<int, double>> ReadGrblSettingsAsync(CancellationToken ct = default)
    {
        if (_transport is not { IsConnected: true })
            throw new InvalidOperationException("Máquina não conectada.");

        _grblSettings.Clear();
        await SendImmediateCommandAsync(_driver.BuildSettingsReadCommand(), ct);
        await Task.Delay(250, ct);
        return GetGrblSettingsSnapshot();
    }

    public async Task WriteGrblSettingAsync(int key, double value, CancellationToken ct = default)
    {
        await SendImmediateCommandAsync(_driver.BuildSettingWriteCommand(key, value), ct);
        _grblSettings[key] = value;
    }

    public async Task CancelFramingAsync()
    {
        var cts = _framingCts;
        var task = _framingTask;
        bool wasActive = task is { IsCompleted: false };

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }

        bool timedOut = false;
        if (task != null)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(1.5)); }
            catch (TimeoutException) { timedOut = true; }
            catch { }
        }

        if (wasActive && timedOut && _transport is { IsConnected: true })
        {
            try { await _transport.SendLineAsync(_driver.BuildLaserOffCommand()); } catch { }
        }

        cts?.Dispose();
        if (ReferenceEquals(_framingCts, cts)) _framingCts = null;
        if (ReferenceEquals(_framingTask, task)) _framingTask = null;
    }

    public async Task StartFramingAsync(string framingGCode, CancellationToken ct = default)
    {
        if (_transport is not { IsConnected: true })
            throw new InvalidOperationException("Máquina não conectada.");
        if (IsJobRunning)
            throw new InvalidOperationException("Não é possível fazer framing durante a execução de um trabalho.");

        var lines = framingGCode
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith(';'))
            .ToList();

        if (lines.Count == 0) return;

        await _framingLock.WaitAsync(ct);
        try
        {
            await CancelFramingAsync();
            _framingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _framingCts.Token;
            _framingTask = Task.Run(() => RunFramingLoopAsync(lines, token), CancellationToken.None);
        }
        finally
        {
            _framingLock.Release();
        }
    }

    public async Task RunFramingAsync(string framingGCode, CancellationToken ct = default)
    {
        await StartFramingAsync(framingGCode, ct);
        var task = _framingTask;
        if (task != null)
            await task;
    }

    private async Task RunFramingLoopAsync(List<string> lines, CancellationToken ct)
    {
        LogConsole($"[FRAMING] Executando contorno ({lines.Count} comandos)...");
        try
        {
            foreach (var line in lines)
            {
                ct.ThrowIfCancellationRequested();
                await SendLineWithAckAsync(line, TimeSpan.FromSeconds(15), ct);
            }
            LogConsole("[FRAMING] Concluído.");
        }
        catch (OperationCanceledException)
        {
            LogConsole("[FRAMING] Cancelado.");
            if (_transport is { IsConnected: true })
            {
                try { await SendLineWithAckAsync(_driver.BuildLaserOffCommand(), TimeSpan.FromSeconds(2), CancellationToken.None); }
                catch { }
            }
        }
        catch (Exception ex)
        {
            LogConsole($"[FRAMING ERROR] {ex.Message}");
            if (_transport is { IsConnected: true })
            {
                try { await _transport.SendLineAsync(_driver.BuildLaserOffCommand(), CancellationToken.None); }
                catch { }
            }
        }
    }

    private async Task SendLineWithAckAsync(string line, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_ackLock) _syncAckWaiters.Enqueue(tcs);

        await _transport!.SendLineAsync(line, ct);
        await tcs.Task.WaitAsync(timeout, ct);
    }

    public async Task StartStreamingAsync(
        IEnumerable<string> gcodeLines,
        StreamingMode mode = StreamingMode.Buffered,
        CancellationToken ct = default,
        bool returnToOriginOnComplete = false,
        double returnX = 0.0,
        double returnY = 0.0,
        string? jobName = null,
        TimeSpan? estimatedDuration = null,
        int startFromLine = 1,
        int exhaustPostJobSeconds = 0,
        string? exhaustOnCmd = null,
        string? exhaustOffCmd = null)
    {
        if (_transport is not { IsConnected: true })
            throw new InvalidOperationException("Máquina desconectada.");
        if (_jobProgress.IsRunning)
            throw new InvalidOperationException("Já existe um trabalho em execução.");

        if (IsFraming)
            await CancelFramingAsync();

        var rawLines = gcodeLines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && (!l.StartsWith(';') || l.StartsWith("; @MANUAL_Z_STEP", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (rawLines.Count == 0)
            throw new InvalidOperationException("Nenhum comando G-code executável para enviar.");

        var lines = startFromLine > 1
            ? JobRecoveryService.BuildResumeLines(rawLines, startFromLine)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith(';'))
                .ToList()
            : rawLines;

        if (startFromLine > 1)
            LogConsole($"[JOB] Retomando trabalho a partir da linha {Math.Clamp(startFromLine, 1, rawLines.Count)}/{rawLines.Count}.");

        _jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _isPaused = false;
        _pauseStartedUtc = null;
        _pausedAccumulated = TimeSpan.Zero;
        _totalJobLines = lines.Count;
        _completedLines = 0;
        _inFlightBytes = 0;
        _activeJobLines = lines;
        _currentJobName = string.IsNullOrWhiteSpace(jobName) ? "Trabalho Laser" : jobName.Trim();
        _estimatedJobDuration = estimatedDuration;
        while (_recentJobLines.TryDequeue(out _)) { }
        lock (_ackLock)
        {
            _inFlightLineLengths.Clear();
            _syncAckWaiters.Clear();
        }
        _jobStartUtc = DateTime.UtcNow;
        var initialEta = estimatedDuration.HasValue && estimatedDuration.Value > TimeSpan.Zero ? estimatedDuration.Value : TimeSpan.Zero;
        _jobProgress = new(true, false, 0, 0, _totalJobLines, 0, TimeSpan.Zero, initialEta, 0, lines[0], _currentJobName, "Running", null);
        JobProgressUpdated?.Invoke(_jobProgress);

        _jobTask = Task.Run(() => StreamLinesLoopAsync(
            lines, mode, returnToOriginOnComplete, returnX, returnY,
            exhaustPostJobSeconds, exhaustOnCmd, exhaustOffCmd, _jobCts.Token), CancellationToken.None);
    }

    private async Task StreamLinesLoopAsync(
        List<string> lines,
        StreamingMode mode,
        bool returnToOriginOnComplete,
        double returnX,
        double returnY,
        int exhaustPostJobSeconds,
        string? exhaustOnCmd,
        string? exhaustOffCmd,
        CancellationToken ct)
    {
        string finalStatus = "Completed";
        string? finalMessage = null;
        bool returnedToOrigin = false;

        try
        {
            int sent = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                while (_isPaused)
                {
                    UpdateProgress(sent, i);
                    await Task.Delay(50, ct);
                }

                var line = lines[i];
                if (line.StartsWith("; @MANUAL_Z_STEP", StringComparison.OrdinalIgnoreCase))
                {
                    // Drain any in-flight buffered commands before pausing for human Z adjustment
                    var wStart = DateTime.UtcNow;
                    while (!ct.IsCancellationRequested && (DateTime.UtcNow - wStart).TotalSeconds < 20)
                    {
                        int rem;
                        lock (_ackLock) rem = _inFlightLineLengths.Count;
                        if (rem == 0) break;
                        await Task.Delay(15, ct);
                    }
                    if (_transport is { IsConnected: true })
                        await SendLineWithAckAsync(_driver.BuildLaserOffCommand(), TimeSpan.FromSeconds(5), ct);

                    double deltaMm = 0.0;
                    string passLabel = "";
                    foreach (var tok in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (tok.StartsWith("delta=", StringComparison.OrdinalIgnoreCase) &&
                            double.TryParse(tok[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out var dVal))
                            deltaMm = Math.Abs(dVal);
                        else if (tok.StartsWith("pass=", StringComparison.OrdinalIgnoreCase))
                            passLabel = tok[5..];
                    }
                    string dirText = line.Contains("delta=-", StringComparison.OrdinalIgnoreCase) ? "baixar" : "subir";
                    string msg = string.Format(
                        CultureInfo.InvariantCulture,
                        "Foco manual ({0}): gire a torre espiral para {1} o cabeçote em {2:0.##} mm e confirme para continuar.",
                        string.IsNullOrEmpty(passLabel) ? "Z-Step" : $"passada {passLabel}", dirText, deltaMm);
                    var prompt = new ManualFocusPrompt(msg, deltaMm, passLabel, DateTime.UtcNow);
                    _currentManualFocusPrompt = prompt;
                    var focusTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _manualFocusTcs = focusTcs;
                    _pauseStartedUtc = DateTime.UtcNow;
                    _jobProgress = _jobProgress with { IsPaused = true, Status = "WaitingManualFocus", StatusMessage = msg };
                    JobProgressUpdated?.Invoke(_jobProgress);
                    LogConsole($"[FOCO MANUAL] {msg}");
                    ManualFocusRequired?.Invoke(prompt);
                    using (ct.Register(() => focusTcs.TrySetCanceled(ct)))
                        await focusTcs.Task;
                    _manualFocusTcs = null;
                    _currentManualFocusPrompt = null;
                    if (_pauseStartedUtc.HasValue)
                    {
                        _pausedAccumulated += DateTime.UtcNow - _pauseStartedUtc.Value;
                        _pauseStartedUtc = null;
                    }
                    _jobProgress = _jobProgress with { IsPaused = false, Status = "Running", StatusMessage = null };
                    JobProgressUpdated?.Invoke(_jobProgress);
                    sent++;
                    continue;
                }

                var byteLen = line.Length + 1;

                if (mode == StreamingMode.Buffered)
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int currentInFlight;
                        lock (_ackLock) currentInFlight = _inFlightBytes;
                        if (currentInFlight + byteLen <= _driver.RxBufferSize)
                            break;
                        await Task.Delay(4, ct);
                    }

                    lock (_ackLock)
                    {
                        _inFlightLineLengths.Enqueue(byteLen);
                        _inFlightBytes += byteLen;
                    }

                    await _transport!.SendLineAsync(line, ct);
                    sent++;
                }
                else
                {
                    int maxAttempts = mode == StreamingMode.RepeatOnError ? 3 : 1;
                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        lock (_ackLock) _syncAckWaiters.Enqueue(tcs);

                        await _transport!.SendLineAsync(line, ct);
                        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
                        var ok = await tcs.Task;
                        if (ok || attempt == maxAttempts)
                            break;
                    }
                    sent++;
                }

                _recentJobLines.Enqueue($"#{i + 1}: {line}");
                while (_recentJobLines.Count > 12)
                    _recentJobLines.TryDequeue(out _);

                UpdateProgress(sent, i);
            }

            // Wait remaining in-flight acks in buffered mode
            var drainStart = DateTime.UtcNow;
            while (!ct.IsCancellationRequested && (DateTime.UtcNow - drainStart).TotalSeconds < 30)
            {
                int remaining;
                lock (_ackLock) remaining = _inFlightLineLengths.Count;
                if (remaining == 0) break;
                await Task.Delay(15, ct);
                UpdateProgress(lines.Count, lines.Count - 1);
            }

            if (!ct.IsCancellationRequested && returnToOriginOnComplete && _transport is { IsConnected: true })
            {
                try
                {
                    LogConsole(string.Format(CultureInfo.InvariantCulture, "[JOB] Retornando laser para posição X{0:0.##} Y{1:0.##}.", returnX, returnY));
                    await SendLineWithAckAsync(_driver.BuildLaserOffCommand(), TimeSpan.FromSeconds(5), ct);
                    await SendLineWithAckAsync("G90", TimeSpan.FromSeconds(5), ct);
                    await SendLineWithAckAsync(
                        string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", returnX, returnY),
                        TimeSpan.FromSeconds(15), ct);
                    returnedToOrigin = true;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogConsole($"[JOB] Aviso ao retornar para origem: {ex.Message}");
                }
            }

            if (!ct.IsCancellationRequested && exhaustPostJobSeconds > 0 && _transport is { IsConnected: true })
            {
                try
                {
                    int exSec = Math.Clamp(exhaustPostJobSeconds, 1, 300);
                    string onCmd = string.IsNullOrWhiteSpace(exhaustOnCmd) ? "M7" : exhaustOnCmd.Trim();
                    string offCmd = string.IsNullOrWhiteSpace(exhaustOffCmd) ? "M9" : exhaustOffCmd.Trim();
                    LogConsole($"[EXHAUST] Pós-exaustão ativa por {exSec}s ({onCmd} -> {offCmd}).");
                    await SendLineWithAckAsync(onCmd, TimeSpan.FromSeconds(5), ct);
                    for (int rem = exSec; rem > 0; rem--)
                    {
                        ct.ThrowIfCancellationRequested();
                        _jobProgress = _jobProgress with
                        {
                            IsRunning = true,
                            Status = "Exhausting",
                            StatusMessage = $"Exaustão pós-trabalho: {rem}s restantes...",
                            EstimatedRemaining = TimeSpan.FromSeconds(rem)
                        };
                        JobProgressUpdated?.Invoke(_jobProgress);
                        await Task.Delay(1000, ct);
                    }
                    await SendLineWithAckAsync(offCmd, TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    LogConsole($"[EXHAUST] Aviso na pós-exaustão: {ex.Message}");
                }
            }

            finalStatus = "Completed";
            finalMessage = returnedToOrigin
                ? string.Format(CultureInfo.InvariantCulture, "Concluído — laser retornou para X{0:0.##} Y{1:0.##}.", returnX, returnY)
                : "Trabalho concluído com sucesso.";
            LogConsole($"[JOB] {finalMessage}");
        }
        catch (OperationCanceledException)
        {
            finalStatus = "Cancelled";
            finalMessage = "Envio cancelado.";
            LogConsole("[JOB] Envio cancelado.");
        }
        catch (Exception ex)
        {
            finalStatus = "Error";
            finalMessage = ex.Message;
            LogConsole($"[JOB ERROR] {ex.Message}");
        }
        finally
        {
            var elapsed = GetActiveElapsed();
            var finalCompleted = finalStatus == "Completed" ? _totalJobLines : _completedLines;
            var finalPct = finalStatus == "Completed"
                ? 100.0
                : (_totalJobLines > 0 ? Math.Min(100.0, (_completedLines * 100.0) / _totalJobLines) : 0.0);
            var lastLineText = _activeJobLines.Count > 0
                ? _activeJobLines[Math.Clamp(finalCompleted - 1, 0, _activeJobLines.Count - 1)]
                : string.Empty;

            _pauseStartedUtc = null;
            _jobProgress = _jobProgress with
            {
                IsRunning = false,
                IsPaused = false,
                CompletedLines = finalCompleted,
                Percent = Math.Round(finalPct, 1),
                Elapsed = elapsed,
                EstimatedRemaining = TimeSpan.Zero,
                CurrentLineNumber = finalCompleted,
                CurrentLineText = lastLineText,
                JobName = _currentJobName,
                Status = finalStatus,
                StatusMessage = finalMessage
            };
            JobProgressUpdated?.Invoke(_jobProgress);
            JobFinished?.Invoke(new JobCompletionEvent(
                _currentJobName,
                finalStatus,
                elapsed,
                finalCompleted,
                _totalJobLines,
                returnedToOrigin,
                finalStatus == "Error" ? finalMessage : null));
        }
    }

    private TimeSpan GetActiveElapsed()
    {
        var raw = DateTime.UtcNow - _jobStartUtc - _pausedAccumulated;
        if (_pauseStartedUtc.HasValue)
            raw -= (DateTime.UtcNow - _pauseStartedUtc.Value);
        return raw < TimeSpan.Zero ? TimeSpan.Zero : raw;
    }

    private void UpdateProgress(int sentLines, int lastSentIndex)
    {
        var elapsed = GetActiveElapsed();
        var pct = _totalJobLines > 0 ? Math.Clamp((_completedLines * 100.0) / _totalJobLines, 0, 100) : 0;

        TimeSpan eta = TimeSpan.Zero;
        double rateEtaSec = pct > 0.5 ? elapsed.TotalSeconds * (100.0 - pct) / pct : -1;
        double estEtaSec = _estimatedJobDuration.HasValue && _estimatedJobDuration.Value > TimeSpan.Zero
            ? Math.Max(0, _estimatedJobDuration.Value.TotalSeconds * (1.0 - pct / 100.0))
            : -1;

        if (pct >= 10.0 && rateEtaSec >= 0)
            eta = TimeSpan.FromSeconds(rateEtaSec);
        else if (estEtaSec >= 0 && rateEtaSec >= 0)
        {
            double alpha = Math.Clamp(pct / 10.0, 0.0, 1.0);
            eta = TimeSpan.FromSeconds((1.0 - alpha) * estEtaSec + alpha * rateEtaSec);
        }
        else if (estEtaSec >= 0)
            eta = TimeSpan.FromSeconds(estEtaSec);
        else if (rateEtaSec >= 0)
            eta = TimeSpan.FromSeconds(rateEtaSec);

        int currentLineNum = _totalJobLines > 0 ? Math.Clamp(_completedLines + 1, 1, _totalJobLines) : 0;
        string currentLineText = string.Empty;
        if (_activeJobLines.Count > 0)
        {
            int idx = Math.Clamp(lastSentIndex, 0, _activeJobLines.Count - 1);
            currentLineText = _activeJobLines[idx];
        }

        _jobProgress = new(
            true,
            _isPaused,
            sentLines,
            _completedLines,
            _totalJobLines,
            Math.Round(pct, 1),
            elapsed,
            eta,
            currentLineNum,
            currentLineText,
            _currentJobName,
            _isPaused ? "Paused" : "Running",
            null);
        JobProgressUpdated?.Invoke(_jobProgress);
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && IsConnected)
        {
            try
            {
                await QueryStatusAsync(ct);
                await Task.Delay(IsJobRunning || IsFraming ? 100 : 350, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(500, ct); }
        }
    }

    private async Task RxLoopAsync(CancellationToken ct)
    {
        if (_transport == null) return;
        await foreach (var line in _transport.IncomingLines.ReadAllAsync(ct))
        {
            if (_driver.TryParseStatus(line, ref _telemetry))
            {
                UpdateTelemetry(_telemetry);
                continue;
            }

            if (_driver.IsAckOk(line))
            {
                CompleteOneAck(true);
                continue;
            }

            if (_driver.IsErrorOrAlarm(line, out var errMsg))
            {
                LogConsole($"[!] {errMsg}");
                AlarmRaised?.Invoke(errMsg);
                CompleteOneAck(false);
                continue;
            }

            // Parse $$ settings ($101=80.000)
            if (line.StartsWith('$') && line.Contains('='))
            {
                var eq = line.IndexOf('=');
                if (int.TryParse(line[1..eq], out var k) &&
                    double.TryParse(line[(eq + 1)..].Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                {
                    _grblSettings[k] = v;
                }
            }

            LogConsole($"< {line}");
        }
    }

    private void CompleteOneAck(bool ok)
    {
        lock (_ackLock)
        {
            if (_inFlightLineLengths.Count > 0)
            {
                var len = _inFlightLineLengths.Dequeue();
                _inFlightBytes = Math.Max(0, _inFlightBytes - len);
            }
            if (_syncAckWaiters.Count > 0)
            {
                _syncAckWaiters.Dequeue().TrySetResult(ok);
            }
            if (IsJobRunning)
                _completedLines++;
        }
    }

    private void UpdateTelemetry(MachineTelemetry next)
    {
        _telemetry = next;
        TelemetryUpdated?.Invoke(next);
    }

    private void LogConsole(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        _consoleHistory.Enqueue(line);
        while (_consoleHistory.Count > 300)
            _consoleHistory.TryDequeue(out _);
        ConsoleLineLogged?.Invoke(line);
    }

    public async ValueTask DisposeAsync()
    {
        await EmergencySafeShutdownAsync();
        _lifecycleLock.Dispose();
        _framingLock.Dispose();
    }
}
