using System.Globalization;
using System.Text;
using LaserIA.Cam.Raster;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;

namespace LaserIA.Cam.Vector;

public enum JigShape
{
    Circle = 0,
    Square = 1,
    Rectangle = 2,
    RoundedRectangle = 3,
    Hexagon = 4
}

public enum JigBatchSourceMode
{
    ActiveImage = 0,
    TextList = 1,
    ImageAndText = 2
}

public sealed class JigPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Gabarito Chaveiro";
    public JigShape Shape { get; set; } = JigShape.Circle;
    public double DiameterMm { get; set; } = 45.0;
    public double WidthMm { get; set; } = 50.0;
    public double HeightMm { get; set; } = 30.0;
    public double CornerRadiusMm { get; set; } = 4.0;
    public double ClearanceMm { get; set; } = 0.3;
    public int GridCols { get; set; } = 3;
    public int GridRows { get; set; } = 2;
    public double SpacingXMm { get; set; } = 6.0;
    public double SpacingYMm { get; set; } = 6.0;
    public double OriginXMm { get; set; } = 10.0;
    public double OriginYMm { get; set; } = 10.0;
    public double HoleDiameterMm { get; set; } = 4.0;
    public double HoleMarginMm { get; set; } = 3.5;
    public bool ShowCrosshair { get; set; } = false;
    public bool ShowSlotNumbers { get; set; } = true;
    public bool IncludeAlignmentFrame { get; set; } = true;
    public bool OptimizeSlotOrder { get; set; } = true;
    public bool CutJigPockets { get; set; } = true;
    public int CutSpeedMmMin { get; set; } = 200;
    public int CutPowerPct { get; set; } = 95;
    public int CutPasses { get; set; } = 1;
    public int ScoreSpeedMmMin { get; set; } = 3000;
    public int ScorePowerPct { get; set; } = 25;
    public bool AirAssist { get; set; } = true;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public JigPreset Clone() => (JigPreset)MemberwiseClone();

    public void ValidateAndClamp()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N")[..12];
        if (string.IsNullOrWhiteSpace(Name)) Name = "Gabarito Chaveiro";
        if (!Enum.IsDefined(typeof(JigShape), Shape)) Shape = JigShape.Circle;
        DiameterMm = Math.Clamp(DiameterMm, 5.0, 500.0);
        WidthMm = Math.Clamp(WidthMm, 5.0, 500.0);
        HeightMm = Math.Clamp(HeightMm, 5.0, 500.0);
        CornerRadiusMm = Math.Clamp(CornerRadiusMm, 0.0, 100.0);
        ClearanceMm = Math.Clamp(ClearanceMm, 0.0, 5.0);
        GridCols = Math.Clamp(GridCols, 1, 30);
        GridRows = Math.Clamp(GridRows, 1, 30);
        SpacingXMm = Math.Clamp(SpacingXMm, 1.0, 100.0);
        SpacingYMm = Math.Clamp(SpacingYMm, 1.0, 100.0);
        OriginXMm = Math.Clamp(OriginXMm, 0.0, 2000.0);
        OriginYMm = Math.Clamp(OriginYMm, 0.0, 2000.0);
        HoleDiameterMm = Math.Clamp(HoleDiameterMm, 0.0, 30.0);
        HoleMarginMm = Math.Clamp(HoleMarginMm, 0.0, 30.0);
        CutSpeedMmMin = Math.Clamp(CutSpeedMmMin, 20, 20000);
        CutPowerPct = Math.Clamp(CutPowerPct, 1, 100);
        CutPasses = Math.Clamp(CutPasses, 1, 20);
        ScoreSpeedMmMin = Math.Clamp(ScoreSpeedMmMin, 100, 20000);
        ScorePowerPct = Math.Clamp(ScorePowerPct, 1, 100);
    }
}

public sealed record JigSlotInfo(
    int Index,
    int Row,
    int Col,
    double X,
    double Y,
    double Width,
    double Height,
    double CenterX,
    double CenterY,
    double SafeX,
    double SafeY,
    double SafeWidth,
    double SafeHeight,
    double SafeCenterX,
    double SafeCenterY);

public sealed record JigCsvImportResult(
    List<string> SlotTexts,
    List<string> SlotSubTexts,
    List<int>? EnabledSlots,
    int ParsedRows,
    List<string>? SlotQrCodes = null,
    List<string>? SlotBarcodes = null,
    List<string>? SlotSerials = null);

public sealed class JigBatchEngraveRequest
{
    public string? JigId { get; set; }
    public JigPreset? Jig { get; set; }
    public JigBatchSourceMode SourceMode { get; set; } = JigBatchSourceMode.ActiveImage;
    public List<string> SlotTexts { get; set; } = new();
    public List<string> SlotSubTexts { get; set; } = new();
    public List<string> SlotQrCodes { get; set; } = new();
    public List<string> SlotBarcodes { get; set; } = new();
    public string? SerialPrefix { get; set; }
    public int SerialStart { get; set; } = 1;
    public int SerialPadDigits { get; set; } = 4;
    public List<int>? EnabledSlots { get; set; }
    public string? CsvText { get; set; }
    public bool OptimizeSlotOrder { get; set; } = true;
    public double PaddingMm { get; set; } = 3.0;
    public int SpeedMmMin { get; set; } = 3000;
    public int MaxPowerPct { get; set; } = 45;
    public int MinPowerPct { get; set; } = 0;
    public string LaserMode { get; set; } = "M4";
    public RasterToolMode RasterTool { get; set; } = RasterToolMode.Line2Line;
    public double QualityLinesPerMm { get; set; } = 8.0;
    public int Passes { get; set; } = 1;
    public bool CrossHatch { get; set; } = false;
    public ReliefMode ReliefMode { get; set; } = ReliefMode.None;
    public bool CleanupPass { get; set; } = false;
    public bool AirAssist { get; set; } = false;
    public double ZStepMm { get; set; } = 0.0;
    public double OverscanMm { get; set; } = 0.0;
    public string FontFamily { get; set; } = TrueTypeFontEngine.HersheyLabel;
    public bool FontFill { get; set; } = false;
    public PhotoStudioOptions? PhotoOptions { get; set; }
}

public sealed class KeychainJigRequest
{
    public JigShape Shape { get; set; } = JigShape.Circle;
    public double DiameterMm { get; set; } = 40.0;
    public double WidthMm { get; set; } = 40.0;
    public double HeightMm { get; set; } = 30.0;
    public double CornerRadiusMm { get; set; } = 3.0;
    public int GridCols { get; set; } = 2;
    public int GridRows { get; set; } = 2;
    public double SpacingXMm { get; set; } = 5.0;
    public double SpacingYMm { get; set; } = 5.0;
    public double OriginXMm { get; set; } = 10.0;
    public double OriginYMm { get; set; } = 10.0;
    public double HoleDiameterMm { get; set; } = 3.5;
    public double HoleMarginMm { get; set; } = 3.0;
    public bool ShowCrosshair { get; set; } = true;
    public int SpeedMmMin { get; set; } = 3000;
    public int PowerPct { get; set; } = 30;
    public int MaxPwm { get; set; } = 1000;
}

public static class KeychainJigGenerator
{
    public static string GenerateGCode(KeychainJigRequest req)
    {
        var (w, h) = GetNominalSize(req.Shape, req.DiameterMm, req.WidthMm, req.HeightMm);
        int cols = Math.Clamp(req.GridCols, 1, 30);
        int rows = Math.Clamp(req.GridRows, 1, 30);
        int speed = Math.Clamp(req.SpeedMmMin, 100, 20000);
        int sVal = (int)Math.Round((Math.Clamp(req.PowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));

        var sb = new StringBuilder();
        sb.AppendLine("; === LaserIA Keychain Jig (Gabarito Multi-Peças) ===");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double x = req.OriginXMm + c * (w + req.SpacingXMm);
                double y = req.OriginYMm + r * (h + req.SpacingYMm);
                double cx = x + w * 0.5;
                double cy = y + h * 0.5;

                var outline = BuildShapeOutline(req.Shape, x, y, w, h, req.CornerRadiusMm);
                QuickShapesGenerator.EmitLoop(sb, outline, speed, sVal, "M3");

                if (req.HoleDiameterMm > 0.5)
                {
                    double hr = req.HoleDiameterMm * 0.5;
                    double hy = y + h - req.HoleMarginMm - hr;
                    QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildCircle(cx, hy, hr, 32), speed, sVal, "M3");
                }

                if (req.ShowCrosshair)
                {
                    double arm = Math.Min(w, h) * 0.12;
                    sb.AppendLine($"F{speed}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", cx - arm, cy));
                    sb.AppendLine($"M3 S{sVal}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", cx + arm));
                    sb.AppendLine("M5 S0");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", cx, cy - arm));
                    sb.AppendLine($"M3 S{sVal}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###}", cy + arm));
                    sb.AppendLine("M5 S0");
                }
            }
        }

        return sb.ToString();
    }

    public static List<JigSlotInfo> ComputeSlots(JigPreset preset)
    {
        preset.ValidateAndClamp();
        var (w, h) = GetNominalSize(preset.Shape, preset.DiameterMm, preset.WidthMm, preset.HeightMm);
        var slots = new List<JigSlotInfo>(preset.GridCols * preset.GridRows);

        double topHoleInset = preset.HoleDiameterMm > 0.5
            ? preset.HoleDiameterMm + preset.HoleMarginMm + 1.5
            : 0.0;
        if (topHoleInset >= h * 0.55)
            topHoleInset = Math.Max(0.0, h * 0.25);

        int idx = 1;
        for (int r = 0; r < preset.GridRows; r++)
        {
            for (int c = 0; c < preset.GridCols; c++)
            {
                double x = preset.OriginXMm + c * (w + preset.SpacingXMm);
                double y = preset.OriginYMm + r * (h + preset.SpacingYMm);
                double cx = x + w * 0.5;
                double cy = y + h * 0.5;

                double safeX = x;
                double safeY = y;
                double safeW = w;
                double safeH = Math.Max(4.0, h - topHoleInset);

                if (preset.Shape == JigShape.Circle)
                {
                    double sideInset = w * 0.12;
                    safeX = x + sideInset;
                    safeW = Math.Max(4.0, w - sideInset * 2.0);
                    safeY = y + w * 0.08;
                    safeH = Math.Max(4.0, h - topHoleInset - w * 0.08);
                }

                slots.Add(new JigSlotInfo(
                    idx++,
                    r,
                    c,
                    Math.Round(x, 3),
                    Math.Round(y, 3),
                    Math.Round(w, 3),
                    Math.Round(h, 3),
                    Math.Round(cx, 3),
                    Math.Round(cy, 3),
                    Math.Round(safeX, 3),
                    Math.Round(safeY, 3),
                    Math.Round(safeW, 3),
                    Math.Round(safeH, 3),
                    Math.Round(safeX + safeW * 0.5, 3),
                    Math.Round(safeY + safeH * 0.5, 3)));
            }
        }

        return slots;
    }

    public static List<JigSlotInfo> OrderSlotsSerpentine(IEnumerable<JigSlotInfo> slots) =>
        slots
            .GroupBy(s => s.Row)
            .OrderBy(g => g.Key)
            .SelectMany(g => g.Key % 2 == 0
                ? g.OrderBy(s => s.Col)
                : g.OrderByDescending(s => s.Col))
            .ToList();

    public static JigCsvImportResult ParseBatchCsv(string csvContent, int maxSlots = 900)
    {
        var texts = new List<string>();
        var subTexts = new List<string>();
        var qrCodes = new List<string>();
        var barcodes = new List<string>();
        var serials = new List<string>();
        var explicitEntries = new List<(int Slot, string Text, string SubText, string Qr, string Barcode, string Serial)>();
        bool hasExplicitSlots = false;

        if (string.IsNullOrWhiteSpace(csvContent))
            return new JigCsvImportResult(texts, subTexts, null, 0, qrCodes, barcodes, serials);

        var cleaned = csvContent.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = cleaned.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (rawLines.Count == 0)
            return new JigCsvImportResult(texts, subTexts, null, 0, qrCodes, barcodes, serials);

        char delimiter = DetectDelimiter(rawLines[0]);
        int startIdx = 0;
        var firstCols = SplitCsvLine(rawLines[0], delimiter);
        int slotCol = -1, textCol = -1, subCol = -1, qrCol = -1, barcodeCol = -1, serialCol = -1;
        bool hasNamedHeader = LooksLikeHeader(firstCols);
        if (hasNamedHeader)
        {
            startIdx = 1;
            for (int ci = 0; ci < firstCols.Count; ci++)
            {
                var h = firstCols[ci].Trim().ToLowerInvariant();
                if (h is "slot" or "posicao" or "posição" or "numero" or "número") slotCol = ci;
                else if (h is "nome" or "name" or "texto" or "text" or "chaveiro") textCol = ci;
                else if (h is "subtexto" or "subtext" or "linha2" or "obs") subCol = ci;
                else if (h is "qr" or "qrcode" or "qr_code" or "pix" or "link" or "url") qrCol = ci;
                else if (h is "barcode" or "codbarras" or "codigo_barras" or "ean" or "code128") barcodeCol = ci;
                else if (h is "serial" or "serie" or "série" or "sn") serialCol = ci;
            }
        }

        string ColAt(List<string> cols, int idx) => idx >= 0 && idx < cols.Count ? cols[idx].Trim() : string.Empty;

        for (int i = startIdx; i < rawLines.Count; i++)
        {
            var cols = SplitCsvLine(rawLines[i], delimiter);
            if (cols.Count == 0 || cols.All(string.IsNullOrWhiteSpace)) continue;

            int? slotNum = null;
            string mainText = string.Empty;
            string subText = string.Empty;
            string qrVal = string.Empty;
            string barcodeVal = string.Empty;
            string serialVal = string.Empty;

            if (hasNamedHeader && (slotCol >= 0 || textCol >= 0 || qrCol >= 0 || barcodeCol >= 0 || serialCol >= 0))
            {
                if (slotCol >= 0 && TryParseSlotNumber(ColAt(cols, slotCol), maxSlots, out var sn)) slotNum = sn;
                mainText = ColAt(cols, textCol);
                subText = ColAt(cols, subCol);
                qrVal = ColAt(cols, qrCol);
                barcodeVal = ColAt(cols, barcodeCol);
                serialVal = ColAt(cols, serialCol);
            }
            else if (cols.Count == 1)
            {
                mainText = cols[0].Trim();
            }
            else if (cols.Count == 2)
            {
                if (TryParseSlotNumber(cols[0], maxSlots, out var s0))
                {
                    slotNum = s0;
                    mainText = cols[1].Trim();
                }
                else
                {
                    mainText = cols[0].Trim();
                    subText = cols[1].Trim();
                }
            }
            else
            {
                if (TryParseSlotNumber(cols[0], maxSlots, out var s0))
                {
                    slotNum = s0;
                    mainText = cols[1].Trim();
                    subText = cols[2].Trim();
                    if (cols.Count > 3) qrVal = cols[3].Trim();
                    if (cols.Count > 4) barcodeVal = cols[4].Trim();
                }
                else if (TryParseSlotNumber(cols[2], maxSlots, out var s2))
                {
                    mainText = cols[0].Trim();
                    subText = cols[1].Trim();
                    slotNum = s2;
                }
                else
                {
                    mainText = cols[0].Trim();
                    subText = cols[1].Trim();
                    if (cols.Count > 2) qrVal = cols[2].Trim();
                    if (cols.Count > 3) barcodeVal = cols[3].Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(mainText) && string.IsNullOrWhiteSpace(qrVal) && string.IsNullOrWhiteSpace(barcodeVal) && string.IsNullOrWhiteSpace(serialVal))
                continue;

            if (slotNum.HasValue)
            {
                hasExplicitSlots = true;
                explicitEntries.Add((slotNum.Value, mainText, subText, qrVal, barcodeVal, serialVal));
            }
            else
            {
                texts.Add(mainText);
                subTexts.Add(subText);
                qrCodes.Add(qrVal);
                barcodes.Add(barcodeVal);
                serials.Add(serialVal);
            }
        }

        if (hasExplicitSlots && explicitEntries.Count > 0)
        {
            var ordered = explicitEntries
                .GroupBy(e => e.Slot)
                .Select(g => g.Last())
                .OrderBy(e => e.Slot)
                .ToList();

            return new JigCsvImportResult(
                ordered.Select(e => e.Text).ToList(),
                ordered.Select(e => e.SubText).ToList(),
                ordered.Select(e => e.Slot).ToList(),
                ordered.Count,
                ordered.Select(e => e.Qr).ToList(),
                ordered.Select(e => e.Barcode).ToList(),
                ordered.Select(e => e.Serial).ToList());
        }

        return new JigCsvImportResult(texts, subTexts, null, texts.Count, qrCodes, barcodes, serials);
    }

    private static char DetectDelimiter(string line)
    {
        int semi = line.Count(c => c == ';');
        int comma = line.Count(c => c == ',');
        int tab = line.Count(c => c == '\t');
        if (tab > semi && tab > comma) return '\t';
        if (semi >= comma && semi > 0) return ';';
        return ',';
    }

    private static List<string> SplitCsvLine(string line, char delimiter)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == delimiter && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }
        result.Add(sb.ToString());
        return result;
    }

    private static bool LooksLikeHeader(List<string> cols)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "nome", "name", "texto", "text", "subtexto", "subtext", "slot",
            "posicao", "posição", "chaveiro", "linha", "item", "numero", "número",
            "qr", "qrcode", "qr_code", "pix", "link", "url", "barcode", "codbarras", "codigo_barras", "code128", "serial", "serie", "série"
        };
        return cols.Any(c => keywords.Contains(c.Trim()));
    }

    private static bool TryParseSlotNumber(string raw, int maxSlots, out int slot)
    {
        slot = 0;
        return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) &&
               n >= 1 && n <= maxSlots &&
               (slot = n) >= 1;
    }

    public static List<GCodeCommand> GenerateJigCutCommands(JigPreset preset, int maxPwm)
    {
        preset.ValidateAndClamp();
        maxPwm = Math.Max(1, maxPwm);
        var slots = ComputeSlots(preset);
        var orderedSlots = preset.OptimizeSlotOrder ? OrderSlotsSerpentine(slots) : slots;
        var commands = new List<GCodeCommand>();

        void AddBlock(string text, string layerId, string color)
        {
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cmd = GCodeParser.ParseLine(raw, layerId, color, GCodeStepKind.Engraving);
                if (cmd != null) commands.Add(cmd);
            }
        }

        int scoreS = (int)Math.Round((Math.Clamp(preset.ScorePowerPct, 1, 100) / 100.0) * maxPwm);
        int cutSpeed = preset.CutJigPockets ? preset.CutSpeedMmMin : preset.ScoreSpeedMmMin;
        int cutPct = preset.CutJigPockets ? preset.CutPowerPct : preset.ScorePowerPct;
        int cutPasses = preset.CutJigPockets ? preset.CutPasses : 1;
        int cutS = (int)Math.Round((Math.Clamp(cutPct, 1, 100) / 100.0) * maxPwm);

        AddBlock($"; === LaserIA Gabarito Step 1: {preset.Name} ({preset.GridCols}x{preset.GridRows}, folga {preset.ClearanceMm:0.##}mm) ===\nG90\nG21\nM5 S0", "C01", "#38BDF8");

        // Layer C01: Slot numbers, crosshairs, and alignment origin L-mark
        var sbMark = new StringBuilder();
        double minX = slots.Min(s => s.X);
        double minY = slots.Min(s => s.Y);
        double maxX = slots.Max(s => s.X + s.Width);
        double maxY = slots.Max(s => s.Y + s.Height);
        double frameMargin = Math.Max(4.0, Math.Min(preset.SpacingXMm, preset.SpacingYMm) * 0.8 + preset.ClearanceMm);
        double fx = Math.Max(0.0, minX - frameMargin);
        double fy = Math.Max(0.0, minY - frameMargin);
        double fw = (maxX + frameMargin) - fx;
        double fh = (maxY + frameMargin) - fy;

        if (preset.ShowSlotNumbers || preset.ShowCrosshair)
        {
            foreach (var slot in orderedSlots)
            {
                if (preset.ShowSlotNumbers)
                {
                    double labelH = Math.Clamp(Math.Min(preset.SpacingYMm * 0.55, 4.0), 2.5, 4.2);
                    double labelY = Math.Max(fy + 1.0, slot.Y - preset.ClearanceMm * 0.5 - labelH * 0.75);
                    HersheyFontEngine.AppendTextGCode(sbMark, slot.Index.ToString(CultureInfo.InvariantCulture), slot.CenterX, labelY, labelH, preset.ScoreSpeedMmMin, scoreS, "M4");
                }
                if (preset.ShowCrosshair)
                {
                    double arm = Math.Min(slot.Width, slot.Height) * 0.12;
                    sbMark.AppendLine($"F{preset.ScoreSpeedMmMin}");
                    sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", slot.CenterX - arm, slot.CenterY));
                    sbMark.AppendLine($"M4 S{scoreS}");
                    sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", slot.CenterX + arm));
                    sbMark.AppendLine("M5 S0");
                    sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", slot.CenterX, slot.CenterY - arm));
                    sbMark.AppendLine($"M4 S{scoreS}");
                    sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 Y{0:0.###}", slot.CenterY + arm));
                    sbMark.AppendLine("M5 S0");
                }
            }
        }

        // Small L-mark at origin corner for visual alignment reference
        double markLen = 6.0;
        sbMark.AppendLine($"F{preset.ScoreSpeedMmMin}");
        sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", fx, fy + markLen));
        sbMark.AppendLine($"M4 S{scoreS}");
        sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", fx, fy));
        sbMark.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", fx + markLen, fy));
        sbMark.AppendLine("M5 S0");

        if (sbMark.Length > 0)
            AddBlock(sbMark.ToString(), "C01", "#38BDF8");

        // Layer C00: Pocket cutouts (enlarged by ClearanceMm) + optional outer alignment frame
        var sbCut = new StringBuilder();
        if (preset.AirAssist && preset.CutJigPockets) sbCut.AppendLine("M8");

        for (int pass = 1; pass <= cutPasses; pass++)
        {
            if (cutPasses > 1) sbCut.AppendLine($"; --- Passada de Corte {pass}/{cutPasses} ---");
            foreach (var slot in orderedSlots)
            {
                double pw = slot.Width + preset.ClearanceMm;
                double ph = slot.Height + preset.ClearanceMm;
                double px = slot.CenterX - pw * 0.5;
                double py = slot.CenterY - ph * 0.5;
                var outline = BuildShapeOutline(preset.Shape, px, py, pw, ph, preset.CornerRadiusMm + preset.ClearanceMm * 0.5);
                QuickShapesGenerator.EmitLoop(sbCut, outline, cutSpeed, cutS, "M3");
            }

            if (preset.IncludeAlignmentFrame)
            {
                var framePoly = QuickShapesGenerator.BuildRoundedRect(fx, fy, fw, fh, 2.0);
                QuickShapesGenerator.EmitLoop(sbCut, framePoly, cutSpeed, cutS, "M3");
            }
        }

        sbCut.AppendLine("M5 S0");
        if (preset.AirAssist && preset.CutJigPockets) sbCut.AppendLine("M9");
        AddBlock(sbCut.ToString(), "C00", "#F97316");

        return commands;
    }

    public static List<GCodeCommand> GenerateBatchEngraveCommands(
        JigPreset preset,
        JigBatchEngraveRequest req,
        byte[]? activeImageBytes,
        int maxPwm)
    {
        preset.ValidateAndClamp();
        maxPwm = Math.Max(1, maxPwm);

        if (req.SourceMode is JigBatchSourceMode.ActiveImage or JigBatchSourceMode.ImageAndText)
        {
            if (activeImageBytes == null || activeImageBytes.Length == 0)
                throw new InvalidOperationException("Nenhuma imagem ativa carregada na mesa para gravação em lote no gabarito.");
        }

        var allSlots = ComputeSlots(preset);
        var slotTexts = req.SlotTexts ?? new List<string>();
        var slotSubTexts = req.SlotSubTexts ?? new List<string>();
        var slotQrCodes = req.SlotQrCodes ?? new List<string>();
        var slotBarcodes = req.SlotBarcodes ?? new List<string>();
        var requestedEnabled = req.EnabledSlots;

        if (!string.IsNullOrWhiteSpace(req.CsvText) && slotTexts.Count == 0 && slotQrCodes.Count == 0 && slotBarcodes.Count == 0)
        {
            var parsedCsv = ParseBatchCsv(req.CsvText, allSlots.Count);
            slotTexts = parsedCsv.SlotTexts;
            if (slotSubTexts.Count == 0) slotSubTexts = parsedCsv.SlotSubTexts;
            if (slotQrCodes.Count == 0 && parsedCsv.SlotQrCodes != null) slotQrCodes = parsedCsv.SlotQrCodes;
            if (slotBarcodes.Count == 0 && parsedCsv.SlotBarcodes != null) slotBarcodes = parsedCsv.SlotBarcodes;
            if ((requestedEnabled == null || requestedEnabled.Count == 0) && parsedCsv.EnabledSlots is { Count: > 0 })
                requestedEnabled = parsedCsv.EnabledSlots;
        }

        var enabledSet = requestedEnabled is { Count: > 0 }
            ? new HashSet<int>(requestedEnabled)
            : null;
        var targetSlots = enabledSet == null
            ? allSlots
            : allSlots.Where(s => enabledSet.Contains(s.Index)).ToList();

        if (targetSlots.Count == 0)
            throw new InvalidOperationException("Nenhum slot válido selecionado para gravação no gabarito.");

        double padding = Math.Clamp(req.PaddingMm, 0.0, 20.0);
        int passes = Math.Clamp(req.Passes, 1, 20);
        int speed = Math.Clamp(req.SpeedMmMin, 50, 20000);
        int maxS = (int)Math.Round((Math.Clamp(req.MaxPowerPct, 1, 100) / 100.0) * maxPwm);
        string laserMode = string.Equals(req.LaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase) ? "M3" : "M4";

        double imgAspect = 1.0;
        if (activeImageBytes != null && activeImageBytes.Length > 0)
        {
            var (iw, ih) = PhotoStudioProcessor.GetImageDimensions(activeImageBytes);
            if (iw > 0 && ih > 0) imgAspect = ih / (double)iw;
        }

        var commands = new List<GCodeCommand>();
        void AddBlock(string text)
        {
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cmd = GCodeParser.ParseLine(raw, "C01", "#38BDF8", GCodeStepKind.Engraving);
                if (cmd != null) commands.Add(cmd);
            }
        }

        AddBlock($"; === LaserIA Gabarito Step 2 (Lote {targetSlots.Count} slots{(req.OptimizeSlotOrder ? ", Zig-Zag" : "")}): {preset.Name} ===\nG90\nG21\nM5 S0");
        if (req.AirAssist) AddBlock("M8");

        bool repeatSingleText = slotTexts.Count == 1;

        // Bind logical text/subtext/QR/barcode/serial to each slot BEFORE serpentine reordering!
        var workItems = new List<(JigSlotInfo Slot, string? Text, string? SubText, string? Qr, string? Barcode)>(targetSlots.Count);
        for (int ti = 0; ti < targetSlots.Count; ti++)
        {
            string? txt = repeatSingleText
                ? slotTexts[0]
                : (ti < slotTexts.Count ? slotTexts[ti] : null);
            string? subTxt = slotSubTexts.Count == 1
                ? slotSubTexts[0]
                : (ti < slotSubTexts.Count ? slotSubTexts[ti] : null);
            if (!string.IsNullOrWhiteSpace(req.SerialPrefix) && string.IsNullOrWhiteSpace(subTxt))
                subTxt = BatchCodeGenerator.FormatSerial(req.SerialPrefix!, req.SerialStart, ti, req.SerialPadDigits);
            string? qr = slotQrCodes.Count == 1
                ? slotQrCodes[0]
                : (ti < slotQrCodes.Count ? slotQrCodes[ti] : null);
            string? bc = slotBarcodes.Count == 1
                ? slotBarcodes[0]
                : (ti < slotBarcodes.Count ? slotBarcodes[ti] : null);
            workItems.Add((targetSlots[ti], txt, subTxt, qr, bc));
        }

        if (req.OptimizeSlotOrder)
        {
            workItems = workItems
                .GroupBy(w => w.Slot.Row)
                .OrderBy(g => g.Key)
                .SelectMany(g => g.Key % 2 == 0
                    ? g.OrderBy(w => w.Slot.Col)
                    : g.OrderByDescending(w => w.Slot.Col))
                .ToList();
        }

        foreach (var (slot, txt, subTxt, qrVal, barcodeVal) in workItems)
        {
            double boxX = slot.SafeX + padding;
            double boxY = slot.SafeY + padding;
            double boxW = Math.Max(4.0, slot.SafeWidth - padding * 2.0);
            double boxH = Math.Max(4.0, slot.SafeHeight - padding * 2.0);

            if (req.SourceMode == JigBatchSourceMode.TextList &&
                string.IsNullOrWhiteSpace(txt) && string.IsNullOrWhiteSpace(qrVal) && string.IsNullOrWhiteSpace(barcodeVal))
                continue;

            AddBlock($"; --- Slot #{slot.Index} (L{slot.Row + 1} C{slot.Col + 1}) ---");

            if (!string.IsNullOrWhiteSpace(qrVal))
            {
                double qrSize = Math.Clamp(Math.Min(boxW, string.IsNullOrWhiteSpace(txt) ? boxH : boxH * 0.65), 8.0, boxW);
                double qrX = boxX + (boxW - qrSize) * 0.5;
                double qrY = string.IsNullOrWhiteSpace(txt) ? boxY + (boxH - qrSize) * 0.5 : boxY + boxH - qrSize;
                var qrG = BatchCodeGenerator.GenerateVectorQrGCode(qrVal!, qrX, qrY, qrSize, speed, req.MaxPowerPct, maxPwm, laserMode);
                AddBlock(qrG);
            }
            else if (!string.IsNullOrWhiteSpace(barcodeVal))
            {
                double bcH = Math.Clamp(string.IsNullOrWhiteSpace(txt) ? boxH * 0.75 : boxH * 0.55, 6.0, boxH);
                double bcY = string.IsNullOrWhiteSpace(txt) ? boxY + (boxH - bcH) * 0.5 : boxY + boxH - bcH;
                var bcG = BatchCodeGenerator.GenerateCode128BarcodeGCode(barcodeVal!, boxX, bcY, boxW, bcH, speed, req.MaxPowerPct, maxPwm, includeLabel: true);
                AddBlock(bcG);
            }

            if (req.SourceMode is JigBatchSourceMode.ActiveImage or JigBatchSourceMode.ImageAndText)
            {
                double imgBoxH = req.SourceMode == JigBatchSourceMode.ImageAndText ? boxH * 0.60 : boxH;
                double imgBoxY = req.SourceMode == JigBatchSourceMode.ImageAndText ? boxY + boxH * 0.38 : boxY;
                double drawW = boxW;
                double drawH = drawW * imgAspect;
                if (drawH > imgBoxH)
                {
                    drawH = imgBoxH;
                    drawW = drawH / Math.Max(1e-4, imgAspect);
                }

                double offX = boxX + (boxW - drawW) * 0.5;
                double offY = imgBoxY + (imgBoxH - drawH) * 0.5;

                var rasterReq = new RasterJobRequest
                {
                    Tool = req.RasterTool,
                    QualityLinesPerMm = req.QualityLinesPerMm,
                    SpeedMmMin = speed,
                    MinPowerPct = req.MinPowerPct,
                    MaxPowerPct = req.MaxPowerPct,
                    LaserMode = laserMode,
                    WidthMm = drawW,
                    HeightMm = drawH,
                    OffsetXMm = offX,
                    OffsetYMm = offY,
                    MaxPwm = maxPwm,
                    Passes = passes,
                    CrossHatch = req.CrossHatch,
                    ReliefMode = req.ReliefMode,
                    CleanupPass = req.CleanupPass,
                    AirAssist = false,
                    ZStepMm = req.ZStepMm,
                    OverscanMm = req.OverscanMm,
                    PhotoOptions = req.PhotoOptions?.Clone() ?? new PhotoStudioOptions()
                };

                var res = RasterGCodeGenerator.Generate(activeImageBytes!, rasterReq);
                // Strip duplicate G90/G21/M5 footer from inner slot chunks
                var innerLines = res.GCode.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Where(l =>
                    {
                        var t = l.Trim();
                        return !t.StartsWith(";") && t != "G90" && t != "G21";
                    });
                AddBlock(string.Join('\n', innerLines));
            }

            if (req.SourceMode is JigBatchSourceMode.TextList or JigBatchSourceMode.ImageAndText && !string.IsNullOrWhiteSpace(txt))
            {
                double textAreaH = req.SourceMode == JigBatchSourceMode.ImageAndText ? boxH * 0.34 : boxH;
                double textCenterY = req.SourceMode == JigBatchSourceMode.ImageAndText
                    ? boxY + textAreaH * 0.5
                    : boxY + boxH * 0.5;

                double textH = Math.Clamp(textAreaH * (string.IsNullOrWhiteSpace(subTxt) ? 0.50 : 0.36), 3.0, 18.0);
                var (tw, _) = TrueTypeFontEngine.MeasureText(txt!, textH, req.FontFamily);
                if (tw > boxW && tw > 0) textH *= boxW / tw;
                textH = Math.Max(2.2, textH);

                double mainY = string.IsNullOrWhiteSpace(subTxt) ? textCenterY : textCenterY + textH * 0.55;
                var sbTxt = new StringBuilder();
                for (int pass = 1; pass <= passes; pass++)
                {
                    TrueTypeFontEngine.AppendTextGCode(sbTxt, txt!, slot.SafeCenterX, mainY, textH, speed, maxS, laserMode, req.FontFamily, req.FontFill);
                    if (!string.IsNullOrWhiteSpace(subTxt))
                    {
                        double subH = Math.Max(2.0, textH * 0.65);
                        var (stw, _) = TrueTypeFontEngine.MeasureText(subTxt!, subH, req.FontFamily);
                        if (stw > boxW && stw > 0) subH *= boxW / stw;
                        TrueTypeFontEngine.AppendTextGCode(sbTxt, subTxt!, slot.SafeCenterX, textCenterY - subH * 0.75, subH, speed, maxS, laserMode, req.FontFamily, req.FontFill);
                    }
                }
                AddBlock(sbTxt.ToString());
            }
        }

        AddBlock("M5 S0");
        if (req.AirAssist) AddBlock("M9");
        return commands;
    }

    private static (double W, double H) GetNominalSize(JigShape shape, double diameterMm, double widthMm, double heightMm)
    {
        double w = shape is JigShape.Circle or JigShape.Hexagon ? diameterMm : widthMm;
        double h = shape switch
        {
            JigShape.Circle or JigShape.Hexagon => diameterMm,
            JigShape.Square => widthMm,
            _ => heightMm
        };
        return (Math.Max(5.0, w), Math.Max(5.0, h));
    }

    private static List<(double X, double Y)> BuildShapeOutline(JigShape shape, double x, double y, double w, double h, double cornerRadiusMm)
    {
        double cx = x + w * 0.5;
        double cy = y + h * 0.5;
        return shape switch
        {
            JigShape.Circle => QuickShapesGenerator.BuildCircle(cx, cy, Math.Min(w, h) * 0.5, 64),
            JigShape.Hexagon => QuickShapesGenerator.BuildPolygon(cx, cy, Math.Min(w, h) * 0.5, 6),
            JigShape.Rectangle => QuickShapesGenerator.BuildRoundedRect(x, y, w, h, 0),
            JigShape.RoundedRectangle => QuickShapesGenerator.BuildRoundedRect(x, y, w, h, cornerRadiusMm),
            _ => QuickShapesGenerator.BuildRoundedRect(x, y, w, h, cornerRadiusMm)
        };
    }
}
