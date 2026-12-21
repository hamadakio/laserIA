namespace LaserIA.Core.Layers;

public enum LayerMode
{
    Line = 0,
    Fill = 1,
    OffsetFill = 2
}

public enum AirAssistLevel
{
    Off = 0,
    LowM7 = 1,
    HighM8 = 2
}

public sealed class LaserLayer
{
    public string Id { get; set; } = "C00";
    public string Code { get; set; } = "C00";
    public string Name { get; set; } = "Camada 00";
    public string ColorHex { get; set; } = "#38BDF8";
    public LayerMode Mode { get; set; } = LayerMode.Line;
    public int SpeedMmMin { get; set; } = 1500;
    public int MinPowerPct { get; set; } = 0;
    public int MaxPowerPct { get; set; } = 80;
    public int Passes { get; set; } = 1;
    public double ZStepMm { get; set; } = 0.0;
    public double FillIntervalMm { get; set; } = 0.15;
    public double FillAngleDeg { get; set; } = 0.0;
    public bool AirAssist { get; set; } = true;
    public AirAssistLevel AirAssistLevel { get; set; } = AirAssistLevel.HighM8;
    public string LaserMode { get; set; } = "M3";
    public double KerfMm { get; set; } = 0.0;
    public int TabCount { get; set; } = 0;
    public double TabWidthMm { get; set; } = 2.0;
    public double LeadInMm { get; set; } = 0.0;
    public double LeadOutMm { get; set; } = 0.0;
    public double OvercutMm { get; set; } = 0.0;
    public double PerforationCutMm { get; set; } = 0.0;
    public double PerforationGapMm { get; set; } = 0.0;
    public double ZOffsetMm { get; set; } = 0.0;
    public bool Enabled { get; set; } = true;
    public int Order { get; set; } = 0;

    public LaserLayer Clone() => (LaserLayer)MemberwiseClone();

    public void ValidateAndClamp()
    {
        SpeedMmMin = Math.Clamp(SpeedMmMin, 10, 20000);
        MinPowerPct = Math.Clamp(MinPowerPct, 0, 100);
        MaxPowerPct = Math.Clamp(MaxPowerPct, 1, 100);
        if (MinPowerPct > MaxPowerPct) MinPowerPct = MaxPowerPct;
        Passes = Math.Clamp(Passes, 1, 30);
        FillIntervalMm = Math.Clamp(FillIntervalMm, 0.03, 5.0);
        LaserMode = string.Equals(LaserMode?.Trim(), "M4", StringComparison.OrdinalIgnoreCase) ? "M4" : "M3";
        KerfMm = double.IsFinite(KerfMm) ? Math.Clamp(KerfMm, 0.0, 2.0) : 0.0;
        TabCount = Math.Clamp(TabCount, 0, 24);
        TabWidthMm = double.IsFinite(TabWidthMm) ? Math.Clamp(TabWidthMm, 0.5, 15.0) : 2.0;
        LeadInMm = double.IsFinite(LeadInMm) ? Math.Clamp(LeadInMm, 0.0, 5.0) : 0.0;
        LeadOutMm = double.IsFinite(LeadOutMm) ? Math.Clamp(LeadOutMm, 0.0, 5.0) : 0.0;
        OvercutMm = double.IsFinite(OvercutMm) ? Math.Clamp(OvercutMm, 0.0, 3.0) : 0.0;
        PerforationCutMm = double.IsFinite(PerforationCutMm) ? Math.Clamp(PerforationCutMm, 0.0, 20.0) : 0.0;
        PerforationGapMm = double.IsFinite(PerforationGapMm) ? Math.Clamp(PerforationGapMm, 0.0, 20.0) : 0.0;
        ZOffsetMm = double.IsFinite(ZOffsetMm) ? Math.Clamp(ZOffsetMm, -10.0, 10.0) : 0.0;
        if (!Enum.IsDefined(typeof(AirAssistLevel), AirAssistLevel))
            AirAssistLevel = AirAssist ? AirAssistLevel.HighM8 : AirAssistLevel.Off;
        if (!AirAssist && AirAssistLevel == AirAssistLevel.HighM8)
            AirAssistLevel = AirAssistLevel.Off;
        else if (AirAssist && AirAssistLevel == AirAssistLevel.Off)
            AirAssistLevel = AirAssistLevel.HighM8;
    }

    public static List<LaserLayer> CreateDefaults() => new()
    {
        new() { Id = "C00", Code = "C00", Name = "Corte Principal", ColorHex = "#F97316", Mode = LayerMode.Line, SpeedMmMin = 300, MinPowerPct = 0, MaxPowerPct = 95, Passes = 1, AirAssist = true, LaserMode = "M3", Order = 2 },
        new() { Id = "C01", Code = "C01", Name = "Gravação / Fill", ColorHex = "#38BDF8", Mode = LayerMode.Fill, SpeedMmMin = 3000, MinPowerPct = 10, MaxPowerPct = 45, Passes = 1, AirAssist = false, LaserMode = "M4", Order = 0 },
        new() { Id = "C02", Code = "C02", Name = "Marcação / Score", ColorHex = "#EF4444", Mode = LayerMode.Line, SpeedMmMin = 1800, MinPowerPct = 0, MaxPowerPct = 30, Passes = 1, AirAssist = false, LaserMode = "M3", Order = 1 },
        new() { Id = "C03", Code = "C03", Name = "Corte Fino", ColorHex = "#10B981", Mode = LayerMode.Line, SpeedMmMin = 500, MinPowerPct = 0, MaxPowerPct = 85, Passes = 1, AirAssist = true, LaserMode = "M3", Order = 3 },
        new() { Id = "C04", Code = "C04", Name = "Gravação Profunda", ColorHex = "#FACC15", Mode = LayerMode.Fill, SpeedMmMin = 1500, MinPowerPct = 15, MaxPowerPct = 70, Passes = 2, AirAssist = true, LaserMode = "M4", Order = 4 },
        new() { Id = "C05", Code = "C05", Name = "Contorno Vetorial", ColorHex = "#C084FC", Mode = LayerMode.Line, SpeedMmMin = 1000, MinPowerPct = 0, MaxPowerPct = 65, Passes = 1, AirAssist = true, LaserMode = "M3", Order = 5 }
    };
}
