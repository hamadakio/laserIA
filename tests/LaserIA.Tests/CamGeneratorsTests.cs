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
}
