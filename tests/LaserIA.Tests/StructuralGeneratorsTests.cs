using System.Text;
using Clipper2Lib;
using LaserIA.Cam.Vector;
using Xunit;

namespace LaserIA.Tests;

public sealed class StructuralGeneratorsTests
{
    [Theory]
    [InlineData(BoxStyle.OpenTop, 5)]
    [InlineData(BoxStyle.ClosedLid, 6)]
    [InlineData(BoxStyle.SlidingLid, 6)]
    [InlineData(BoxStyle.HingedLid, 6)]
    [InlineData(BoxStyle.DisplayStand, 4)]
    public void BoxFingerJointGenerator_ProducesExpectedPanels(BoxStyle style, int expectedBasePanels)
    {
        var res = BoxFingerJointGenerator.Generate(new BoxGeneratorRequest
        {
            Style = style,
            InnerWidthMm = 80,
            InnerDepthMm = 60,
            InnerHeightMm = 40,
            MaterialThicknessMm = 2.85,
            KerfMm = 0.12,
            DividerCols = style == BoxStyle.DisplayStand ? 0 : 1,
            DividerRows = style == BoxStyle.DisplayStand ? 0 : 1
        });

        int expected = style == BoxStyle.DisplayStand ? expectedBasePanels : expectedBasePanels + 2;
        Assert.Equal(expected, res.PanelCount);
        Assert.Contains("Finger-Joint", res.GCode);
    }

    [Theory]
    [InlineData(LivingHingePattern.StraightInterleaved)]
    [InlineData(LivingHingePattern.Wave)]
    [InlineData(LivingHingePattern.DiamondLattice)]
    public void LivingHingeGenerator_CalculatesMinRadiusAndWarning(LivingHingePattern pattern)
    {
        var res = LivingHingeGenerator.Generate(new LivingHingeRequest
        {
            Pattern = pattern,
            WidthMm = 60,
            HeightMm = 50,
            MaterialThicknessMm = 3.0,
            MaterialKind = "Acrylic",
            TargetBendRadiusMm = 5.0 // intentionally too tight
        });

        Assert.True(res.MinBendRadiusMm > 5.0);
        Assert.False(res.IsBendRadiusSafe);
        Assert.NotNull(res.WarningMessage);
        Assert.True(res.CutSegmentCount > 10);
    }

    [Fact]
    public void PuzzleAndMandalaGenerator_ProducesValidGCode()
    {
        string puzzle = PuzzleAndMandalaGenerator.GenerateJigsawGCode(new JigsawRequest { Rows = 3, Cols = 4, WidthMm = 80, HeightMm = 60 });
        Assert.Contains("4x3 = 12 peças", puzzle);
        Assert.Contains("G1 X", puzzle);

        string pins = PuzzleAndMandalaGenerator.GenerateMandalaPinHolesGCode(new MandalaPinRequest { PinCount = 3, PinDiameterMm = 3.0 });
        Assert.Contains("3 furos", pins);
    }

    [Fact]
    public void InlayGenerator_MaleIsLargerThanFemaleWithKerf()
    {
        var square = QuickShapesGenerator.BuildRoundedRect(10, 10, 30, 30, 0);
        var res = InlayGenerator.Generate(new InlayRequest
        {
            Polygons = new() { square },
            KerfMm = 0.4,
            ToleranceMm = 0.05,
            MirrorMaleInsert = true
        });

        double Area(List<(double X, double Y)> poly)
        {
            var p = new Path64(poly.Select(pt => new Point64((long)(pt.X * 1000), (long)(pt.Y * 1000))));
            return Math.Abs(Clipper.Area(p)) / 1_000_000.0;
        }

        double femaleArea = Area(res.FemalePolygons[0]);
        double maleArea = Area(res.MalePolygons[0]);
        Assert.True(maleArea > femaleArea, $"Male insert ({maleArea:0.1}) must exceed female pocket ({femaleArea:0.1}) when kerf > 0.");
    }

    [Fact]
    public void StlObjSlicer_ParsesAsciiStlBinaryStlAndObj_StackedAndWaffle()
    {
        // Build unit cube 20x20x12 as OBJ
        string obj = @"
v 0 0 0
v 20 0 0
v 20 20 0
v 0 20 0
v 0 0 12
v 20 0 12
v 20 20 12
v 0 20 12
f 1 3 2
f 1 4 3
f 5 6 7
f 5 7 8
f 1 2 6
f 1 6 5
f 2 3 7
f 2 7 6
f 3 4 8
f 3 8 7
f 4 1 5
f 4 5 8";

        var objTris = StlObjSlicer.ParseObj(obj);
        Assert.Equal(12, objTris.Count);

        // Convert to binary STL and verify round-trip
        var bin = BuildBinaryStl(objTris);
        var binTris = StlObjSlicer.ParseStl(bin);
        Assert.Equal(12, binTris.Count);

        // ASCII STL round-trip
        var ascii = BuildAsciiStl(objTris);
        var asciiTris = StlObjSlicer.ParseStl(Encoding.UTF8.GetBytes(ascii));
        Assert.Equal(12, asciiTris.Count);

        var stacked = StlObjSlicer.SliceTriangles(objTris, new Slicer3DRequest { Mode = SliceMode.StackedLayers, MaterialThicknessMm = 3.0 });
        Assert.Equal(4, stacked.SliceCount);
        Assert.Contains("#01", stacked.SliceLabels);

        var waffle = StlObjSlicer.SliceTriangles(objTris, new Slicer3DRequest { Mode = SliceMode.WaffleGrid, MaterialThicknessMm = 3.0, WaffleCountX = 3, WaffleCountY = 3 });
        Assert.Equal(6, waffle.SliceCount);
        Assert.Contains("X1", waffle.SliceLabels);
        Assert.Contains("Y1", waffle.SliceLabels);
    }

    [Fact]
    public void TrueShapeNester_PacksWithoutOverlap()
    {
        var parts = Enumerable.Range(1, 6).Select(i =>
            new NestPart($"P{i}", QuickShapesGenerator.BuildRoundedRect(0, 0, 20 + i * 2, 15, 0))).ToList();

        var res = TrueShapeNester.Nest(new NestRequest
        {
            Parts = parts,
            SheetWidthMm = 120,
            SheetHeightMm = 120,
            SheetMarginMm = 4,
            PartSpacingMm = 2,
            RotationStepDeg = 90
        });

        Assert.Equal(6, res.Placements.Count);
        Assert.True(res.UtilizationPercent > 5.0);

        // Verify zero pairwise overlap on same sheet
        for (int i = 0; i < res.Placements.Count; i++)
        {
            for (int j = i + 1; j < res.Placements.Count; j++)
            {
                if (res.Placements[i].SheetIndex != res.Placements[j].SheetIndex) continue;
                var a = new Path64(res.Placements[i].TransformedOuter.Select(p => new Point64((long)(p.X * 1000), (long)(p.Y * 1000))));
                var b = new Path64(res.Placements[j].TransformedOuter.Select(p => new Point64((long)(p.X * 1000), (long)(p.Y * 1000))));
                var inter = Clipper.Intersect(new Paths64 { a }, new Paths64 { b }, FillRule.NonZero);
                double overlapArea = inter.Sum(p => Math.Abs(Clipper.Area(p)));
                Assert.True(overlapArea < 1e4, $"Parts {i} and {j} overlapped!");
            }
        }
    }

    [Fact]
    public void BatchCodeGenerator_And_CsvJigIntegration()
    {
        string pix = BatchCodeGenerator.BuildPixPayload("11999999999", "LOJA TESTE", "SAO PAULO", 15.50m);
        Assert.StartsWith("000201", pix);
        Assert.Contains("br.gov.bcb.pix", pix);
        Assert.Contains("6304", pix);

        string wifi = BatchCodeGenerator.BuildWifiPayload("Oficina", "senha123", "WPA");
        Assert.StartsWith("WIFI:T:WPA;S:Oficina;P:senha123;", wifi);

        Assert.Equal("SN-0005", BatchCodeGenerator.FormatSerial("SN-", 1, 4, 4));

        string qrG = BatchCodeGenerator.GenerateVectorQrGCode(pix, 10, 10, 30);
        Assert.Contains("Vector QR Code", qrG);

        string bcG = BatchCodeGenerator.GenerateCode128BarcodeGCode("LASER123", 10, 10, 40, 18);
        Assert.Contains("Code 128B", bcG);

        string csv = "slot;texto;qr;barcode\n1;Joao;https://ex.com/1;0001\n2;Maria;https://ex.com/2;0002";
        var parsed = KeychainJigGenerator.ParseBatchCsv(csv);
        Assert.Equal(2, parsed.ParsedRows);
        Assert.Equal("https://ex.com/1", parsed.SlotQrCodes![0]);
        Assert.Equal("0002", parsed.SlotBarcodes![1]);
    }

    private static byte[] BuildBinaryStl(List<StlObjSlicer.Tri> tris)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(new byte[80]);
        bw.Write((uint)tris.Count);
        foreach (var t in tris)
        {
            bw.Write(0f); bw.Write(0f); bw.Write(0f);
            foreach (var v in new[] { t.A, t.B, t.C })
            {
                bw.Write((float)v.X); bw.Write((float)v.Y); bw.Write((float)v.Z);
            }
            bw.Write((ushort)0);
        }
        return ms.ToArray();
    }

    private static string BuildAsciiStl(List<StlObjSlicer.Tri> tris)
    {
        var sb = new StringBuilder();
        sb.AppendLine("solid cube");
        foreach (var t in tris)
        {
            sb.AppendLine("facet normal 0 0 0");
            sb.AppendLine("  outer loop");
            foreach (var v in new[] { t.A, t.B, t.C })
                sb.AppendLine($"    vertex {v.X} {v.Y} {v.Z}");
            sb.AppendLine("  endloop");
            sb.AppendLine("endfacet");
        }
        sb.AppendLine("endsolid cube");
        return sb.ToString();
    }
}
