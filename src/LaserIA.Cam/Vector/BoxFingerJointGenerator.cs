using System.Globalization;
using System.Text;

namespace LaserIA.Cam.Vector;

public enum BoxStyle
{
    OpenTop = 0,
    ClosedLid = 1,
    SlidingLid = 2,
    HingedLid = 3,
    DisplayStand = 4
}

public sealed class BoxGeneratorRequest
{
    public BoxStyle Style { get; set; } = BoxStyle.OpenTop;
    public double InnerWidthMm { get; set; } = 100.0;
    public double InnerDepthMm { get; set; } = 70.0;
    public double InnerHeightMm { get; set; } = 50.0;
    public double MaterialThicknessMm { get; set; } = 2.85;
    public double FingerWidthMm { get; set; } = 10.0;
    public double KerfMm { get; set; } = 0.12;
    public int DividerCols { get; set; } = 0; // 0 = no dividers
    public int DividerRows { get; set; } = 0;
    public double PartSpacingMm { get; set; } = 4.0;
    public bool IncludeLabels { get; set; } = false;
    public int CutSpeedMmMin { get; set; } = 220;
    public int CutPowerPct { get; set; } = 95;
    public int Passes { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record BoxGeneratorResult(
    string GCode,
    int PanelCount,
    double TotalLayoutWidthMm,
    double TotalLayoutHeightMm,
    List<string> PanelNames);

public static class BoxFingerJointGenerator
{
    private enum EdgeKind { Straight, TabsOut, SlotsIn }

    public static BoxGeneratorResult Generate(BoxGeneratorRequest req)
    {
        double iw = Math.Clamp(req.InnerWidthMm, 15.0, 600.0);
        double id = Math.Clamp(req.InnerDepthMm, 15.0, 600.0);
        double ih = Math.Clamp(req.InnerHeightMm, 10.0, 400.0);
        double t = Math.Clamp(req.MaterialThicknessMm, 0.8, 25.0);
        double fw = Math.Clamp(req.FingerWidthMm, Math.Max(3.0, t * 1.2), 60.0);
        double kerf = Math.Clamp(req.KerfMm, 0.0, 1.0);
        double spacing = Math.Clamp(req.PartSpacingMm, 1.5, 30.0);
        int speed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int sVal = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int labelS = (int)Math.Round(0.28 * Math.Max(1, req.MaxPwm));
        int passes = Math.Clamp(req.Passes, 1, 15);

        double ow = iw + 2.0 * t;
        double od = id + 2.0 * t;
        double oh = ih + (req.Style == BoxStyle.ClosedLid || req.Style == BoxStyle.HingedLid ? 2.0 * t : t);

        var panels = new List<(string Name, double W, double H, List<(double X, double Y)> Poly, List<List<(double X, double Y)>> ExtraCuts)>();

        if (req.Style == BoxStyle.DisplayStand)
        {
            // Angled tabletop display stand: back plate, cradle base, 2 triangular gussets
            var back = QuickShapesGenerator.BuildRoundedRect(0, 0, iw, ih, 3.0);
            var basePlate = QuickShapesGenerator.BuildRoundedRect(0, 0, iw, id, 2.0);
            var extraSlots = new List<List<(double X, double Y)>>
            {
                QuickShapesGenerator.BuildRoundedRect(iw * 0.2 - t * 0.5, id * 0.35, t - kerf * 0.5 > 0.5 ? t - kerf * 0.5 : t, ih * 0.25, 0),
                QuickShapesGenerator.BuildRoundedRect(iw * 0.8 - t * 0.5, id * 0.35, t - kerf * 0.5 > 0.5 ? t - kerf * 0.5 : t, ih * 0.25, 0)
            };
            var gusset = new List<(double X, double Y)>
            {
                (0, 0), (id, 0), (id * 0.25, ih * 0.72), (0, ih * 0.72)
            };
            panels.Add(("BASE", iw, id, basePlate, extraSlots));
            panels.Add(("ENCOSTO", iw, ih, back, new()));
            panels.Add(("APOIO-E", id, ih * 0.72, gusset, new()));
            panels.Add(("APOIO-D", id, ih * 0.72, gusset.ToList(), new()));
        }
        else
        {
            bool hasTop = req.Style is BoxStyle.ClosedLid or BoxStyle.HingedLid;
            var topBottomEdge = hasTop ? EdgeKind.SlotsIn : EdgeKind.Straight;

            // Bottom
            panels.Add(("FUNDO", ow, od, BuildPanelPolygon(ow, od, t, fw, kerf,
                EdgeKind.TabsOut, EdgeKind.TabsOut, EdgeKind.TabsOut, EdgeKind.TabsOut), new()));

            // Front & Back
            var frontExtras = new List<List<(double X, double Y)>>();
            if (req.Style == BoxStyle.SlidingLid)
            {
                // Slot near top for sliding lid
                double slotY = oh - t * 2.2;
                frontExtras.Add(QuickShapesGenerator.BuildRoundedRect(t, slotY, iw, Math.Max(0.8, t - kerf * 0.5), 0));
            }
            panels.Add(("FRENTE", ow, oh, BuildPanelPolygon(ow, oh, t, fw, kerf,
                EdgeKind.SlotsIn, EdgeKind.TabsOut, topBottomEdge, EdgeKind.TabsOut), frontExtras));
            panels.Add(("TRAS", ow, oh, BuildPanelPolygon(ow, oh, t, fw, kerf,
                EdgeKind.SlotsIn, EdgeKind.TabsOut, topBottomEdge, EdgeKind.TabsOut), new()));

            // Left & Right
            var sideExtras = new List<List<(double X, double Y)>>();
            if (req.Style == BoxStyle.HingedLid)
            {
                // Hinge pin holes near top rear corner
                double hy = oh - t * 1.4;
                sideExtras.Add(QuickShapesGenerator.BuildCircle(od - t * 1.4, hy, Math.Max(1.0, t * 0.55 - kerf * 0.25), 24));
            }
            panels.Add(("LATERAL-E", od, oh, BuildPanelPolygon(od, oh, t, fw, kerf,
                EdgeKind.SlotsIn, EdgeKind.SlotsIn, topBottomEdge, EdgeKind.SlotsIn), sideExtras));
            panels.Add(("LATERAL-D", od, oh, BuildPanelPolygon(od, oh, t, fw, kerf,
                EdgeKind.SlotsIn, EdgeKind.SlotsIn, topBottomEdge, EdgeKind.SlotsIn), sideExtras.Select(c => c.ToList()).ToList()));

            // Lid
            if (req.Style == BoxStyle.ClosedLid)
            {
                panels.Add(("TAMPA", ow, od, BuildPanelPolygon(ow, od, t, fw, kerf,
                    EdgeKind.TabsOut, EdgeKind.TabsOut, EdgeKind.TabsOut, EdgeKind.TabsOut), new()));
            }
            else if (req.Style == BoxStyle.SlidingLid)
            {
                double lidW = iw + t * 0.9;
                double lidD = id + t * 0.9;
                var fingerNotch = new List<List<(double X, double Y)>>
                {
                    QuickShapesGenerator.BuildCircle(lidW * 0.5, 8.0, 5.5, 28)
                };
                panels.Add(("TAMPA-DESL", lidW, lidD, QuickShapesGenerator.BuildRoundedRect(0, 0, lidW, lidD, 2.0), fingerNotch));
            }
            else if (req.Style == BoxStyle.HingedLid)
            {
                var lidPoly = BuildPanelPolygon(ow, od, t, fw, kerf,
                    EdgeKind.Straight, EdgeKind.Straight, EdgeKind.Straight, EdgeKind.Straight);
                // Side pivot ears
                var ear = new List<List<(double X, double Y)>>
                {
                    QuickShapesGenerator.BuildCircle(ow * 0.5, od * 0.5, 4.0, 24)
                };
                panels.Add(("TAMPA-ARTIC", ow, od, lidPoly, ear));
            }

            // Optional internal dividers (halved cross-slots)
            int dCols = Math.Clamp(req.DividerCols, 0, 8);
            int dRows = Math.Clamp(req.DividerRows, 0, 8);
            double divH = Math.Max(8.0, ih - (req.Style == BoxStyle.SlidingLid ? t * 2.5 : t * 0.5));
            double slotW = Math.Max(0.8, t - kerf * 0.5);

            for (int c = 0; c < dCols; c++)
            {
                var slots = new List<List<(double X, double Y)>>();
                for (int r = 0; r < dRows; r++)
                {
                    double sx = (r + 1) * (id / (dRows + 1.0)) - slotW * 0.5;
                    slots.Add(QuickShapesGenerator.BuildRoundedRect(sx, divH * 0.5, slotW, divH * 0.52, 0));
                }
                panels.Add(($"DIV-C{c + 1}", id, divH, QuickShapesGenerator.BuildRoundedRect(0, 0, id, divH, 0.5), slots));
            }

            for (int r = 0; r < dRows; r++)
            {
                var slots = new List<List<(double X, double Y)>>();
                for (int c = 0; c < dCols; c++)
                {
                    double sx = (c + 1) * (iw / (dCols + 1.0)) - slotW * 0.5;
                    slots.Add(QuickShapesGenerator.BuildRoundedRect(sx, 0, slotW, divH * 0.52, 0));
                }
                panels.Add(($"DIV-L{r + 1}", iw, divH, QuickShapesGenerator.BuildRoundedRect(0, 0, iw, divH, 0.5), slots));
            }
        }

        // Pack panels cleanly in rows
        double maxRowW = Math.Max(ow * 2.2 + spacing * 3, 280.0);
        double curX = 5.0, curY = 5.0, rowH = 0.0;
        double maxX = 0.0, maxY = 0.0;
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Box Finger-Joint ({0} | {1:0.#}x{2:0.#}x{3:0.#}mm | esp {4:0.##}mm | kerf {5:0.##}mm) ===",
            req.Style, iw, id, ih, t, kerf));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");

        var names = new List<string>(panels.Count);
        foreach (var (name, pw, ph, poly, extras) in panels)
        {
            if (curX > 5.0 && curX + pw > maxRowW)
            {
                curX = 5.0;
                curY += rowH + spacing;
                rowH = 0.0;
            }

            double ox = curX, oy = curY;
            sb.AppendLine($"; --- Painel {name} ({pw:0.##}x{ph:0.##}mm) ---");

            if (req.IncludeLabels)
            {
                HersheyFontEngine.AppendTextGCode(sb, name, ox + pw * 0.5, oy + ph * 0.5, Math.Clamp(Math.Min(pw, ph) * 0.14, 3.0, 6.0), 1800, labelS, "M3");
            }

            for (int pass = 1; pass <= passes; pass++)
            {
                foreach (var ex in extras)
                {
                    var shiftedEx = ex.Select(p => (p.X + ox, p.Y + oy)).ToList();
                    QuickShapesGenerator.EmitLoop(sb, shiftedEx, speed, sVal, "M3");
                }
                var shiftedPoly = poly.Select(p => (p.X + ox, p.Y + oy)).ToList();
                QuickShapesGenerator.EmitLoop(sb, shiftedPoly, speed, sVal, "M3");
            }

            names.Add(name);
            curX += pw + spacing;
            rowH = Math.Max(rowH, ph);
            maxX = Math.Max(maxX, curX);
            maxY = Math.Max(maxY, curY + ph);
        }

        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M9");

        return new BoxGeneratorResult(sb.ToString(), panels.Count, Math.Round(maxX, 2), Math.Round(maxY + 5.0, 2), names);
    }

    private static List<(double X, double Y)> BuildPanelPolygon(
        double w, double h, double t, double fingerW, double kerf,
        EdgeKind bottom, EdgeKind right, EdgeKind top, EdgeKind left)
    {
        var pts = new List<(double X, double Y)>();
        AppendEdge(pts, 0, 0, w, 0, 0, -1, bottom, t, fingerW, kerf);
        AppendEdge(pts, w, 0, w, h, 1, 0, right, t, fingerW, kerf);
        AppendEdge(pts, w, h, 0, h, 0, 1, top, t, fingerW, kerf);
        AppendEdge(pts, 0, h, 0, 0, -1, 0, left, t, fingerW, kerf);
        return pts;
    }

    private static void AppendEdge(
        List<(double X, double Y)> pts,
        double x1, double y1, double x2, double y2,
        double outNx, double outNy,
        EdgeKind kind, double t, double fingerW, double kerf)
    {
        if (kind == EdgeKind.Straight)
        {
            pts.Add((x1, y1));
            return;
        }

        double dx = x2 - x1, dy = y2 - y1;
        double len = Math.Sqrt(dx * dx + dy * dy);
        int count = Math.Max(3, (int)Math.Round(len / fingerW));
        if (count % 2 == 0) count++; // odd count ensures symmetrical corners
        double step = len / count;
        double ux = dx / len, uy = dy / len;
        double halfKerf = kerf * 0.5;
        double sign = kind == EdgeKind.TabsOut ? 1.0 : -1.0;

        for (int i = 0; i < count; i++)
        {
            bool isRaised = (i % 2 == 1);
            double d0 = i * step;
            double d1 = (i + 1) * step;

            if (!isRaised)
            {
                pts.Add((x1 + ux * d0, y1 + uy * d0));
            }
            else
            {
                double adj0 = Math.Max(0.1, d0 - sign * halfKerf);
                double adj1 = Math.Min(len - 0.1, d1 + sign * halfKerf);
                pts.Add((x1 + ux * adj0, y1 + uy * adj0));
                pts.Add((x1 + ux * adj0 + outNx * sign * t, y1 + uy * adj0 + outNy * sign * t));
                pts.Add((x1 + ux * adj1 + outNx * sign * t, y1 + uy * adj1 + outNy * sign * t));
                pts.Add((x1 + ux * adj1, y1 + uy * adj1));
            }
        }
    }
}
