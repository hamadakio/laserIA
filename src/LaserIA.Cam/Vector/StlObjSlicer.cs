using System.Globalization;
using System.Text;
using Clipper2Lib;

namespace LaserIA.Cam.Vector;

public enum SliceMode
{
    StackedLayers = 0,
    WaffleGrid = 1
}

public sealed class Slicer3DRequest
{
    public SliceMode Mode { get; set; } = SliceMode.StackedLayers;
    public double MaterialThicknessMm { get; set; } = 3.0;
    public double KerfMm { get; set; } = 0.1;
    public double TargetHeightMm { get; set; } = 0.0; // 0 = use native model size
    public int WaffleCountX { get; set; } = 5;
    public int WaffleCountY { get; set; } = 5;
    public bool AddAlignmentPinHoles { get; set; } = true;
    public double PinDiameterMm { get; set; } = 3.0;
    public bool EngraveAssemblyNumbers { get; set; } = true;
    public double SheetWidthMm { get; set; } = 400.0;
    public double SheetHeightMm { get; set; } = 400.0;
    public int CutSpeedMmMin { get; set; } = 220;
    public int CutPowerPct { get; set; } = 95;
    public int LabelSpeedMmMin { get; set; } = 2400;
    public int LabelPowerPct { get; set; } = 35;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record Slicer3DResult(
    string GCode,
    int SliceCount,
    int TriangleCount,
    double ModelWidthMm,
    double ModelDepthMm,
    double ModelHeightMm,
    List<string> SliceLabels);

public static class StlObjSlicer
{
    private const double Scale = 1000.0;

    public readonly record struct Vec3(double X, double Y, double Z);
    public readonly record struct Tri(Vec3 A, Vec3 B, Vec3 C);

    public static Slicer3DResult Slice(byte[] modelBytes, string fileName, Slicer3DRequest req)
    {
        bool isObj = fileName.EndsWith(".obj", StringComparison.OrdinalIgnoreCase);
        var tris = isObj ? ParseObj(Encoding.UTF8.GetString(modelBytes)) : ParseStl(modelBytes);
        if (tris.Count == 0)
            throw new InvalidOperationException("Nenhum triângulo 3D encontrado no arquivo STL/OBJ.");

        return SliceTriangles(tris, req);
    }

    public static Slicer3DResult SliceTriangles(List<Tri> rawTris, Slicer3DRequest req)
    {
        if (rawTris.Count == 0)
            throw new InvalidOperationException("Malha 3D vazia.");

        // Normalize bounding box to start at (0,0,0)
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var t in rawTris)
        {
            foreach (var v in new[] { t.A, t.B, t.C })
            {
                if (v.X < minX) minX = v.X; if (v.X > maxX) maxX = v.X;
                if (v.Y < minY) minY = v.Y; if (v.Y > maxY) maxY = v.Y;
                if (v.Z < minZ) minZ = v.Z; if (v.Z > maxZ) maxZ = v.Z;
            }
        }

        double rawH = Math.Max(1e-3, maxZ - minZ);
        double scaleFactor = req.TargetHeightMm > 1.0 ? req.TargetHeightMm / rawH : 1.0;

        Vec3 Norm(Vec3 v) => new((v.X - minX) * scaleFactor, (v.Y - minY) * scaleFactor, (v.Z - minZ) * scaleFactor);
        var tris = rawTris.Select(t => new Tri(Norm(t.A), Norm(t.B), Norm(t.C))).ToList();

        double modelW = (maxX - minX) * scaleFactor;
        double modelD = (maxY - minY) * scaleFactor;
        double modelH = (maxZ - minZ) * scaleFactor;
        double thick = Math.Clamp(req.MaterialThicknessMm, 0.8, 25.0);
        double kerf = Math.Clamp(req.KerfMm, 0.0, 1.0);
        int cutSpeed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int cutS = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        int labelS = (int)Math.Round((Math.Clamp(req.LabelPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA 3D Slicer ({0} | {1:0.#}x{2:0.#}x{3:0.#}mm | esp {4:0.##}mm) ===",
            req.Mode, modelW, modelD, modelH, thick));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");

        var labels = new List<string>();
        double curX = 5.0, curY = 5.0, rowH = 0.0;
        double spacing = 5.0;
        double maxRowW = Math.Max(req.SheetWidthMm - 10.0, 120.0);

        if (req.Mode == SliceMode.StackedLayers)
        {
            int layers = Math.Max(1, (int)Math.Ceiling(modelH / thick));
            double pinCx = modelW * 0.5, pinCy = modelD * 0.5;
            double pinR = Math.Max(0.4, (req.PinDiameterMm - kerf) * 0.5);

            for (int k = 0; k < layers; k++)
            {
                double z = (k + 0.5) * thick;
                if (z >= modelH) z = modelH - 1e-3;
                var segs = SliceAtPlane(tris, 2, z);
                var loops = ChainSegmentsToLoops(segs);
                if (loops.Count == 0) continue;

                double lxMin = loops.SelectMany(l => l).Min(p => p.X);
                double lyMin = loops.SelectMany(l => l).Min(p => p.Y);
                double lxMax = loops.SelectMany(l => l).Max(p => p.X);
                double lyMax = loops.SelectMany(l => l).Max(p => p.Y);
                double lw = lxMax - lxMin, lh = lyMax - lyMin;

                if (curX > 5.0 && curX + lw > maxRowW) { curX = 5.0; curY += rowH + spacing; rowH = 0.0; }
                double ox = curX - lxMin, oy = curY - lyMin;
                string label = $"#{k + 1:00}";
                labels.Add(label);
                sb.AppendLine($"; --- Lâmina {label} (Z={z:0.##}mm) ---");

                if (req.EngraveAssemblyNumbers)
                {
                    HersheyFontEngine.AppendTextGCode(sb, label, curX + lw * 0.5, curY + lh * 0.5, Math.Clamp(Math.Min(lw, lh) * 0.16, 2.5, 5.5), req.LabelSpeedMmMin, labelS, "M3");
                }

                if (req.AddAlignmentPinHoles)
                {
                    double px = pinCx + ox, py = pinCy + oy;
                    if (px > curX + pinR + 1.0 && px < curX + lw - pinR - 1.0 &&
                        py > curY + pinR + 1.0 && py < curY + lh - pinR - 1.0)
                    {
                        QuickShapesGenerator.EmitLoop(sb, QuickShapesGenerator.BuildCircle(px, py, pinR, 20), cutSpeed, cutS, "M3");
                    }
                }

                foreach (var loop in loops)
                {
                    var shifted = loop.Select(p => (p.X + ox, p.Y + oy)).ToList();
                    QuickShapesGenerator.EmitLoop(sb, shifted, cutSpeed, cutS, "M3");
                }

                curX += lw + spacing;
                rowH = Math.Max(rowH, lh);
            }
        }
        else // WaffleGrid
        {
            int countX = Math.Clamp(req.WaffleCountX, 2, 25);
            int countY = Math.Clamp(req.WaffleCountY, 2, 25);
            double slotW = Math.Max(0.8, thick - kerf);
            double notchHalfH = modelH * 0.5;

            var yPositions = Enumerable.Range(0, countY).Select(j => (j + 0.5) * (modelD / countY)).ToList();
            var xPositions = Enumerable.Range(0, countX).Select(i => (i + 0.5) * (modelW / countX)).ToList();

            // X-ribs (sliced perpendicular to X -> 2D profile in (Y, Z)) with bottom notches
            for (int i = 0; i < countX; i++)
            {
                double xPlane = xPositions[i];
                var loops = ChainSegmentsToLoops(SliceAtPlane(tris, 0, xPlane));
                if (loops.Count == 0) continue;

                var notched = SubtractWaffleNotches(loops, yPositions, slotW, 0.0, notchHalfH);
                EmitRib(sb, notched, $"X{i + 1}", ref curX, ref curY, ref rowH, spacing, maxRowW, req, cutSpeed, cutS, labelS, labels);
            }

            // Y-ribs (sliced perpendicular to Y -> 2D profile in (X, Z)) with top notches
            for (int j = 0; j < countY; j++)
            {
                double yPlane = yPositions[j];
                var loops = ChainSegmentsToLoops(SliceAtPlane(tris, 1, yPlane));
                if (loops.Count == 0) continue;

                var notched = SubtractWaffleNotches(loops, xPositions, slotW, notchHalfH, modelH + 1.0);
                EmitRib(sb, notched, $"Y{j + 1}", ref curX, ref curY, ref rowH, spacing, maxRowW, req, cutSpeed, cutS, labelS, labels);
            }
        }

        sb.AppendLine("M5 S0");
        return new Slicer3DResult(sb.ToString(), labels.Count, tris.Count, Math.Round(modelW, 2), Math.Round(modelD, 2), Math.Round(modelH, 2), labels);
    }

    private static void EmitRib(
        StringBuilder sb,
        List<List<(double X, double Y)>> loops,
        string label,
        ref double curX, ref double curY, ref double rowH,
        double spacing, double maxRowW,
        Slicer3DRequest req,
        int cutSpeed, int cutS, int labelS,
        List<string> labels)
    {
        if (loops.Count == 0) return;
        double minX = loops.SelectMany(l => l).Min(p => p.X);
        double minY = loops.SelectMany(l => l).Min(p => p.Y);
        double maxX = loops.SelectMany(l => l).Max(p => p.X);
        double maxY = loops.SelectMany(l => l).Max(p => p.Y);
        double lw = maxX - minX, lh = maxY - minY;
        if (curX > 5.0 && curX + lw > maxRowW) { curX = 5.0; curY += rowH + spacing; rowH = 0.0; }
        double ox = curX - minX, oy = curY - minY;
        labels.Add(label);
        sb.AppendLine($"; --- Costela Waffle {label} ---");
        if (req.EngraveAssemblyNumbers)
            HersheyFontEngine.AppendTextGCode(sb, label, curX + lw * 0.5, curY + lh * 0.5, Math.Clamp(Math.Min(lw, lh) * 0.2, 2.5, 5.0), req.LabelSpeedMmMin, labelS, "M3");
        foreach (var l in loops)
            QuickShapesGenerator.EmitLoop(sb, l.Select(p => (p.X + ox, p.Y + oy)).ToList(), cutSpeed, cutS, "M3");
        curX += lw + spacing;
        rowH = Math.Max(rowH, lh);
    }

    private static List<List<(double X, double Y)>> SubtractWaffleNotches(
        List<List<(double X, double Y)>> loops,
        List<double> slotCenters,
        double slotWidth,
        double zMin,
        double zMax)
    {
        var subject = new Paths64();
        foreach (var l in loops)
        {
            var p = new Path64(l.Count);
            foreach (var (x, y) in l) p.Add(new Point64((long)Math.Round(x * Scale), (long)Math.Round(y * Scale)));
            subject.Add(p);
        }

        var clip = new Paths64();
        foreach (double c in slotCenters)
        {
            double x0 = c - slotWidth * 0.5, x1 = c + slotWidth * 0.5;
            clip.Add(new Path64
            {
                new Point64((long)Math.Round(x0 * Scale), (long)Math.Round(zMin * Scale)),
                new Point64((long)Math.Round(x1 * Scale), (long)Math.Round(zMin * Scale)),
                new Point64((long)Math.Round(x1 * Scale), (long)Math.Round(zMax * Scale)),
                new Point64((long)Math.Round(x0 * Scale), (long)Math.Round(zMax * Scale))
            });
        }

        var diff = Clipper.Difference(subject, clip, FillRule.NonZero);
        if (diff.Count == 0) return loops;
        return diff.Where(p => p.Count >= 3).Select(p => p.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList()).ToList();
    }

    public static List<Tri> ParseStl(byte[] data)
    {
        if (data.Length >= 84)
        {
            uint triCount = BitConverter.ToUInt32(data, 80);
            long expectedSize = 84L + triCount * 50L;
            if (expectedSize == data.Length && triCount > 0)
            {
                var tris = new List<Tri>((int)triCount);
                int off = 84;
                for (uint i = 0; i < triCount; i++)
                {
                    off += 12; // skip normal
                    var a = ReadVec3(data, ref off);
                    var b = ReadVec3(data, ref off);
                    var c = ReadVec3(data, ref off);
                    off += 2; // attribute byte count
                    tris.Add(new Tri(a, b, c));
                }
                return tris;
            }
        }

        // ASCII STL fallback
        var text = Encoding.UTF8.GetString(data);
        var asciiTris = new List<Tri>();
        var verts = new List<Vec3>(3);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("vertex ", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4 &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                verts.Add(new Vec3(x, y, z));
                if (verts.Count == 3)
                {
                    asciiTris.Add(new Tri(verts[0], verts[1], verts[2]));
                    verts.Clear();
                }
            }
        }
        return asciiTris;
    }

    public static List<Tri> ParseObj(string objText)
    {
        var vertices = new List<Vec3>();
        var tris = new List<Tri>();
        foreach (var raw in objText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                    vertices.Add(new Vec3(x, y, z));
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var faceIdx = new List<int>();
                for (int i = 1; i < parts.Length; i++)
                {
                    var tok = parts[i].Split('/')[0];
                    if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                    {
                        int zeroIdx = idx > 0 ? idx - 1 : vertices.Count + idx;
                        if (zeroIdx >= 0 && zeroIdx < vertices.Count) faceIdx.Add(zeroIdx);
                    }
                }
                for (int k = 1; k + 1 < faceIdx.Count; k++)
                    tris.Add(new Tri(vertices[faceIdx[0]], vertices[faceIdx[k]], vertices[faceIdx[k + 1]]));
            }
        }
        return tris;
    }

    private static Vec3 ReadVec3(byte[] data, ref int off)
    {
        float x = BitConverter.ToSingle(data, off); off += 4;
        float y = BitConverter.ToSingle(data, off); off += 4;
        float z = BitConverter.ToSingle(data, off); off += 4;
        return new Vec3(x, y, z);
    }

    private static List<((double X, double Y) A, (double X, double Y) B)> SliceAtPlane(List<Tri> tris, int axis, double planeVal)
    {
        double Coord(Vec3 v) => axis == 0 ? v.X : (axis == 1 ? v.Y : v.Z);
        (double X, double Y) Project(Vec3 v) => axis == 0 ? (v.Y, v.Z) : (axis == 1 ? (v.X, v.Z) : (v.X, v.Y));

        var segs = new List<((double X, double Y), (double X, double Y))>();
        foreach (var t in tris)
        {
            var hits = new List<(double X, double Y)>(2);
            CheckEdge(t.A, t.B);
            CheckEdge(t.B, t.C);
            CheckEdge(t.C, t.A);
            if (hits.Count == 2)
            {
                double dx = hits[0].X - hits[1].X, dy = hits[0].Y - hits[1].Y;
                if (dx * dx + dy * dy > 1e-6)
                    segs.Add((hits[0], hits[1]));
            }

            void CheckEdge(Vec3 p1, Vec3 p2)
            {
                double d1 = Coord(p1) - planeVal;
                double d2 = Coord(p2) - planeVal;
                if ((d1 < 0 && d2 >= 0) || (d2 < 0 && d1 >= 0))
                {
                    double tRatio = d1 / (d1 - d2);
                    var v = new Vec3(p1.X + (p2.X - p1.X) * tRatio, p1.Y + (p2.Y - p1.Y) * tRatio, p1.Z + (p2.Z - p1.Z) * tRatio);
                    hits.Add(Project(v));
                }
            }
        }
        return segs;
    }

    private static List<List<(double X, double Y)>> ChainSegmentsToLoops(List<((double X, double Y) A, (double X, double Y) B)> segs)
    {
        const double tolSq = 0.04; // 0.2 mm snapping tolerance
        var used = new bool[segs.Count];
        var loops = new List<List<(double X, double Y)>>();

        for (int i = 0; i < segs.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var loop = new List<(double X, double Y)> { segs[i].A, segs[i].B };

            while (true)
            {
                var tail = loop[^1];
                int best = -1;
                bool flip = false;
                double bestD = tolSq;
                for (int j = 0; j < segs.Count; j++)
                {
                    if (used[j]) continue;
                    double da = DistSq(tail, segs[j].A);
                    if (da < bestD) { bestD = da; best = j; flip = false; }
                    double db = DistSq(tail, segs[j].B);
                    if (db < bestD) { bestD = db; best = j; flip = true; }
                }
                if (best < 0) break;
                used[best] = true;
                var nextPt = flip ? segs[best].A : segs[best].B;
                if (DistSq(nextPt, loop[0]) < tolSq) break;
                loop.Add(nextPt);
            }

            if (loop.Count >= 3)
                loops.Add(loop);
        }
        return loops;
    }

    private static double DistSq((double X, double Y) a, (double X, double Y) b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
