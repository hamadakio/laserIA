using System.Text.Json;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Transports;

namespace LaserIA.AI.Agent;

public sealed partial class AiToolExecutor
{
    private ToolExecutionOutcome ExecCheckMaterialSafety(Dictionary<string, JsonElement> args)
    {
        var mat = GetStr(args, "material") ?? string.Empty;
        var report = MaterialPhysicsGuard.Evaluate(mat, _ws.Settings.Machine.LaserType);
        return new(OkJson(report), $"Escudo Físico: {report.Verdict} — {report.DetectedMaterial}");
    }

    private ToolExecutionOutcome ExecOptimizeLaserSpot(Dictionary<string, JsonElement> args)
    {
        var mat = GetStr(args, "material") ?? "MDF";
        var res = SpotAndKinematicsOptimizer.Optimize(_ws.GetActiveImageBytes(), mat, _ws.Settings.Machine);
        return new(OkJson(res), $"Spot otimizado: {res.RecommendedLinesPerMm:0.0} L/mm (passo {res.LineIntervalMm:0.###} mm), $121≤{res.RecommendedYAccelMmSec2}");
    }

    private ToolExecutionOutcome ExecGenerateMicroCalibration(Dictionary<string, JsonElement> args)
    {
        var plan = MaterialScientistService.BuildPlan(
            GetStr(args, "material_name") ?? "Material Novo",
            GetStr(args, "corner") ?? "BottomLeft",
            _ws.Settings.Machine,
            GetInt(args, "grid_size", 3),
            GetInt(args, "min_speed", 800),
            GetInt(args, "max_speed", 3200),
            GetInt(args, "min_power_pct", 30),
            GetInt(args, "max_power_pct", 90));
        _ws.LoadGeneratedGCode(plan.GCode, $"Micro-Calibração {plan.CalibrationMetadata.MaterialName}");
        return new(OkJson(new { plan.Corner, plan.FootprintMm, plan.CalibrationMetadata }), $"Mini-matriz econômica 3×3 cm gerada no canto {plan.Corner}");
    }

    private ToolExecutionOutcome ExecCheckEsp32SdDispatch()
    {
        var rec = Esp32SdCardClient.EvaluateJobWeight(_ws.Document, _ws.Settings.Machine);
        return new(OkJson(rec), rec.RecommendSd ? "Recomendado despacho offline via cartão TF (ESP32)" : "Streaming direto adequado");
    }

    private ToolExecutionOutcome ExecApplyMachineCatalogPreset(Dictionary<string, JsonElement> args)
    {
        var id = GetStr(args, "machine_id") ?? "twotrees-tts10-pro";
        var entry = MachineProfileCatalog.GetById(id);
        if (entry == null)
            return new(ErrJson($"Máquina '{id}' não encontrada no catálogo."), "Máquina inválida");
        _ws.Settings.Machine = entry.Profile;
        _ws.Settings.Save();
        return new(OkJson(entry), $"Perfil '{entry.Brand} {entry.Model}' aplicado ({entry.Profile.BedWidthMm:0}×{entry.Profile.BedHeightMm:0}mm, {entry.Profile.OpticalPowerWatts:0.#}W)");
    }

    private ToolExecutionOutcome ExecGetLensHealthStatus(Dictionary<string, JsonElement> args)
    {
        var lens = new LensHealthHistoryService();
        var trend = lens.AnalyzeTrend(GetStr(args, "preset_id"));
        return new(OkJson(trend), trend.Message);
    }

    private ToolExecutionOutcome ExecGenerateProductMockup(Dictionary<string, JsonElement> args)
    {
        var matStr = GetStr(args, "material") ?? "MdfRaw";
        var mat = Enum.TryParse<MockupMaterial>(matStr, true, out var pm) ? pm : MockupMaterial.MdfRaw;
        var png = ProductMockupRenderer.RenderLocalMockupPng(_ws.Document, mat);
        return new(OkJson(new { material = mat.ToString(), sizeBytes = png.Length, tip = "Mockup disponível na aba IA TTS-10 do Pro Studio." }), $"Mockup local gerado em {mat}");
    }
}
