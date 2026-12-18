using System.Globalization;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace LaserIA.Tests;

public sealed class CamGeneratorsTests
{
    private static byte[] CreateTestImagePng()
    {
        using var img = new Image<Rgba32>(64, 64, Color.White);
        for (int y = 16; y < 48; y++)
            for (int x = 16; x < 48; x++)
                if (x < 24 || y > 40) // L-shape stroke for clean skeleton & contour testing
                    img[x, y] = new Rgba32(20, 20, 20, 255);
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(RasterToolMode.Line2Line)]
    [InlineData(RasterToolMode.Dithering)]
    [InlineData(RasterToolMode.Vectorize)]
    [InlineData(RasterToolMode.Centerline)]
    public void RasterGenerator_AllModes_ShouldProduceValidGCode(RasterToolMode mode)
    {
        var png = CreateTestImagePng();
        var res = RasterGCodeGenerator.Generate(png, new RasterJobRequest
        {
            Tool = mode,
            WidthMm = 40,
            QualityLinesPerMm = 3,
            SpeedMmMin = 3000,
            MaxPowerPct = 50,
            PhotoOptions = new PhotoStudioOptions { AutoEnhance = true, Contrast = 110 }
        });

        Assert.True(res.LineCount > 10);
        Assert.Contains("G1", res.GCode);
    }

    [Fact]
    public void VectorImporters_CutAround_Craft_Jig_TestGrid_AndFraming_ShouldWork()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <rect x="10" y="10" width="80" height="80" stroke="#38BDF8" fill="none"/>
              <circle cx="50" cy="50" r="20" stroke="#F97316" fill="none"/>
            </svg>
            """;
        var svgRes = SvgImporter.Import(svg, targetWidthMm: 60);
        Assert.Equal(2, svgRes.Layers.Count);
        Assert.Equal(60, svgRes.WidthMm, 1);

        const string dxf = "0\nSECTION\n2\nENTITIES\n0\nLINE\n8\nCUT\n10\n0\n20\n0\n11\n40\n21\n0\n0\nCIRCLE\n8\nENG\n10\n20\n20\n20\n40\n10\n0\nENDSEC\n0\nEOF";
        var dxfRes = DxfImporter.Import(dxf);
        Assert.Equal(2, dxfRes.Layers.Count);

        var craftCmds = ParametricCraftGenerator.GenerateCommands(new ParametricCraftRequest
        {
            Shape = CraftOutlineShape.Circle,
            WidthMm = 45,
            Text = "AKIO",
            IncludeKeyringHole = true,
            HoleDiameterMm = 4.0,
            GridCols = 2,
            GridRows = 1
        });
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(craftCmds, "Chaveiro");
        Assert.True(doc.DrawingBounds.Width > 80);

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Contour, MarginMm = 2.0 });
        Assert.True(doc.HasCutAround);
        Assert.True(doc.CutAroundPolygon.Count >= 4);

        var framing = FramingGenerator.GenerateFramingGCode(doc, FramingMode.RubberBand, 2000, 999, 1000, 1);
        Assert.Contains("M3 S50", framing); // Clamped safely to <= 5% of 1000 = 50

        // Circle CutAround + RubberBand framing must follow the CutAroundPolygon closely
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Circle, MarginMm = 1.0 });
        var circleFraming = FramingGenerator.GenerateFramingGCode(doc, FramingMode.RubberBand, 2000, 10, 1000, 1);
        Assert.True(circleFraming.Split('\n').Length > 50);

        var jig = KeychainJigGenerator.GenerateGCode(new KeychainJigRequest { GridCols = 2, GridRows = 2 });
        Assert.Contains("G1", jig);

        var grid = MaterialTestGenerator.GenerateTestGridGCode(new MaterialTestRequest { Columns = 3, Rows = 3, Title = "MDF" });
        Assert.Contains("Material Test", grid);
        Assert.Contains("G1", MaterialTestGenerator.GenerateCuttingTestGCode(100, 400, 3, 90, 1));
        Assert.Contains("G1", MaterialTestGenerator.GenerateShakeTestGCode());
    }

    [Fact]
    public void FramingGenerator_AfterTranslate_EmitsM5BeforeG0_AndStartsAtNearestVertex_StrictlyAtNewBounds()
    {
        var cmds = ParametricCraftGenerator.GenerateCommands(new ParametricCraftRequest
        {
            Shape = CraftOutlineShape.Circle,
            WidthMm = 50,
            Text = "TEST",
            IncludeKeyringHole = false,
            GridCols = 1,
            GridRows = 1
        });
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(cmds, "CircleTest");
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Circle, MarginMm = 2.0 });

        doc.Translate(60.0, 110.0);
        var movedBounds = doc.DrawingBounds;

        // Place laser right next to the left-most side of the moved circle so nearest vertex is near MinX
        double startX = movedBounds.MinX - 5.0;
        double startY = movedBounds.CenterY;
        var gcode = FramingGenerator.GenerateFramingGCode(
            doc, FramingMode.RubberBand, 3000, 15, 1000, loops: 1, startFromX: startX, startFromY: startY);

        var lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int idxM5 = Array.FindIndex(lines, l => l == "M5 S0");
        int idxG0 = Array.FindIndex(lines, l => l.StartsWith("G0 "));
        Assert.True(idxM5 >= 0 && idxG0 > idxM5, "M5 S0 must be emitted before initial G0 rapid move.");

        var g1Lines = lines.Where(l => l.StartsWith("G1 ")).ToList();
        Assert.InRange(g1Lines.Count, 4, 49);

        var motionCmds = lines
            .Where(l => l.StartsWith("G0 ") || l.StartsWith("G1 "))
            .Select(l => GCodeParser.ParseLine(l))
            .Where(c => c != null)
            .ToList();

        Assert.All(motionCmds, c =>
        {
            Assert.NotNull(c!.X);
            Assert.NotNull(c.Y);
            Assert.InRange(c.X!.Value, movedBounds.MinX - 0.1, movedBounds.MaxX + 0.1);
            Assert.InRange(c.Y!.Value, movedBounds.MinY - 0.1, movedBounds.MaxY + 0.1);
        });

        // First G0 vertex should be closer to (startX, startY) than the circle center
        var firstG0 = motionCmds[0]!;
        double distFirst = Math.Sqrt(Math.Pow(firstG0.X!.Value - startX, 2) + Math.Pow(firstG0.Y!.Value - startY, 2));
        double distCenter = Math.Sqrt(Math.Pow(movedBounds.CenterX - startX, 2) + Math.Pow(movedBounds.CenterY - startY, 2));
        Assert.True(distFirst < distCenter, "First framing point should be the closest perimeter vertex to the laser head.");
    }

    [Fact]
    public void CutAround_Contour_ShouldFollowConcaveSilhouette_ExcludingEmptyRecess()
    {
        var gcodeLines = new List<string> { "G90", "G21", "F3000" };
        for (double y = 0; y <= 60.0; y += 0.5)
        {
            double maxX = y <= 15.0 ? 60.0 : 15.0;
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X0 Y{0:0.##}", y));
            gcodeLines.Add("M4 S500");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", maxX, y));
            gcodeLines.Add("M5 S0");
        }

        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcodeLines), "LShapeLogo");

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 0
        });

        Assert.True(doc.HasCutAround);
        Assert.True(doc.CutAroundPolygon.Count >= 6);

        var hull = FramingGenerator.ComputeConvexHull(doc.GetEngravingBurningPointsSample(12000));
        double contourArea = Math.Abs(SignedArea(doc.CutAroundPolygon));
        double hullArea = Math.Abs(SignedArea(hull));
        Assert.True(contourArea < hullArea * 0.78, $"Expected concave contour area ({contourArea:0.1}) < 78% of convex hull ({hullArea:0.1}).");

        Assert.False(PointInPolygon(42.0, 42.0, doc.CutAroundPolygon), "Empty concave pocket (42, 42) must be outside the contour.");
        Assert.True(PointInPolygon(7.5, 50.0, doc.CutAroundPolygon));
        Assert.True(PointInPolygon(7.5, 7.5, doc.CutAroundPolygon));
        Assert.True(PointInPolygon(50.0, 7.5, doc.CutAroundPolygon));

        // With 2mm outward margin, bounds expand by ~2mm while keeping the empty recess outside
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 2.0
        });

        double cMinX = doc.CutAroundPolygon.Min(p => p.X);
        double cMaxX = doc.CutAroundPolygon.Max(p => p.X);
        double cMinY = doc.CutAroundPolygon.Min(p => p.Y);
        double cMaxY = doc.CutAroundPolygon.Max(p => p.Y);
        Assert.True(cMinX <= -1.3 && cMaxX >= 61.3 && cMinY <= -1.3 && cMaxY >= 61.3,
            $"Expected ~2mm margin expansion around [0..60], got X[{cMinX:0.##}..{cMaxX:0.##}] Y[{cMinY:0.##}..{cMaxY:0.##}]");
        Assert.False(PointInPolygon(45.0, 45.0, doc.CutAroundPolygon), "Recess (45, 45) should remain outside even with 2mm margin.");
    }

    private static double SignedArea(IReadOnlyList<(double X, double Y)> poly)
    {
        double area = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            area += (a.X * b.Y) - (b.X * a.Y);
        }
        return area * 0.5;
    }

    private static bool PointInPolygon(double px, double py, IReadOnlyList<(double X, double Y)> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            double xi = poly[i].X, yi = poly[i].Y;
            double xj = poly[j].X, yj = poly[j].Y;
            bool intersect = ((yi > py) != (yj > py)) &&
                             (px < (xj - xi) * (py - yi) / ((yj - yi) == 0 ? 1e-12 : (yj - yi)) + xi);
            if (intersect) inside = !inside;
        }
        return inside;
    }
}
