namespace LaserIA.Core.Settings;

public sealed class RotaryProfileSettings
{
    public bool IsRotaryActive { get; set; } = false;
    public bool UseFourthAxisA { get; set; } = false;
    public bool AxisAInDegrees { get; set; } = true;
    public int RotaryMaxSpeedMmMin { get; set; } = 1200;
    public int RotaryAccelMmSec2 { get; set; } = 80;
    public bool DisableHomingAndSoftLimits { get; set; } = true;
    public Dictionary<int, double> BackupFlatGrblParams { get; set; } = new();

    public double DiameterLargeMm { get; set; } = 75.0;
    public double DiameterSmallMm { get; set; } = 75.0;
    public double ConeLengthMm { get; set; } = 120.0;
    public double FullWrapOverlapMm { get; set; } = 0.15;
    public double HandleAngleDeg { get; set; } = 0.0;
    public double SplitStripWidthMm { get; set; } = 0.0; // 0 = off; 2..5 mm typical anti-slip
    public bool ScanAlongX { get; set; } = true;
    public double StepsPerMmRotary { get; set; } = 80.0;

    public RotaryProfileSettings Clone() => new()
    {
        IsRotaryActive = IsRotaryActive,
        UseFourthAxisA = UseFourthAxisA,
        AxisAInDegrees = AxisAInDegrees,
        RotaryMaxSpeedMmMin = RotaryMaxSpeedMmMin,
        RotaryAccelMmSec2 = RotaryAccelMmSec2,
        DisableHomingAndSoftLimits = DisableHomingAndSoftLimits,
        BackupFlatGrblParams = BackupFlatGrblParams != null ? new Dictionary<int, double>(BackupFlatGrblParams) : new(),
        DiameterLargeMm = DiameterLargeMm,
        DiameterSmallMm = DiameterSmallMm,
        ConeLengthMm = ConeLengthMm,
        FullWrapOverlapMm = FullWrapOverlapMm,
        HandleAngleDeg = HandleAngleDeg,
        SplitStripWidthMm = SplitStripWidthMm,
        ScanAlongX = ScanAlongX,
        StepsPerMmRotary = StepsPerMmRotary
    };

    public void ValidateAndClamp()
    {
        RotaryMaxSpeedMmMin = Math.Clamp(RotaryMaxSpeedMmMin, 100, 10000);
        RotaryAccelMmSec2 = Math.Clamp(RotaryAccelMmSec2, 10, 2000);
        DiameterLargeMm = double.IsFinite(DiameterLargeMm) ? Math.Clamp(DiameterLargeMm, 5.0, 500.0) : 75.0;
        DiameterSmallMm = double.IsFinite(DiameterSmallMm) ? Math.Clamp(DiameterSmallMm, 5.0, 500.0) : DiameterLargeMm;
        ConeLengthMm = double.IsFinite(ConeLengthMm) ? Math.Clamp(ConeLengthMm, 5.0, 1000.0) : 120.0;
        FullWrapOverlapMm = double.IsFinite(FullWrapOverlapMm) ? Math.Clamp(FullWrapOverlapMm, 0.0, 2.0) : 0.15;
        HandleAngleDeg = double.IsFinite(HandleAngleDeg) ? ((HandleAngleDeg % 360.0) + 360.0) % 360.0 : 0.0;
        SplitStripWidthMm = double.IsFinite(SplitStripWidthMm) ? Math.Clamp(SplitStripWidthMm, 0.0, 50.0) : 0.0;
        StepsPerMmRotary = double.IsFinite(StepsPerMmRotary) ? Math.Clamp(StepsPerMmRotary, 1.0, 5000.0) : 80.0;
        BackupFlatGrblParams ??= new Dictionary<int, double>();
    }
}

public enum SentinelAction
{
    EmergencyStop = 0,
    Pause = 1,
    AlertOnly = 2
}

public sealed class VisualSentinelSettings
{
    public bool Enabled { get; set; } = false;
    public int IntervalMs { get; set; } = 1500;
    public SentinelAction ActionOnAnomaly { get; set; } = SentinelAction.EmergencyStop;
    public int ConsecutiveFramesRequired { get; set; } = 2;
    public int FireBrightnessThreshold { get; set; } = 240;
    public double FireAreaRatioThreshold { get; set; } = 0.015;
    public double SmokeBlurDropRatio { get; set; } = 0.45;
    public double ShiftDiffThreshold { get; set; } = 0.22;

    public VisualSentinelSettings Clone() => (VisualSentinelSettings)MemberwiseClone();

    public void ValidateAndClamp()
    {
        if (!Enum.IsDefined(typeof(SentinelAction), ActionOnAnomaly))
            ActionOnAnomaly = SentinelAction.EmergencyStop;
        IntervalMs = Math.Clamp(IntervalMs, 500, 10000);
        ConsecutiveFramesRequired = Math.Clamp(ConsecutiveFramesRequired, 1, 10);
        FireBrightnessThreshold = Math.Clamp(FireBrightnessThreshold, 180, 255);
        FireAreaRatioThreshold = double.IsFinite(FireAreaRatioThreshold) ? Math.Clamp(FireAreaRatioThreshold, 0.002, 0.5) : 0.015;
        SmokeBlurDropRatio = double.IsFinite(SmokeBlurDropRatio) ? Math.Clamp(SmokeBlurDropRatio, 0.1, 0.9) : 0.45;
        ShiftDiffThreshold = double.IsFinite(ShiftDiffThreshold) ? Math.Clamp(ShiftDiffThreshold, 0.05, 0.8) : 0.22;
    }
}
