using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace LaserIA.Camera;

public readonly record struct AffineTransform2D(
    double A, double B, double Tx,
    double C, double D, double Ty,
    double ResidualErrorMm,
    double RotationDeg,
    double ScaleX,
    double ScaleY)
{
    public (double X, double Y) Apply(double x, double y) =>
        (A * x + B * y + Tx, C * x + D * y + Ty);

    public static AffineTransform2D Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1, 1);
}

public static class PrintAndCutAligner
{
    public static string GenerateRegistrationMarksSvg(double widthMm, double heightMm, double markOffsetMm = 5.0, double crossArmMm = 4.0)
    {
        double w = Math.Max(10.0, widthMm);
        double h = Math.Max(10.0, heightMm);
        double m = Math.Max(2.0, markOffsetMm);
        double totalW = w + m * 2.0 + crossArmMm * 2.0;
        double totalH = h + m * 2.0 + crossArmMm * 2.0;

        var marks = new[]
        {
            (m + crossArmMm, m + crossArmMm),
            (totalW - m - crossArmMm, m + crossArmMm),
            (m + crossArmMm, totalH - m - crossArmMm)
        };

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{0:0.##}mm\" height=\"{1:0.##}mm\" viewBox=\"0 0 {0:0.##} {1:0.##}\">", totalW, totalH));
        foreach (var (cx, cy) in marks)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  <line x1=\"{0:0.##}\" y1=\"{1:0.##}\" x2=\"{2:0.##}\" y2=\"{1:0.##}\" stroke=\"#000\" stroke-width=\"0.4\"/>", cx - crossArmMm, cy, cx + crossArmMm));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  <line x1=\"{0:0.##}\" y1=\"{1:0.##}\" x2=\"{0:0.##}\" y2=\"{2:0.##}\" stroke=\"#000\" stroke-width=\"0.4\"/>", cx, cy - crossArmMm, cy + crossArmMm));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  <circle cx=\"{0:0.##}\" cy=\"{1:0.##}\" r=\"1.2\" fill=\"none\" stroke=\"#000\" stroke-width=\"0.3\"/>", cx, cy));
        }
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    public static List<(double X, double Y)> DetectFiducialCrosses(
        byte[] rectifiedBedImageBytes,
        double bedWidthMm,
        double bedHeightMm,
        IReadOnlyList<(double X, double Y)> expectedMarksMm,
        double searchRadiusMm = 20.0)
    {
        using var bmp = SKBitmap.Decode(rectifiedBedImageBytes);
        if (bmp == null) return expectedMarksMm.ToList();

        double pxPerMmX = bmp.Width / Math.Max(1.0, bedWidthMm);
        double pxPerMmY = bmp.Height / Math.Max(1.0, bedHeightMm);
        var pixels = bmp.Pixels;
        int w = bmp.Width, h = bmp.Height;

        byte LumaAt(int px, int py)
        {
            px = Math.Clamp(px, 0, w - 1);
            py = Math.Clamp(py, 0, h - 1);
            var c = pixels[py * w + px];
            return (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
        }

        var detected = new List<(double X, double Y)>(expectedMarksMm.Count);
        foreach (var (ex, ey) in expectedMarksMm)
        {
            int centerPx = (int)Math.Round(ex * pxPerMmX);
            int centerPy = (int)Math.Round((bedHeightMm - ey) * pxPerMmY);
            int radX = Math.Max(6, (int)Math.Round(searchRadiusMm * pxPerMmX));
            int radY = Math.Max(6, (int)Math.Round(searchRadiusMm * pxPerMmY));
            int arm = Math.Clamp((int)Math.Round(3.0 * Math.Min(pxPerMmX, pxPerMmY)), 4, 16);

            double bestScore = -1;
            int bestPx = centerPx, bestPy = centerPy;

            for (int py = Math.Max(arm, centerPy - radY); py < Math.Min(h - arm, centerPy + radY); py += 2)
            {
                for (int px = Math.Max(arm, centerPx - radX); px < Math.Min(w - arm, centerPx + radX); px += 2)
                {
                    // Score dark crosshair (low luma along H and V arms, higher luma in the 4 diagonal quadrants)
                    double crossSum = 0, diagSum = 0;
                    int samples = 0;
                    for (int k = -arm; k <= arm; k += 2)
                    {
                        crossSum += LumaAt(px + k, py) + LumaAt(px, py + k);
                        samples += 2;
                    }
                    int d = Math.Max(2, arm / 2);
                    diagSum += LumaAt(px - d, py - d) + LumaAt(px + d, py - d) + LumaAt(px - d, py + d) + LumaAt(px + d, py + d);
                    double score = (diagSum / 4.0) - (crossSum / samples);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPx = px;
                        bestPy = py;
                    }
                }
            }

            detected.Add((
                Math.Round(bestPx / pxPerMmX, 3),
                Math.Round(bedHeightMm - bestPy / pxPerMmY, 3)));
        }

        return detected;
    }

    public static AffineTransform2D SolveTransform(
        IReadOnlyList<(double X, double Y)> designMarks,
        IReadOnlyList<(double X, double Y)> observedMarks)
    {
        int n = Math.Min(designMarks.Count, observedMarks.Count);
        if (n < 2)
            throw new InvalidOperationException("São necessárias pelo menos 2 marcas fiduciais para alinhamento Print & Cut.");

        if (n == 2)
        {
            // Exact 2D similarity transform (translation + rotation + uniform scale)
            var p0 = designMarks[0]; var p1 = designMarks[1];
            var q0 = observedMarks[0]; var q1 = observedMarks[1];
            double dpX = p1.X - p0.X, dpY = p1.Y - p0.Y;
            double dqX = q1.X - q0.X, dqY = q1.Y - q0.Y;
            double denom = dpX * dpX + dpY * dpY;
            if (denom < 1e-6)
                return AffineTransform2D.Identity;

            double a = (dpX * dqX + dpY * dqY) / denom;
            double c = (dpX * dqY - dpY * dqX) / denom;
            double tx = q0.X - (a * p0.X - c * p0.Y);
            double ty = q0.Y - (c * p0.X + a * p0.Y);
            double scale = Math.Sqrt(a * a + c * c);
            double rotDeg = Math.Atan2(c, a) * 180.0 / Math.PI;
            return new AffineTransform2D(a, -c, tx, c, a, ty, 0.0, Math.Round(rotDeg, 3), Math.Round(scale, 5), Math.Round(scale, 5));
        }

        // 3+ points: least-squares 2D affine transform via 3x3 normal equations
        double[,] m = new double[3, 3];
        double[] bx = new double[3], by = new double[3];
        for (int i = 0; i < n; i++)
        {
            double[] row = { designMarks[i].X, designMarks[i].Y, 1.0 };
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++) m[r, c] += row[r] * row[c];
                bx[r] += row[r] * observedMarks[i].X;
                by[r] += row[r] * observedMarks[i].Y;
            }
        }

        var sx = Solve3x3(m, bx);
        var sy = Solve3x3(m, by);
        if (sx == null || sy == null)
            return SolveTransform(designMarks.Take(2).ToList(), observedMarks.Take(2).ToList());

        double errSum = 0;
        for (int i = 0; i < n; i++)
        {
            double px = sx[0] * designMarks[i].X + sx[1] * designMarks[i].Y + sx[2];
            double py = sy[0] * designMarks[i].X + sy[1] * designMarks[i].Y + sy[2];
            errSum += Math.Sqrt(Math.Pow(px - observedMarks[i].X, 2) + Math.Pow(py - observedMarks[i].Y, 2));
        }

        double scaleX = Math.Sqrt(sx[0] * sx[0] + sy[0] * sy[0]);
        double scaleY = Math.Sqrt(sx[1] * sx[1] + sy[1] * sy[1]);
        double rot = Math.Atan2(sy[0], sx[0]) * 180.0 / Math.PI;
        return new AffineTransform2D(sx[0], sx[1], sx[2], sy[0], sy[1], sy[2], Math.Round(errSum / n, 4), Math.Round(rot, 3), Math.Round(scaleX, 5), Math.Round(scaleY, 5));
    }

    public static string TransformGCode(string gcode, AffineTransform2D tx)
    {
        var sb = new StringBuilder();
        double curX = 0, curY = 0;
        var rxX = new Regex(@"\bX(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
        var rxY = new Regex(@"\bY(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);

        foreach (var raw in gcode.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('$'))
            {
                sb.AppendLine(raw);
                continue;
            }

            var mx = rxX.Match(trimmed);
            var my = rxY.Match(trimmed);
            if (!mx.Success && !my.Success)
            {
                sb.AppendLine(raw);
                continue;
            }

            double nx = mx.Success ? double.Parse(mx.Groups[1].Value, CultureInfo.InvariantCulture) : curX;
            double ny = my.Success ? double.Parse(my.Groups[1].Value, CultureInfo.InvariantCulture) : curY;
            var (ox, oy) = tx.Apply(nx, ny);

            string updated = raw;
            if (mx.Success && my.Success)
            {
                updated = rxX.Replace(updated, $"X{ox.ToString("0.###", CultureInfo.InvariantCulture)}", 1);
                updated = rxY.Replace(updated, $"Y{oy.ToString("0.###", CultureInfo.InvariantCulture)}", 1);
            }
            else if (mx.Success)
            {
                updated = rxX.Replace(updated, $"X{ox.ToString("0.###", CultureInfo.InvariantCulture)} Y{oy.ToString("0.###", CultureInfo.InvariantCulture)}", 1);
            }
            else
            {
                updated = rxY.Replace(updated, $"X{ox.ToString("0.###", CultureInfo.InvariantCulture)} Y{oy.ToString("0.###", CultureInfo.InvariantCulture)}", 1);
            }

            sb.AppendLine(updated);
            curX = nx;
            curY = ny;
        }

        return sb.ToString();
    }

    private static double[]? Solve3x3(double[,] a, double[] b)
    {
        var m = new double[3, 4];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) m[r, c] = a[r, c];
            m[r, 3] = b[r];
        }

        for (int i = 0; i < 3; i++)
        {
            int pivot = i;
            for (int r = i + 1; r < 3; r++)
                if (Math.Abs(m[r, i]) > Math.Abs(m[pivot, i])) pivot = r;
            if (Math.Abs(m[pivot, i]) < 1e-10) return null;
            if (pivot != i)
                for (int c = i; c < 4; c++) (m[i, c], m[pivot, c]) = (m[pivot, c], m[i, c]);
            double div = m[i, i];
            for (int c = i; c < 4; c++) m[i, c] /= div;
            for (int r = 0; r < 3; r++)
            {
                if (r == i) continue;
                double factor = m[r, i];
                for (int c = i; c < 4; c++) m[r, c] -= factor * m[i, c];
            }
        }
        return new[] { m[0, 3], m[1, 3], m[2, 3] };
    }
}
