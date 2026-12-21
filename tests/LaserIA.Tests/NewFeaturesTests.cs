using System.Net;
using System.Text;
using System.Text.Json;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class NewFeaturesTests
{
    [Fact]
    public async Task MachineController_ReturnToOriginOnComplete_AndLineTracking_ShouldWork()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);

        JobCompletionEvent? finished = null;
        var seenLines = new List<JobProgress>();
        mc.JobFinished += ev => finished = ev;
        mc.JobProgressUpdated += p => { if (p.IsRunning) seenLines.Add(p); };

        var lines = new[]
        {
            "G90",
            "G21",
            "G0 X40 Y30",
            "M3 S400 F6000",
            "G1 X60 Y30",
            "G1 X60 Y50",
            "M5 S0"
        };

        await mc.StartStreamingAsync(
            lines,
            StreamingMode.Buffered,
            CancellationToken.None,
            returnToOriginOnComplete: true,
            returnX: 0.0,
            returnY: 0.0,
            jobName: "Teste Retorno",
            estimatedDuration: TimeSpan.FromSeconds(2));

        var timeout = DateTime.UtcNow.AddSeconds(6);
        while ((mc.IsJobRunning || finished == null) && DateTime.UtcNow < timeout)
            await Task.Delay(40);

        Assert.NotNull(finished);
        Assert.Equal("Completed", finished!.Status);
        Assert.True(finished.ReturnedToOrigin);
        Assert.Equal("Teste Retorno", finished.JobName);
        Assert.Contains(seenLines, p => p.CurrentLineNumber > 0 && !string.IsNullOrEmpty(p.CurrentLineText));
        Assert.NotEmpty(mc.GetRecentJobLinesSnapshot());

        var settleTimeout = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < settleTimeout)
        {
            await mc.QueryStatusAsync();
            await Task.Delay(80);
            if (Math.Abs(mc.Telemetry.WorkX) < 1.0 && Math.Abs(mc.Telemetry.WorkY) < 1.0)
                break;
        }
        Assert.InRange(mc.Telemetry.WorkX, -1.0, 1.0);
        Assert.InRange(mc.Telemetry.WorkY, -1.0, 1.0);

        // Export with return-to-origin footer
        var doc = new GCodeDocument();
        doc.LoadFromText(string.Join('\n', lines), "ExportTest", 1000);
        var plainExport = doc.ExportGCodeText();
        var withReturnExport = doc.ExportGCodeText(true, 0, 0);
        Assert.DoesNotContain("G0 X0 Y0", plainExport);
        Assert.Contains("G0 X0 Y0", withReturnExport);
    }

    [Fact]
    public async Task MachineController_EmergencyStop_ShouldNotReturnToOrigin()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);

        JobCompletionEvent? finished = null;
        mc.JobFinished += ev => finished = ev;

        var longJob = new List<string> { "G90", "G0 X80 Y70", "M3 S200 F300" };
        for (int i = 0; i < 40; i++)
            longJob.Add($"G1 X{80 + (i % 2) * 10} Y{70 + i}");
        longJob.Add("M5 S0");

        await mc.StartStreamingAsync(
            longJob,
            StreamingMode.Buffered,
            CancellationToken.None,
            returnToOriginOnComplete: true,
            returnX: 0,
            returnY: 0,
            jobName: "LongJob");

        await Task.Delay(120);
        await mc.EmergencyStopAsync();

        var timeout = DateTime.UtcNow.AddSeconds(3);
        while (finished == null && DateTime.UtcNow < timeout)
            await Task.Delay(40);

        Assert.NotNull(finished);
        Assert.Equal("Cancelled", finished!.Status);
        Assert.False(finished.ReturnedToOrigin);
    }

    [Fact]
    public void KeychainJig_TwoStepWorkflow_AndLibraryPersistence_ShouldWork()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Jig_" + Guid.NewGuid().ToString("N"));
        try
        {
            var lib = new JigLibraryService(tmpDir);
            Assert.True(lib.GetAll().Count >= 2);

            var preset = new JigPreset
            {
                Name = "Meu Gabarito 45mm 3x2",
                Shape = JigShape.Circle,
                DiameterMm = 45.0,
                ClearanceMm = 0.4,
                GridCols = 3,
                GridRows = 2,
                SpacingXMm = 6.0,
                SpacingYMm = 8.0,
                OriginXMm = 10.0,
                OriginYMm = 10.0,
                HoleDiameterMm = 4.0,
                HoleMarginMm = 3.5,
                ShowSlotNumbers = true,
                IncludeAlignmentFrame = true,
                CutJigPockets = true
            };

            var saved = lib.Upsert(preset);
            var reloadedLib = new JigLibraryService(tmpDir);
            Assert.NotNull(reloadedLib.GetByIdOrName(saved.Id));

            var slots = KeychainJigGenerator.ComputeSlots(saved);
            Assert.Equal(6, slots.Count);
            // Safe engraving area must stay below the keyring hole at top of slot
            foreach (var s in slots)
                Assert.True(s.SafeY + s.SafeHeight < s.Y + s.Height - saved.HoleDiameterMm);

            var cutCmds = KeychainJigGenerator.GenerateJigCutCommands(saved, 1000);
            Assert.Contains(cutCmds, c => c.LayerId == "C01");
            Assert.Contains(cutCmds, c => c.LayerId == "C00");

            // Step 2: TextList batch on subset of slots
            var textReq = new JigBatchEngraveRequest
            {
                Jig = saved,
                SourceMode = JigBatchSourceMode.TextList,
                SlotTexts = new List<string> { "Ana", "Beto" },
                EnabledSlots = new List<int> { 1, 5 },
                PaddingMm = 2.0,
                SpeedMmMin = 2500,
                MaxPowerPct = 50
            };
            var textCmds = KeychainJigGenerator.GenerateBatchEngraveCommands(saved, textReq, null, 1000);
            Assert.Contains(textCmds, c => c.RawLine.Contains("Slot #1"));
            Assert.Contains(textCmds, c => c.RawLine.Contains("Slot #5"));
            Assert.DoesNotContain(textCmds, c => c.RawLine.Contains("Slot #2"));

            // Step 2: ActiveImage batch
            using var img = new SKBitmap(24, 24, SKColorType.Bgra8888, SKAlphaType.Opaque);
            img.Erase(SKColors.White);
            for (int y = 4; y < 20; y++)
                for (int x = 4; x < 20; x++)
                    img.SetPixel(x, y, new SKColor(20, 20, 20, 255));
            using var skImg = SKImage.FromBitmap(img);
            using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);

            var imgReq = new JigBatchEngraveRequest
            {
                Jig = saved,
                SourceMode = JigBatchSourceMode.ActiveImage,
                EnabledSlots = new List<int> { 2, 4 },
                QualityLinesPerMm = 2.0,
                SpeedMmMin = 3000,
                MaxPowerPct = 45
            };
            var imgCmds = KeychainJigGenerator.GenerateBatchEngraveCommands(saved, imgReq, data.ToArray(), 1000);
            Assert.Contains(imgCmds, c => c.RawLine.Contains("Slot #2"));
            Assert.Contains(imgCmds, c => c.RawLine.Contains("Slot #4"));
            Assert.True(imgCmds.Count > 15);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void RasterGCodeGenerator_DepthMap3D_AndCleanupPass_AndMaterialPresets_ShouldWork()
    {
        // Build vertical gradient image (light gray to black)
        using var img = new SKBitmap(20, 20, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int y = 0; y < 20; y++)
        {
            byte v = (byte)(220 - y * 10);
            for (int x = 0; x < 20; x++)
                img.SetPixel(x, y, new SKColor(v, v, v, 255));
        }
        using var skImg = SKImage.FromBitmap(img);
        using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream(data.ToArray());

        var req = new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 20,
            HeightMm = 20,
            QualityLinesPerMm = 1.0,
            SpeedMmMin = 1400,
            MaxPowerPct = 85,
            Passes = 3,
            CrossHatch = true,
            ReliefMode = ReliefMode.DepthMap3D,
            CleanupPass = true,
            AirAssist = true,
            MaxPwm = 1000
        };

        var res = RasterGCodeGenerator.Generate(ms.ToArray(), req);
        Assert.Contains("Camada 3D 1/3", res.GCode);
        Assert.Contains("Camada 3D 2/3", res.GCode);
        Assert.Contains("Camada 3D 3/3", res.GCode);
        Assert.Contains("Passada de Limpeza", res.GCode);
        Assert.Contains("F2100", res.GCode); // 1400 * 1.5 cleanup speed

        // Verify pass 3 has fewer burning lines than pass 1 due to higher darkness threshold
        var p1Start = res.GCode.IndexOf("Camada 3D 1/3", StringComparison.Ordinal);
        var p2Start = res.GCode.IndexOf("Camada 3D 2/3", StringComparison.Ordinal);
        var p3Start = res.GCode.IndexOf("Camada 3D 3/3", StringComparison.Ordinal);
        var cleanStart = res.GCode.IndexOf("Passada de Limpeza", StringComparison.Ordinal);
        int p1G1 = res.GCode[p1Start..p2Start].Split("G1 ").Length - 1;
        int p3G1 = res.GCode[p3Start..cleanStart].Split("G1 ").Length - 1;
        Assert.True(p3G1 < p1G1, $"Expected deeper pass 3 ({p3G1}) to carve fewer lines than pass 1 ({p1G1}).");

        // Verify wood/MDF relief starter presets
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_MatRelief_" + Guid.NewGuid().ToString("N"));
        try
        {
            var matLib = new MaterialLibraryService(tmpDir);
            Assert.Contains(matLib.GetAll(), m => m.Id == "mdf-3mm-baixo-relevo");
            Assert.Contains(matLib.GetAll(), m => m.Id == "pinus-baixo-relevo");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    private sealed class MockLocalAiHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/tags"))
            {
                var json = """
                    {
                      "models": [
                        { "name": "qwen2.5:3b", "details": { "parameter_size": "3B", "quantization_level": "Q4_K_M" } }
                      ]
                    }
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            if (path.EndsWith("/api/chat"))
            {
                var ndjson =
                    "{\"message\":{\"role\":\"assistant\",\"content\":\"Olá \"},\"done\":false}\n" +
                    "{\"message\":{\"role\":\"assistant\",\"content\":\"```tool_call\\n{\\\"name\\\":\\\"list_materials\\\",\\\"arguments\\\":{\\\"query\\\":\\\"MDF\\\"}}\\n```\"},\"done\":false}\n" +
                    "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"prompt_eval_count\":120,\"eval_count\":42}\n";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ndjson, Encoding.UTF8, "application/x-ndjson")
                });
            }

            if (path.EndsWith("/chat/completions"))
            {
                var sse =
                    "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"list_materials\",\"arguments\":\"{\\\"que\"}}]}}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"ry\\\":\\\"MDF\\\"}\"}}]}}]}\n\n" +
                    "data: [DONE]\n\n";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task UnifiedAiClient_OllamaAndOpenAiCompatible_ShouldStreamAndParseTools()
    {
        var client = new UnifiedAiClient(new MockLocalAiHandler());
        var tools = AiToolRegistry.GetAll();

        // Ollama: list + text tool_call fallback
        var ollamaSettings = new GeminiSettings
        {
            Provider = AiProviderKind.Ollama,
            LocalEndpointUrl = "http://127.0.0.1:11434",
            LocalModelId = "qwen2.5:3b",
            LocalModelSupportsTools = false,
            LocalModelSupportsVision = false
        };

        var models = await client.ListModelsForSettingsAsync(ollamaSettings);
        Assert.Single(models);
        Assert.Equal("qwen2.5:3b", models[0].Id);

        var ollamaEvents = new List<GeminiStreamEvent>();
        await foreach (var ev in client.StreamChatAsync(ollamaSettings, "Sys", new[] { GeminiChatMessage.User("oi") }, tools))
            ollamaEvents.Add(ev);

        Assert.Contains(ollamaEvents, e => e.Kind == GeminiStreamEventKind.ToolCall && e.ToolCall?.Name == "list_materials");
        Assert.Contains(ollamaEvents, e => e.Kind == GeminiStreamEventKind.Usage && e.Usage?.TotalTokens == 162);

        // OpenAI-compatible: streamed delta tool_calls accumulation
        var oaiSettings = new GeminiSettings
        {
            Provider = AiProviderKind.OpenAiCompatible,
            LocalEndpointUrl = "http://127.0.0.1:1234",
            LocalModelId = "local-qwen",
            LocalModelSupportsTools = true
        };

        var oaiEvents = new List<GeminiStreamEvent>();
        await foreach (var ev in client.StreamChatAsync(oaiSettings, "Sys", new[] { GeminiChatMessage.User("oi") }, tools))
            oaiEvents.Add(ev);

        var tc = oaiEvents.FirstOrDefault(e => e.Kind == GeminiStreamEventKind.ToolCall)?.ToolCall;
        Assert.NotNull(tc);
        Assert.Equal("list_materials", tc!.Name);
        Assert.Equal("MDF", tc.Arguments["query"].GetString());
    }

    [Fact]
    public async Task ProgramGuideBuilder_AndConfigureAppSettingsTool_ShouldWork()
    {
        var tools = AiToolRegistry.GetAll();
        var machine = new MachineProfile { MachineName = "Diodo Teste", BedWidthMm = 400, BedHeightMm = 400, ReturnToOriginOnJobComplete = true };

        var complete = ProgramGuideBuilder.BuildGuide(new GeminiSettings { IncludeProgramGuide = true, ProgramGuideProfile = "Complete", AutoGenerateCapabilityManifest = true }, machine, tools);
        var compact = ProgramGuideBuilder.BuildGuide(new GeminiSettings { IncludeProgramGuide = true, ProgramGuideProfile = "Compact", AutoGenerateCapabilityManifest = true }, machine, tools);
        var custom = ProgramGuideBuilder.BuildGuide(new GeminiSettings { IncludeProgramGuide = true, ProgramGuideProfile = "Custom", AutoGenerateCapabilityManifest = false, CustomSystemInstructions = "MINHA REGRA ESPECIAL" }, machine, tools);

        Assert.Contains("Baixo relevo", complete, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("engrave_keychain_jig_batch", complete);
        Assert.Contains("configure_app_settings", complete);
        Assert.Contains("0,0", complete);
        Assert.True(compact.Length < complete.Length);
        Assert.Contains("engrave_keychain_jig_batch", compact);
        Assert.Equal("MINHA REGRA ESPECIAL", custom);

        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_CfgTool_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var materials = new MaterialLibraryService(tmpDir);
            var jigs = new JigLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);
            var executor = new AiToolExecutor(ws, materials, new SafetyGate(), jigs);

            using var argsDoc = JsonDocument.Parse("""
                {
                  "return_to_origin_on_complete": false,
                  "return_origin_x_mm": 15,
                  "return_origin_y_mm": 20,
                  "notify_on_complete": true
                }
                """);
            var call = new GeminiToolCall
            {
                Name = "configure_app_settings",
                Arguments = argsDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var outcome = await executor.ExecuteAsync(call);
            Assert.Contains("\"ok\":true", outcome.ResultJson);
            Assert.False(ws.Settings.Machine.ReturnToOriginOnJobComplete);
            Assert.Equal(15.0, ws.Settings.Machine.ReturnOriginXMm, 2);
            Assert.Equal(20.0, ws.Settings.Machine.ReturnOriginYMm, 2);
            Assert.True(ws.Settings.Notifications.NotifyOnComplete);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void KeychainJig_SerpentineOrder_AndCsvImport_ShouldPreserveSlotMapping()
    {
        var preset = new JigPreset
        {
            Name = "ZigZag 3x2",
            Shape = JigShape.Circle,
            DiameterMm = 40.0,
            GridCols = 3,
            GridRows = 2,
            SpacingXMm = 6.0,
            SpacingYMm = 6.0,
            OriginXMm = 10.0,
            OriginYMm = 10.0,
            OptimizeSlotOrder = true
        };

        var slots = KeychainJigGenerator.ComputeSlots(preset);
        var zigzag = KeychainJigGenerator.OrderSlotsSerpentine(slots);
        Assert.Equal(new[] { 1, 2, 3, 6, 5, 4 }, zigzag.Select(s => s.Index).ToArray());

        // CSV with header, semicolon delimiter, explicit slot numbers
        const string csvExplicit = "Slot;Nome;Subtexto\n1;Ana;SP\n4;Diego;RJ\n6;Fernanda;MG\n";
        var parsedExplicit = KeychainJigGenerator.ParseBatchCsv(csvExplicit, 6);
        Assert.Equal(3, parsedExplicit.ParsedRows);
        Assert.Equal(new[] { 1, 4, 6 }, parsedExplicit.EnabledSlots);
        Assert.Equal(new[] { "Ana", "Diego", "Fernanda" }, parsedExplicit.SlotTexts);
        Assert.Equal(new[] { "SP", "RJ", "MG" }, parsedExplicit.SlotSubTexts);

        // Comma CSV without slot numbers
        const string csvSimple = "Nome,Subtexto\n\"Carlos, Jr.\",VIP\nBianca,2026\n";
        var parsedSimple = KeychainJigGenerator.ParseBatchCsv(csvSimple, 6);
        Assert.Null(parsedSimple.EnabledSlots);
        Assert.Equal(new[] { "Carlos, Jr.", "Bianca" }, parsedSimple.SlotTexts);
        Assert.Equal(new[] { "VIP", "2026" }, parsedSimple.SlotSubTexts);

        // Verify batch emission uses Zig-Zag order (Row 0: #1, then Row 1 reversed: #6 before #4)
        var req = new JigBatchEngraveRequest
        {
            Jig = preset,
            SourceMode = JigBatchSourceMode.TextList,
            CsvText = csvExplicit,
            OptimizeSlotOrder = true
        };
        var cmds = KeychainJigGenerator.GenerateBatchEngraveCommands(preset, req, null, 1000);
        int idx1 = cmds.ToList().FindIndex(c => c.RawLine.Contains("Slot #1"));
        int idx6 = cmds.ToList().FindIndex(c => c.RawLine.Contains("Slot #6"));
        int idx4 = cmds.ToList().FindIndex(c => c.RawLine.Contains("Slot #4"));
        Assert.True(idx1 >= 0 && idx6 > idx1 && idx4 > idx6,
            $"Expected serpentine slot order 1 -> 6 -> 4, got indices {idx1}, {idx6}, {idx4}.");
    }

    [Fact]
    public void JobCostCalculator_ShouldComputeAreaEnergyMaterialAndTotalCost()
    {
        var doc = new GCodeDocument();
        // 100mm x 100mm square at F6000
        doc.LoadFromText("G90\nG21\nG0 X0 Y0\nM3 S1000 F600\nG1 X100 Y0\nG1 X100 Y100\nG1 X0 Y100\nG1 X0 Y0\nM5 S0", "CostTest", 1000);

        var machine = new MachineProfile
        {
            CurrencySymbol = "R$",
            ElectricityCostPerKwh = 1.00,
            MachinePowerDrawWatts = 600.0,
            MaterialCostPerM2 = 100.0,
            MachineHourlyRate = 30.0
        };

        var est = JobCostCalculator.Calculate(doc, machine);
        Assert.Equal("R$", est.CurrencySymbol);
        Assert.Equal(100.0, est.AreaCm2, 1);
        Assert.Equal(0.01, est.AreaM2, 4);
        Assert.Equal(1.00, est.MaterialCost, 2);
        Assert.True(est.DurationMinutes > 0);
        Assert.True(est.EnergyKwh > 0);
        Assert.True(est.MachineTimeCost > 0);
        Assert.Equal(Math.Round(est.EnergyCost + est.MaterialCost + est.MachineTimeCost, 2), est.TotalCost, 2);
    }
}
