using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaserIA.AI.Gemini;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using SkiaSharp;

namespace LaserIA.AI.Agent;

public sealed record VisualDoctorReport(
    bool UsedAiVision,
    string Severity, // Low | Medium | High
    List<string> ProbableCauses,
    List<string> Checks,
    List<string> RecommendedGrblAdjustments,
    double MeasuredContrast01,
    double MeasuredSharpness,
    string Summary,
    LensHealthReport LensHealth);

public sealed class MachineVisualDoctor
{
    private readonly IGeminiClient _ai;
    private readonly AppSettings _settings;
    private readonly LensHealthHistoryService _lensHealth;

    public MachineVisualDoctor(IGeminiClient ai, AppSettings settings, LensHealthHistoryService lensHealth)
    {
        _ai = ai;
        _settings = settings;
        _lensHealth = lensHealth;
    }

    public async Task<VisualDoctorReport> DiagnoseAsync(
        byte[] defectPhotoJpeg,
        string symptomDescription,
        string presetId,
        IReadOnlyDictionary<int, double>? grblSettings = null,
        CancellationToken ct = default)
    {
        var (contrast, meanLuma, sharpness) = MeasurePhotoMetrics(defectPhotoJpeg);
        _lensHealth.RecordSample(string.IsNullOrWhiteSpace(presetId) ? "default" : presetId, contrast, meanLuma, symptomDescription);
        var trend = _lensHealth.AnalyzeTrend(presetId);

        // Build objective offline heuristic diagnosis first (fallback if no AI key configured)
        string desc = (symptomDescription ?? string.Empty).ToLowerInvariant();
        var causes = new List<string>();
        var checks = new List<string>();
        var grblTips = new List<string>();
        if (desc.Contains("dupl") || desc.Contains("fantasma") || desc.Contains("desalinh"))
        {
            causes.Add("Correia X ou Y frouxa ou polia solta no eixo do motor.");
            causes.Add("Dessincronia entre os dois motores do eixo Y (TTS-10 Pro).");
            checks.Add("Verificar tensão das correias GT2 e aperto dos parafusos Allen nas polias.");
        }
        if (desc.Contains("ondula") || desc.Contains("ringing") || desc.Contains("canto"))
        {
            causes.Add("Aceleração ($120/$121) acima do limite rígido do chassi ou velocidade excessiva.");
            grblTips.Add($"Reduzir $121 para ≤ {_settings.Machine.SafeDualYMaxAccelMmSec2} mm/s².");
        }
        if (desc.Contains("fraco") || desc.Contains("não cort") || desc.Contains("nao cort") || trend.IsDegrading)
        {
            causes.Add("Lente C-Lens suja de resina/fumaça reduzindo potência óptica efetiva.");
            causes.Add($"Foco manual fora da distância nominal ({_settings.Machine.ManualFocusDistanceMm:0.#} mm).");
            checks.Add("Limpar lente C-Lens com cotonete e álcool isopropílico.");
            checks.Add($"Reconfirmar altura do cabeçote com o gabarito de {_settings.Machine.ManualFocusDistanceMm:0.#} mm.");
        }
        if (causes.Count == 0)
        {
            causes.Add("Revisar foco manual, limpeza da lente e velocidade de gravação.");
            checks.Add("Executar micro-calibração 3×3 cm no canto da chapa.");
        }

        string severity = trend.IsDegrading || desc.Contains("não cort") || desc.Contains("dupl") ? "High" : "Medium";
        string summary = trend.IsDegrading ? trend.Message : "Diagnóstico heurístico concluído — revise as causas prováveis acima.";

        bool usedAi = false;
        bool hasAi = _settings.Gemini.Provider != AiProviderKind.Gemini || !string.IsNullOrWhiteSpace(_settings.Gemini.GetApiKey());
        if (hasAi && defectPhotoJpeg.Length > 0 && (_settings.Gemini.Provider == AiProviderKind.Gemini || _settings.Gemini.LocalModelSupportsVision))
        {
            try
            {
                string grblText = grblSettings != null && grblSettings.Count > 0
                    ? string.Join(", ", grblSettings.Where(kv => kv.Key is 100 or 101 or 110 or 111 or 120 or 121).Select(kv => $"${kv.Key}={kv.Value}"))
                    : "não lido";

                string prompt = $@"Você é um engenheiro especialista na gravadora CNC laser {_settings.Machine.MachineName} (spot {_settings.Machine.LaserSpotMm}mm, foco manual {_settings.Machine.ManualFocusDistanceMm}mm).
Sintoma relatado: '{symptomDescription}'.
Parâmetros GRBL atuais: {grblText}.
Métricas medidas: contraste={contrast:0.2f}, nitidez={sharpness:0.1f}. Tendência lente: {trend.Message}.
Analise a foto e retorne APENAS JSON:
{{""severity"":""Low|Medium|High"",""probableCauses"":[""...""],""checks"":[""...""],""recommendedGrblAdjustments"":[""...""],""summary"":""resumo direto em PT-BR""}}";

                var sb = new StringBuilder();
                await foreach (var ev in _ai.StreamChatAsync(
                    _settings.Gemini,
                    "Diagnostique defeitos ópticos e mecânicos em gravadoras laser. Retorne exclusivamente JSON válido.",
                    new[] { GeminiChatMessage.User(prompt, new GeminiMediaAttachment("image/jpeg", Convert.ToBase64String(defectPhotoJpeg))) },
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
                    if (r.TryGetProperty("severity", out var sv)) severity = sv.GetString() ?? severity;
                    if (r.TryGetProperty("probableCauses", out var pc) && pc.ValueKind == JsonValueKind.Array)
                        causes = pc.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();
                    if (r.TryGetProperty("checks", out var ck) && ck.ValueKind == JsonValueKind.Array)
                        checks = ck.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();
                    if (r.TryGetProperty("recommendedGrblAdjustments", out var ga) && ga.ValueKind == JsonValueKind.Array)
                        grblTips = ga.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();
                    if (r.TryGetProperty("summary", out var sm)) summary = sm.GetString() ?? summary;
                    usedAi = true;
                }
            }
            catch { /* graceful fallback to offline heuristic */ }
        }

        return new(usedAi, severity, causes, checks, grblTips, Math.Round(contrast, 3), Math.Round(sharpness, 2), summary, trend);
    }

    private static (double Contrast01, double MeanLuma, double Sharpness) MeasurePhotoMetrics(byte[] jpegBytes)
    {
        if (jpegBytes == null || jpegBytes.Length == 0) return (0.5, 128, 0);
        using var bmp = SKBitmap.Decode(jpegBytes);
        if (bmp == null) return (0.5, 128, 0);
        int w = Math.Min(bmp.Width, 160);
        int h = Math.Max(2, (int)Math.Round(w * (bmp.Height / (double)Math.Max(1, bmp.Width))));
        using var scaled = bmp.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (scaled == null) return (0.5, 128, 0);

        var px = scaled.Pixels;
        var lumas = new double[w * h];
        double sum = 0;
        for (int i = 0; i < px.Length; i++)
        {
            var c = px[i];
            lumas[i] = 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            sum += lumas[i];
        }
        double mean = sum / px.Length;
        double varSum = 0;
        for (int i = 0; i < lumas.Length; i++) varSum += Math.Pow(lumas[i] - mean, 2);
        double std = Math.Sqrt(varSum / lumas.Length);

        double lapSum = 0, lapSq = 0; int cnt = 0;
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                double lap = -4 * lumas[y * w + x] + lumas[y * w + x - 1] + lumas[y * w + x + 1] + lumas[(y - 1) * w + x] + lumas[(y + 1) * w + x];
                lapSum += lap; lapSq += lap * lap; cnt++;
            }
        double lapVar = cnt > 0 ? Math.Max(0, lapSq / cnt - Math.Pow(lapSum / cnt, 2)) : 0;
        return (Math.Clamp(std / 90.0, 0.0, 1.0), mean, Math.Sqrt(lapVar));
    }
}
