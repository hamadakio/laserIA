using System.Net;
using System.Text;
using System.Text.Json;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Camera;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class GeminiAndSafetyGateTests
{
    private sealed class MockGeminiHttpHandler : HttpMessageHandler
    {
        public List<string> CapturedBodies { get; } = new();
        private int _turn = 0;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/models"))
            {
                var modelsJson = """
                    {
                      "models": [
                        { "name": "models/gemini-2.5-flash", "displayName": "Gemini 2.5 Flash", "supportedGenerationMethods": ["generateContent"] },
                        { "name": "models/gemini-3.5-flash-lite", "displayName": "Gemini 3.5 Flash-Lite", "supportedGenerationMethods": ["generateContent"] },
                        { "name": "models/gemini-3.5-pro", "displayName": "Gemini 3.5 Pro", "supportedGenerationMethods": ["generateContent"] }
                      ]
                    }
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(modelsJson, Encoding.UTF8, "application/json")
                });
            }

            var reqBody = request.Content != null ? request.Content.ReadAsStringAsync(cancellationToken).Result : "";
            CapturedBodies.Add(reqBody);
            _turn++;

            string sse;
            if (_turn == 1)
            {
                sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"functionCall\":{\"name\":\"create_custom_craft\",\"args\":{\"shape\":\"Circle\",\"width_mm\":45,\"text\":\"AKIO\"}},\"thoughtSignature\":\"sig-abc-123\"}]}}]}\n\n";
            }
            else if (_turn == 2)
            {
                sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"functionCall\":{\"name\":\"request_framing\",\"args\":{\"mode\":\"BoundingBox\"}},\"thoughtSignature\":\"sig-def-456\"}]}}]}\n\n";
            }
            else
            {
                sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Chaveiro criado e pronto! Confirme o framing abaixo para mostrar na mesa.\"}]}}]}\n\n";
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    [Fact]
    public async Task GeminiClient_ShouldListModels_AndPreserveThoughtSignature()
    {
        var handler = new MockGeminiHttpHandler();
        var client = new GeminiClient(handler);

        var models = await client.ListModelsAsync("fake-key");
        Assert.Equal(3, models.Count);
        Assert.Equal("gemini-3.5-flash-lite", models[0].Id);

        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_AI_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            settings.Gemini.SetApiKey("fake-key");
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);
            var agent = new LaserAiAgent(client, ws, materials);

            var events = new List<AgentStreamEvent>();
            await foreach (var ev in agent.SendMessageStreamAsync("Crie um chaveiro 45mm com texto AKIO e mostre a area"))
                events.Add(ev);

            Assert.Contains(events, e => e.Type == AgentEventType.ToolCompleted && e.ToolName == "create_custom_craft");
            Assert.Contains(events, e => e.Type == AgentEventType.SafetyConfirmationRequired);
            Assert.NotNull(agent.PendingAction);
            Assert.Equal(PhysicalActionType.Framing, agent.PendingAction!.Type);

            // Verify thoughtSignature was preserved in follow-up request body!
            Assert.True(handler.CapturedBodies.Count >= 2);
            Assert.Contains("sig-abc-123", handler.CapturedBodies[1]);

            // Confirming pending framing must actually execute on the GRBL emulator without throwing
            var confirmRes = await agent.ConfirmPendingActionAsync();
            Assert.True(confirmRes.Success);
            Assert.Null(agent.PendingAction);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task SafetyGate_ShouldBlockExecutionWhenDisconnected()
    {
        var settings = new AppSettings();
        await using var mc = new MachineController(); // disconnected!
        var cam = new CameraStateService(settings);
        var ws = new WorkspaceStateService(settings, mc, cam);
        var gate = new SafetyGate();

        var pending = gate.CreateStartJobAction(ws);
        Assert.NotEmpty(pending.Warnings);

        var res = await gate.ExecuteConfirmedAsync(pending, ws);
        Assert.False(res.Success);
    }

    [Fact]
    public async Task AiToolExecutor_ShouldParseStringifiedNumbers_AndApplyReliefAndSeparateCutAround()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Tool_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);

            using var img = new SKBitmap(48, 48, SKColorType.Bgra8888, SKAlphaType.Opaque);
            img.Erase(SKColors.White);
            for (int y = 8; y < 40; y++)
                for (int x = 12; x < 36; x++)
                    img.SetPixel(x, y, new SKColor(15, 15, 15, 255));
            using var skImg = SKImage.FromBitmap(img);
            using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
            ws.LoadActiveImage(data.ToArray(), "sample.png", autoBuildInitialEngraving: true);

            var executor = new AiToolExecutor(ws, materials, new SafetyGate());

            using var engraveArgsDoc = JsonDocument.Parse("""
                {
                  "speed_mm_min": "1400",
                  "max_power_pct": "88",
                  "passes": "3",
                  "cross_hatch": "true",
                  "z_step_mm": "0.5",
                  "air_assist": "true",
                  "width_mm": "35",
                  "quality_lines_mm": "2"
                }
                """);
            var engraveCall = new GeminiToolCall
            {
                Name = "configure_image_engraving",
                Arguments = engraveArgsDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var engraveOutcome = await executor.ExecuteAsync(engraveCall);
            Assert.Contains("\"ok\":true", engraveOutcome.ResultJson);

            var cfg = ws.GetSnapshotInfo().LastRasterConfig!;
            Assert.Equal(1400, cfg.SpeedMmMin);
            Assert.Equal(88, cfg.MaxPowerPct);
            Assert.Equal(3, cfg.Passes);
            Assert.True(cfg.CrossHatch);
            Assert.Equal(0.5, cfg.ZStepMm, 2);
            Assert.True(cfg.AirAssist);

            using var cutArgsDoc = JsonDocument.Parse("""
                {
                  "enabled": "true",
                  "shape": "Contour",
                  "separate_parts": "true",
                  "part_merge_gap_mm": "2.5",
                  "margin_mm": "1.5",
                  "speed_mm_min": "220",
                  "power_pct": "95",
                  "passes": "2"
                }
                """);
            var cutCall = new GeminiToolCall
            {
                Name = "configure_cut_around",
                Arguments = cutArgsDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var cutOutcome = await executor.ExecuteAsync(cutCall);
            Assert.Contains("\"ok\":true", cutOutcome.ResultJson);
            Assert.True(ws.Document.CutAroundConfig.SeparateParts);
            Assert.Equal(2.5, ws.Document.CutAroundConfig.PartMergeGapMm, 2);
            Assert.Equal(220, ws.Document.CutAroundConfig.SpeedMmMin);
            Assert.Equal(2, ws.Document.CutAroundConfig.Passes);
            Assert.True(ws.Document.CutAroundPolygons.Count >= 1);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    private sealed class CapturingGeminiClient : IGeminiClient
    {
        public List<List<GeminiChatMessage>> CapturedHistories { get; } = new();
        public List<string> CapturedSystemPrompts { get; } = new();

        public Task<List<GeminiModelInfo>> ListModelsAsync(string apiKey, int timeoutSeconds = 30, CancellationToken ct = default) =>
            Task.FromResult(new List<GeminiModelInfo>());

        public Task<string> TestConnectionAsync(string apiKey, string modelId, int timeoutSeconds = 30, CancellationToken ct = default) =>
            Task.FromResult("ok");

        public async IAsyncEnumerable<GeminiStreamEvent> StreamChatAsync(
            GeminiSettings settings,
            string systemPrompt,
            IReadOnlyList<GeminiChatMessage> history,
            IReadOnlyList<GeminiToolDefinition> tools,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            CapturedSystemPrompts.Add(systemPrompt);
            CapturedHistories.Add(history.ToList());
            yield return new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: "Entendido.");
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task LaserAiAgent_NotifyNewFileLoaded_ShouldResetStaleConversationContext()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Reset_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);
            var mockGemini = new CapturingGeminiClient();
            var agent = new LaserAiAgent(mockGemini, ws, materials);

            // Turn 1 about old artwork
            await foreach (var _ in agent.SendMessageStreamAsync("Grave o dragao com velocidade 900 em baixo relevo")) { }
            Assert.Single(mockGemini.CapturedHistories);
            Assert.Single(mockGemini.CapturedHistories[0]);

            // Upload new file triggers context reset
            agent.NotifyNewFileLoaded("kanji_novo.jpg");
            Assert.Null(agent.PendingAction);

            // Turn 2 must NOT contain turn 1's stale message
            await foreach (var _ in agent.SendMessageStreamAsync("Agora prepare esta nova imagem")) { }
            Assert.Equal(2, mockGemini.CapturedHistories.Count);
            Assert.Single(mockGemini.CapturedHistories[1]);
            Assert.DoesNotContain(mockGemini.CapturedHistories[1], m => (m.Text ?? "").Contains("dragao"));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task UnitConversion_ParseLengthToMm_AndAgentHint_AndToolCmArgs_ShouldProduceExactMm()
    {
        Assert.Equal(100.0, AiToolExecutor.ParseLengthToMm("10 cm")!.Value, 2);
        Assert.Equal(55.0, AiToolExecutor.ParseLengthToMm("5,5cm")!.Value, 2);
        Assert.Equal(3.0, AiToolExecutor.ParseLengthToMm("0,3 cm")!.Value, 2);
        Assert.Equal(50.8, AiToolExecutor.ParseLengthToMm("2 pol")!.Value, 2);
        Assert.Equal(45.0, AiToolExecutor.ParseLengthToMm("45 mm")!.Value, 2);
        Assert.Equal(500.0, AiToolExecutor.ParseLengthToMm("0.5 m")!.Value, 2);

        var hint = LaserAiAgent.AppendUnitConversionHint("Grave com 12,5 cm de altura e 0,4 cm de margem");
        Assert.Contains("125 mm", hint);
        Assert.Contains("4 mm", hint);

        // Must not trigger on plain Portuguese words containing "in"
        var plain = "Pode iniciar a gravação com 45mm";
        Assert.Equal(plain, LaserAiAgent.AppendUnitConversionHint(plain));

        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Units_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);

            using var img = new SKBitmap(120, 60, SKColorType.Bgra8888, SKAlphaType.Opaque);
            img.Erase(SKColors.White);
            for (int y = 5; y < 55; y++)
                for (int x = 45; x < 75; x++)
                    img.SetPixel(x, y, new SKColor(10, 10, 10, 255));
            using var skImg = SKImage.FromBitmap(img);
            using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
            ws.LoadActiveImage(data.ToArray(), "kanji.png", autoBuildInitialEngraving: true);

            var executor = new AiToolExecutor(ws, materials, new SafetyGate());

            using var engraveArgs = JsonDocument.Parse("""{ "height_cm": 10, "speed_mm_min": 2000, "max_power_pct": 50, "quality_lines_mm": 2 }""");
            var engraveCall = new GeminiToolCall
            {
                Name = "configure_image_engraving",
                Arguments = engraveArgs.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var res1 = await executor.ExecuteAsync(engraveCall);
            Assert.Contains("\"ok\":true", res1.ResultJson);
            Assert.InRange(ws.Document.DrawingBounds.Height, 98.5, 101.5);

            using var resizeArgs = JsonDocument.Parse("""{ "target_height_cm": 15 }""");
            var resizeCall = new GeminiToolCall
            {
                Name = "position_transform_job",
                Arguments = resizeArgs.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var res2 = await executor.ExecuteAsync(resizeCall);
            Assert.Contains("\"ok\":true", res2.ResultJson);
            Assert.InRange(ws.Document.DrawingBounds.Height, 148.5, 151.5);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    private sealed class UsageSseHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Tudo pronto!\"}]}}],\"usageMetadata\":{\"promptTokenCount\":320,\"candidatesTokenCount\":85,\"thoughtsTokenCount\":40,\"totalTokenCount\":445}}\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    [Fact]
    public async Task GeminiClient_AndAgent_ShouldParseAndAggregateUsageMetadata()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Usage_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            settings.Gemini.SetApiKey("fake-key");
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);
            var client = new GeminiClient(new UsageSseHttpHandler());
            var agent = new LaserAiAgent(client, ws, materials);

            var events = new List<AgentStreamEvent>();
            await foreach (var ev in agent.SendMessageStreamAsync("Ola"))
                events.Add(ev);

            Assert.Contains(events, e => e.Type == AgentEventType.UsageUpdated && e.Usage != null);
            var stats = agent.GetUsageStats();
            Assert.Equal(1, stats.Requests);
            Assert.Equal(320, stats.SessionPromptTokens);
            Assert.Equal(85, stats.SessionOutputTokens);
            Assert.Equal(40, stats.SessionThoughtsTokens);
            Assert.Equal(445, stats.SessionTotalTokens);
            Assert.True(stats.LastLatencyMs >= 0);
            Assert.Equal("Baixo", stats.UsageTier);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    private sealed class ThinkingAndOrchestrationHandler : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = new();
        public bool FailFirstThinking400 { get; set; }
        private bool _failedOnce;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content != null ? request.Content.ReadAsStringAsync(cancellationToken).Result : "";
            Requests.Add((url, body));

            if (FailFirstThinking400 && !_failedOnce)
            {
                _failedOnce = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"thinkingLevel is not supported for this model\"}}", Encoding.UTF8, "application/json")
                });
            }

            string sse;
            if (url.Contains("gemini-3.5-pro"))
            {
                sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"1. Chamar list_materials para MDF 3mm\\n2. Configurar gravacao\"}]}}],\"usageMetadata\":{\"promptTokenCount\":200,\"candidatesTokenCount\":60,\"thoughtsTokenCount\":90,\"totalTokenCount\":350}}\n\n";
            }
            else
            {
                sse = "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Plano executado com sucesso.\"}]}}],\"usageMetadata\":{\"promptTokenCount\":180,\"candidatesTokenCount\":40,\"thoughtsTokenCount\":10,\"totalTokenCount\":230}}\n\n";
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    [Fact]
    public async Task GeminiClient_ShouldSendThinkingConfig_AndFallbackOn400()
    {
        var handler = new ThinkingAndOrchestrationHandler { FailFirstThinking400 = true };
        var client = new GeminiClient(handler);

        // 1) Gemini 3.x/4.x sends thinkingLevel=HIGH, then retries cleanly without thinkingConfig on HTTP 400
        var s3 = new GeminiSettings { ModelId = "gemini-3.5-flash-lite", ThinkingLevel = AiThinkingLevel.High };
        s3.SetApiKey("fake-key");
        await foreach (var _ in client.StreamChatAsync(s3, "sys", new[] { GeminiChatMessage.User("oi") }, Array.Empty<GeminiToolDefinition>())) { }

        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("\"thinkingLevel\":\"HIGH\"", handler.Requests[0].Body);
        Assert.DoesNotContain("thinkingConfig", handler.Requests[1].Body);

        // 2) Gemini 2.5 sends thinkingBudget=12288
        handler.FailFirstThinking400 = false;
        handler.Requests.Clear();
        var s25 = new GeminiSettings { ModelId = "gemini-2.5-flash", ThinkingLevel = AiThinkingLevel.High };
        s25.SetApiKey("fake-key");
        await foreach (var _ in client.StreamChatAsync(s25, "sys", new[] { GeminiChatMessage.User("oi") }, Array.Empty<GeminiToolDefinition>())) { }

        Assert.Single(handler.Requests);
        Assert.Contains("\"thinkingBudget\":12288", handler.Requests[0].Body);
    }

    [Fact]
    public async Task LaserAiAgent_DualModelOrchestration_ShouldCallPlannerThenExecutor_AndTrackSplitUsage()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Dual_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            settings.Gemini.SetApiKey("fake-key");
            settings.Gemini.ModelId = "gemini-3.5-flash-lite";
            settings.Gemini.EnableDualModelOrchestration = true;
            settings.Gemini.PlannerModelId = "gemini-3.5-pro";
            settings.Gemini.PlannerThinkingLevel = AiThinkingLevel.High;
            settings.Gemini.ExecutorModelId = "gemini-3.5-flash-lite";
            settings.Gemini.ExecutorThinkingLevel = AiThinkingLevel.Low;

            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);

            var handler = new ThinkingAndOrchestrationHandler();
            var client = new GeminiClient(handler);
            var agent = new LaserAiAgent(client, ws, materials);

            var events = new List<AgentStreamEvent>();
            await foreach (var ev in agent.SendMessageStreamAsync("Prepare em MDF 3mm"))
                events.Add(ev);

            Assert.Equal(2, handler.Requests.Count);

            // Request #1: Planner model (pro), HIGH thinking, NO tools
            Assert.Contains("gemini-3.5-pro", handler.Requests[0].Url);
            Assert.Contains("\"thinkingLevel\":\"HIGH\"", handler.Requests[0].Body);
            Assert.DoesNotContain("\"functionDeclarations\"", handler.Requests[0].Body);

            // Request #2: Executor model (flash-lite), LOW thinking, WITH tools & planner plan injected
            Assert.Contains("gemini-3.5-flash-lite", handler.Requests[1].Url);
            Assert.Contains("\"thinkingLevel\":\"LOW\"", handler.Requests[1].Body);
            Assert.Contains("\"functionDeclarations\"", handler.Requests[1].Body);
            Assert.Contains("Chamar list_materials para MDF 3mm", handler.Requests[1].Body);

            var stats = agent.GetUsageStats();
            Assert.True(stats.DualModeEnabled);
            Assert.Equal(1, stats.PlannerRequests);
            Assert.Equal(350, stats.PlannerTotalTokens);
            Assert.Equal(1, stats.ExecutorRequests);
            Assert.Equal(230, stats.ExecutorTotalTokens);
            Assert.Equal(580, stats.SessionTotalTokens);
            Assert.Equal("Baixo", stats.UsageTier);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task ExecConfigureImageEngraving_CutOnlyVectorize_ShouldPreservePositionSize_DisableCutAround_AndUse150Speed98Power()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_CutOnly_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var materials = new MaterialLibraryService(tmpDir);
            await using var mc = new MachineController();
            var cam = new CameraStateService(settings);
            var ws = new WorkspaceStateService(settings, mc, cam);

            using var img = new SKBitmap(80, 60, SKColorType.Bgra8888, SKAlphaType.Opaque);
            img.Erase(SKColors.White);
            for (int y = 10; y < 50; y++)
                for (int x = 10; x < 70; x++)
                    img.SetPixel(x, y, new SKColor(10, 10, 10, 255));
            using var skImg = SKImage.FromBitmap(img);
            using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
            ws.LoadActiveImage(data.ToArray(), "cut_shape.png", autoBuildInitialEngraving: true);

            // User resizes to 55mm wide, moves to X=140 Y=170, and previously had a CutAround active
            ws.PositionOrTransformJob(moveToX: 140, moveToY: 170, centerOnBed: false, resetToOrigin: false, translateDx: null, translateDy: null, rotateDeg: null, scaleFactor: null, targetWidthMm: 55, targetHeightMm: null);
            ws.ApplyCutAround(new LaserIA.Core.GCode.CutAroundConfig { Enabled = true, Shape = LaserIA.Core.GCode.CutAroundShape.Contour, MarginMm = 1.0, Passes = 2 });
            Assert.True(ws.Document.HasCutAround);

            var executor = new AiToolExecutor(ws, materials, new SafetyGate());
            using var argsDoc = JsonDocument.Parse("""
                {
                  "tool": "Vectorize",
                  "laser_mode": "M3",
                  "speed_mm_min": 150,
                  "max_power_pct": 98,
                  "air_assist": true
                }
                """);
            var call = new GeminiToolCall
            {
                Name = "configure_image_engraving",
                Arguments = argsDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            };
            var outcome = await executor.ExecuteAsync(call);
            Assert.Contains("\"ok\":true", outcome.ResultJson);

            // No redundant CutAround double cut
            Assert.False(ws.Document.HasCutAround);

            // Size and bed position preserved
            Assert.InRange(ws.Document.DrawingBounds.Width, 53.0, 57.5);
            Assert.InRange(ws.Document.DrawingBounds.MinX, 138.0, 142.0);
            Assert.InRange(ws.Document.DrawingBounds.MinY, 168.0, 172.0);

            var gcode = ws.Document.ExportGCodeText();
            Assert.Contains("F150", gcode);
            Assert.Contains("M3", gcode);
            Assert.Contains("S980", gcode);
            Assert.Contains("M8", gcode);
            Assert.Equal(1, ws.GetSnapshotInfo().LastRasterConfig!.Passes);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
