using System.Globalization;
using System.Text;
using Clipper2Lib;

namespace LaserIA.Cam.Vector;

public sealed class InlayRequest
{
    public List<List<(double X, double Y)>> Polygons { get; set; } = new();
    public double KerfMm { get; set; } = 0.15;
    public double ToleranceMm { get; set; } = 0.0; // extra male tightness (+) or clearance (-)
    public bool MirrorMaleInsert { get; set; } = true;
    public bool IncludePocketFillOnFemale { get; set; } = false;
    public double FillIntervalMm { get; set; } = 0.15;
    public double SpacingMm { get; set; } = 12.0;
    public int CutSpeedMmMin { get; set; } = 220;
    public int CutPowerPct { get; set; } = 95;
    public int EngraveSpeedMmMin { get; set; } = 2500;
    public int EngravePowerPct { get; set; } = 65;
    public int Passes { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record InlayResult(
    string CombinedGCode,
    string FemaleGCode,
    string MaleGCode,
    List<List<(double X, double Y)>> FemalePolygons,
    List<List<(double X, double Y)>> MalePolygons);

public static class InlayGenerator
{
    private const double Scale = 1000.0;

    public static InlayResult Generate(InlayRequest req)
    {
        var inputPolys = req.Polygons.Where(p => p.Count >= 3).ToList();
        if (inputPolys.Count == 0)
            throw new InvalidOperationException("Nenhum polígono fechado fornecido para o Modo Marchetaria (Auto-Inlay).");

        double kerf = Math.Clamp(req.KerfMm, 0.0, 2.0);
        double tol = Math.Clamp(req.ToleranceMm, -1.0, 1.0);
        double spacing = Math.Clamp(req.SpacingMm, 2.0, 100.0);
        int cutSpeed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int cutS = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int engSpeed = Math.Clamp(req.EngraveSpeedMmMin, 100, 15000);
        int engS = (int)Math.Round((Math.Clamp(req.EngravePowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int passes = Math.Clamp(req.Passes, 1, 15);

        double minX = inputPolys.SelectMany(p => p).Min(p => p.X);
        double maxX = inputPolys.SelectMany(p => p).Max(p => p.X);
        double width = Math.Max(1.0, maxX - minX);
        double cx = (minX + maxX) * 0.5;

        // Female pocket: inset by -kerf/2 so actual cut boundary lands precisely on nominal shape
        var femalePolys = OffsetPolygons(inputPolys, -kerf * 0.5);

        // Male insert: expand by +kerf/2 + tolerance, optionally mirrored horizontally for bevel compensation
        var maleSource = inputPolys.Select(p =>
            req.MirrorMaleInsert
                ? p.Select(pt => (2.0 * cx - pt.X, pt.Y)).Reverse().ToList()
                : p.ToList()).ToList();
        var malePolys = OffsetPolygons(maleSource, kerf * 0.5 + tol);

        // Place male beside female for combined layout
        double maleShiftX = width + spacing;
        var maleShifted = malePolys
            .Select(p => p.Select(pt => (pt.X + maleShiftX, pt.Y)).ToList())
            .ToList();

        string femaleG = EmitJob("Auto-Inlay Base FÊMEA", femalePolys, req.IncludePocketFillOnFemale, req.FillIntervalMm, cutSpeed, cutS, engSpeed, engS, passes, req.AirAssist);
        string maleG = EmitJob($"Auto-Inlay Inserto MACHO{(req.MirrorMaleInsert ? " (Espelhado)" : "")}", malePolys, false, req.FillIntervalMm, cutSpeed, cutS, engSpeed, engS, passes, req.AirAssist);

        var combinedSb = new StringBuilder();
        combinedSb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Auto-Inlay (Marchetaria | Kerf {0:0.##}mm | Tol {1:+0.##;-0.##;0}mm | Espelhado={2}) ===",
            kerf, tol, req.MirrorMaleInsert));
        combinedSb.AppendLine(femaleG);
        combinedSb.AppendLine(EmitJob("Inserto MACHO (posicionado ao lado)", maleShifted, false, req.FillIntervalMm, cutSpeed, cutS, engSpeed, engS, passes, req.AirAssist));

        return new InlayResult(combinedSb.ToString(), femaleG, maleG, femalePolys, malePolys);
    }

    private static List<List<(double X, double Y)>> OffsetPolygons(List<List<(double X, double Y)>> polys, double deltaMm)
    {
        if (Math.Abs(deltaMm) < 1e-4) return polys.Select(p => p.ToList()).ToList();

        var result = new List<List<(double X, double Y)>>(polys.Count);
        foreach (var poly in polys)
        {
            var path = new Path64(poly.Count);
            foreach (var (x, y) in poly)
                path.Add(new Point64((long)Math.Round(x * Scale), (long)Math.Round(y * Scale)));
            if (Clipper.Area(path) < 0) path.Reverse();

            var inflated = Clipper.InflatePaths(new Paths64 { path }, deltaMm * Scale, JoinType.Round, EndType.Polygon);
            if (inflated.Count == 0)
            {
                result.Add(poly.ToList());
                continue;
            }
            foreach (var r in inflated)
            {
                if (r.Count >= 3)
                    result.Add(r.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList());
            }
        }
        return result;
    }

    private static string EmitJob(
        string title,
        List<List<(double X, double Y)>> polys,
        bool pocketFill,
        double fillInterval,
        int cutSpeed, int cutS,
        int engSpeed, int engS,
        int passes,
        bool airAssist)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"; --- {title} ---");
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (airAssist) sb.AppendLine("M8");

        if (pocketFill && polys.Count > 0)
        {
            double minY = polys.SelectMany(p => p).Min(p => p.Y);
            double maxY = polys.SelectMany(p => p).Max(p => p.Y);
            double step = Math.Clamp(fillInterval, 0.08, 2.0);
            sb.AppendLine($"F{engSpeed}");
            bool flip = false;
            for (double y = minY + step * 0.5; y < maxY; y += step)
            {
                var xs = new List<double>();
                foreach (var poly in polys)
                {
                    for (int i = 0; i < poly.Count; i++)
                    {
                        var a = poly[i];
                        var b = poly[(i + 1) % poly.Count];
                        if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                            xs.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                    }
                }
                xs.Sort();
                for (int i = 0; i + 1 < xs.Count; i += 2)
                {
                    double sx = flip ? xs[i + 1] : xs[i];
                    double ex = flip ? xs[i] : xs[i + 1];
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", sx, y));
                    sb.AppendLine($"M4 S{engS}");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###}", ex));
                    sb.AppendLine("M5 S0");
                }
                flip = !flip;
            }
        }

        for (int p = 0; p < passes; p++)
        {
            foreach (var poly in polys)
                QuickShapesGenerator.EmitLoop(sb, poly, cutSpeed, cutS, "M3");
        }

        sb.AppendLine("M5 S0");
        if (airAssist) sb.AppendLine("M9");
        return sb.ToString();
    }
}
