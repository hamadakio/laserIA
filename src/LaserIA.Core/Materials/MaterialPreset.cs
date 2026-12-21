namespace LaserIA.Core.Materials;

public enum RasterToolMode
{
    Line2Line = 0,
    Dithering = 1,
    Vectorize = 2,
    Centerline = 3
}

public enum ReliefMode
{
    None = 0,
    DeepUniform = 1,
    DepthMap3D = 2
}

public enum FeedbackOutcome
{
    Perfect = 0,
    TooLight = 1,
    TooDark = 2,
    DidNotCutThrough = 3,
    Charred = 4
}

public sealed class MaterialPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Material";
    public string Category { get; set; } = "Madeira";
    public double ThicknessMm { get; set; } = 3.0;
    public string LaserProfileTag { get; set; } = "Diodo 10W";

    public int EngraveSpeedMmMin { get; set; } = 3500;
    public int EngraveMinPowerPct { get; set; } = 0;
    public int EngraveMaxPowerPct { get; set; } = 40;
    public string EngraveLaserMode { get; set; } = "M4";
    public RasterToolMode EngraveTool { get; set; } = RasterToolMode.Line2Line;
    public double QualityLinesPerMm { get; set; } = 8.0;

    public int CutSpeedMmMin { get; set; } = 200;
    public int CutPowerPct { get; set; } = 95;
    public int CutPasses { get; set; } = 1;
    public string CutLaserMode { get; set; } = "M3";
    public bool CutAirAssist { get; set; } = true;
    public double CutZStepMm { get; set; } = 0.0;

    public int ReliefSpeedMmMin { get; set; } = 1400;
    public int ReliefPowerPct { get; set; } = 85;
    public int ReliefPasses { get; set; } = 3;
    public double ReliefZStepMm { get; set; } = 0.0;
    public bool ReliefCrossHatch { get; set; } = true;
    public bool ReliefCleanupPass { get; set; } = true;
    public ReliefMode DefaultReliefMode { get; set; } = ReliefMode.DeepUniform;

    public string Notes { get; set; } = string.Empty;
    public int SuccessfulRuns { get; set; } = 0;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public MaterialPreset Clone() => (MaterialPreset)MemberwiseClone();

    public void ValidateAndClamp()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name)) Name = "Material";
        if (string.IsNullOrWhiteSpace(Category)) Category = "Outro";
        ThicknessMm = Math.Clamp(ThicknessMm, 0.0, 50.0);
        EngraveSpeedMmMin = Math.Clamp(EngraveSpeedMmMin, 50, 20000);
        EngraveMinPowerPct = Math.Clamp(EngraveMinPowerPct, 0, 100);
        EngraveMaxPowerPct = Math.Clamp(EngraveMaxPowerPct, 1, 100);
        if (EngraveMinPowerPct > EngraveMaxPowerPct) EngraveMinPowerPct = EngraveMaxPowerPct;
        EngraveLaserMode = string.Equals(EngraveLaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase) ? "M3" : "M4";
        QualityLinesPerMm = Math.Clamp(QualityLinesPerMm, 1.0, 20.0);

        CutSpeedMmMin = Math.Clamp(CutSpeedMmMin, 10, 10000);
        CutPowerPct = Math.Clamp(CutPowerPct, 1, 100);
        CutPasses = Math.Clamp(CutPasses, 1, 30);
        CutLaserMode = string.Equals(CutLaserMode?.Trim(), "M4", StringComparison.OrdinalIgnoreCase) ? "M4" : "M3";
        CutZStepMm = Math.Clamp(CutZStepMm, 0.0, 20.0);

        ReliefSpeedMmMin = Math.Clamp(ReliefSpeedMmMin, 50, 15000);
        ReliefPowerPct = Math.Clamp(ReliefPowerPct, 1, 100);
        ReliefPasses = Math.Clamp(ReliefPasses, 1, 20);
        ReliefZStepMm = Math.Clamp(ReliefZStepMm, 0.0, 10.0);
        if (!Enum.IsDefined(typeof(ReliefMode), DefaultReliefMode)) DefaultReliefMode = ReliefMode.DeepUniform;
    }
}

public sealed class MaterialFeedbackEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string MaterialName { get; set; } = string.Empty;
    public string Operation { get; set; } = "Engrave"; // Engrave | Cut
    public FeedbackOutcome Outcome { get; set; } = FeedbackOutcome.Perfect;
    public int UsedSpeedMmMin { get; set; }
    public int UsedPowerPct { get; set; }
    public int UsedPasses { get; set; } = 1;
    public string UserNote { get; set; } = string.Empty;
    public string AppliedAdjustment { get; set; } = string.Empty;
}
