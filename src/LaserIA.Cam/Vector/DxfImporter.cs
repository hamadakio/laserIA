using System.Globalization;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;

namespace LaserIA.Cam.Vector;

public static class DxfImporter
{
    public static SvgImportResult Import(string dxfContent, int maxPwm = 1000)
    {
        var lines = dxfContent.Replace("\r\n", "\n").Split('\n');
        var entities = new List<(string Layer, bool Closed, List<(double X, double Y)> Points)>();

        int i = 0;
        while (i + 1 < lines.Length)
        {
            var code = lines[i].Trim();
            var val = lines[i + 1].Trim();
            if (code == "0" && val is "LINE" or "LWPOLYLINE" or "CIRCLE" or "ARC")
            {
                i += 2;
                var entityType = val;
                string layer = "0";
                double x1 = 0, y1 = 0, x2 = 0, y2 = 0, r = 0, a1 = 0, a2 = 360;
                bool closed = false;
                var polyPts = new List<(double X, double Y)>();
                double? pendingX = null;

                while (i + 1 < lines.Length)
                {
                    var gc = lines[i].Trim();
                    var gv = lines[i + 1].Trim();
                    if (gc == "0") break;
                    i += 2;

                    switch (gc)
                    {
                        case "8": layer = gv; break;
                        case "10":
                            double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out x1);
                            if (entityType == "LWPOLYLINE") pendingX = x1;
                            break;
                        case "20":
                            double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out y1);
                            if (entityType == "LWPOLYLINE" && pendingX.HasValue)
                            {
                                polyPts.Add((pendingX.Value, y1));
                                pendingX = null;
                            }
                            break;
                        case "11": double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out x2); break;
                        case "21": double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out y2); break;
                        case "40": double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out r); break;
                        case "50": double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out a1); break;
                        case "51": double.TryParse(gv, NumberStyles.Float, CultureInfo.InvariantCulture, out a2); break;
                        case "70":
                            if (int.TryParse(gv, out int f70)) closed = (f70 & 1) == 1;
                            break;
                    }
                }

                if (entityType == "LINE")
                    entities.Add((layer, false, new List<(double, double)> { (x1, y1), (x2, y2) }));
                else if (entityType == "LWPOLYLINE" && polyPts.Count >= 2)
                    entities.Add((layer, closed, polyPts));
                else if (entityType == "CIRCLE" && r > 0)
                    entities.Add((layer, true, SampleArc(x1, y1, r, 0, 360, true)));
                else if (entityType == "ARC" && r > 0)
                    entities.Add((layer, false, SampleArc(x1, y1, r, a1, a2, false)));
            }
            else
            {
                i += 2;
            }
        }

        if (entities.Count == 0)
            throw new InvalidOperationException("Nenhuma entidade LINE/LWPOLYLINE/CIRCLE/ARC encontrada no DXF.");

        double minX = entities.SelectMany(e => e.Points).Min(p => p.X);
        double minY = entities.SelectMany(e => e.Points).Min(p => p.Y);
        double maxX = entities.SelectMany(e => e.Points).Max(p => p.X);
        double maxY = entities.SelectMany(e => e.Points).Max(p => p.Y);

        var palette = new[] { "#F97316", "#38BDF8", "#10B981", "#EF4444", "#FACC15", "#C084FC" };
        var groups = entities.GroupBy(e => e.Layer, StringComparer.OrdinalIgnoreCase).ToList();
        var layers = new List<LaserLayer>();
        var cmds = new List<GCodeCommand>();

        for (int li = 0; li < groups.Count; li++)
        {
            var g = groups[li];
            var layer = new LaserLayer
            {
                Id = $"C{li:00}",
                Code = $"C{li:00}",
                Name = $"DXF {g.Key}",
                ColorHex = palette[li % palette.Length],
                Mode = LayerMode.Line,
                SpeedMmMin = 600,
                MaxPowerPct = 90,
                Passes = 1,
                AirAssist = true,
                LaserMode = "M3",
                Order = li
            };
            layers.Add(layer);
            int sVal = (int)Math.Round(0.9 * maxPwm);
            cmds.Add(GCodeParser.ParseLine($"F{layer.SpeedMmMin}", layer.Id, layer.ColorHex)!);

            var orderedEntities = g
                .Select(ent => new SvgShapeItem(layer.ColorHex, ent.Closed, ent.Points.Select(p => (p.X - minX, p.Y - minY)).ToList()))
                .ToList();
            orderedEntities = VectorPathOptimizer.OptimizeSvgShapes(orderedEntities);

            foreach (var ent in orderedEntities)
            {
                var pts = ent.Points;
                cmds.Add(GCodeParser.ParseLine($"G0 X{pts[0].X.ToString("0.###", CultureInfo.InvariantCulture)} Y{pts[0].Y.ToString("0.###", CultureInfo.InvariantCulture)} S0", layer.Id, layer.ColorHex)!);
                cmds.Add(GCodeParser.ParseLine($"M3 S{sVal}", layer.Id, layer.ColorHex)!);
                for (int pi = 1; pi < pts.Count; pi++)
                    cmds.Add(GCodeParser.ParseLine($"G1 X{pts[pi].X.ToString("0.###", CultureInfo.InvariantCulture)} Y{pts[pi].Y.ToString("0.###", CultureInfo.InvariantCulture)}", layer.Id, layer.ColorHex)!);
                if (ent.Closed)
                    cmds.Add(GCodeParser.ParseLine($"G1 X{pts[0].X.ToString("0.###", CultureInfo.InvariantCulture)} Y{pts[0].Y.ToString("0.###", CultureInfo.InvariantCulture)}", layer.Id, layer.ColorHex)!);
                cmds.Add(GCodeParser.ParseLine("M5 S0", layer.Id, layer.ColorHex)!);
            }
        }

        return new SvgImportResult(layers, cmds, Math.Round(maxX - minX, 2), Math.Round(maxY - minY, 2));
    }

    private static List<(double X, double Y)> SampleArc(double cx, double cy, double r, double startDeg, double endDeg, bool closed)
    {
        double sweep = endDeg - startDeg;
        if (sweep <= 0 && !closed) sweep += 360.0;
        if (closed) sweep = 360.0;

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / 6.0), 8, 72);
        var pts = new List<(double, double)>(steps + 1);
        int limit = closed ? steps : steps + 1;
        for (int s = 0; s < limit; s++)
        {
            double a = (startDeg + sweep * (s / (double)steps)) * Math.PI / 180.0;
            pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        return pts;
    }
}
