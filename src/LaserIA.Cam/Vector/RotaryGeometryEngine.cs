using System.Globalization;
using System.Text;
using LaserIA.Cam.Raster;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public static class RotaryGeometryEngine
{
    public static List<(double X, double Y)> ApplyConeWarpToPoints(
        IReadOnlyList<(double X, double Y)> pts,
        double diameterLargeMm,
        double diameterSmallMm,
        double coneLengthMm,
        double? centerX = null,
        double? centerY = null)
    {
        if (pts.Count == 0) return new();
        double d1 = Math.Clamp(diameterLargeMm, 5.0, 500.0);
        double d2 = Math.Clamp(diameterSmallMm, 5.0, 500.0);
        double len = Math.Clamp(coneLengthMm, 5.0, 1000.0);

        if (Math.Abs(d1 - d2) < 0.05)
            return pts.ToList();

        double cx = centerX ?? (pts.Min(p => p.X) + pts.Max(p => p.X)) * 0.5;
        double cy = centerY ?? (pts.Min(p => p.Y) + pts.Max(p => p.Y)) * 0.5;

        // Subdivide segments longer than 0.5 mm so straight segments bend smoothly along the cone arc
        var dense = SubdividePolyline(pts, 0.5);
        var warped = new List<(double X, double Y)>(dense.Count);

        double r1 = d1 * 0.5;
        double r2 = d2 * 0.5;
        bool reversed = r2 > r1;
        double rBig = reversed ? r2 : r1;
        double rSmall = reversed ? r1 : r2;
        double sinAlpha = Math.Clamp((rBig - rSmall) / len, 1e-4, 0.99);
        double rCenter = (r1 + r2) * 0.5;
        double sCenter = rCenter / sinAlpha;

        foreach (var (x, y) in dense)
        {
            double dx = reversed ? -(x - cx) : (x - cx);
            double dy = y - cy;

            double s = Math.Max(1.0, sCenter - dx);
            double phi = dy / s;

            double wx = sCenter - s * Math.Cos(phi);
            double wy = s * Math.Sin(phi);

            warped.Add((cx + (reversed ? -wx : wx), cy + wy));
        }

        return warped;
    }

    public static string ApplyConeWarpToGCode(
        GCodeDocument doc,
        double diameterLargeMm,
        double diameterSmallMm,
        double coneLengthMm)
    {
        var bounds = doc.DrawingBounds.IsValid ? doc.DrawingBounds : doc.TotalBounds;
        double cx = bounds.IsValid ? bounds.CenterX : 0.0;
        double cy = bounds.IsValid ? bounds.CenterY : 0.0;

        double d1 = Math.Clamp(diameterLargeMm, 5.0, 500.0);
        double d2 = Math.Clamp(diameterSmallMm, 5.0, 500.0);
        double len = Math.Clamp(coneLengthMm, 5.0, 1000.0);

        if (Math.Abs(d1 - d2) < 0.05)
            return doc.ExportGCodeText();

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Cone/Taper Warp (D1={0:0.##}mm, D2={1:0.##}mm, L={2:0.##}mm) ===",
            d1, d2, len));
        sb.AppendLine("G90");
        sb.AppendLine("G21");

        double curX = 0, curY = 0;
        bool abs = true;
        int modalG = 0;
        double curF = 1500;
        double curS = 0;
        bool laserOn = false;

        foreach (var cmd in doc.Commands)
        {
            if (cmd.G == 90) { abs = true; continue; }
            if (cmd.G == 91) { abs = false; continue; }
            if (cmd.F.HasValue && cmd.F.Value > 0)
            {
                curF = cmd.F.Value;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "F{0:0.##}", curF));
            }
            if (cmd.M == 5)
            {
                laserOn = false;
                curS = 0;
                sb.AppendLine("M5 S0");
                continue;
            }
            if (cmd.M is 3 or 4)
            {
                laserOn = true;
                if (cmd.S.HasValue) curS = cmd.S.Value;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "M{0} S{1:0.##}", cmd.M.Value, curS));
                continue;
            }
            if (cmd.S.HasValue) curS = cmd.S.Value;
            if (cmd.G is 0 or 1 or 2 or 3) modalG = cmd.G.Value;

            if (cmd.M is 7 or 8 or 9)
            {
                sb.AppendLine($"M{cmd.M.Value}");
                continue;
            }

            if (cmd.Z.HasValue && !cmd.X.HasValue && !cmd.Y.HasValue)
            {
                sb.AppendLine(cmd.FormatCommand());
                continue;
            }

            if (!cmd.X.HasValue && !cmd.Y.HasValue) continue;

            double nx = cmd.X.HasValue ? (abs ? cmd.X.Value : curX + cmd.X.Value) : curX;
            double ny = cmd.Y.HasValue ? (abs ? cmd.Y.Value : curY + cmd.Y.Value) : curY;

            if (modalG == 0 || !laserOn || curS <= 0)
            {
                var wp = ApplyConeWarpToPoints(new[] { (nx, ny) }, d1, d2, len, cx, cy)[0];
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", wp.X, wp.Y));
            }
            else
            {
                var wpts = ApplyConeWarpToPoints(new[] { (curX, curY), (nx, ny) }, d1, d2, len, cx, cy);
                for (int i = 1; i < wpts.Count; i++)
                {
                    sb.AppendLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "G1 X{0:0.###} Y{1:0.###} S{2:0.##}",
                        wpts[i].X, wpts[i].Y, curS));
                }
            }

            curX = nx;
            curY = ny;
        }

        sb.AppendLine("M5 S0");
        return sb.ToString();
    }

    public static GrayscaleImage ApplyConeWarpToImage(
        GrayscaleImage src,
        double artworkWidthMm,
        double artworkHeightMm,
        double diameterLargeMm,
        double diameterSmallMm,
        double coneLengthMm)
    {
        double d1 = Math.Clamp(diameterLargeMm, 5.0, 500.0);
        double d2 = Math.Clamp(diameterSmallMm, 5.0, 500.0);
        double len = Math.Clamp(coneLengthMm, 5.0, 1000.0);

        if (Math.Abs(d1 - d2) < 0.05 || src.Width < 2 || src.Height < 2)
            return new GrayscaleImage(src.Width, src.Height, (byte[])src.Pixels.Clone());

        double r1 = d1 * 0.5;
        double r2 = d2 * 0.5;
        bool reversed = r2 > r1;
        double rBig = reversed ? r2 : r1;
        double rSmall = reversed ? r1 : r2;
        double sinAlpha = Math.Clamp((rBig - rSmall) / len, 1e-4, 0.99);
        double rCenter = (r1 + r2) * 0.5;
        double sCenter = rCenter / sinAlpha;

        var dst = new GrayscaleImage(src.Width, src.Height);
        double halfW = artworkWidthMm * 0.5;
        double halfH = artworkHeightMm * 0.5;

        for (int py = 0; py < src.Height; py++)
        {
            // Output Y in mm relative to center
            double wy = halfH - ((py + 0.5) / src.Height) * artworkHeightMm;
            for (int px = 0; px < src.Width; px++)
            {
                double wxRaw = ((px + 0.5) / src.Width) * artworkWidthMm - halfW;
                double wx = reversed ? -wxRaw : wxRaw;

                // Inverse map from unrolled flat plane (wx, wy) -> cone coordinates (dx, dy)
                double vx = sCenter - wx;
                double vy = wy;
                double s = Math.Sqrt(vx * vx + vy * vy);
                double phi = Math.Atan2(vy, vx);
                double dx = sCenter - s;
                double dy = s * phi;
                double srcXmm = (reversed ? -dx : dx) + halfW;
                double srcYmm = halfH - dy;

                double u = (srcXmm / Math.Max(0.01, artworkWidthMm)) * (src.Width - 1);
                double v = (srcYmm / Math.Max(0.01, artworkHeightMm)) * (src.Height - 1);

                dst[px, py] = SampleBilinear(src, u, v);
            }
        }

        return dst;
    }

    public static string ApplySplitMarking(GCodeDocument doc, double stripWidthMm)
    {
        double stripW = Math.Clamp(stripWidthMm, 0.5, 50.0);
        var bounds = doc.DrawingBounds.IsValid ? doc.DrawingBounds : doc.TotalBounds;
        if (!bounds.IsValid)
            return doc.ExportGCodeText();

        var burnSegs = doc.Segments
            .Where(s => s.Kind is SegmentKind.Engrave or SegmentKind.Cut && s.Power01 > 0.0)
            .ToList();

        if (burnSegs.Count == 0)
            return doc.ExportGCodeText();

        int maxPwm = Math.Max(1, doc.MaxPwmReference);
        int stripCount = Math.Max(1, (int)Math.Ceiling(bounds.Height / stripW));

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Rotary Split-Marking ({0} faixas de {1:0.##}mm, avanço monotônico Y) ===",
            stripCount, stripW));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        double y0 = bounds.MinY;
        for (int k = 0; k < stripCount; k++)
        {
            double stripMinY = y0 + k * stripW;
            double stripMaxY = (k == stripCount - 1) ? bounds.MaxY + 1e-4 : stripMinY + stripW;

            var clipped = new List<(double X1, double Y1, double X2, double Y2, int S, bool IsCut)>();
            foreach (var seg in burnSegs)
            {
                if (ClipSegmentY(seg.X1, seg.Y1, seg.X2, seg.Y2, stripMinY, stripMaxY, out var cx1, out var cy1, out var cx2, out var cy2))
                {
                    int sVal = Math.Clamp((int)Math.Round(seg.Power01 * maxPwm), 1, maxPwm);
                    clipped.Add((cx1, cy1, cx2, cy2, sVal, seg.Kind == SegmentKind.Cut));
                }
            }

            if (clipped.Count == 0) continue;

            // Within each strip, order strictly by ascending Y to avoid backward roller slip
            clipped.Sort((a, b) =>
            {
                double ay = Math.Min(a.Y1, a.Y2);
                double by = Math.Min(b.Y1, b.Y2);
                int cmp = ay.CompareTo(by);
                return cmp != 0 ? cmp : Math.Min(a.X1, a.X2).CompareTo(Math.Min(b.X1, b.X2));
            });

            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "; --- Faixa {0}/{1} Y[{2:0.##}..{3:0.##}] ({4} segs) ---",
                k + 1, stripCount, stripMinY, stripMaxY, clipped.Count));

            double curX = double.NaN, curY = double.NaN;
            int curS = -1;
            foreach (var s in clipped)
            {
                // Orient segment so Y never decreases
                double x1 = s.X1, y1 = s.Y1, x2 = s.X2, y2 = s.Y2;
                if (y2 < y1) { (x1, x2) = (x2, x1); (y1, y2) = (y2, y1); }

                bool connected = !double.IsNaN(curX) &&
                    Math.Abs(curX - x1) < 0.02 && Math.Abs(curY - y1) < 0.02 && curS == s.S;
                if (!connected)
                {
                    if (curS >= 0) sb.AppendLine("M5 S0");
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", x1, y1));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} S{1}", s.IsCut ? "M3" : "M4", s.S));
                    curS = s.S;
                }

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", x2, y2));
                curX = x2;
                curY = y2;
            }
            sb.AppendLine("M5 S0");
        }

        return sb.ToString();
    }

    private static List<(double X, double Y)> SubdividePolyline(IReadOnlyList<(double X, double Y)> pts, double maxSegLen)
    {
        if (pts.Count <= 1) return pts.ToList();
        var result = new List<(double X, double Y)>(pts.Count * 2) { pts[0] };
        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Ceiling(len / maxSegLen));
            for (int s = 1; s <= steps; s++)
            {
                double t = s / (double)steps;
                result.Add((a.X + dx * t, a.Y + dy * t));
            }
        }
        return result;
    }

    private static bool ClipSegmentY(
        double x1, double y1, double x2, double y2,
        double minY, double maxY,
        out double cx1, out double cy1, out double cx2, out double cy2)
    {
        cx1 = x1; cy1 = y1; cx2 = x2; cy2 = y2;
        double dy = y2 - y1;
        if (Math.Abs(dy) < 1e-9)
        {
            if (y1 < minY || y1 >= maxY) return false;
            return true;
        }

        double t0 = 0.0, t1 = 1.0;
        double tMin = (minY - y1) / dy;
        double tMax = (maxY - y1) / dy;
        if (tMin > tMax) (tMin, tMax) = (tMax, tMin);

        t0 = Math.Max(t0, tMin);
        t1 = Math.Min(t1, tMax);
        if (t1 <= t0 + 1e-7) return false;

        cx1 = x1 + (x2 - x1) * t0;
        cy1 = y1 + dy * t0;
        cx2 = x1 + (x2 - x1) * t1;
        cy2 = y1 + dy * t1;
        return true;
    }

    private static byte SampleBilinear(GrayscaleImage img, double u, double v)
    {
        if (u < 0 || v < 0 || u > img.Width - 1 || v > img.Height - 1)
            return 255; // white background outside artwork

        int x0 = (int)Math.Floor(u);
        int y0 = (int)Math.Floor(v);
        int x1 = Math.Min(img.Width - 1, x0 + 1);
        int y1 = Math.Min(img.Height - 1, y0 + 1);
        double fx = u - x0;
        double fy = v - y0;

        double c00 = img[x0, y0];
        double c10 = img[x1, y0];
        double c01 = img[x0, y1];
        double c11 = img[x1, y1];
        double top = c00 + (c10 - c00) * fx;
        double bot = c01 + (c11 - c01) * fx;
        return (byte)Math.Clamp((int)Math.Round(top + (bot - top) * fy), 0, 255);
    }
}
