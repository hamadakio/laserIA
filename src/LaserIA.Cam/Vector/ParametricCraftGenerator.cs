using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public enum CraftOutlineShape
{
    Circle = 0,
    RoundedRectangle = 1,
    Rectangle = 2,
    Hexagon = 3,
    Heart = 4,
    Tag = 5
}

public sealed class ParametricCraftRequest
{
    public CraftOutlineShape Shape { get; set; } = CraftOutlineShape.Circle;
    public double WidthMm { get; set; } = 45.0;
    public double HeightMm { get; set; } = 45.0;
    public double CornerRadiusMm { get; set; } = 5.0;
    public string Text { get; set; } = "LASERIA";
    public string? SubText { get; set; }
    public string FontFamily { get; set; } = TrueTypeFontEngine.HersheyLabel;
    public bool FontFill { get; set; } = false;
    public bool IncludeKeyringHole { get; set; } = true;
    public double HoleDiameterMm { get; set; } = 4.0;
    public double HoleMarginMm { get; set; } = 3.5;
    public bool IncludeInnerBorder { get; set; } = false;

    public int EngraveSpeedMmMin { get; set; } = 2500;
    public int EngravePowerPct { get; set; } = 45;
    public int CutSpeedMmMin { get; set; } = 200;
    public int CutPowerPct { get; set; } = 95;
    public int CutPasses { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;

    public int GridCols { get; set; } = 1;
    public int GridRows { get; set; } = 1;
    public double SpacingMm { get; set; } = 4.0;
}

public static class ParametricCraftGenerator
{
    public static List<GCodeCommand> GenerateCommands(ParametricCraftRequest req)
    {
        double w = Math.Clamp(req.WidthMm, 12.0, 500.0);
        double h = req.Shape is CraftOutlineShape.Circle or CraftOutlineShape.Hexagon
            ? w
            : Math.Clamp(req.HeightMm, 12.0, 500.0);

        int maxPwm = Math.Max(1, req.MaxPwm);
        int engraveS = (int)Math.Round((Math.Clamp(req.EngravePowerPct, 1, 100) / 100.0) * maxPwm);
        int cutS = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * maxPwm);
        int cols = Math.Clamp(req.GridCols, 1, 20);
        int rows = Math.Clamp(req.GridRows, 1, 20);
        double stepX = w + Math.Max(1.0, req.SpacingMm);
        double stepY = h + Math.Max(1.0, req.SpacingMm);

        var commands = new List<GCodeCommand>();
        void AddLines(string text, string layerId, string color, GCodeStepKind kind)
        {
            foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var c = GCodeParser.ParseLine(raw, layerId, color, kind);
                if (c != null) commands.Add(c);
            }
        }

        AddLines("; === LaserIA Parametric Craft (1: Gravação -> 2: Furo -> 3: Corte) ===\nG90\nG21\nM5 S0", "C01", "#38BDF8", GCodeStepKind.Engraving);

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double ox = c * stepX;
                double oy = r * stepY;
                double cx = ox + w * 0.5;
                double cy = oy + h * 0.5;

                // 1. Gravação interna (Texto + Subtexto + Moldura opcional)
                var sbEngrave = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(req.Text))
                {
                    double textScaleH = Math.Clamp(h * 0.22, 4.0, 20.0);
                    var (tw, _) = TrueTypeFontEngine.MeasureText(req.Text, textScaleH, req.FontFamily);
                    double maxTextW = w * 0.72;
                    if (tw > maxTextW && tw > 0) textScaleH *= maxTextW / tw;

                    double textY = string.IsNullOrWhiteSpace(req.SubText) ? cy : cy + textScaleH * 0.55;
                    TrueTypeFontEngine.AppendTextGCode(sbEngrave, req.Text, cx, textY, textScaleH, req.EngraveSpeedMmMin, engraveS, "M4", req.FontFamily, req.FontFill);

                    if (!string.IsNullOrWhiteSpace(req.SubText))
                    {
                        double subH = Math.Max(3.5, textScaleH * 0.65);
                        TrueTypeFontEngine.AppendTextGCode(sbEngrave, req.SubText!, cx, cy - subH * 0.85, subH, req.EngraveSpeedMmMin, engraveS, "M4", req.FontFamily, req.FontFill);
                    }
                }

                if (req.IncludeInnerBorder)
                {
                    var innerPoly = BuildOutline(req.Shape, ox + 2.5, oy + 2.5, w - 5.0, h - 5.0, Math.Max(1.0, req.CornerRadiusMm - 1.5));
                    QuickShapesGenerator.EmitLoop(sbEngrave, innerPoly, req.EngraveSpeedMmMin, engraveS, "M4");
                }
                AddLines(sbEngrave.ToString(), "C01", "#38BDF8", GCodeStepKind.Engraving);

                // 2. Furo de argola (Corte interno antes do contorno externo!)
                var sbCut = new StringBuilder();
                if (req.AirAssist) sbCut.AppendLine("M8");

                for (int pass = 1; pass <= Math.Clamp(req.CutPasses, 1, 20); pass++)
                {
                    if (req.IncludeKeyringHole && req.HoleDiameterMm > 0.8)
                    {
                        double holeR = req.HoleDiameterMm * 0.5;
                        double hx = req.Shape == CraftOutlineShape.Tag ? ox + req.HoleMarginMm + holeR : cx;
                        double hy = req.Shape == CraftOutlineShape.Tag ? cy : oy + h - req.HoleMarginMm - holeR;
                        QuickShapesGenerator.EmitLoop(sbCut, QuickShapesGenerator.BuildCircle(hx, hy, holeR, 36), req.CutSpeedMmMin, cutS, "M3");
                    }

                    // 3. Corte externo
                    var outerPoly = BuildOutline(req.Shape, ox, oy, w, h, req.CornerRadiusMm);
                    QuickShapesGenerator.EmitLoop(sbCut, outerPoly, req.CutSpeedMmMin, cutS, "M3");
                }

                if (req.AirAssist) sbCut.AppendLine("M9");
                AddLines(sbCut.ToString(), "C00", "#F97316", GCodeStepKind.Engraving);
            }
        }

        AddLines("M5 S0", "C00", "#F97316", GCodeStepKind.Engraving);
        return commands;
    }

    private static List<(double X, double Y)> BuildOutline(CraftOutlineShape shape, double x, double y, double w, double h, double cornerR)
    {
        double cx = x + w * 0.5;
        double cy = y + h * 0.5;
        return shape switch
        {
            CraftOutlineShape.Circle => QuickShapesGenerator.BuildCircle(cx, cy, Math.Min(w, h) * 0.5, 72),
            CraftOutlineShape.Hexagon => QuickShapesGenerator.BuildPolygon(cx, cy, Math.Min(w, h) * 0.5, 6),
            CraftOutlineShape.Rectangle => QuickShapesGenerator.BuildRoundedRect(x, y, w, h, 0),
            CraftOutlineShape.Tag => BuildTagShape(x, y, w, h),
            CraftOutlineShape.Heart => BuildHeart(cx, cy, w, h),
            _ => QuickShapesGenerator.BuildRoundedRect(x, y, w, h, cornerR)
        };
    }

    private static List<(double X, double Y)> BuildTagShape(double x, double y, double w, double h)
    {
        double chamfer = Math.Min(w, h) * 0.28;
        return new List<(double, double)>
        {
            (x + chamfer, y),
            (x + w, y),
            (x + w, y + h),
            (x + chamfer, y + h),
            (x, y + h - chamfer),
            (x, y + chamfer)
        };
    }

    private static List<(double X, double Y)> BuildHeart(double cx, double cy, double w, double h)
    {
        const int steps = 72;
        var raw = new List<(double X, double Y)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double t = (2 * Math.PI * i) / steps;
            double hx = 16 * Math.Pow(Math.Sin(t), 3);
            double hy = 13 * Math.Cos(t) - 5 * Math.Cos(2 * t) - 2 * Math.Cos(3 * t) - Math.Cos(4 * t);
            raw.Add((hx, hy));
        }

        double minX = raw.Min(p => p.X), maxX = raw.Max(p => p.X);
        double minY = raw.Min(p => p.Y), maxY = raw.Max(p => p.Y);
        double sx = w / (maxX - minX);
        double sy = h / (maxY - minY);
        double rcx = (minX + maxX) * 0.5;
        double rcy = (minY + maxY) * 0.5;

        return raw.Select(p => (cx + (p.X - rcx) * sx, cy + (p.Y - rcy) * sy)).ToList();
    }
}
