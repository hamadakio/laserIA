using LaserIA.Core.Settings;
using SkiaSharp;

namespace LaserIA.Camera;

public sealed record SentinelFrameReport(
    bool FireDetected,
    bool SmokeDetected,
    bool ShiftDetected,
    double FireAreaRatio,
    double SharpnessRatio,
    double ShiftScore,
    string Summary);

public sealed record SentinelAlertEvent(
    string Kind, // Fire | Smoke | Shift
    string ActionTaken, // EmergencyStop | Pause | AlertOnly
    string Summary,
    DateTime TimestampUtc,
    SentinelFrameReport Report);

public sealed class VisualSafetySentinel : IDisposable
{
    private readonly AppSettings _settings;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private SKBitmap? _baselineFrame;
    private SKBitmap? _previousFrame;
    private int _consecutiveFire;
    private int _consecutiveSmoke;
    private int _consecutiveShift;

    public SentinelFrameReport? LastReport { get; private set; }
    public SentinelAlertEvent? LastAlert { get; private set; }
    public bool IsMonitoring { get; private set; }

    public event Action<SentinelAlertEvent>? AnomalyTriggered;

    public VisualSafetySentinel(AppSettings settings)
    {
        _settings = settings;
    }

    public static SentinelFrameReport AnalyzeFrame(
        SKBitmap currentFrame,
        SKBitmap? baselineFrame,
        SKBitmap? previousFrame,
        VisualSentinelSettings cfg)
    {
        int sampleW = Math.Min(currentFrame.Width, 160);
        int sampleH = Math.Max(1, (int)Math.Round(sampleW * (currentFrame.Height / (double)Math.Max(1, currentFrame.Width))));

        using var cur = currentFrame.Resize(new SKImageInfo(sampleW, sampleH, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (cur == null) return new(false, false, false, 0, 1.0, 0, "Frame inválido.");

        var curPx = cur.Pixels;
        int total = sampleW * sampleH;
        int firePixels = 0;
        var curGray = new double[total];

        for (int i = 0; i < total; i++)
        {
            var c = curPx[i];
            double luma = 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            curGray[i] = luma;

            // Detect sustained bright flame core (hot white or intense orange-yellow flare)
            bool warmFlare = c.Red >= 235 && c.Green >= 130 && c.Blue <= 200;
            bool hotWhite = luma >= cfg.FireBrightnessThreshold;
            if (warmFlare || hotWhite)
                firePixels++;
        }

        double fireRatio = firePixels / (double)Math.Max(1, total);
        bool fireHit = fireRatio >= cfg.FireAreaRatioThreshold;

        double sharpnessRatio = 1.0;
        bool smokeHit = false;
        double shiftScore = 0.0;
        bool shiftHit = false;

        if (baselineFrame != null)
        {
            using var bas = baselineFrame.Resize(new SKImageInfo(sampleW, sampleH, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (bas != null)
            {
                var basPx = bas.Pixels;
                var basGray = new double[total];
                for (int i = 0; i < total; i++)
                {
                    var c = basPx[i];
                    basGray[i] = 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
                }

                double curSharp = ComputeLaplacianVariance(curGray, sampleW, sampleH);
                double basSharp = ComputeLaplacianVariance(basGray, sampleW, sampleH);
                if (basSharp > 5.0)
                {
                    sharpnessRatio = curSharp / basSharp;
                    smokeHit = sharpnessRatio <= (1.0 - cfg.SmokeBlurDropRatio);
                }
            }
        }

        if (previousFrame != null)
        {
            using var prev = previousFrame.Resize(new SKImageInfo(sampleW, sampleH, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (prev != null)
            {
                var prevPx = prev.Pixels;
                double diffSum = 0.0;
                for (int i = 0; i < total; i++)
                {
                    var p = prevPx[i];
                    double pLuma = 0.299 * p.Red + 0.587 * p.Green + 0.114 * p.Blue;
                    diffSum += Math.Abs(curGray[i] - pLuma) / 255.0;
                }
                shiftScore = diffSum / Math.Max(1, total);
                shiftHit = shiftScore >= cfg.ShiftDiffThreshold;
            }
        }

        string summary = fireHit
            ? $"Clarão/Chama detectado ({fireRatio * 100:0.1}% da cena)"
            : smokeHit
                ? $"Fumaça densa / perda de nitidez ({sharpnessRatio * 100:0}% da baseline)"
                : shiftHit
                    ? $"Possível deslocamento da peça (Δ={shiftScore * 100:0.1}%)"
                    : "Cena normal";

        return new(fireHit, smokeHit, shiftHit, Math.Round(fireRatio, 4), Math.Round(sharpnessRatio, 3), Math.Round(shiftScore, 4), summary);
    }

    public SentinelAlertEvent? ProcessFrame(SKBitmap currentFrame, Func<SentinelAction, Task>? onExecuteAction = null)
    {
        var cfg = _settings.VisualSentinel;
        SentinelFrameReport report;
        SentinelAlertEvent? triggered = null;

        lock (_lock)
        {
            if (_baselineFrame == null)
            {
                _baselineFrame = currentFrame.Copy();
                _previousFrame = currentFrame.Copy();
                LastReport = new(false, false, false, 0, 1.0, 0, "Baseline capturada");
                return null;
            }

            report = AnalyzeFrame(currentFrame, _baselineFrame, _previousFrame, cfg);
            LastReport = report;

            _consecutiveFire = report.FireDetected ? _consecutiveFire + 1 : 0;
            _consecutiveSmoke = report.SmokeDetected ? _consecutiveSmoke + 1 : 0;
            _consecutiveShift = report.ShiftDetected ? _consecutiveShift + 1 : 0;

            _previousFrame?.Dispose();
            _previousFrame = currentFrame.Copy();

            int req = Math.Max(1, cfg.ConsecutiveFramesRequired);
            string? kind = _consecutiveFire >= req ? "Fire"
                : _consecutiveSmoke >= req ? "Smoke"
                : _consecutiveShift >= req ? "Shift"
                : null;

            if (kind != null)
            {
                triggered = new SentinelAlertEvent(kind, cfg.ActionOnAnomaly.ToString(), report.Summary, DateTime.UtcNow, report);
                LastAlert = triggered;
                _consecutiveFire = _consecutiveSmoke = _consecutiveShift = 0;
            }
        }

        if (triggered != null)
        {
            if (onExecuteAction != null)
                _ = onExecuteAction(cfg.ActionOnAnomaly);
            AnomalyTriggered?.Invoke(triggered);
        }

        return triggered;
    }

    public void ResetBaseline()
    {
        lock (_lock)
        {
            _baselineFrame?.Dispose(); _baselineFrame = null;
            _previousFrame?.Dispose(); _previousFrame = null;
            _consecutiveFire = _consecutiveSmoke = _consecutiveShift = 0;
        }
    }

    public void StartLoop(
        Func<bool> isJobRunning,
        Func<byte[]?> getFrameJpeg,
        Func<SentinelAction, Task> onExecuteAction)
    {
        StopLoop();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsMonitoring = true;

        _loopTask = Task.Run(async () =>
        {
            bool wasRunning = false;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var cfg = _settings.VisualSentinel;
                    int delay = Math.Clamp(cfg.IntervalMs, 500, 10000);
                    await Task.Delay(delay, ct);

                    bool running = isJobRunning();
                    if (!running || !cfg.Enabled)
                    {
                        if (wasRunning) ResetBaseline();
                        wasRunning = false;
                        continue;
                    }

                    wasRunning = true;
                    var jpeg = getFrameJpeg();
                    if (jpeg == null || jpeg.Length == 0) continue;

                    using var bmp = SKBitmap.Decode(jpeg);
                    if (bmp == null) continue;
                    ProcessFrame(bmp, onExecuteAction);
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
            IsMonitoring = false;
        }, CancellationToken.None);
    }

    public void StopLoop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        IsMonitoring = false;
    }

    private static double ComputeLaplacianVariance(double[] gray, int w, int h)
    {
        if (w < 3 || h < 3) return 0.0;
        double sum = 0.0, sumSq = 0.0;
        int count = 0;
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                double lap = -4 * gray[y * w + x]
                    + gray[y * w + (x - 1)]
                    + gray[y * w + (x + 1)]
                    + gray[(y - 1) * w + x]
                    + gray[(y + 1) * w + x];
                sum += lap;
                sumSq += lap * lap;
                count++;
            }
        }
        if (count == 0) return 0.0;
        double mean = sum / count;
        return Math.Max(0.0, (sumSq / count) - (mean * mean));
    }

    public void Dispose()
    {
        StopLoop();
        ResetBaseline();
    }
}
