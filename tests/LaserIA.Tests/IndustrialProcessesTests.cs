using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using Xunit;

namespace LaserIA.Tests;

public sealed class IndustrialProcessesTests
{
    [Fact]
    public void EmitClosedLoopAdvanced_LeadInOutAndOvercut_OuterVsInner()
    {
        // CCW square (0,0)-(20,0)-(20,20)-(0,20): outward normal of bottom edge is (0, -1)
        var square = new List<(double X, double Y)> { (0, 0), (20, 0), (20, 20), (0, 20) };

        var outerLines = new List<string>();
        VectorPathOptimizer.EmitClosedLoopAdvanced(
            outerLines.Add, square, 900, "M3",
            new VectorPathOptimizer.CutProcessOptions(LeadInMm: 2.0, LeadOutMm: 1.5, OvercutMm: 0.5, IsInnerContour: false));

        // Outer lead-in must start OUTSIDE at Y = -2
        Assert.Contains("G0 X0 Y-2 S0", outerLines);
        Assert.Contains("G1 X0.5 Y0", outerLines); // overcut past start (0,0) along bottom edge
        Assert.Contains("G1 X0.5 Y-1.5", outerLines); // lead-out into waste side

        var innerLines = new List<string>();
        VectorPathOptimizer.EmitClosedLoopAdvanced(
            innerLines.Add, square, 900, "M3",
            new VectorPathOptimizer.CutProcessOptions(LeadInMm: 2.0, IsInnerContour: true));

        // Inner hole lead-in must start INSIDE at Y = +2
        Assert.Contains("G0 X0 Y2 S0", innerLines);
    }

    [Fact]
    public void EmitClosedLoopAdvanced_PerforationMode_AlternatesCutAndGap()
    {
        var rect = QuickShapesGenerator.BuildRoundedRect(0, 0, 20, 10, 0);
        var lines = new List<string>();
        VectorPathOptimizer.EmitClosedLoopAdvanced(
            lines.Add, rect, 800, "M3",
            new VectorPathOptimizer.CutProcessOptions(PerforationCutMm: 3.0, PerforationGapMm: 2.0));

        int laserOffCount = lines.Count(l => l == "M5 S0");
        Assert.True(laserOffCount >= 6, $"Expected repeated perforation pauses, got {laserOffCount}.");
    }

    [Fact]
    public void CutAroundGenerator_DefocusZ_And_AirAssistM7()
    {
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "G0 X10 Y10 S0", "M3 S500", "G1 X30 Y10", "G1 X30 Y20", "M5 S0"
        }), "TestCut", 1000);

        var cfg = new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Rectangle,
            ZOffsetMm = 2.0,
            AirAssist = true,
            AirAssistLevel = AirAssistLevel.LowM7
        };
        CutAroundGenerator.ApplyToDocument(doc, cfg, 1000);
        var text = doc.ExportGCodeText();
        Assert.Contains("G0 Z2", text);
        Assert.Contains("G0 Z0", text);
        Assert.Contains("M7", text);
        Assert.Contains("M9", text);
    }

    [Fact]
    public void MaterialTestGenerator_DefocusSpeedMatrix_EmitsZOffsets()
    {
        string g = MaterialTestGenerator.GenerateDefocusSpeedMatrixGCode(new MaterialTestGenerator.DefocusTestRequest
        {
            Columns = 3,
            Rows = 3,
            MinSpeed = 500,
            MaxSpeed = 1500,
            MinZOffsetMm = 0.0,
            MaxZOffsetMm = 2.0,
            PowerPct = 80
        });

        Assert.Contains("G0 Z0", g);
        Assert.Contains("G0 Z1", g);
        Assert.Contains("G0 Z2", g);
        Assert.EndsWith("M5 S0", g.Trim());
    }

    [Fact]
    public void StampRampGenerator_GeneratesShoulderGradientAndPreview()
    {
        // White square in center (raised relief) surrounded by black background (carved)
        var img = new GrayscaleImage(40, 40);
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 40; x++)
                img[x, y] = (x >= 16 && x <= 24 && y >= 16 && y <= 24) ? (byte)255 : (byte)0;

        var res = StampRampGenerator.GenerateFromGrayscale(img, new StampRampRequest
        {
            WidthMm = 20,
            HeightMm = 20,
            QualityLinesPerMm = 2.0,
            RampWidthMm = 2.5,
            RampProfile = StampRampProfile.Parabolic,
            IncludeCutAround = true,
            Passes = 1
        });

        Assert.Contains("Stamp Ramp Mode", res.GCode);
        Assert.NotEmpty(res.PreviewPngBytes);
        Assert.Contains("M3 S", res.GCode); // CutAround border
        Assert.Contains("M4 S", res.GCode); // Graduated ramp burn
    }
}
