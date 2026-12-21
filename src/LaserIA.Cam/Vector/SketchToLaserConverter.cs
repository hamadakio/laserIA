using System.Globalization;
using System.Text;
using Clipper2Lib;
using LaserIA.Cam.Raster;
using SkiaSharp;

namespace LaserIA.Cam.Vector;

public sealed record SketchToLaserResult(
    string SvgContent,
    int OuterCutCount,
    int InnerEngraveCount,
    double WidthMm,
    double HeightMm);

public static class SketchToLaserConverter
{
    private const double Scale = 100.0;

    public static SketchToLaserResult Convert(byte[] sketchImageBytes, double targetWidthMm = 120.0, int thresholdOffset = 18)
    {
        using var bmp = SKBitmap.Decode(sketchImageBytes) ?? throw new InvalidOperationException("Não foi possível decodificar o rascunho.");
        int maxW = 480;
        int w = Math.Min(bmp.Width, maxW);
        int h = Math.Max(32, (int)Math.Round(w * (bmp.Height / (double)Math.Max(1, bmp.Width))));
        using var scaled = bmp.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (scaled == null) throw new InvalidOperationException("Falha ao redimensionar imagem do rascunho.");

        // Build locally adaptive thresholded image (handles uneven phone lighting on paper)
        var px = scaled.Pixels;
        var lum = new byte[w * h];
        for (int i = 0; i < lum.Length; i++)
            lum[i] = (byte)((px[i].Red * 299 + px[i].Green * 587 + px[i].Blue * 114) / 1000);

        var integral = new long[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long rowSum = 0;
            for (int x = 0; x < w; x++)
            {
                rowSum += lum[y * w + x];
                integral[(y + 1) * (w + 1) + (x + 1)] = integral[y * (w + 1) + (x + 1)] + rowSum;
            }
        }

        int win = Math.Clamp(Math.Min(w, h) / 12, 7, 25);
        var bin = new GrayscaleImage(w, h);
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - win), y1 = Math.Min(h - 1, y + win);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - win), x1 = Math.Min(w - 1, x + win);
                long sum = integral[(y1 + 1) * (w + 1) + (x1 + 1)]
                         - integral[y0 * (w + 1) + (x1 + 1)]
                         - integral[(y1 + 1) * (w + 1) + x0]
                         + integral[y0 * (w + 1) + x0];
                double mean = sum / (double)((x1 - x0 + 1) * (y1 - y0 + 1));
                bin[x, y] = lum[y * w + x] < mean - thresholdOffset ? (byte)0 : (byte)255;
            }
        }

        var contours = PotraceTracer.TraceContours(bin, 128, 0.8)
            .Where(c => c.Count >= 4)
            .ToList();

        if (contours.Count == 0)
            throw new InvalidOperationException("Nenhum traço de desenho detectado no papel. Melhore o contraste/iluminação.");

        double targetW = Math.Clamp(targetWidthMm, 15.0, 1000.0);
        double mmPerPx = targetW / w;
        double targetH = Math.Round(h * mmPerPx, 2);

        // Classify each contour: outermost contour (not contained inside any larger contour) -> Cut (C00 #F97316); inner -> Engrave (C01 #38BDF8)
        var paths = contours.Select(c =>
        {
            var pts = c.Select(p => (X: p.X * mmPerPx, Y: (h - p.Y) * mmPerPx)).ToList();
            var p64 = new Path64(pts.Select(pt => new Point64((long)Math.Round(pt.X * Scale), (long)Math.Round(pt.Y * Scale))));
            return (Pts: pts, P64: p64, AbsArea: Math.Abs(Clipper.Area(p64)));
        }).Where(x => x.AbsArea > 50.0).OrderByDescending(x => x.AbsArea).ToList();

        if (paths.Count == 0)
            throw new InvalidOperationException("Traços muito pequenos para converter em camadas.");

        var outerCuts = new List<List<(double X, double Y)>>();
        var innerEngraves = new List<List<(double X, double Y)>>();

        for (int i = 0; i < paths.Count; i++)
        {
            var cur = paths[i];
            var testPt = cur.P64[0];
            bool isInsideLarger = false;
            for (int j = 0; j < i; j++)
            {
                if (Clipper.PointInPolygon(testPt, paths[j].P64) == PointInPolygonResult.IsInside)
                {
                    isInsideLarger = true;
                    break;
                }
            }

            if (isInsideLarger)
                innerEngraves.Add(cur.Pts);
            else
                outerCuts.Add(cur.Pts);
        }

        // Build clean multi-layer SVG (LightBurn color-coded: #F97316 = Cut, #38BDF8 = Engrave)
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{0:0.##}mm\" height=\"{1:0.##}mm\" viewBox=\"0 0 {2:0.##} {3:0.##}\">",
            targetW, targetH, targetW * 96.0 / 25.4, targetH * 96.0 / 25.4));
        double mmToPx = 96.0 / 25.4;

        void AppendPolys(List<List<(double X, double Y)>> list, string stroke, string layerName)
        {
            if (list.Count == 0) return;
            sb.AppendLine($"  <g id=\"{layerName}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"0.6\">");
            foreach (var poly in list)
            {
                var d = string.Join(" ", poly.Select(p => string.Format(CultureInfo.InvariantCulture, "{0:0.##},{1:0.##}", p.X * mmToPx, p.Y * mmToPx)));
                sb.AppendLine($"    <polygon points=\"{d}\" />");
            }
            sb.AppendLine("  </g>");
        }

        AppendPolys(innerEngraves, "#38BDF8", "C01_Engrave");
        AppendPolys(outerCuts, "#F97316", "C00_Cut");
        sb.AppendLine("</svg>");

        return new SketchToLaserResult(sb.ToString(), outerCuts.Count, innerEngraves.Count, Math.Round(targetW, 2), targetH);
    }
}
