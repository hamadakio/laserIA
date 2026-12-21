using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Raster;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public sealed record PhotoStudioCurationResult(
    bool UsedAiVision,
    PhotoStudioOptions PhotoOptions,
    RasterToolMode RecommendedTool,
    DitheringAlgorithm RecommendedDithering,
    double RecommendedLinesPerMm,
    int RecommendedSpeedMmMin,
    bool DarkMaterialInverted,
    string Reasoning);

public sealed class PhotoStudioAutoCurator
{
    private readonly IGeminiClient _ai;
    private readonly AppSettings _settings;

    public PhotoStudioAutoCurator(IGeminiClient ai, AppSettings settings)
    {
        _ai = ai;
        _settings = settings;
    }

    public async Task<PhotoStudioCurationResult> CurateAsync(
        byte[] imageBytes,
        string materialName,
        bool useAiVision = true,
        CancellationToken ct = default)
    {
        var spot = SpotAndKinematicsOptimizer.Optimize(imageBytes, materialName, _settings.Machine);
        string matLow = (materialName ?? string.Empty).Trim().ToLowerInvariant();
        bool isDark = matLow.Contains("ardósia") || matLow.Contains("ardosia") || matLow.Contains("slate") ||
                      matLow.Contains("preto") || matLow.Contains("black") || matLow.Contains("anodizado") ||
                      matLow.Contains("espelho") || matLow.Contains("copo");

        var opts = new PhotoStudioOptions
        {
            AutoEnhance = true,
            Invert = isDark,
            Gamma = isDark ? 1.0 : 1.15,
            Contrast = 112,
            SharpenAmount = spot.DetailScore01 > 0.55 ? 0.8 : 1.2,
            WhiteClip = 248,
            RemoveBackground = false
        };

        var tool = RasterToolMode.Dithering;
        var dither = DitheringAlgorithm.Atkinson;
        string reasoning = isDark
            ? "Material escuro detectado: inversão automática ativada para revelar marcação clara com contraste."
            : "Retrato/foto em material claro: Atkinson + AutoEnhance + Nitidez preservam meio-tom sem carbonizar.";

        bool usedAi = false;
        bool hasAi = _settings.Gemini.Provider != AiProviderKind.Gemini || !string.IsNullOrWhiteSpace(_settings.Gemini.GetApiKey());
        if (useAiVision && hasAi && imageBytes.Length > 0 && (_settings.Gemini.Provider == AiProviderKind.Gemini || _settings.Gemini.LocalModelSupportsVision))
        {
            try
            {
                string prompt = $@"Analise esta imagem para gravação laser no material '{materialName}' com máquina {_settings.Machine.MachineName} (spot {_settings.Machine.LaserSpotMm}mm).
Escolha o melhor pipeline entre: tool (Line2Line|Dithering|Vectorize), dithering (FloydSteinberg|Atkinson|Stucki|JarvisJudiceNinke|Burkes|Sierra|Bayer4x4), removeBackground (bool), invert (bool), gamma (0.6..1.8), sharpen (0..2.5).
Retorne APENAS JSON: {{""tool"":""Dithering"",""dithering"":""Atkinson"",""removeBackground"":false,""invert"":{isDark.ToString().ToLowerInvariant()},""gamma"":1.15,""sharpen"":1.0,""reasoning"":""...""}}";

                var sb = new StringBuilder();
                await foreach (var ev in _ai.StreamChatAsync(
                    _settings.Gemini,
                    "Você é especialista em preparação PhotoStudio para laser diodo. Retorne exclusivamente JSON válido.",
                    new[] { GeminiChatMessage.User(prompt, new GeminiMediaAttachment("image/jpeg", Convert.ToBase64String(PhotoStudioProcessor.CreateVisionThumbnailJpeg(imageBytes, 512)))) },
                    Array.Empty<GeminiToolDefinition>(),
                    ct))
                {
                    if (ev.Kind == GeminiStreamEventKind.TextDelta && ev.TextDelta != null) sb.Append(ev.TextDelta);
                }

                var m = Regex.Match(sb.ToString(), @"\{[\s\S]*\}");
                if (m.Success)
                {
                    using var doc = JsonDocument.Parse(m.Value);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("tool", out var tEl) && Enum.TryParse<RasterToolMode>(tEl.GetString(), true, out var pt)) tool = pt;
                    if (r.TryGetProperty("dithering", out var dEl) && Enum.TryParse<DitheringAlgorithm>(dEl.GetString(), true, out var pd)) dither = pd;
                    if (r.TryGetProperty("removeBackground", out var rb)) opts.RemoveBackground = rb.GetBoolean();
                    if (r.TryGetProperty("invert", out var inv)) opts.Invert = inv.GetBoolean();
                    if (r.TryGetProperty("gamma", out var gm)) opts.Gamma = Math.Clamp(gm.GetDouble(), 0.5, 2.2);
                    if (r.TryGetProperty("sharpen", out var sh)) opts.SharpenAmount = Math.Clamp(sh.GetDouble(), 0.0, 3.0);
                    if (r.TryGetProperty("reasoning", out var rs)) reasoning = rs.GetString() ?? reasoning;
                    usedAi = true;
                }
            }
            catch { }
        }

        opts.ValidateAndClamp();
        return new(usedAi, opts, tool, dither, spot.RecommendedLinesPerMm, spot.RecommendedMaxSpeedMmMin, opts.Invert, $"{reasoning} ({spot.Reasoning})");
    }
}
