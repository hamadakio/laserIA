using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaserIA.AI.Gemini;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public sealed record VisionCalibrationRequest(
    string MaterialName,
    string Operation, // Engrave | Cut
    int Rows,
    int Columns,
    int MinSpeed,
    int MaxSpeed,
    int MinPowerPct,
    int MaxPowerPct,
    double? MinZOffsetMm = null,
    double? MaxZOffsetMm = null);

public sealed record VisionCalibrationResult(
    bool Success,
    int BestRow,
    int BestCol,
    int RecommendedSpeedMmMin,
    int RecommendedPowerPct,
    double RecommendedZOffsetMm,
    double Confidence,
    string Reasoning,
    MaterialPreset? UpdatedPreset);

public sealed class VisionAutoCalibrator
{
    private readonly IGeminiClient _ai;
    private readonly AppSettings _settings;
    private readonly MaterialLibraryService _materials;

    public VisionAutoCalibrator(IGeminiClient ai, AppSettings settings, MaterialLibraryService materials)
    {
        _ai = ai;
        _settings = settings;
        _materials = materials;
    }

    public async Task<VisionCalibrationResult> CalibrateFromImageAsync(
        byte[] jpegImageBytes,
        VisionCalibrationRequest req,
        CancellationToken ct = default)
    {
        if (jpegImageBytes == null || jpegImageBytes.Length == 0)
            return new(false, 0, 0, req.MinSpeed, req.MinPowerPct, 0, 0, "Nenhuma foto da câmera disponível para auto-calibração.", null);

        string base64 = Convert.ToBase64String(jpegImageBytes);
        string zInfo = req.MinZOffsetMm.HasValue && req.MaxZOffsetMm.HasValue
            ? $"Linhas variam o desfoque Z de {req.MinZOffsetMm:0.##}mm (baixo) até {req.MaxZOffsetMm:0.##}mm (alto)."
            : $"Linhas variam a potência de {req.MinPowerPct}% (baixo) até {req.MaxPowerPct}% (alto).";

        string prompt = $@"Analise esta foto de uma matriz de teste laser {req.Columns}x{req.Rows} no material '{req.MaterialName}' (operação: {req.Operation}).
Colunas variam a velocidade de {req.MinSpeed} mm/min (esquerda) até {req.MaxSpeed} mm/min (direita).
{zInfo}
Identifique a célula com o melhor equilíbrio entre alto contraste/nitidez e ausência de carbonização excessiva ou queima.
Responda APENAS com um objeto JSON válido neste formato exato:
{{""bestRow"": 0, ""bestCol"": 0, ""recommendedSpeed"": 2000, ""recommendedPowerPct"": 50, ""recommendedZOffsetMm"": 0.0, ""confidence"": 0.85, ""reasoning"": ""explicação curta em PT-BR""}}";

        var history = new List<GeminiChatMessage>
        {
            GeminiChatMessage.User(prompt, new GeminiMediaAttachment("image/jpeg", base64))
        };

        var sb = new StringBuilder();
        await foreach (var ev in _ai.StreamChatAsync(
            _settings.Gemini,
            "Você é um especialista em calibração óptica CNC laser. Retorne exclusivamente JSON válido.",
            history,
            Array.Empty<GeminiToolDefinition>(),
            ct))
        {
            if (ev.Kind == GeminiStreamEventKind.TextDelta && ev.TextDelta != null)
                sb.Append(ev.TextDelta);
        }

        var raw = sb.ToString();
        var jsonMatch = Regex.Match(raw, @"\{[\s\S]*\}");
        if (!jsonMatch.Success)
            return new(false, 0, 0, req.MinSpeed, req.MinPowerPct, 0, 0, $"Resposta da IA não continha JSON válido: {raw}", null);

        using var doc = JsonDocument.Parse(jsonMatch.Value);
        var root = doc.RootElement;
        int bestRow = root.TryGetProperty("bestRow", out var br) ? br.GetInt32() : 0;
        int bestCol = root.TryGetProperty("bestCol", out var bc) ? bc.GetInt32() : 0;
        int recSpeed = root.TryGetProperty("recommendedSpeed", out var rs) ? Math.Clamp(rs.GetInt32(), 40, 20000) : req.MinSpeed;
        int recPower = root.TryGetProperty("recommendedPowerPct", out var rp) ? Math.Clamp(rp.GetInt32(), 1, 100) : req.MinPowerPct;
        double recZ = root.TryGetProperty("recommendedZOffsetMm", out var rz) ? Math.Clamp(rz.GetDouble(), -10.0, 10.0) : 0.0;
        double conf = root.TryGetProperty("confidence", out var cf) ? Math.Clamp(cf.GetDouble(), 0.0, 1.0) : 0.7;
        string reasoning = root.TryGetProperty("reasoning", out var rg) ? rg.GetString() ?? "" : "";

        // Update or create matching preset in MaterialLibraryService
        var existing = _materials.Search(req.MaterialName).FirstOrDefault() ?? new MaterialPreset
        {
            Name = string.IsNullOrWhiteSpace(req.MaterialName) ? "Material Calibrado IA" : req.MaterialName.Trim(),
            Category = "Calibrado IA"
        };

        bool isCut = req.Operation.Equals("Cut", StringComparison.OrdinalIgnoreCase) || req.Operation.Equals("Corte", StringComparison.OrdinalIgnoreCase);
        if (isCut)
        {
            existing.CutSpeedMmMin = recSpeed;
            existing.CutPowerPct = recPower;
        }
        else
        {
            existing.EngraveSpeedMmMin = recSpeed;
            existing.EngraveMaxPowerPct = recPower;
        }
        existing.Notes = $"{existing.Notes} [Auto-Calibrado IA: {recSpeed} mm/min, {recPower}%{(Math.Abs(recZ) > 0.05 ? $", Z{recZ:+0.#;-0.#}" : "")}]".Trim();
        var updated = _materials.Upsert(existing);

        return new(true, bestRow, bestCol, recSpeed, recPower, recZ, conf, reasoning, updated);
    }
}
