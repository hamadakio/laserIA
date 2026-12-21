using System.Net;
using System.Text;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Settings;
using LaserIA.Machine.Transports;
using Xunit;

namespace LaserIA.Tests;

public sealed class Esp32HybridOrchestratorTests
{
    private sealed class MockEsp32Handler : HttpMessageHandler
    {
        public string? LastMethod { get; private set; }
        public string? LastPath { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastMethod = request.Method.Method;
            LastPath = request.RequestUri?.PathAndQuery;
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;

            string json = LastPath?.Contains("/upload") == true && LastMethod == "GET"
                ? "{\"files\":[{\"name\":\"teste.nc\",\"size\":\"12 KB\"}]}"
                : "OK";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task Esp32SdCardClient_ListUploadAndRun_AndWeightEvaluator()
    {
        var handler = new MockEsp32Handler();
        var client = new Esp32SdCardClient(handler);

        var files = await client.ListFilesAsync("192.168.1.50", 80);
        Assert.Single(files);
        Assert.Equal("teste.nc", files[0].Name);

        var (upOk, _) = await client.UploadGCodeAsync("192.168.1.50", 80, "meu job.nc", "G90\nG21\nM5 S0");
        Assert.True(upOk);
        Assert.Equal("POST", handler.LastMethod);
        Assert.Contains("/upload", handler.LastPath);

        var (runOk, _) = await client.StartSdFileAsync("192.168.1.50", 80, "meu_job.nc");
        Assert.True(runOk);
        Assert.Contains("ESP220", Uri.UnescapeDataString(handler.LastPath ?? ""));

        var smallDoc = new GCodeDocument();
        smallDoc.LoadBaseCommands(GCodeParser.ParseLines(new[] { "G90", "G21", "G0 X1 Y1" }), "Small");
        var mp = new MachineProfile { SdAutoSuggestMinLines = 2 };
        var rec = Esp32SdCardClient.EvaluateJobWeight(smallDoc, mp);
        Assert.True(rec.RecommendSd);
    }

    [Fact]
    public void MaterialTestGenerator_MicroCalibrationMatrix_FitsInRequestedCorner()
    {
        string bl = MaterialTestGenerator.GenerateMicroCalibrationMatrixGCode(new MaterialTestGenerator.MicroCalibrationRequest
        {
            Corner = "BottomLeft", BedWidthMm = 300, BedHeightMm = 300, GridSize = 3, TotalSizeMm = 30
        });
        var docBl = new GCodeDocument();
        docBl.LoadBaseCommands(GCodeParser.ParseLines(bl.Split('\n')), "MicroBL");
        Assert.True(docBl.DrawingBounds.MaxX <= 40.0);
        Assert.True(docBl.DrawingBounds.MaxY <= 40.0);

        string tr = MaterialTestGenerator.GenerateMicroCalibrationMatrixGCode(new MaterialTestGenerator.MicroCalibrationRequest
        {
            Corner = "TopRight", BedWidthMm = 300, BedHeightMm = 300, GridSize = 3, TotalSizeMm = 30
        });
        var docTr = new GCodeDocument();
        docTr.LoadBaseCommands(GCodeParser.ParseLines(tr.Split('\n')), "MicroTR");
        Assert.True(docTr.DrawingBounds.MinX >= 255.0);
        Assert.True(docTr.DrawingBounds.MinY >= 255.0);
    }

    [Fact]
    public void LaserAiAgent_HybridRouting_ChoosesLocalForShortText_CloudForVision()
    {
        var g = new GeminiSettings { EnableHybridLocalCloudRouting = true, HybridLocalProvider = AiProviderKind.Ollama };

        Assert.True(LaserAiAgent.ShouldUseLocalHybridRoute(g, "qual o status da mesa?", Array.Empty<GeminiMediaAttachment>()));
        Assert.False(LaserAiAgent.ShouldUseLocalHybridRoute(g, "analise a foto da câmera", Array.Empty<GeminiMediaAttachment>()));
        Assert.False(LaserAiAgent.ShouldUseLocalHybridRoute(g, "qual o status?", new[] { new GeminiMediaAttachment("image/jpeg", "abc") }));

        g.EnableHybridLocalCloudRouting = false;
        Assert.False(LaserAiAgent.ShouldUseLocalHybridRoute(g, "qual o status da mesa?", Array.Empty<GeminiMediaAttachment>()));
    }
}
