using System.Globalization;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class CamGeneratorsTests
{
    private static byte[] CreateTestImagePng()
    {
        using var img = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque);
        img.Erase(SKColors.White);
        for (int y = 16; y < 48; y++)
            for (int x = 16; x < 48; x++)
                if (x < 24 || y > 40) // L-shape stroke for clean skeleton & contour testing
                    img.SetPixel(x, y, new SKColor(20, 20, 20, 255));
        using var skImg = SKImage.FromBitmap(img);
        using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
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
        using var img = new SKBitmap(160, 80, SKColorType.Bgra8888, SKAlphaType.Opaque);
        img.Erase(SKColors.White);
        for (int y = 10; y < 70; y++)
            for (int x = 70; x < 90; x++)
                img.SetPixel(x, y, new SKColor(15, 15, 15, 255));
        using var skImg = SKImage.FromBitmap(img);
        using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());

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
        using var img = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque);
        img.Erase(SKColors.White);
        for (int x = 8; x < 56; x++)
        {
            for (int y = 6; y <= 14; y++) img.SetPixel(x, y, new SKColor(20, 20, 20, 255));
            img.SetPixel(x, 15, new SKColor(249, 249, 249, 255)); // faint edge pixel next to white void

            img.SetPixel(x, 49, new SKColor(249, 249, 249, 255)); // faint edge pixel next to white void
            for (int y = 50; y <= 58; y++) img.SetPixel(x, y, new SKColor(20, 20, 20, 255));
        }
        using var skImg = SKImage.FromBitmap(img);
        using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());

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

    [Fact]
    public void GCodeDocument_ResizeToDimensions_KeepAspectVsUnlocked_AndRotate_ShouldWork()
    {
        var lines = new[]
        {
            "G90", "G21", "F1000",
            "G0 X10 Y10", "M3 S500",
            "G1 X60 Y10", "G1 X60 Y35", "G1 X10 Y35", "G1 X10 Y10",
            "M5 S0"
        };
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(lines), "Rect50x25");
        Assert.Equal(50, doc.DrawingBounds.Width, 1);
        Assert.Equal(25, doc.DrawingBounds.Height, 1);

        // Keep aspect ratio: width 100 => height automatically 50
        doc.ResizeToDimensions(100, null, keepAspectRatio: true);
        Assert.Equal(100, doc.DrawingBounds.Width, 1);
        Assert.Equal(50, doc.DrawingBounds.Height, 1);

        // Unlock aspect ratio: width 100, height 40 independently
        doc.ResizeToDimensions(100, 40, keepAspectRatio: false);
        Assert.Equal(100, doc.DrawingBounds.Width, 1);
        Assert.Equal(40, doc.DrawingBounds.Height, 1);

        // Rotate 90 deg swaps width and height
        doc.RotateDegrees(90);
        Assert.Equal(40, doc.DrawingBounds.Width, 1);
        Assert.Equal(100, doc.DrawingBounds.Height, 1);
    }

    [Fact]
    public void CutAround_Contour_ShouldDetectInnerSlotsFirst_AndKeepTightZeroMarginAfterScale()
    {
        // Build a line-art plaque (100x60 mm) with an outer border, floating center strokes ("2026"-like),
        // and 2 isolated closed vertical rectangular slots (3.2x18 mm each) inside the plaque.
        var gcodeLines = new List<string> { "G90", "G21", "F3000" };
        void AddRect(double x0, double y0, double x1, double y1)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y0));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M5 S0");
        }

        // Outer plaque border 0..100 x 0..60
        AddRect(0, 0, 100, 60);
        // Floating engraved center artwork inside the empty plaque interior (hatched strokes simulating "2026",
        // plus an open/curved glyph — must NOT make the whole background or the artwork an inner cut)
        for (double y = 24; y <= 36; y += 0.6)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X38 Y{0:0.##}", y));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X46 Y{0:0.##}", y));
            gcodeLines.Add("M5 S0");

            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X52 Y{0:0.##}", y));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X60 Y{0:0.##}", y));
            gcodeLines.Add("M5 S0");
        }
        // Two vertical interlocking mortise slots (3.2 x 18 mm each)
        AddRect(20, 21, 23.2, 39);
        AddRect(76.8, 21, 80, 39);

        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcodeLines), "Plaque2026");

        var cfg = new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            IncludeInnerCuts = true
            // MarginMm defaults to 0.0
        };
        CutAroundGenerator.ApplyToDocument(doc, cfg);

        Assert.True(doc.HasCutAround);
        Assert.Equal(2, doc.CutAroundInnerCount);
        Assert.Equal(3, doc.CutAroundPolygons.Count);

        var gcode = doc.ExportGCodeText();
        int idxInner1 = gcode.IndexOf("; --- Corte Interno 1/2 ---", StringComparison.Ordinal);
        int idxInner2 = gcode.IndexOf("; --- Corte Interno 2/2 ---", StringComparison.Ordinal);
        int idxOuter1 = gcode.IndexOf("; --- Peça Externa 1/1 ---", StringComparison.Ordinal);
        Assert.True(idxInner1 >= 0 && idxInner2 > idxInner1 && idxOuter1 > idxInner2,
            $"Inner cutouts must be emitted before outer contour. inner1={idxInner1}, inner2={idxInner2}, outer1={idxOuter1}");

        // Outer polygon sits tightly within <= 0.6 mm of the plaque edges (0..100, 0..60)
        var outer = doc.CutAroundPolygons[doc.CutAroundInnerCount];
        Assert.InRange(outer.Min(p => p.X), -0.6, 0.3);
        Assert.InRange(outer.Max(p => p.X), 99.7, 100.6);
        Assert.InRange(outer.Min(p => p.Y), -0.6, 0.3);
        Assert.InRange(outer.Max(p => p.Y), 59.7, 60.6);

        // Scaling 2x via WorkspaceStateService must recompute CutAround so MarginMm=1.0 stays ~1.0 mm (not 2.0 mm!)
        var settings = new LaserIA.Core.Settings.AppSettings();
        var mc = new LaserIA.Machine.Controller.MachineController();
        var cam = new LaserIA.Camera.CameraStateService(settings);
        var ws = new LaserIA.Server.Services.WorkspaceStateService(settings, mc, cam);
        ws.LoadGeneratedCommands(GCodeParser.ParseLines(gcodeLines), "Plaque2026");
        ws.ApplyCutAround(new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Contour, MarginMm = 1.0, IncludeInnerCuts = true });

        ws.PositionOrTransformJob(
            moveToX: null, moveToY: null,
            centerOnBed: false, resetToOrigin: false,
            translateDx: null, translateDy: null,
            rotateDeg: null, scaleFactor: null,
            targetWidthMm: 200.0, targetHeightMm: null, keepAspectRatio: true);

        var scaledEng = ws.Document.EngravingBounds;
        var scaledOuter = ws.Document.CutAroundPolygons[ws.Document.CutAroundInnerCount];
        double leftGap = scaledEng.MinX - scaledOuter.Min(p => p.X);
        double rightGap = scaledOuter.Max(p => p.X) - scaledEng.MaxX;
        Assert.InRange(leftGap, 0.5, 1.6);
        Assert.InRange(rightGap, 0.5, 1.6);
    }

    [Fact]
    public void QuickPrompts_ShouldSeedDefaults_AndPersistEditsAndAdditions()
    {
        var tmpPath = Path.Combine(Path.GetTempPath(), $"laseria_qp_{Guid.NewGuid():N}.json");
        try
        {
            var fresh = LaserIA.Core.Settings.AppSettings.Load(tmpPath);
            Assert.Equal(4, fresh.QuickPrompts.Count);

            fresh.QuickPrompts[0].Title = "Chaveiro editado";
            fresh.QuickPrompts[0].Prompt = "Crie um chaveiro de 50mm com margem 0mm";
            fresh.QuickPrompts.Add(new LaserIA.Core.Settings.QuickPromptItem
            {
                Id = "custom1",
                Title = "Corte MDF 3mm",
                Prompt = "Vectorize M3 150 mm/min 98%",
                Icon = "bolt"
            });
            fresh.Save(tmpPath);

            var reloaded = LaserIA.Core.Settings.AppSettings.Load(tmpPath);
            Assert.Equal(5, reloaded.QuickPrompts.Count);
            Assert.Equal("Chaveiro editado", reloaded.QuickPrompts[0].Title);
            Assert.Equal("Crie um chaveiro de 50mm com margem 0mm", reloaded.QuickPrompts[0].Prompt);
            Assert.Equal("custom1", reloaded.QuickPrompts[4].Id);
            Assert.Equal("bolt", reloaded.QuickPrompts[4].Icon);
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void CutAround_Contour_ShouldDetectNarrowSlotsAt80mmScale_AndSupportManualInnerCuts()
    {
        // Simulate the user's 80x24.7 mm plaque layout with two narrow vertical interlocking slots (0.8 x 7.5 mm)
        var gcodeLines = new List<string> { "G90", "G21", "F3000" };
        void AddRect(double x0, double y0, double x1, double y1)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y0));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M5 S0");
        }

        // Plaque border (0..37 x 0..24.7) plus a second separate piece to reach 80 mm total job width
        AddRect(0, 0, 37, 24.7);
        for (double y = 9; y <= 15.5; y += 0.4)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X13 Y{0:0.##}", y));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X24 Y{0:0.##}", y));
            gcodeLines.Add("M5 S0");
        }
        // Two narrow vertical interlocking slots inside the plaque
        AddRect(8.2, 8.6, 9.0, 16.1);
        AddRect(28.0, 8.6, 28.8, 16.1);
        // Right-hand solid piece spanning to X=80 mm
        AddRect(45, 0, 80, 24.7);

        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcodeLines), "Plaque80mm");

        var cfg = new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            IncludeInnerCuts = true
            // Defaults: MarginMm = 0, MinInnerCutAreaMm2 = 0 (Auto)
        };
        CutAroundGenerator.ApplyToDocument(doc, cfg);

        Assert.True(doc.HasCutAround);
        Assert.Equal(2, doc.CutAroundInnerCount);
        Assert.Equal(4, doc.CutAroundPolygons.Count); // 2 inner slots + 2 outer pieces

        // Add a manual inner circle cutout via WorkspaceStateService and scale 2x
        var settings = new LaserIA.Core.Settings.AppSettings();
        var mc = new LaserIA.Machine.Controller.MachineController();
        var cam = new LaserIA.Camera.CameraStateService(settings);
        var ws = new LaserIA.Server.Services.WorkspaceStateService(settings, mc, cam);
        ws.LoadGeneratedCommands(GCodeParser.ParseLines(gcodeLines), "Plaque80mm");

        cfg.ManualInnerCuts.Add(new ManualInnerCut
        {
            Id = "hole1",
            Shape = InnerCutShape.Circle,
            NormX = 0.5,
            NormY = 0.85,
            NormWidth = 0.1,
            NormHeight = 0.15
        });
        ws.ApplyCutAround(cfg);
        Assert.Equal(3, ws.Document.CutAroundInnerCount);

        ws.PositionOrTransformJob(
            moveToX: null, moveToY: null,
            centerOnBed: false, resetToOrigin: false,
            translateDx: null, translateDy: null,
            rotateDeg: null, scaleFactor: null,
            targetWidthMm: 160.0, targetHeightMm: null, keepAspectRatio: true);

        Assert.Equal(3, ws.Document.CutAroundInnerCount);
        var gcode = ws.Document.ExportGCodeText();
        int idxInner = gcode.IndexOf("; --- Corte Interno 1/3 ---", StringComparison.Ordinal);
        int idxOuter = gcode.IndexOf("; --- Peça Externa 1/2 ---", StringComparison.Ordinal);
        Assert.True(idxInner >= 0 && idxOuter > idxInner, "Manual and auto inner cuts must remain BEFORE outer cuts after scaling.");

        var scaledEng = ws.Document.EngravingBounds;
        var anyInnerInside = ws.Document.CutAroundPolygons
            .Take(ws.Document.CutAroundInnerCount)
            .All(poly => poly.Min(p => p.X) >= scaledEng.MinX - 0.5 && poly.Max(p => p.X) <= scaledEng.MaxX + 0.5);
        Assert.True(anyInnerInside, "All scaled inner cuts must stay inside the scaled engraving bounds.");
    }

    [Fact]
    public void CutAround_DefaultConfig_ShouldNotAutoCutInteriorDetails_AndShouldSupportCandidatePolygonSelection()
    {
        var gcodeLines = new List<string> { "G90", "G21", "F3000" };
        void AddRect(double x0, double y0, double x1, double y1)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y0));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x1, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y1));
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.##} Y{1:0.##}", x0, y0));
            gcodeLines.Add("M5 S0");
        }

        AddRect(0, 0, 100, 60);
        for (double y = 24; y <= 36; y += 0.6)
        {
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G0 X38 Y{0:0.##}", y));
            gcodeLines.Add("M4 S600");
            gcodeLines.Add(string.Format(CultureInfo.InvariantCulture, "G1 X46 Y{0:0.##}", y));
            gcodeLines.Add("M5 S0");
        }
        AddRect(20, 21, 23.2, 39);
        AddRect(76.8, 21, 80, 39);

        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcodeLines), "PlaqueSelect");

        // Default config must NOT blindly auto-cut interior regions
        var defaultCfg = new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Contour };
        Assert.False(defaultCfg.IncludeInnerCuts);
        CutAroundGenerator.ApplyToDocument(doc, defaultCfg);
        Assert.Equal(0, doc.CutAroundInnerCount);
        Assert.Single(doc.CutAroundPolygons);

        // Candidate detection still surfaces both slots so the user can pick ONLY the one(s) they want
        var candidates = CutAroundGenerator.DetectInnerCutoutCandidates(doc);
        Assert.Equal(2, candidates.Count);

        var chosen = candidates[0];
        var bounds = doc.EngravingBounds;
        var normPts = new List<double>(chosen.Count * 2);
        foreach (var pt in chosen)
        {
            normPts.Add((pt.X - bounds.MinX) / bounds.Width);
            normPts.Add((pt.Y - bounds.MinY) / bounds.Height);
        }

        defaultCfg.ManualInnerCuts.Add(new ManualInnerCut
        {
            Id = "pick1",
            Shape = InnerCutShape.Polygon,
            NormX = (chosen.Average(p => p.X) - bounds.MinX) / bounds.Width,
            NormY = (chosen.Average(p => p.Y) - bounds.MinY) / bounds.Height,
            NormWidth = (chosen.Max(p => p.X) - chosen.Min(p => p.X)) / bounds.Width,
            NormHeight = (chosen.Max(p => p.Y) - chosen.Min(p => p.Y)) / bounds.Height,
            NormPoints = normPts
        });
        CutAroundGenerator.ApplyToDocument(doc, defaultCfg);

        Assert.Equal(1, doc.CutAroundInnerCount);
        Assert.Equal(2, doc.CutAroundPolygons.Count);
        var gcode = doc.ExportGCodeText();
        int idxInner = gcode.IndexOf("; --- Corte Interno 1/1 ---", StringComparison.Ordinal);
        int idxOuter = gcode.IndexOf("; --- Peça Externa 1/1 ---", StringComparison.Ordinal);
        Assert.True(idxInner >= 0 && idxOuter > idxInner);
    }

    [Fact]
    public void Workspace_ScalingRasterImage_ShouldRegenerateFullDensityScanlines()
    {
        var png = CreateTestImagePng();
        var settings = new LaserIA.Core.Settings.AppSettings();
        var mc = new LaserIA.Machine.Controller.MachineController();
        var cam = new LaserIA.Camera.CameraStateService(settings);
        var ws = new LaserIA.Server.Services.WorkspaceStateService(settings, mc, cam);

        ws.LoadActiveImage(png, "test.png", autoBuildInitialEngraving: false);
        ws.BuildImageEngraving(new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 40,
            QualityLinesPerMm = 4,
            SpeedMmMin = 3000,
            MaxPowerPct = 60
        }, preserveCutAround: false);

        int baseCountBefore = ws.Document.BaseCommands.Count;
        Assert.True(baseCountBefore > 20);

        ws.PositionOrTransformJob(
            moveToX: 15, moveToY: 20,
            centerOnBed: false, resetToOrigin: false,
            translateDx: null, translateDy: null,
            rotateDeg: null, scaleFactor: null,
            targetWidthMm: 120.0, targetHeightMm: null, keepAspectRatio: true);

        Assert.InRange(ws.Document.EngravingBounds.Width, 118.0, 122.0);
        Assert.InRange(ws.Document.EngravingBounds.MinX, 14.5, 15.5);
        Assert.InRange(ws.Document.EngravingBounds.MinY, 19.5, 20.5);
        Assert.True(ws.Document.BaseCommands.Count > baseCountBefore * 2,
            $"Expected regenerated raster to have > 2x commands after 3x scale (before={baseCountBefore}, after={ws.Document.BaseCommands.Count}).");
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
