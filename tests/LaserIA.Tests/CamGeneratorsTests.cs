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

    [Fact]
    public void RasterGenerator_Vectorize_ShouldHonorSpeed_AndDeepReliefShouldEmitMultiPassCrossHatchAndZStep()
    {
        var png = CreateTestImagePng();

        // Vectorize must honor SpeedMmMin instead of overriding with VectorBorderSpeedMmMin (1200)
        var vecRes = RasterGCodeGenerator.Generate(png, new RasterJobRequest
        {
            Tool = RasterToolMode.Vectorize,
            WidthMm = 40,
            QualityLinesPerMm = 3,
            SpeedMmMin = 1850,
            VectorBorderSpeedMmMin = 1200,
            MaxPowerPct = 60
        });
        Assert.Contains("F1850", vecRes.GCode);
        Assert.DoesNotContain("F1200", vecRes.GCode);

        // Deep relief ("baixo relevo"): 3 passes, CrossHatch=true, ZStep=0.5, AirAssist=true
        var reliefRes = RasterGCodeGenerator.Generate(png, new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 30,
            QualityLinesPerMm = 2,
            SpeedMmMin = 1100,
            MaxPowerPct = 90,
            Passes = 3,
            CrossHatch = true,
            ZStepMm = 0.5,
            AirAssist = true
        });
        Assert.Contains("M8", reliefRes.GCode);
        Assert.Contains("M9", reliefRes.GCode);
        Assert.Contains("G0 Z-0.5", reliefRes.GCode);
        Assert.Contains("G0 Z-1", reliefRes.GCode);
        Assert.Contains("G0 Z0", reliefRes.GCode);
        Assert.Contains("G1 Y", reliefRes.GCode); // Vertical cross-hatch pass 2
        Assert.Contains("F1100", reliefRes.GCode);
    }

    [Fact]
    public void CutAround_Contour_ShouldCutSeparatedPiecesIndividually_AndUniteWhenSeparatePartsFalse()
    {
        // Build 4 vertically separated rectangular blocks simulating 4 kanji with clear white gaps
        var gcodeLines = new List<string> { "G90", "G21", "F3000" };
        for (int idx = 0; idx < 4; idx++)
        {
            double yBase = idx * 24.0;
            for (double y = yBase; y <= yBase + 14.0; y += 0.5)
            {
                gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X10 Y{0:0.##}", y));
                gcodeLines.Add("M4 S600");
                gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X26 Y{0:0.##}", y));
                gcodeLines.Add("M5 S0");
            }
        }

        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcodeLines), "FourKanji");

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 1.5,
            SeparateParts = true,
            Passes = 1
        });

        Assert.True(doc.HasCutAround);
        Assert.Equal(4, doc.CutAroundPolygons.Count);

        int m3Count = doc.CutAroundCommands.Count(c => c.M == 3);
        int m5Count = doc.CutAroundCommands.Count(c => c.M == 5);
        Assert.Equal(4, m3Count);
        Assert.True(m5Count >= 4);

        // When SeparateParts is false, all 4 blocks must be bridged into a single cut contour
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 1.5,
            SeparateParts = false,
            Passes = 1
        });

        Assert.Single(doc.CutAroundPolygons);
        Assert.Equal(1, doc.CutAroundCommands.Count(c => c.M == 3));
    }

    [Fact]
    public void RasterGenerator_AutoTrimAndHeightOnly_ShouldMatchExactPhysicalDimensions()
    {
        // Wide 160x80 white canvas with a narrow centered 20x60 dark bar (simulating vertical kanji on a 16:9 image)
        using var img = new Image<Rgba32>(160, 80, Color.White);
        for (int y = 10; y < 70; y++)
            for (int x = 70; x < 90; x++)
                img[x, y] = new Rgba32(15, 15, 15, 255);
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);

        // Request height = 100mm (10cm), width = 0 (proportional)
        var res = RasterGCodeGenerator.Generate(ms.ToArray(), new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 0,
            HeightMm = 100,
            QualityLinesPerMm = 2,
            SpeedMmMin = 2500,
            MaxPowerPct = 50,
            PhotoOptions = new PhotoStudioOptions { AutoTrimMargins = true }
        });

        var doc = new GCodeDocument();
        doc.LoadFromText(res.GCode, "AutoTrimKanji");

        Assert.InRange(doc.DrawingBounds.Height, 98.5, 101.5);
        // Trimmed dark bar is ~22x62 (1px pad each side), so width at 100mm height is ~35mm (NOT 200mm and NOT shrunk)
        Assert.InRange(doc.DrawingBounds.Width, 28.0, 42.0);
    }

    [Fact]
    public void RasterGenerator_GrayscaleAndCrossHatch_ShouldNeverBurnAcrossWhiteVoidAfterFaintEdgePixel()
    {
        // Pure-white 64x64 image with two separated dark bars and pale anti-aliased edge pixels (lum=249)
        // bordering the empty middle void — triggers sVal <= maxS/40 if burning/white runs are erroneously merged.
        using var img = new Image<Rgba32>(64, 64, Color.White);
        for (int x = 8; x < 56; x++)
        {
            for (int y = 6; y <= 14; y++) img[x, y] = new Rgba32(20, 20, 20, 255);
            img[x, 15] = new Rgba32(249, 249, 249, 255); // faint edge pixel next to white void

            img[x, 49] = new Rgba32(249, 249, 249, 255); // faint edge pixel next to white void
            for (int y = 50; y <= 58; y++) img[x, y] = new Rgba32(20, 20, 20, 255);
        }
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);

        var res = RasterGCodeGenerator.Generate(ms.ToArray(), new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 48,
            HeightMm = 54,
            QualityLinesPerMm = 2,
            SpeedMmMin = 2000,
            MaxPowerPct = 90,
            MaxPwm = 1000,
            Passes = 2,
            CrossHatch = true,
            PhotoOptions = new PhotoStudioOptions { AutoTrimMargins = true, WhiteClip = 250 }
        });

        var doc = new GCodeDocument();
        doc.LoadFromText(res.GCode, "WhiteVoidTest");

        double midY = doc.DrawingBounds.CenterY;
        bool crossesVoid = doc.Segments.Any(s =>
            s.Kind == SegmentKind.Engrave &&
            Math.Min(s.Y1, s.Y2) <= midY + 5.0 &&
            Math.Max(s.Y1, s.Y2) >= midY - 5.0);
        Assert.False(crossesVoid, "No engraving segment may burn across the empty white void.");

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 0,
            SeparateParts = true
        });
        Assert.Equal(2, doc.CutAroundPolygons.Count);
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
