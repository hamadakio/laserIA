using System.Globalization;
using System.Text.Json;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Vector;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;

namespace LaserIA.AI.Agent;

public sealed record ToolExecutionOutcome(
    string ResultJson,
    string HumanSummary,
    PendingSafetyAction? PendingAction = null,
    GeminiMediaAttachment? CapturedMedia = null);

public sealed partial class AiToolExecutor
{
    private readonly IWorkspaceContext _ws;
    private readonly MaterialLibraryService _materials;
    private readonly SafetyGate _safety;
    private readonly JigLibraryService _jigs;
    private readonly JobHistoryService _history;
    private readonly JobRecoveryService _recovery;

    public AiToolExecutor(
        IWorkspaceContext ws,
        MaterialLibraryService materials,
        SafetyGate safety,
        JigLibraryService? jigs = null,
        JobHistoryService? history = null,
        JobRecoveryService? recovery = null,
        LaserHourMeterService? hourMeter = null)
    {
        _ws = ws;
        _materials = materials;
        _safety = safety;
        _jigs = jigs ?? new JigLibraryService();
        _history = history ?? new JobHistoryService();
        _recovery = recovery ?? new JobRecoveryService();
        _hourMeter = hourMeter;
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(GeminiToolCall call, CancellationToken ct = default)
    {
        try
        {
            var args = call.Arguments;
            switch (call.Name)
            {
                case "get_workspace_state":
                    return ExecGetWorkspaceState();
                case "capture_camera_view":
                    return ExecCaptureCameraView();
                case "list_materials":
                    return ExecListMaterials(args);
                case "save_material_preset":
                    return ExecSaveMaterial(args);
                case "record_material_feedback":
                    return ExecRecordFeedback(args);
                case "enhance_active_image":
                    return ExecEnhanceImage(args);
                case "configure_image_engraving":
                    return ExecConfigureImageEngraving(args);
                case "configure_svg_layers":
                    return ExecConfigureSvgLayers(args);
                case "configure_cut_around":
                    return ExecConfigureCutAround(args);
                case "position_transform_job":
                    return ExecPositionTransform(args);
                case "create_quick_shape":
                    return ExecQuickShape(args);
                case "create_custom_craft":
                    return ExecCustomCraft(args);
                case "create_keychain_jig":
                    return ExecKeychainJig(args);
                case "list_keychain_jigs":
                    return ExecListKeychainJigs();
                case "engrave_keychain_jig_batch":
                    return ExecEngraveKeychainJigBatch(args);
                case "configure_app_settings":
                    return ExecConfigureAppSettings(args);
                case "create_material_test_grid":
                    return ExecMaterialTestGrid(args);
                case "configure_rotary_axis":
                    return ExecRotary(args);
                case "apply_rotary_transform":
                    return ExecApplyRotaryTransform(args);
                case "generate_finger_joint_box":
                    return ExecGenerateBox(args);
                case "generate_living_hinge":
                    return ExecGenerateLivingHinge(args);
                case "generate_jigsaw_overlay":
                    return ExecGenerateJigsaw(args);
                case "generate_auto_inlay":
                    return ExecGenerateInlay(args);
                case "generate_batch_code":
                    return ExecGenerateBatchCode(args);
                case "split_passthrough_job":
                    return ExecSplitPassThrough(args);
                case "get_maintenance_hour_meter":
                    return ExecGetMaintenanceStatus();
                case "check_material_safety":
                    return ExecCheckMaterialSafety(args);
                case "optimize_laser_spot":
                    return ExecOptimizeLaserSpot(args);
                case "generate_micro_calibration":
                    return ExecGenerateMicroCalibration(args);
                case "check_esp32_sd_dispatch":
                    return ExecCheckEsp32SdDispatch();
                case "get_lens_health_status":
                    return ExecGetLensHealthStatus(args);
                case "generate_product_mockup":
                    return ExecGenerateProductMockup(args);
                case "apply_machine_catalog_preset":
                    return ExecApplyMachineCatalogPreset(args);
                case "read_grbl_settings":
                    return await ExecReadGrblSettingsAsync(ct);
                case "export_gcode":
                    return ExecExportGCode(args);
                case "clear_workspace":
                    _ws.ClearWorkspace();
                    return new(OkJson(new { cleared = true }), "Mesa limpa");
                case "simulate_job_summary":
                    return ExecSimulateSummary();
                case "get_job_history":
                    return ExecGetJobHistory(args);
                case "request_resume_last_job":
                {
                    var cp = _recovery.LoadCheckpoint();
                    var p = _safety.CreateResumeJobAction(_ws, cp, GetIntN(args, "from_line"));
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_framing":
                {
                    var p = _safety.CreateFramingAction(_ws, GetStr(args, "mode"), GetIntN(args, "speed_mm_min"), GetIntN(args, "guide_power_s"), GetIntN(args, "loops"));
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_start_job":
                {
                    var p = _safety.CreateStartJobAction(_ws);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_machine_action":
                {
                    var actStr = GetStr(args, "action") ?? "GoOrigin";
                    var act = Enum.TryParse<MachineQuickAction>(actStr, true, out var parsed) ? parsed : MachineQuickAction.GoOrigin;
                    var p = _safety.CreateMachineAction(_ws, act, GetLengthMm(args, "dx_mm", 0), GetLengthMm(args, "dy_mm", 0), GetLengthMm(args, "dz_mm", 0), GetInt(args, "feed_mm_min", 2000));
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_job_control":
                {
                    var cmdStr = GetStr(args, "command") ?? "Pause";
                    var kind = Enum.TryParse<JobControlKind>(cmdStr, true, out var parsed) ? parsed : JobControlKind.Pause;
                    var p = _safety.CreateJobControlAction(_ws, kind);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_update_grbl_setting":
                {
                    int num = GetInt(args, "setting_number", 101);
                    double val = GetDouble(args, "value", 80);
                    var p = _safety.CreateUpdateSettingAction(_ws, num, val);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                default:
                    return new(ErrJson($"Ferramenta desconhecida: {call.Name}"), $"Erro: {call.Name}");
            }
        }
        catch (Exception ex)
        {
            return new(ErrJson(ex.Message), $"Falha em {call.Name}: {ex.Message}");
        }
    }

    private static string OkJson(object data) => JsonSerializer.Serialize(new { ok = true, data });
    private static string ErrJson(string err) => JsonSerializer.Serialize(new { ok = false, error = err });

    private static bool Has(Dictionary<string, JsonElement> d, string k) => d.ContainsKey(k) && d[k].ValueKind != JsonValueKind.Null;
    private static string? GetStr(Dictionary<string, JsonElement> d, string k) =>
        d.TryGetValue(k, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static int GetInt(Dictionary<string, JsonElement> d, string k, int def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetInt32(out var v) ? v : (el.TryGetDouble(out var dv) ? (int)Math.Round(dv) : def);
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv)) return sv;
            if (double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sdv)) return (int)Math.Round(sdv);
        }
        return def;
    }

    private static int? GetIntN(Dictionary<string, JsonElement> d, string k)
    {
        if (!d.TryGetValue(k, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number) return (int)Math.Round(el.GetDouble());
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv)) return sv;
            if (double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sdv)) return (int)Math.Round(sdv);
        }
        return null;
    }

    private static double GetDouble(Dictionary<string, JsonElement> d, string k, double def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString()?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
            return dv;
        return def;
    }

    private static double? GetDoubleN(Dictionary<string, JsonElement> d, string k)
    {
        if (!d.TryGetValue(k, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString()?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
            return dv;
        return null;
    }

    public static double? ParseLengthToMm(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            raw.Trim(),
            @"^\s*(?<val>[-+]?\d+(?:[.,]\d+)?)\s*(?<unit>mm|mil[ií]metros?|cm|cent[ií]metros?|m|metros?|pol|polegadas?|in|inch|inches|"")?\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        var numStr = m.Groups["val"].Value.Replace(',', '.');
        if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            return null;

        var unit = m.Groups["unit"].Value.ToLowerInvariant();
        double mult = unit switch
        {
            "cm" or "centimetro" or "centimetros" or "centímetro" or "centímetros" => 10.0,
            "m" or "metro" or "metros" => 1000.0,
            "in" or "inch" or "inches" or "pol" or "polegada" or "polegadas" or "\"" => 25.4,
            _ => 1.0
        };
        return val * mult;
    }

    private static double GetLengthMm(Dictionary<string, JsonElement> d, string mmKey, double def, string? cmKey = null) =>
        GetLengthMmN(d, mmKey, cmKey) ?? def;

    private static double? GetLengthMmN(Dictionary<string, JsonElement> d, string mmKey, string? cmKey = null)
    {
        if (d.TryGetValue(mmKey, out var el) && el.ValueKind != JsonValueKind.Null)
        {
            if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
            if (el.ValueKind == JsonValueKind.String)
            {
                var parsed = ParseLengthToMm(el.GetString());
                if (parsed.HasValue) return parsed.Value;
            }
        }

        if (!string.IsNullOrEmpty(cmKey) && d.TryGetValue(cmKey, out var cel) && cel.ValueKind != JsonValueKind.Null)
        {
            if (cel.ValueKind == JsonValueKind.Number) return cel.GetDouble() * 10.0;
            if (cel.ValueKind == JsonValueKind.String)
            {
                var s = cel.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s))
                {
                    bool hasUnit = System.Text.RegularExpressions.Regex.IsMatch(s, @"[a-zA-Z""]");
                    if (hasUnit)
                    {
                        var parsed = ParseLengthToMm(s);
                        if (parsed.HasValue) return parsed.Value;
                    }
                    else if (double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var cv))
                    {
                        return cv * 10.0;
                    }
                }
            }
        }

        return null;
    }

    private static bool GetBool(Dictionary<string, JsonElement> d, string k, bool def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False) return el.GetBoolean();
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim().ToLowerInvariant();
            if (s is "true" or "1" or "sim" or "yes") return true;
            if (s is "false" or "0" or "nao" or "não" or "no") return false;
        }
        return def;
    }

    private static List<string> GetStringList(Dictionary<string, JsonElement> d, string k)
    {
        var list = new List<string>();
        if (!d.TryGetValue(k, out var el)) return list;
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (s != null) list.Add(s.Trim());
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
                list.AddRange(raw.Split(new[] { '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        return list;
    }

    private static List<int> GetIntList(Dictionary<string, JsonElement> d, string k)
    {
        var list = new List<int>();
        if (!d.TryGetValue(k, out var el)) return list;
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var iv)) list.Add(iv);
                else if (item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString()?.Trim(), out var sv)) list.Add(sv);
            }
        }
        return list;
    }
}
