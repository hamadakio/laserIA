using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using Xunit;

namespace LaserIA.Tests;

public sealed class GCodeDocumentTests
{
    [Fact]
    public void ParseAndBounds_ShouldHandleLinesAndArcs()
    {
        var doc = new GCodeDocument();
        doc.LoadFromText("""
            G90
            G21
            G0 X10 Y10 S0
            M4 S600 F1200
            G1 X30 Y10
            G3 X30 Y30 I0 J10
            G1 X10 Y30
            G1 X10 Y10
            M5 S0
            """, "QuadradoComArco", 1000);

        Assert.True(doc.DrawingBounds.IsValid);
        Assert.Equal(10, doc.DrawingBounds.MinX, 1);
        Assert.Equal(40, doc.DrawingBounds.MaxX, 1); // arc bulges right by radius 10 from X30 -> X40
        Assert.Equal(10, doc.DrawingBounds.MinY, 1);
        Assert.Equal(30, doc.DrawingBounds.MaxY, 1);
        Assert.True(doc.EstimatedDuration.TotalSeconds > 0);
        Assert.True(doc.TotalLaserDistanceMm > 60);
    }

    [Fact]
    public void Transformations_ShouldCenterResetRotateAndScale()
    {
        var doc = new GCodeDocument();
        doc.LoadFromText("G90\nG0 X0 Y0 S0\nM3 S500 F1000\nG1 X20 Y0\nG1 X20 Y10\nG1 X0 Y10\nG1 X0 Y0\nM5", "Rect");

        doc.CenterOnBed(400, 400);
        Assert.Equal(200, doc.DrawingBounds.CenterX, 1);
        Assert.Equal(200, doc.DrawingBounds.CenterY, 1);

        doc.RotateDegrees(90);
        Assert.Equal(10, doc.DrawingBounds.Width, 1);
        Assert.Equal(20, doc.DrawingBounds.Height, 1);

        doc.ScaleUniform(2.0);
        Assert.Equal(20, doc.DrawingBounds.Width, 1);
        Assert.Equal(40, doc.DrawingBounds.Height, 1);

        doc.ResetToOrigin();
        Assert.Equal(0, doc.DrawingBounds.MinX, 1);
        Assert.Equal(0, doc.DrawingBounds.MinY, 1);
    }

    [Fact]
    public void CutAround_ShouldAlwaysExecuteAfterBaseEngraving()
    {
        var doc = new GCodeDocument();
        doc.LoadFromText("G90\nG0 X10 Y10 S0\nM4 S400 F3000\nG1 X50 Y50\nM5", "Engrave");

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.RoundedRectangle,
            MarginMm = 2.0,
            SpeedMmMin = 200,
            PowerPercent = 95,
            Passes = 1
        });

        Assert.True(doc.HasCutAround);
        int firstCutIdx = doc.Commands.ToList().FindIndex(c => c.StepKind == GCodeStepKind.CutAround);
        int lastEngraveIdx = doc.Commands.ToList().FindLastIndex(c => c.StepKind == GCodeStepKind.Engraving);
        Assert.True(firstCutIdx > lastEngraveIdx);
        Assert.Equal(44.0, doc.DrawingBounds.Width, 1);

        doc.ClearCutAround();
        Assert.False(doc.HasCutAround);
        Assert.Equal(40.0, doc.DrawingBounds.Width, 1);
    }

    [Fact]
    public void CircularCutAround_ShouldMatchExactDiameter_AndBeIdempotent()
    {
        var circlePts = QuickShapesGenerator.BuildCircle(50, 50, 20, 72);
        var sb = new System.Text.StringBuilder("G90\nG21\nF3000\n");
        QuickShapesGenerator.EmitLoop(sb, circlePts, 3000, 400, "M4");

        var doc = new GCodeDocument();
        doc.LoadFromText(sb.ToString(), "LogoCircular");
        Assert.Equal(40.0, doc.EngravingBounds.Width, 0.2);

        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Circle,
            MarginMm = 0.0
        });
        Assert.InRange(doc.DrawingBounds.Width, 39.8, 40.3);
        Assert.InRange(doc.DrawingBounds.Height, 39.8, 40.3);

        // Re-apply with 2mm margin twice -> must stay 44mm, never grow cumulatively
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Circle, MarginMm = 2.0 });
        CutAroundGenerator.ApplyToDocument(doc, new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Circle, MarginMm = 2.0 });
        Assert.Equal(40.0, doc.EngravingBounds.Width, 0.2);
        Assert.InRange(doc.DrawingBounds.Width, 43.7, 44.3);
    }
}
