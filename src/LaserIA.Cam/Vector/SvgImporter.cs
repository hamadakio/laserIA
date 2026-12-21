using System.Globalization;
using System.Text;
using System.Xml.Linq;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;

namespace LaserIA.Cam.Vector;

public sealed record SvgShapeItem(string ColorHex, bool Closed, List<(double X, double Y)> Points);

public sealed record SvgImportResult(
    List<LaserLayer> Layers,
    List<GCodeCommand> Commands,
    double WidthMm,
    double HeightMm);

public static class SvgImporter
{
    public static SvgImportResult Import(
        string svgContent,
        IReadOnlyList<LaserLayer>? existingLayers = null,
        int maxPwm = 1000,
        double? targetWidthMm = null)
    {
        var doc = XDocument.Parse(svgContent);
        var root = doc.Root ?? throw new InvalidOperationException("SVG inválido.");

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        double mmPerUnit = 25.4 / 96.0; // standard CSS 96 DPI -> mm
        var items = new List<SvgShapeItem>();
        CollectElements(root, Matrix3x2Simple.Identity, "#38BDF8", items);

        if (items.Count == 0)
            throw new InvalidOperationException("Nenhuma geometria vetorial encontrada no SVG.");

        // Flip Y from SVG Y-down to machine Y-up and normalize origin to (0,0)
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var item in items)
        {
            for (int i = 0; i < item.Points.Count; i++)
            {
                var pt = item.Points[i];
                double mx = (pt.X - vbX) * mmPerUnit;
                double my = (vbH - (pt.Y - vbY)) * mmPerUnit;
                item.Points[i] = (mx, my);
                minX = Math.Min(minX, mx); maxX = Math.Max(maxX, mx);
                minY = Math.Min(minY, my); maxY = Math.Max(maxY, my);
            }
        }

        double curW = Math.Max(0.1, maxX - minX);
        double curH = Math.Max(0.1, maxY - minY);
        double scale = targetWidthMm.HasValue && targetWidthMm.Value > 0 ? targetWidthMm.Value / curW : 1.0;

        foreach (var item in items)
        {
            for (int i = 0; i < item.Points.Count; i++)
                item.Points[i] = ((item.Points[i].X - minX) * scale, (item.Points[i].Y - minY) * scale);
        }

        double finalW = Math.Round(curW * scale, 2);
        double finalH = Math.Round(curH * scale, 2);

        // Group shapes by color into LaserLayers (LightBurn style)
        var byColor = items.GroupBy(i => i.ColorHex, StringComparer.OrdinalIgnoreCase).ToList();
        var layerList = new List<LaserLayer>();
        var defaults = existingLayers?.ToList() ?? LaserLayer.CreateDefaults();
        var commands = new List<GCodeCommand>();

        for (int li = 0; li < byColor.Count; li++)
        {
            var grp = byColor[li];
            var baseLayer = li < defaults.Count ? defaults[li].Clone() : new LaserLayer
            {
                Id = $"C{li:00}",
                Code = $"C{li:00}",
                Name = $"Camada {li:00}",
                SpeedMmMin = 1200,
                MaxPowerPct = 80,
                Passes = 1
            };
            baseLayer.Id = $"C{li:00}";
            baseLayer.Code = $"C{li:00}";
            baseLayer.ColorHex = grp.Key;
            baseLayer.Order = li;
            baseLayer.ValidateAndClamp();
            layerList.Add(baseLayer);

            if (!baseLayer.Enabled) continue;

            int sMax = (int)Math.Round((baseLayer.MaxPowerPct / 100.0) * maxPwm);
            double curZ = baseLayer.ZOffsetMm;
            bool useDefocusZ = Math.Abs(baseLayer.ZOffsetMm) > 0.001;
            if (useDefocusZ)
                AddCmd(commands, $"G0 Z{curZ.ToString("0.###", CultureInfo.InvariantCulture)}", baseLayer);

            bool hasAdvancedCut = baseLayer.TabCount > 0 || baseLayer.LeadInMm > 0.05 || baseLayer.LeadOutMm > 0.05 ||
                baseLayer.OvercutMm > 0.02 || (baseLayer.PerforationCutMm > 0.05 && baseLayer.PerforationGapMm > 0.05);
            var procOpts = new VectorPathOptimizer.CutProcessOptions(
                TabCount: baseLayer.TabCount,
                TabWidthMm: baseLayer.TabWidthMm,
                LeadInMm: baseLayer.LeadInMm,
                LeadOutMm: baseLayer.LeadOutMm,
                OvercutMm: baseLayer.OvercutMm,
                PerforationCutMm: baseLayer.PerforationCutMm,
                PerforationGapMm: baseLayer.PerforationGapMm);

            for (int pass = 1; pass <= baseLayer.Passes; pass++)
            {
                if (pass > 1 && Math.Abs(baseLayer.ZStepMm) > 1e-4)
                {
                    curZ += baseLayer.ZStepMm;
                    AddCmd(commands, $"G0 Z{curZ.ToString("0.###", CultureInfo.InvariantCulture)}", baseLayer);
                }

                if (baseLayer.AirAssistLevel == AirAssistLevel.LowM7) AddCmd(commands, "M7", baseLayer);
                else if (baseLayer.AirAssistLevel == AirAssistLevel.HighM8) AddCmd(commands, "M8", baseLayer);
                AddCmd(commands, $"F{baseLayer.SpeedMmMin}", baseLayer);

                var shapes = VectorPathOptimizer.OptimizeSvgShapes(grp.ToList());
                if (baseLayer.Mode is LayerMode.Fill or LayerMode.OffsetFill)
                {
                    EmitScanlineFill(commands, shapes, baseLayer, sMax);
                }

                foreach (var shape in shapes)
                {
                    if (shape.Points.Count < 2) continue;
                    var pts = shape.Points;
                    if (shape.Closed && baseLayer.Mode == LayerMode.Line && baseLayer.KerfMm > 0.001 && pts.Count >= 3)
                    {
                        var offset = VectorPathOptimizer.ApplyKerfOffset(new[] { pts }, baseLayer.KerfMm * 0.5);
                        if (offset.Count > 0) pts = offset[0];
                    }

                    if (shape.Closed && pts.Count >= 3 && baseLayer.Mode == LayerMode.Line && hasAdvancedCut)
                    {
                        VectorPathOptimizer.EmitClosedLoopAdvanced(
                            line => AddCmd(commands, line, baseLayer),
                            pts, sMax, baseLayer.LaserMode, procOpts);
                    }
                    else
                    {
                        var p0 = pts[0];
                        AddCmd(commands, $"G0 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)} S0", baseLayer);
                        AddCmd(commands, $"{baseLayer.LaserMode} S{sMax}", baseLayer);
                        for (int pi = 1; pi < pts.Count; pi++)
                        {
                            var pt = pts[pi];
                            AddCmd(commands, $"G1 X{pt.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{pt.Y.ToString("0.###", CultureInfo.InvariantCulture)}", baseLayer);
                        }
                        if (shape.Closed)
                            AddCmd(commands, $"G1 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)}", baseLayer);
                        AddCmd(commands, "M5 S0", baseLayer);
                    }
                }

                if (baseLayer.AirAssistLevel != AirAssistLevel.Off) AddCmd(commands, "M9", baseLayer);
            }

            if (useDefocusZ || Math.Abs(curZ) > 0.001)
                AddCmd(commands, "G0 Z0", baseLayer);
        }

        return new SvgImportResult(layerList, commands, finalW, finalH);
    }

    private static void EmitScanlineFill(List<GCodeCommand> cmds, List<SvgShapeItem> shapes, LaserLayer layer, int sMax)
    {
        var closedPolys = shapes.Where(s => s.Closed && s.Points.Count >= 3).ToList();
        if (closedPolys.Count == 0) return;

        double minY = closedPolys.SelectMany(s => s.Points).Min(p => p.Y);
        double maxY = closedPolys.SelectMany(s => s.Points).Max(p => p.Y);
        double step = Math.Clamp(layer.FillIntervalMm, 0.05, 5.0);

        bool flip = false;
        for (double y = minY + step * 0.5; y < maxY; y += step)
        {
            var xs = new List<double>();
            foreach (var poly in closedPolys)
            {
                int n = poly.Points.Count;
                for (int i = 0; i < n; i++)
                {
                    var a = poly.Points[i];
                    var b = poly.Points[(i + 1) % n];
                    if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                    {
                        double x = a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                        xs.Add(x);
                    }
                }
            }

            xs.Sort();
            if (xs.Count < 2) continue;

            var pairs = new List<(double X1, double X2)>();
            for (int i = 0; i + 1 < xs.Count; i += 2)
            {
                if (xs[i + 1] - xs[i] > 0.02)
                    pairs.Add((xs[i], xs[i + 1]));
            }
            if (flip) pairs.Reverse();

            foreach (var (x1, x2) in pairs)
            {
                double sx = flip ? x2 : x1;
                double ex = flip ? x1 : x2;
                AddCmd(cmds, $"G0 X{sx.ToString("0.###", CultureInfo.InvariantCulture)} Y{y.ToString("0.###", CultureInfo.InvariantCulture)} S0", layer);
                AddCmd(cmds, $"{layer.LaserMode} S{sMax}", layer);
                AddCmd(cmds, $"G1 X{ex.ToString("0.###", CultureInfo.InvariantCulture)}", layer);
                AddCmd(cmds, "M5 S0", layer);
            }
            flip = !flip;
        }
    }

    private static void AddCmd(List<GCodeCommand> list, string raw, LaserLayer layer)
    {
        var parsed = GCodeParser.ParseLine(raw, layer.Id, layer.ColorHex, GCodeStepKind.Engraving);
        if (parsed != null) list.Add(parsed);
    }

    private static (double X, double Y, double W, double H) ParseViewBox(XElement root)
    {
        var vb = (string?)root.Attribute("viewBox");
        if (!string.IsNullOrWhiteSpace(vb))
        {
            var parts = vb.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                return (x, y, Math.Max(1, w), Math.Max(1, h));
        }

        double width = ParseLength((string?)root.Attribute("width"), 300);
        double height = ParseLength((string?)root.Attribute("height"), 300);
        return (0, 0, width, height);
    }

    private static double ParseLength(string? val, double fallback)
    {
        if (string.IsNullOrWhiteSpace(val)) return fallback;
        var clean = val.Trim().ToLowerInvariant();
        double mult = 1.0;
        if (clean.EndsWith("mm")) { mult = 96.0 / 25.4; clean = clean[..^2]; }
        else if (clean.EndsWith("cm")) { mult = 96.0 / 2.54; clean = clean[..^2]; }
        else if (clean.EndsWith("px")) { clean = clean[..^2]; }
        return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d * mult : fallback;
    }

    private static void CollectElements(XElement el, Matrix3x2Simple parentTx, string inheritedColor, List<SvgShapeItem> outItems)
    {
        var tx = parentTx.Multiply(ParseTransform((string?)el.Attribute("transform")));
        var color = ExtractColor(el) ?? inheritedColor;
        var tag = el.Name.LocalName.ToLowerInvariant();

        switch (tag)
        {
            case "rect":
            {
                double x = AttrD(el, "x", 0), y = AttrD(el, "y", 0);
                double w = AttrD(el, "width", 0), h = AttrD(el, "height", 0);
                if (w > 0 && h > 0)
                {
                    var pts = new[] { (x, y), (x + w, y), (x + w, y + h), (x, y + h) }.Select(tx.Transform).ToList();
                    outItems.Add(new SvgShapeItem(color, true, pts));
                }
                break;
            }
            case "circle":
            {
                double cx = AttrD(el, "cx", 0), cy = AttrD(el, "cy", 0), r = AttrD(el, "r", 0);
                if (r > 0)
                    outItems.Add(new SvgShapeItem(color, true, SampleEllipse(cx, cy, r, r, tx)));
                break;
            }
            case "ellipse":
            {
                double cx = AttrD(el, "cx", 0), cy = AttrD(el, "cy", 0);
                double rx = AttrD(el, "rx", 0), ry = AttrD(el, "ry", 0);
                if (rx > 0 && ry > 0)
                    outItems.Add(new SvgShapeItem(color, true, SampleEllipse(cx, cy, rx, ry, tx)));
                break;
            }
            case "line":
            {
                double x1 = AttrD(el, "x1", 0), y1 = AttrD(el, "y1", 0);
                double x2 = AttrD(el, "x2", 0), y2 = AttrD(el, "y2", 0);
                outItems.Add(new SvgShapeItem(color, false, new List<(double, double)> { tx.Transform((x1, y1)), tx.Transform((x2, y2)) }));
                break;
            }
            case "polyline":
            case "polygon":
            {
                var pts = ParsePointsList((string?)el.Attribute("points")).Select(tx.Transform).ToList();
                if (pts.Count >= 2)
                    outItems.Add(new SvgShapeItem(color, tag == "polygon", pts));
                break;
            }
            case "path":
            {
                var d = (string?)el.Attribute("d");
                if (!string.IsNullOrWhiteSpace(d))
                {
                    foreach (var sub in ParseSvgPath(d))
                    {
                        var pts = sub.Points.Select(tx.Transform).ToList();
                        if (pts.Count >= 2)
                            outItems.Add(new SvgShapeItem(color, sub.Closed, pts));
                    }
                }
                break;
            }
        }

        foreach (var child in el.Elements())
            CollectElements(child, tx, color, outItems);
    }

    private static List<(double X, double Y)> SampleEllipse(double cx, double cy, double rx, double ry, Matrix3x2Simple tx)
    {
        const int steps = 64;
        var pts = new List<(double, double)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double a = (2.0 * Math.PI * i) / steps;
            pts.Add(tx.Transform((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a))));
        }
        return pts;
    }

    private static List<(bool Closed, List<(double X, double Y)> Points)> ParseSvgPath(string d)
    {
        var tokens = TokenizePath(d);
        var subpaths = new List<(bool Closed, List<(double X, double Y)> Points)>();
        var current = new List<(double X, double Y)>();

        int i = 0;
        char cmd = 'M';
        double cx = 0, cy = 0, sx = 0, sy = 0, lastCtrlX = 0, lastCtrlY = 0;
        char prevCmd = '\0';

        double NextNum() => i < tokens.Count && double.TryParse(tokens[i++], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        bool HasNum() => i < tokens.Count && !IsCmdToken(tokens[i]);

        while (i < tokens.Count)
        {
            if (IsCmdToken(tokens[i]))
            {
                cmd = tokens[i++][0];
                if (cmd is 'Z' or 'z')
                {
                    if (current.Count >= 2)
                        subpaths.Add((true, current));
                    current = new List<(double, double)>();
                    cx = sx; cy = sy;
                    prevCmd = cmd;
                    continue;
                }
            }

            bool rel = char.IsLower(cmd);
            char upper = char.ToUpperInvariant(cmd);

            if (!HasNum()) { prevCmd = cmd; continue; }

            switch (upper)
            {
                case 'M':
                {
                    if (current.Count >= 2) subpaths.Add((false, current));
                    current = new List<(double, double)>();
                    double x = NextNum(), y = NextNum();
                    cx = rel ? cx + x : x; cy = rel ? cy + y : y;
                    sx = cx; sy = cy;
                    current.Add((cx, cy));
                    cmd = rel ? 'l' : 'L';
                    break;
                }
                case 'L':
                {
                    double x = NextNum(), y = NextNum();
                    cx = rel ? cx + x : x; cy = rel ? cy + y : y;
                    current.Add((cx, cy));
                    break;
                }
                case 'H':
                {
                    double x = NextNum();
                    cx = rel ? cx + x : x;
                    current.Add((cx, cy));
                    break;
                }
                case 'V':
                {
                    double y = NextNum();
                    cy = rel ? cy + y : y;
                    current.Add((cx, cy));
                    break;
                }
                case 'C':
                {
                    double x1 = NextNum(), y1 = NextNum(), x2 = NextNum(), y2 = NextNum(), x = NextNum(), y = NextNum();
                    if (rel) { x1 += cx; y1 += cy; x2 += cx; y2 += cy; x += cx; y += cy; }
                    FlattenCubic(cx, cy, x1, y1, x2, y2, x, y, current);
                    lastCtrlX = x2; lastCtrlY = y2; cx = x; cy = y;
                    break;
                }
                case 'S':
                {
                    double x1 = prevCmd is 'C' or 'c' or 'S' or 's' ? 2 * cx - lastCtrlX : cx;
                    double y1 = prevCmd is 'C' or 'c' or 'S' or 's' ? 2 * cy - lastCtrlY : cy;
                    double x2 = NextNum(), y2 = NextNum(), x = NextNum(), y = NextNum();
                    if (rel) { x2 += cx; y2 += cy; x += cx; y += cy; }
                    FlattenCubic(cx, cy, x1, y1, x2, y2, x, y, current);
                    lastCtrlX = x2; lastCtrlY = y2; cx = x; cy = y;
                    break;
                }
                case 'Q':
                {
                    double x1 = NextNum(), y1 = NextNum(), x = NextNum(), y = NextNum();
                    if (rel) { x1 += cx; y1 += cy; x += cx; y += cy; }
                    FlattenQuadratic(cx, cy, x1, y1, x, y, current);
                    lastCtrlX = x1; lastCtrlY = y1; cx = x; cy = y;
                    break;
                }
                case 'T':
                {
                    double x1 = prevCmd is 'Q' or 'q' or 'T' or 't' ? 2 * cx - lastCtrlX : cx;
                    double y1 = prevCmd is 'Q' or 'q' or 'T' or 't' ? 2 * cy - lastCtrlY : cy;
                    double x = NextNum(), y = NextNum();
                    if (rel) { x += cx; y += cy; }
                    FlattenQuadratic(cx, cy, x1, y1, x, y, current);
                    lastCtrlX = x1; lastCtrlY = y1; cx = x; cy = y;
                    break;
                }
                case 'A':
                {
                    double rx = NextNum(), ry = NextNum(), rot = NextNum();
                    double large = NextNum(), sweep = NextNum(), x = NextNum(), y = NextNum();
                    if (rel) { x += cx; y += cy; }
                    FlattenArc(cx, cy, rx, ry, rot, large != 0, sweep != 0, x, y, current);
                    cx = x; cy = y;
                    break;
                }
            }
            prevCmd = cmd;
        }

        if (current.Count >= 2)
            subpaths.Add((false, current));
        return subpaths;
    }

    private static void FlattenCubic(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, List<(double, double)> outPts)
    {
        const int steps = 16;
        for (int s = 1; s <= steps; s++)
        {
            double t = s / (double)steps, u = 1.0 - t;
            double x = u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3;
            double y = u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3;
            outPts.Add((x, y));
        }
    }

    private static void FlattenQuadratic(double x0, double y0, double x1, double y1, double x2, double y2, List<(double, double)> outPts)
    {
        const int steps = 12;
        for (int s = 1; s <= steps; s++)
        {
            double t = s / (double)steps, u = 1.0 - t;
            outPts.Add((u * u * x0 + 2 * u * t * x1 + t * t * x2, u * u * y0 + 2 * u * t * y1 + t * t * y2));
        }
    }

    private static void FlattenArc(double x0, double y0, double rx, double ry, double angleDeg, bool largeArc, bool sweep, double x, double y, List<(double, double)> outPts)
    {
        if (rx <= 1e-6 || ry <= 1e-6) { outPts.Add((x, y)); return; }
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        double phi = angleDeg * Math.PI / 180.0;
        double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);
        double dx2 = (x0 - x) * 0.5, dy2 = (y0 - y) * 0.5;
        double x1p = cosPhi * dx2 + sinPhi * dy2;
        double y1p = -sinPhi * dx2 + cosPhi * dy2;
        double lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
        if (lambda > 1.0) { double sl = Math.Sqrt(lambda); rx *= sl; ry *= sl; }

        double num = Math.Max(0.0, rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p);
        double den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        double factor = den > 1e-9 ? Math.Sqrt(num / den) : 0;
        if (largeArc == sweep) factor = -factor;
        double cxp = factor * (rx * y1p) / ry;
        double cyp = factor * (-ry * x1p) / rx;
        double cx = cosPhi * cxp - sinPhi * cyp + (x0 + x) * 0.5;
        double cy = sinPhi * cxp + cosPhi * cyp + (y0 + y) * 0.5;

        static double VecAngle(double ux, double uy, double vx, double vy)
        {
            double dot = ux * vx + uy * vy;
            double len = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
            double ang = len > 1e-9 ? Math.Acos(Math.Clamp(dot / len, -1.0, 1.0)) : 0;
            return ux * vy - uy * vx < 0 ? -ang : ang;
        }

        double theta1 = VecAngle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double dtheta = VecAngle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && dtheta > 0) dtheta -= 2 * Math.PI;
        if (sweep && dtheta < 0) dtheta += 2 * Math.PI;

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(dtheta) / (Math.PI / 18.0)), 4, 64);
        for (int s = 1; s <= steps; s++)
        {
            double t = theta1 + dtheta * (s / (double)steps);
            double xp = rx * Math.Cos(t), yp = ry * Math.Sin(t);
            outPts.Add((cx + cosPhi * xp - sinPhi * yp, cy + sinPhi * xp + cosPhi * yp));
        }
    }

    private static List<string> TokenizePath(string d)
    {
        var list = new List<string>();
        int i = 0;
        while (i < d.Length)
        {
            if (char.IsWhiteSpace(d[i]) || d[i] == ',') { i++; continue; }
            if (char.IsLetter(d[i]) && d[i] is not 'e' and not 'E')
            {
                list.Add(d[i].ToString());
                i++;
                continue;
            }
            int start = i;
            if (d[i] is '-' or '+') i++;
            bool hasDot = false;
            while (i < d.Length)
            {
                char c = d[i];
                if (char.IsDigit(c)) { i++; continue; }
                if (c == '.' && !hasDot) { hasDot = true; i++; continue; }
                if (c is 'e' or 'E')
                {
                    i++;
                    if (i < d.Length && d[i] is '-' or '+') i++;
                    continue;
                }
                break;
            }
            if (i > start) list.Add(d[start..i]);
            else i++;
        }
        return list;
    }

    private static bool IsCmdToken(string t) => t.Length == 1 && char.IsLetter(t[0]);

    private static List<(double X, double Y)> ParsePointsList(string? ptsStr)
    {
        var res = new List<(double, double)>();
        if (string.IsNullOrWhiteSpace(ptsStr)) return res;
        var nums = ptsStr.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < nums.Length; i += 2)
        {
            if (double.TryParse(nums[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(nums[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                res.Add((x, y));
        }
        return res;
    }

    private static double AttrD(XElement el, string name, double fallback) =>
        double.TryParse(((string?)el.Attribute(name))?.Replace("px", "").Replace("mm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static string? ExtractColor(XElement el)
    {
        var stroke = (string?)el.Attribute("stroke");
        if (!string.IsNullOrWhiteSpace(stroke) && stroke != "none") return NormalizeColor(stroke);
        var fill = (string?)el.Attribute("fill");
        if (!string.IsNullOrWhiteSpace(fill) && fill != "none") return NormalizeColor(fill);
        var style = (string?)el.Attribute("style");
        if (!string.IsNullOrWhiteSpace(style))
        {
            foreach (var kv in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split(':');
                if (p.Length == 2 && p[0].Trim() is "stroke" or "fill" && p[1].Trim() != "none")
                    return NormalizeColor(p[1].Trim());
            }
        }
        return null;
    }

    private static string NormalizeColor(string c) => c.ToLowerInvariant() switch
    {
        "black" => "#F97316",
        "red" => "#EF4444",
        "blue" => "#38BDF8",
        "green" => "#10B981",
        "yellow" => "#FACC15",
        _ when c.StartsWith('#') && (c.Length == 7 || c.Length == 4) => c,
        _ => "#38BDF8"
    };

    private static Matrix3x2Simple ParseTransform(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Matrix3x2Simple.Identity;
        var res = Matrix3x2Simple.Identity;
        int idx = 0;
        while (idx < raw.Length)
        {
            int open = raw.IndexOf('(', idx);
            if (open < 0) break;
            int close = raw.IndexOf(')', open);
            if (close < 0) break;

            var name = raw[idx..open].Trim().ToLowerInvariant();
            var args = raw[(open + 1)..close].Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0).ToArray();

            Matrix3x2Simple m = name switch
            {
                "translate" when args.Length >= 1 => Matrix3x2Simple.Translate(args[0], args.Length > 1 ? args[1] : 0),
                "scale" when args.Length >= 1 => Matrix3x2Simple.Scale(args[0], args.Length > 1 ? args[1] : args[0]),
                "rotate" when args.Length >= 1 => Matrix3x2Simple.Rotate(args[0], args.Length >= 3 ? args[1] : 0, args.Length >= 3 ? args[2] : 0),
                "matrix" when args.Length >= 6 => new Matrix3x2Simple(args[0], args[1], args[2], args[3], args[4], args[5]),
                _ => Matrix3x2Simple.Identity
            };
            res = res.Multiply(m);
            idx = close + 1;
        }
        return res;
    }

    private readonly record struct Matrix3x2Simple(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix3x2Simple Identity => new(1, 0, 0, 1, 0, 0);
        public static Matrix3x2Simple Translate(double tx, double ty) => new(1, 0, 0, 1, tx, ty);
        public static Matrix3x2Simple Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);
        public static Matrix3x2Simple Rotate(double deg, double cx, double cy)
        {
            double r = deg * Math.PI / 180.0, cos = Math.Cos(r), sin = Math.Sin(r);
            return Translate(cx, cy).Multiply(new Matrix3x2Simple(cos, sin, -sin, cos, 0, 0)).Multiply(Translate(-cx, -cy));
        }

        public Matrix3x2Simple Multiply(Matrix3x2Simple o) => new(
            A * o.A + C * o.B,
            B * o.A + D * o.B,
            A * o.C + C * o.D,
            B * o.C + D * o.D,
            A * o.E + C * o.F + E,
            B * o.E + D * o.F + F);

        public (double X, double Y) Transform((double X, double Y) p) => (A * p.X + C * p.Y + E, B * p.X + D * p.Y + F);
    }
}
