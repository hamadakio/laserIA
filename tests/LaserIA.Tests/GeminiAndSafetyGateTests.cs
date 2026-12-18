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
}
