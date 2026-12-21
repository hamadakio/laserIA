using System.Globalization;

namespace LaserIA.Core.GCode;

public enum CutAroundShape
{
    Rectangle = 0,
    RoundedRectangle = 1,
    Circle = 2,
    Ellipse = 3,
    Contour = 4
}

public enum InnerCutShape
{
    Rectangle = 0,
    Circle = 1,
    RoundedRectangle = 2,
    Polygon = 3
}

public sealed class ManualInnerCut
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public InnerCutShape Shape { get; set; } = InnerCutShape.Rectangle;
    /// <summary>Normalized center X (0..1) relative to EngravingBounds so moves/scales track automatically.</summary>
    public double NormX { get; set; } = 0.5;
    /// <summary>Normalized center Y (0..1) relative to EngravingBounds (0 = bottom, 1 = top).</summary>
    public double NormY { get; set; } = 0.5;
    /// <summary>Normalized width (0..1) relative to EngravingBounds.Width.</summary>
    public double NormWidth { get; set; } = 0.1;
    /// <summary>Normalized height (0..1) relative to EngravingBounds.Height.</summary>
    public double NormHeight { get; set; } = 0.1;
    public double CornerRadiusMm { get; set; } = 0.0;
    /// <summary>Flat [nx0, ny0, nx1, ny1, ...] normalized 0..1 relative to EngravingBounds (used when Shape == Polygon).</summary>
    public List<double>? NormPoints { get; set; }

    public ManualInnerCut Clone() => new()
    {
        Id = Id,
        Shape = Shape,
        NormX = NormX,
        NormY = NormY,
        NormWidth = NormWidth,
        NormHeight = NormHeight,
        CornerRadiusMm = CornerRadiusMm,
        NormPoints = NormPoints != null ? new List<double>(NormPoints) : null
    };
}

public sealed class CutAroundConfig
{
    public bool Enabled { get; set; } = false;
    public CutAroundShape Shape { get; set; } = CutAroundShape.Rectangle;
    public double MarginMm { get; set; } = 0.0;
    public double CornerRadiusMm { get; set; } = 3.0;
    public int SpeedMmMin { get; set; } = 250;
    public int PowerPercent { get; set; } = 90;
    public int Passes { get; set; } = 1;
    public string LaserMode { get; set; } = "M3";
    public double ZStepMm { get; set; } = 0.0;
    public bool AirAssist { get; set; } = true;
    public Layers.AirAssistLevel AirAssistLevel { get; set; } = Layers.AirAssistLevel.HighM8;
    public bool SeparateParts { get; set; } = true;
    public double PartMergeGapMm { get; set; } = 0.0;
    public bool IncludeInnerCuts { get; set; } = false;
    /// <summary>0 = Auto scale-adaptive threshold based on job dimensions; positive values override explicitly.</summary>
    public double MinInnerCutAreaMm2 { get; set; } = 0.0;
    public double KerfMm { get; set; } = 0.0;
    public int TabCount { get; set; } = 0;
    public double TabWidthMm { get; set; } = 2.0;
    public double LeadInMm { get; set; } = 0.0;
    public double LeadOutMm { get; set; } = 0.0;
    public double OvercutMm { get; set; } = 0.0;
    public double PerforationCutMm { get; set; } = 0.0;
    public double PerforationGapMm { get; set; } = 0.0;
    public double ZOffsetMm { get; set; } = 0.0;
    public bool ManualFocusZStep { get; set; } = false;
    public List<ManualInnerCut> ManualInnerCuts { get; set; } = new();

    public CutAroundConfig Clone() => new()
    {
        Enabled = Enabled,
        Shape = Shape,
        MarginMm = MarginMm,
        CornerRadiusMm = CornerRadiusMm,
        SpeedMmMin = SpeedMmMin,
        PowerPercent = PowerPercent,
        Passes = Passes,
        LaserMode = LaserMode,
        ZStepMm = ZStepMm,
        AirAssist = AirAssist,
        AirAssistLevel = AirAssistLevel,
        SeparateParts = SeparateParts,
        PartMergeGapMm = PartMergeGapMm,
        IncludeInnerCuts = IncludeInnerCuts,
        MinInnerCutAreaMm2 = MinInnerCutAreaMm2,
        KerfMm = KerfMm,
        TabCount = TabCount,
        TabWidthMm = TabWidthMm,
        LeadInMm = LeadInMm,
        LeadOutMm = LeadOutMm,
        OvercutMm = OvercutMm,
        PerforationCutMm = PerforationCutMm,
        PerforationGapMm = PerforationGapMm,
        ZOffsetMm = ZOffsetMm,
        ManualFocusZStep = ManualFocusZStep,
        ManualInnerCuts = ManualInnerCuts?.Select(c => c.Clone()).ToList() ?? new()
    };

    public void ValidateAndClamp()
    {
        if (!Enum.IsDefined(typeof(CutAroundShape), Shape))
            Shape = CutAroundShape.Rectangle;
        if (double.IsNaN(MarginMm) || double.IsInfinity(MarginMm) || MarginMm < 0) MarginMm = 0;
        if (double.IsNaN(CornerRadiusMm) || double.IsInfinity(CornerRadiusMm) || CornerRadiusMm < 0) CornerRadiusMm = 0;
        SpeedMmMin = Math.Clamp(SpeedMmMin, 10, 20000);
        PowerPercent = Math.Clamp(PowerPercent, 1, 100);
        Passes = Math.Clamp(Passes, 1, 30);
        LaserMode = string.Equals(LaserMode?.Trim(), "M4", StringComparison.OrdinalIgnoreCase) ? "M4" : "M3";
        if (double.IsNaN(ZStepMm) || double.IsInfinity(ZStepMm)) ZStepMm = 0;
        ZStepMm = Math.Clamp(ZStepMm, 0, 20);
        if (double.IsNaN(PartMergeGapMm) || double.IsInfinity(PartMergeGapMm)) PartMergeGapMm = 0;
        PartMergeGapMm = Math.Clamp(PartMergeGapMm, 0, 20);
        if (double.IsNaN(MinInnerCutAreaMm2) || double.IsInfinity(MinInnerCutAreaMm2)) MinInnerCutAreaMm2 = 0.0;
        MinInnerCutAreaMm2 = Math.Clamp(MinInnerCutAreaMm2, 0.0, 5000.0);
        KerfMm = double.IsFinite(KerfMm) ? Math.Clamp(KerfMm, 0.0, 2.0) : 0.0;
        TabCount = Math.Clamp(TabCount, 0, 24);
        TabWidthMm = double.IsFinite(TabWidthMm) ? Math.Clamp(TabWidthMm, 0.5, 15.0) : 2.0;
        LeadInMm = double.IsFinite(LeadInMm) ? Math.Clamp(LeadInMm, 0.0, 5.0) : 0.0;
        LeadOutMm = double.IsFinite(LeadOutMm) ? Math.Clamp(LeadOutMm, 0.0, 5.0) : 0.0;
        OvercutMm = double.IsFinite(OvercutMm) ? Math.Clamp(OvercutMm, 0.0, 3.0) : 0.0;
        PerforationCutMm = double.IsFinite(PerforationCutMm) ? Math.Clamp(PerforationCutMm, 0.0, 20.0) : 0.0;
        PerforationGapMm = double.IsFinite(PerforationGapMm) ? Math.Clamp(PerforationGapMm, 0.0, 20.0) : 0.0;
        ZOffsetMm = double.IsFinite(ZOffsetMm) ? Math.Clamp(ZOffsetMm, -10.0, 10.0) : 0.0;
        if (!Enum.IsDefined(typeof(Layers.AirAssistLevel), AirAssistLevel))
            AirAssistLevel = AirAssist ? Layers.AirAssistLevel.HighM8 : Layers.AirAssistLevel.Off;
        if (!AirAssist && AirAssistLevel == Layers.AirAssistLevel.HighM8)
            AirAssistLevel = Layers.AirAssistLevel.Off;
        else if (AirAssist && AirAssistLevel == Layers.AirAssistLevel.Off)
            AirAssistLevel = Layers.AirAssistLevel.HighM8;

        ManualInnerCuts ??= new();
        for (int i = 0; i < ManualInnerCuts.Count; i++)
        {
            var c = ManualInnerCuts[i] ?? new ManualInnerCut();
            if (string.IsNullOrWhiteSpace(c.Id)) c.Id = Guid.NewGuid().ToString("N")[..8];
            if (!Enum.IsDefined(typeof(InnerCutShape), c.Shape)) c.Shape = InnerCutShape.Rectangle;
            c.NormX = double.IsFinite(c.NormX) ? Math.Clamp(c.NormX, -0.2, 1.2) : 0.5;
            c.NormY = double.IsFinite(c.NormY) ? Math.Clamp(c.NormY, -0.2, 1.2) : 0.5;
            c.NormWidth = double.IsFinite(c.NormWidth) ? Math.Clamp(c.NormWidth, 0.003, 1.2) : 0.1;
            c.NormHeight = double.IsFinite(c.NormHeight) ? Math.Clamp(c.NormHeight, 0.003, 1.2) : 0.1;
            c.CornerRadiusMm = double.IsFinite(c.CornerRadiusMm) ? Math.Clamp(c.CornerRadiusMm, 0.0, 50.0) : 0.0;
            if (c.NormPoints != null)
            {
                for (int pi = 0; pi < c.NormPoints.Count; pi++)
                    c.NormPoints[pi] = double.IsFinite(c.NormPoints[pi]) ? Math.Clamp(c.NormPoints[pi], -0.2, 1.2) : 0.5;
            }
            ManualInnerCuts[i] = c;
        }
    }
}

public sealed class GCodeDocument
{
    private readonly List<GCodeCommand> _baseCommands = new();
    private readonly List<GCodeCommand> _cutAroundCommands = new();
    private readonly List<GCodeCommand> _combinedCommands = new();
    private readonly List<RenderSegment> _segments = new();

    public string JobName { get; set; } = "Sem trabalho";
    public CutAroundConfig CutAroundConfig { get; private set; } = new();
    public bool HasCutAround => CutAroundConfig.Enabled && _cutAroundCommands.Count > 0;
    public int CutAroundInnerCount { get; private set; }
    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> CutAroundPolygons { get; private set; } = Array.Empty<IReadOnlyList<(double, double)>>();
    public IReadOnlyList<(double X, double Y)> CutAroundPolygon =>
        CutAroundPolygons.Count > CutAroundInnerCount
            ? CutAroundPolygons[CutAroundInnerCount]
            : (CutAroundPolygons.Count > 0 ? CutAroundPolygons[0] : Array.Empty<(double, double)>());

    public IReadOnlyList<GCodeCommand> BaseCommands => _baseCommands;
    public IReadOnlyList<GCodeCommand> CutAroundCommands => _cutAroundCommands;
    public IReadOnlyList<GCodeCommand> Commands => _combinedCommands;
    public IReadOnlyList<RenderSegment> Segments => _segments;

    public BoundingBox EngravingBounds { get; private set; } = BoundingBox.Empty;
    public BoundingBox DrawingBounds { get; private set; } = BoundingBox.Empty;
    public BoundingBox TotalBounds { get; private set; } = BoundingBox.Empty;
    public TimeSpan EstimatedDuration { get; private set; } = TimeSpan.Zero;
    public double TotalLaserDistanceMm { get; private set; }
    public double TotalTravelDistanceMm { get; private set; }
    public int MaxPwmReference { get; private set; } = 1000;

    public bool IsEmpty => _combinedCommands.Count == 0;
    public int LineCount => _combinedCommands.Count;

    public void LoadBaseCommands(IEnumerable<GCodeCommand> commands, string jobName, int maxPwm = 1000)
    {
        _baseCommands.Clear();
        _cutAroundCommands.Clear();
        CutAroundConfig.Enabled = false;
        CutAroundInnerCount = 0;
        CutAroundPolygons = Array.Empty<IReadOnlyList<(double, double)>>();
        JobName = string.IsNullOrWhiteSpace(jobName) ? "Trabalho" : jobName.Trim();
        MaxPwmReference = Math.Max(1, maxPwm);

        foreach (var cmd in commands)
        {
            cmd.StepKind = GCodeStepKind.Engraving;
            _baseCommands.Add(cmd);
        }

        RebuildCombinedAndAnalyze(MaxPwmReference);
    }

    public void LoadFromText(string gcodeText, string jobName = "G-Code", int maxPwm = 1000)
    {
        var lines = (gcodeText ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var cmds = GCodeParser.ParseLines(lines);
        LoadBaseCommands(cmds, jobName, maxPwm);
    }

    public void SetCutAround(
        CutAroundConfig config,
        IEnumerable<GCodeCommand> cutCommands,
        IReadOnlyList<(double X, double Y)> polygon,
        int maxPwm = 1000) =>
        SetCutAround(config, cutCommands, polygon.Count > 0 ? new[] { polygon } : Array.Empty<IReadOnlyList<(double, double)>>(), maxPwm, 0);

    public void SetCutAround(
        CutAroundConfig config,
        IEnumerable<GCodeCommand> cutCommands,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> polygons,
        int maxPwm = 1000,
        int innerCutoutCount = 0)
    {
        config.ValidateAndClamp();
        CutAroundConfig = config.Clone();
        CutAroundConfig.Enabled = true;
        _cutAroundCommands.Clear();
        foreach (var cmd in cutCommands)
        {
            cmd.StepKind = GCodeStepKind.CutAround;
            cmd.LayerId = "CUT";
            cmd.ColorHex = "#F97316";
            _cutAroundCommands.Add(cmd);
        }
        CutAroundPolygons = polygons;
        CutAroundInnerCount = Math.Clamp(innerCutoutCount, 0, polygons.Count);
        RebuildCombinedAndAnalyze(maxPwm);
    }

    public void ClearCutAround(int maxPwm = 1000)
    {
        CutAroundConfig.Enabled = false;
        _cutAroundCommands.Clear();
        CutAroundInnerCount = 0;
        CutAroundPolygons = Array.Empty<IReadOnlyList<(double, double)>>();
        RebuildCombinedAndAnalyze(maxPwm);
    }

    public void Clear()
    {
        _baseCommands.Clear();
        _cutAroundCommands.Clear();
        _combinedCommands.Clear();
        _segments.Clear();
        CutAroundConfig = new CutAroundConfig();
        CutAroundInnerCount = 0;
        CutAroundPolygons = Array.Empty<IReadOnlyList<(double, double)>>();
        EngravingBounds = BoundingBox.Empty;
        DrawingBounds = BoundingBox.Empty;
        TotalBounds = BoundingBox.Empty;
        EstimatedDuration = TimeSpan.Zero;
        TotalLaserDistanceMm = 0;
        TotalTravelDistanceMm = 0;
        JobName = "Sem trabalho";
    }

    public IEnumerable<string> GetExecutableLines()
    {
        foreach (var cmd in _combinedCommands)
        {
            if (!cmd.IsEmpty)
                yield return cmd.CleanLine;
        }
    }

    public string ExportGCodeText() => string.Join(Environment.NewLine, _combinedCommands.Select(c => c.RawLine));

    public string ExportGCodeText(bool includeReturnToOrigin, double returnX = 0.0, double returnY = 0.0)
    {
        var baseText = ExportGCodeText();
        if (!includeReturnToOrigin || _combinedCommands.Count == 0)
            return baseText;

        var returnLines = string.Join(
            Environment.NewLine,
            "; --- Retorno automático à origem ---",
            "M5 S0",
            "G90",
            string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", returnX, returnY));
        return string.IsNullOrEmpty(baseText) ? returnLines : $"{baseText}{Environment.NewLine}{returnLines}";
    }

    public void Translate(double dx, double dy, int maxPwm = 1000)
    {
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6) return;
        TransformList(_baseCommands, x => x + dx, y => y + dy);
        TransformList(_cutAroundCommands, x => x + dx, y => y + dy);
        if (CutAroundPolygons.Count > 0)
            CutAroundPolygons = CutAroundPolygons
                .Select(poly => (IReadOnlyList<(double X, double Y)>)poly.Select(p => (p.X + dx, p.Y + dy)).ToArray())
                .ToArray();

        RebuildCombinedAndAnalyze(maxPwm);
    }

    public void MoveOriginTo(double targetMinX, double targetMinY, int maxPwm = 1000)
    {
        var b = DrawingBounds.IsValid ? DrawingBounds : TotalBounds;
        if (!b.IsValid) return;
        Translate(targetMinX - b.MinX, targetMinY - b.MinY, maxPwm);
    }

    public void CenterOnBed(double bedWidthMm, double bedHeightMm, int maxPwm = 1000)
    {
        var b = DrawingBounds.IsValid ? DrawingBounds : TotalBounds;
        if (!b.IsValid) return;
        var dx = (bedWidthMm * 0.5) - b.CenterX;
        var dy = (bedHeightMm * 0.5) - b.CenterY;
        Translate(dx, dy, maxPwm);
    }

    public void ResetToOrigin(int maxPwm = 1000) => MoveOriginTo(0.0, 0.0, maxPwm);

    public void RotateDegrees(double angleDeg, int maxPwm = 1000)
    {
        if (Math.Abs(angleDeg) < 1e-6) return;
        var b = DrawingBounds.IsValid ? DrawingBounds : TotalBounds;
        if (!b.IsValid) return;

        var cx = b.CenterX;
        var cy = b.CenterY;
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        RotateList(_baseCommands, cx, cy, cos, sin);
        RotateList(_cutAroundCommands, cx, cy, cos, sin);
        if (CutAroundPolygons.Count > 0)
        {
            CutAroundPolygons = CutAroundPolygons
                .Select(poly => (IReadOnlyList<(double X, double Y)>)poly.Select(p =>
                {
                    var px = p.X - cx;
                    var py = p.Y - cy;
                    return (cx + px * cos - py * sin, cy + px * sin + py * cos);
                }).ToArray())
                .ToArray();
        }

        RebuildCombinedAndAnalyze(maxPwm);
    }

    public void ScaleUniform(double scaleFactor, int maxPwm = 1000) =>
        ScaleXY(scaleFactor, scaleFactor, maxPwm);

    public void ScaleXY(double scaleX, double scaleY, int maxPwm = 1000)
    {
        if (scaleX <= 0.01 || scaleY <= 0.01) return;
        if (Math.Abs(scaleX - 1.0) < 1e-6 && Math.Abs(scaleY - 1.0) < 1e-6) return;
        var b = DrawingBounds.IsValid ? DrawingBounds : TotalBounds;
        if (!b.IsValid) return;

        var ox = b.MinX;
        var oy = b.MinY;
        TransformList(_baseCommands, x => ox + (x - ox) * scaleX, y => oy + (y - oy) * scaleY);
        TransformList(_cutAroundCommands, x => ox + (x - ox) * scaleX, y => oy + (y - oy) * scaleY);
        if (CutAroundPolygons.Count > 0)
            CutAroundPolygons = CutAroundPolygons
                .Select(poly => (IReadOnlyList<(double X, double Y)>)poly.Select(p => (ox + (p.X - ox) * scaleX, oy + (p.Y - oy) * scaleY)).ToArray())
                .ToArray();

        RebuildCombinedAndAnalyze(maxPwm);
    }

    public void ResizeToDimensions(double? targetWidthMm, double? targetHeightMm, int maxPwm = 1000, bool keepAspectRatio = true)
    {
        var b = DrawingBounds.IsValid ? DrawingBounds : TotalBounds;
        if (!b.IsValid) return;

        double? scaleW = targetWidthMm.HasValue && targetWidthMm.Value > 0.1 && b.Width > 0.01
            ? targetWidthMm.Value / b.Width
            : null;
        double? scaleH = targetHeightMm.HasValue && targetHeightMm.Value > 0.1 && b.Height > 0.01
            ? targetHeightMm.Value / b.Height
            : null;

        if (!keepAspectRatio && scaleW.HasValue && scaleH.HasValue)
        {
            ScaleXY(scaleW.Value, scaleH.Value, maxPwm);
            return;
        }

        double? factor = (scaleW, scaleH) switch
        {
            (not null, not null) => Math.Min(scaleW.Value, scaleH.Value),
            (not null, null) => scaleW.Value,
            (null, not null) => scaleH.Value,
            _ => null
        };

        if (factor.HasValue)
            ScaleUniform(factor.Value, maxPwm);
    }

    public IReadOnlyList<(double X, double Y)> GetEngravingBurningPointsSample(int maxPoints = 15000) =>
        SampleBurningPoints(onlyEngraving: true, maxPoints);

    public IReadOnlyList<(double X, double Y)> GetBurningPointsSample(int maxPoints = 15000) =>
        SampleBurningPoints(onlyEngraving: false, maxPoints);

    private IReadOnlyList<(double X, double Y)> SampleBurningPoints(bool onlyEngraving, int maxPoints)
    {
        var pts = new List<(double X, double Y)>();
        foreach (var seg in _segments)
        {
            if (onlyEngraving ? seg.Kind == SegmentKind.Engrave : seg.Kind is SegmentKind.Engrave or SegmentKind.Cut)
            {
                pts.Add((seg.X1, seg.Y1));
                pts.Add((seg.X2, seg.Y2));
            }
        }
        if (pts.Count <= maxPoints) return pts;

        var step = Math.Max(1, pts.Count / maxPoints);
        var sampled = new List<(double X, double Y)>(maxPoints + 1);
        for (int i = 0; i < pts.Count; i += step)
            sampled.Add(pts[i]);
        return sampled;
    }

    public void RebuildCombinedAndAnalyze(int maxPwm = 1000)
    {
        MaxPwmReference = Math.Max(1, maxPwm);
        _combinedCommands.Clear();
        _segments.Clear();

        // Always 1st: Engraving base -> 2nd: CutAround
        _combinedCommands.AddRange(_baseCommands);
        if (CutAroundConfig.Enabled && _cutAroundCommands.Count > 0)
            _combinedCommands.AddRange(_cutAroundCommands);

        AnalyzeGeometry(MaxPwmReference);
    }

    private void AnalyzeGeometry(int maxPwm)
    {
        double curX = 0, curY = 0, curZ = 0;
        bool absolute = true;
        bool metric = true;
        int modalG = 0;
        bool laserM3 = false, laserM4 = false;
        double currentS = 0;
        double currentF = 1000;

        double eMinX = double.MaxValue, eMaxX = double.MinValue;
        double eMinY = double.MaxValue, eMaxY = double.MinValue;
        double eMinZ = double.MaxValue, eMaxZ = double.MinValue;
        bool hasEngraving = false;

        double dMinX = double.MaxValue, dMaxX = double.MinValue;
        double dMinY = double.MaxValue, dMaxY = double.MinValue;
        double dMinZ = double.MaxValue, dMaxZ = double.MinValue;
        bool hasDrawing = false;

        double tMinX = double.MaxValue, tMaxX = double.MinValue;
        double tMinY = double.MaxValue, tMaxY = double.MinValue;
        double tMinZ = double.MaxValue, tMaxZ = double.MinValue;
        bool hasTotal = false;

        double totalMinutes = 0;
        double laserDist = 0;
        double travelDist = 0;

        foreach (var cmd in _combinedCommands)
        {
            if (cmd.IsEmpty) continue;

            if (cmd.G == 90) absolute = true;
            else if (cmd.G == 91) absolute = false;
            else if (cmd.G == 20) metric = false;
            else if (cmd.G == 21) metric = true;

            if (cmd.G is 0 or 1 or 2 or 3)
                modalG = cmd.G.Value;

            if (cmd.M == 3) { laserM3 = true; laserM4 = false; }
            else if (cmd.M == 4) { laserM4 = true; laserM3 = false; }
            else if (cmd.M == 5) { laserM3 = false; laserM4 = false; currentS = 0; }

            if (cmd.S.HasValue) currentS = cmd.S.Value;
            if (cmd.F.HasValue && cmd.F.Value > 0) currentF = cmd.F.Value;

            var scale = metric ? 1.0 : 25.4;
            var nextX = cmd.X.HasValue ? (absolute ? cmd.X.Value * scale : curX + cmd.X.Value * scale) : curX;
            var nextY = cmd.Y.HasValue ? (absolute ? cmd.Y.Value * scale : curY + cmd.Y.Value * scale) : curY;
            var nextZ = cmd.Z.HasValue ? (absolute ? cmd.Z.Value * scale : curZ + cmd.Z.Value * scale) : curZ;

            var moved = Math.Abs(nextX - curX) > 1e-6 || Math.Abs(nextY - curY) > 1e-6 || Math.Abs(nextZ - curZ) > 1e-6;
            if (moved || cmd.IsMovement)
            {
                bool isBurning = modalG != 0 && (laserM3 || laserM4) && currentS > 0;
                double power01 = isBurning ? Math.Clamp(currentS / maxPwm, 0.05, 1.0) : 0.0;
                SegmentKind segKind = !isBurning
                    ? SegmentKind.Travel
                    : cmd.StepKind == GCodeStepKind.CutAround
                        ? SegmentKind.Cut
                        : cmd.StepKind == GCodeStepKind.Framing
                            ? SegmentKind.Framing
                            : SegmentKind.Engrave;

                if (modalG is 2 or 3 && (cmd.I.HasValue || cmd.J.HasValue))
                {
                    var arcPoints = ExpandArc(curX, curY, nextX, nextY, (cmd.I ?? 0) * scale, (cmd.J ?? 0) * scale, modalG == 2);
                    double px = curX, py = curY;
                    foreach (var (ax, ay) in arcPoints)
                    {
                        var dist = Math.Sqrt((ax - px) * (ax - px) + (ay - py) * (ay - py));
                        _segments.Add(new RenderSegment(px, py, curZ, ax, ay, nextZ, power01, segKind, cmd.LayerId, cmd.ColorHex));
                        if (segKind == SegmentKind.Engrave)
                            ExpandBox(px, py, curZ, ax, ay, nextZ, ref eMinX, ref eMaxX, ref eMinY, ref eMaxY, ref eMinZ, ref eMaxZ, ref hasEngraving);
                        AccumulateBoundsAndMetrics(px, py, curZ, ax, ay, nextZ, dist, isBurning, currentF,
                            ref dMinX, ref dMaxX, ref dMinY, ref dMaxY, ref dMinZ, ref dMaxZ, ref hasDrawing,
                            ref tMinX, ref tMaxX, ref tMinY, ref tMaxY, ref tMinZ, ref tMaxZ, ref hasTotal,
                            ref totalMinutes, ref laserDist, ref travelDist);
                        px = ax; py = ay;
                    }
                }
                else
                {
                    var dist = Math.Sqrt(Math.Pow(nextX - curX, 2) + Math.Pow(nextY - curY, 2) + Math.Pow(nextZ - curZ, 2));
                    _segments.Add(new RenderSegment(curX, curY, curZ, nextX, nextY, nextZ, power01, segKind, cmd.LayerId, cmd.ColorHex));
                    if (segKind == SegmentKind.Engrave)
                        ExpandBox(curX, curY, curZ, nextX, nextY, nextZ, ref eMinX, ref eMaxX, ref eMinY, ref eMaxY, ref eMinZ, ref eMaxZ, ref hasEngraving);
                    AccumulateBoundsAndMetrics(curX, curY, curZ, nextX, nextY, nextZ, dist, isBurning, modalG == 0 ? Math.Max(currentF, 3000) : currentF,
                        ref dMinX, ref dMaxX, ref dMinY, ref dMaxY, ref dMinZ, ref dMaxZ, ref hasDrawing,
                        ref tMinX, ref tMaxX, ref tMinY, ref tMaxY, ref tMinZ, ref tMaxZ, ref hasTotal,
                        ref totalMinutes, ref laserDist, ref travelDist);
                }
            }

            curX = nextX;
            curY = nextY;
            curZ = nextZ;
        }

        DrawingBounds = hasDrawing
            ? new BoundingBox(dMinX, dMaxX, dMinY, dMaxY, dMinZ, dMaxZ, true)
            : BoundingBox.Empty;

        if (hasEngraving)
            EngravingBounds = new BoundingBox(eMinX, eMaxX, eMinY, eMaxY, eMinZ, eMaxZ, true);
        else
            EngravingBounds = BoundingBox.Empty;

        TotalBounds = hasTotal
            ? new BoundingBox(tMinX, tMaxX, tMinY, tMaxY, tMinZ, tMaxZ, true)
            : BoundingBox.Empty;

        TotalLaserDistanceMm = laserDist;
        TotalTravelDistanceMm = travelDist;
        EstimatedDuration = TimeSpan.FromMinutes(totalMinutes * 1.12); // +12% accel overhead estimate
    }

    private static void ExpandBox(
        double x1, double y1, double z1,
        double x2, double y2, double z2,
        ref double minX, ref double maxX, ref double minY, ref double maxY, ref double minZ, ref double maxZ, ref bool hasAny)
    {
        minX = Math.Min(minX, Math.Min(x1, x2));
        maxX = Math.Max(maxX, Math.Max(x1, x2));
        minY = Math.Min(minY, Math.Min(y1, y2));
        maxY = Math.Max(maxY, Math.Max(y1, y2));
        minZ = Math.Min(minZ, Math.Min(z1, z2));
        maxZ = Math.Max(maxZ, Math.Max(z1, z2));
        hasAny = true;
    }

    private static void AccumulateBoundsAndMetrics(
        double x1, double y1, double z1,
        double x2, double y2, double z2,
        double dist, bool isBurning, double speedMmMin,
        ref double dMinX, ref double dMaxX, ref double dMinY, ref double dMaxY, ref double dMinZ, ref double dMaxZ, ref bool hasDrawing,
        ref double tMinX, ref double tMaxX, ref double tMinY, ref double tMaxY, ref double tMinZ, ref double tMaxZ, ref bool hasTotal,
        ref double totalMinutes, ref double laserDist, ref double travelDist)
    {
        tMinX = Math.Min(tMinX, Math.Min(x1, x2));
        tMaxX = Math.Max(tMaxX, Math.Max(x1, x2));
        tMinY = Math.Min(tMinY, Math.Min(y1, y2));
        tMaxY = Math.Max(tMaxY, Math.Max(y1, y2));
        tMinZ = Math.Min(tMinZ, Math.Min(z1, z2));
        tMaxZ = Math.Max(tMaxZ, Math.Max(z1, z2));
        hasTotal = true;

        if (isBurning)
        {
            dMinX = Math.Min(dMinX, Math.Min(x1, x2));
            dMaxX = Math.Max(dMaxX, Math.Max(x1, x2));
            dMinY = Math.Min(dMinY, Math.Min(y1, y2));
            dMaxY = Math.Max(dMaxY, Math.Max(y1, y2));
            dMinZ = Math.Min(dMinZ, Math.Min(z1, z2));
            dMaxZ = Math.Max(dMaxZ, Math.Max(z1, z2));
            hasDrawing = true;
            laserDist += dist;
        }
        else
        {
            travelDist += dist;
        }

        if (dist > 0 && speedMmMin > 0)
            totalMinutes += dist / speedMmMin;
    }

    private static List<(double X, double Y)> ExpandArc(double sx, double sy, double ex, double ey, double i, double j, bool clockwise)
    {
        var cx = sx + i;
        var cy = sy + j;
        var radius = Math.Sqrt(i * i + j * j);
        if (radius < 1e-4)
            return new List<(double, double)> { (ex, ey) };

        var startAngle = Math.Atan2(sy - cy, sx - cx);
        var endAngle = Math.Atan2(ey - cy, ex - cx);

        var sweep = endAngle - startAngle;
        if (clockwise)
        {
            if (sweep >= 0) sweep -= 2 * Math.PI;
            if (Math.Abs(sx - ex) < 1e-4 && Math.Abs(sy - ey) < 1e-4) sweep = -2 * Math.PI;
        }
        else
        {
            if (sweep <= 0) sweep += 2 * Math.PI;
            if (Math.Abs(sx - ex) < 1e-4 && Math.Abs(sy - ey) < 1e-4) sweep = 2 * Math.PI;
        }

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24.0)), 6, 128);
        var result = new List<(double, double)>(steps);
        for (int s = 1; s < steps; s++)
        {
            var a = startAngle + sweep * (s / (double)steps);
            result.Add((cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
        result.Add((ex, ey));
        return result;
    }

    private static void TransformList(List<GCodeCommand> commands, Func<double, double> mapX, Func<double, double> mapY)
    {
        bool absolute = true;
        for (int idx = 0; idx < commands.Count; idx++)
        {
            var cmd = commands[idx];
            if (cmd.G == 90) absolute = true;
            else if (cmd.G == 91) absolute = false;

            if (!absolute || (!cmd.X.HasValue && !cmd.Y.HasValue)) continue;

            var nx = cmd.X.HasValue ? mapX(cmd.X.Value) : (double?)null;
            var ny = cmd.Y.HasValue ? mapY(cmd.Y.Value) : (double?)null;
            var formatted = cmd.FormatCommand(nx, ny);
            commands[idx] = new GCodeCommand(formatted, formatted, cmd.Comment)
            {
                G = cmd.G,
                M = cmd.M,
                X = nx,
                Y = ny,
                Z = cmd.Z,
                I = cmd.I,
                J = cmd.J,
                F = cmd.F,
                S = cmd.S,
                LayerId = cmd.LayerId,
                ColorHex = cmd.ColorHex,
                StepKind = cmd.StepKind
            };
        }
    }

    private static void RotateList(List<GCodeCommand> commands, double cx, double cy, double cos, double sin)
    {
        double curX = 0, curY = 0;
        bool absolute = true;
        for (int idx = 0; idx < commands.Count; idx++)
        {
            var cmd = commands[idx];
            if (cmd.G == 90) absolute = true;
            else if (cmd.G == 91) absolute = false;
            if (!absolute) continue;

            var rawX = cmd.X ?? curX;
            var rawY = cmd.Y ?? curY;

            if (cmd.X.HasValue || cmd.Y.HasValue)
            {
                var rx = cx + (rawX - cx) * cos - (rawY - cy) * sin;
                var ry = cy + (rawX - cx) * sin + (rawY - cy) * cos;

                double? ri = null, rj = null;
                if (cmd.I.HasValue || cmd.J.HasValue)
                {
                    var iv = cmd.I ?? 0;
                    var jv = cmd.J ?? 0;
                    ri = iv * cos - jv * sin;
                    rj = iv * sin + jv * cos;
                }

                var formatted = cmd.FormatCommand(rx, ry, cmd.Z, ri, rj);
                commands[idx] = new GCodeCommand(formatted, formatted, cmd.Comment)
                {
                    G = cmd.G,
                    M = cmd.M,
                    X = rx,
                    Y = ry,
                    Z = cmd.Z,
                    I = ri,
                    J = rj,
                    F = cmd.F,
                    S = cmd.S,
                    LayerId = cmd.LayerId,
                    ColorHex = cmd.ColorHex,
                    StepKind = cmd.StepKind
                };
            }

            curX = rawX;
            curY = rawY;
        }
    }
}
