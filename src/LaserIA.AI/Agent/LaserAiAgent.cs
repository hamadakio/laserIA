using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public enum AgentEventType
{
    TextDelta = 0,
    ToolStarted = 1,
    ToolCompleted = 2,
    SafetyConfirmationRequired = 3,
    Done = 4,
    Error = 5,
    UsageUpdated = 6
}

public sealed record AiUsageStats(
    string ModelId,
    int Requests,
    int SessionPromptTokens,
    int SessionOutputTokens,
    int SessionThoughtsTokens,
    int SessionTotalTokens,
    int LastPromptTokens,
    int LastOutputTokens,
    int LastThoughtsTokens,
    int LastTotalTokens,
    int HistoryMessageCount,
    int MaxHistoryMessages,
    double LastLatencyMs,
    DateTime? LastRequestUtc,
    string UsageTier,
    string ThinkingLevel,
    bool DualModeEnabled,
    string PlannerModelId,
    string ExecutorModelId,
    string PlannerThinkingLevel,
    string ExecutorThinkingLevel,
    int PlannerRequests,
    int PlannerTotalTokens,
    int ExecutorRequests,
    int ExecutorTotalTokens,
    string Provider = "Gemini",
    string LastRouteUsed = "Cloud");

public sealed record AgentStreamEvent(
    AgentEventType Type,
    string? Text = null,
    string? ToolName = null,
    PendingSafetyAction? PendingAction = null,
    AiUsageStats? Usage = null);

public sealed class LaserAiAgent
{
    private const int MaxIterationsPerTurn = 10;
    private const int MaxHistoryWindow = 18;

    private readonly IGeminiClient _gemini;
    private readonly IWorkspaceContext _ws;
    private readonly MaterialLibraryService _materials;
    private readonly SafetyGate _safety;
    private readonly AiToolExecutor _executor;
    private readonly List<GeminiChatMessage> _history = new();
    private readonly List<GeminiToolDefinition> _tools = AiToolRegistry.GetAll();

    private string? _lastVisionImageName;
    private bool _visionSentForImage;

    // Live session usage telemetry
    private int _sessionRequests;
    private int _sessionPromptTokens;
    private int _sessionOutputTokens;
    private int _sessionThoughtsTokens;
    private int _sessionTotalTokens;
    private int _lastPromptTokens;
    private int _lastOutputTokens;
    private int _lastThoughtsTokens;
    private int _lastTotalTokens;
    private double _lastLatencyMs;
    private DateTime? _lastRequestUtc;
    private int _plannerRequests;
    private int _plannerTotalTokens;
    private int _executorRequests;
    private int _executorTotalTokens;
    private string _lastRouteUsed = "Cloud";

    public string LastRouteUsed => _lastRouteUsed;

    public static bool ShouldUseLocalHybridRoute(
        GeminiSettings settings,
        string userText,
        IReadOnlyCollection<GeminiMediaAttachment> media)
    {
        if (!settings.EnableHybridLocalCloudRouting) return false;
        if (media != null && media.Count > 0) return false;
        var low = (userText ?? string.Empty).Trim().ToLowerInvariant();
        if (low.Length == 0) return false;

        string[] cloudKeywords =
        {
            "foto", "imagem", "câmera", "camera", "rework", "retoque", "sketch", "rascunho",
            "mockup", "curar", "médico", "medico", "defeito", "lente", "olhe", "veja", "analise a mesa"
        };
        return !cloudKeywords.Any(k => low.Contains(k, StringComparison.Ordinal));
    }

    public PendingSafetyAction? PendingAction { get; private set; }

    public static string ComputeUsageTier(int sessionTotalTokens) => sessionTotalTokens switch
    {
        < 4000 => "Baixo",
        < 15000 => "Médio",
        < 40000 => "Alto",
        _ => "Muito Alto"
    };

    private static string FormatLevelPt(AiThinkingLevel level) => level switch
    {
        AiThinkingLevel.Off => "Mín",
        AiThinkingLevel.Low => "Baixo",
        AiThinkingLevel.Medium => "Médio",
        AiThinkingLevel.High => "Alto",
        _ => "Baixo"
    };

    public AiUsageStats GetUsageStats()
    {
        var g = _ws.Settings.Gemini;
        var activeModel = g.GetActiveModelId();
        var plannerModel = string.IsNullOrWhiteSpace(g.PlannerModelId) ? activeModel : g.PlannerModelId;
        var executorModel = string.IsNullOrWhiteSpace(g.ExecutorModelId) ? activeModel : g.ExecutorModelId;
        return new(
            ModelId: activeModel,
            Requests: _sessionRequests,
            SessionPromptTokens: _sessionPromptTokens,
            SessionOutputTokens: _sessionOutputTokens,
            SessionThoughtsTokens: _sessionThoughtsTokens,
            SessionTotalTokens: _sessionTotalTokens,
            LastPromptTokens: _lastPromptTokens,
            LastOutputTokens: _lastOutputTokens,
            LastThoughtsTokens: _lastThoughtsTokens,
            LastTotalTokens: _lastTotalTokens,
            HistoryMessageCount: _history.Count,
            MaxHistoryMessages: GetEffectiveHistoryWindow(),
            LastLatencyMs: Math.Round(_lastLatencyMs, 0),
            LastRequestUtc: _lastRequestUtc,
            UsageTier: ComputeUsageTier(_sessionTotalTokens),
            ThinkingLevel: g.ThinkingLevel.ToString(),
            DualModeEnabled: g.EnableDualModelOrchestration,
            PlannerModelId: plannerModel,
            ExecutorModelId: executorModel,
            PlannerThinkingLevel: g.PlannerThinkingLevel.ToString(),
            ExecutorThinkingLevel: g.ExecutorThinkingLevel.ToString(),
            PlannerRequests: _plannerRequests,
            PlannerTotalTokens: _plannerTotalTokens,
            ExecutorRequests: _executorRequests,
            ExecutorTotalTokens: _executorTotalTokens,
            Provider: g.Provider.ToString(),
            LastRouteUsed: _lastRouteUsed);
    }

    private int GetEffectiveHistoryWindow()
    {
        var g = _ws.Settings.Gemini;
        if (g.Provider != AiProviderKind.Gemini && g.LocalContextLength <= 4096)
            return 8;
        return MaxHistoryWindow;
    }

    public LaserAiAgent(
        IGeminiClient gemini,
        IWorkspaceContext ws,
        MaterialLibraryService materials,
        SafetyGate? safety = null,
        JigLibraryService? jigs = null,
        JobHistoryService? history = null,
        JobRecoveryService? recovery = null,
        LaserHourMeterService? hourMeter = null)
    {
        _gemini = gemini;
        _ws = ws;
        _materials = materials;
        _safety = safety ?? new SafetyGate();
        _executor = new AiToolExecutor(ws, materials, _safety, jigs, history, recovery, hourMeter);
    }

    public void ResetConversation()
    {
        _history.Clear();
        _visionSentForImage = false;
        _lastVisionImageName = null;
        PendingAction = null;
    }

    public void NotifyNewFileLoaded(string? fileName)
    {
        // Clear stale conversation turns whenever a new file is loaded or cleared so prior job parameters never leak
        _history.Clear();
        _visionSentForImage = false;
        _lastVisionImageName = null;
        PendingAction = null;
    }

    public void CancelPendingAction() => PendingAction = null;

    public async Task<SafetyExecutionResult> ConfirmPendingActionAsync(string? actionId = null, CancellationToken ct = default)
    {
        var pending = PendingAction;
        if (pending == null)
            return new(false, "Nenhuma ação física pendente para confirmar.", PhysicalActionType.Framing);

        if (!string.IsNullOrWhiteSpace(actionId) && !string.Equals(pending.Id, actionId, StringComparison.OrdinalIgnoreCase))
            return new(false, "A ação solicitada já expirou ou foi substituída.", pending.Type);

        PendingAction = null;
        var res = await _safety.ExecuteConfirmedAsync(pending, _ws, ct);

        _history.Add(GeminiChatMessage.User("Sim, confirmo executar a ação física."));
        if (res.Success && pending.Type == PhysicalActionType.Framing)
        {
            _history.Add(GeminiChatMessage.ModelText("Enquadramento (framing) executado com sucesso na mesa. O alinhamento está bom? Se quiser, posso solicitar o início da gravação/corte."));
        }
        else
        {
            _history.Add(GeminiChatMessage.ModelText(res.Message));
        }

        return res;
    }

    public async IAsyncEnumerable<AgentStreamEvent> SendMessageStreamAsync(
        string? userText,
        byte[]? audioBytes = null,
        string? audioMimeType = null,
        bool includeActiveImage = true,
        bool includeCameraBed = false,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var text = (userText ?? string.Empty).Trim();
        if (text.Length == 0 && (audioBytes == null || audioBytes.Length == 0))
            yield break;

        if (PendingAction != null && text.Length > 0)
        {
            if (IsAffirmative(text))
            {
                var confirmRes = await ConfirmPendingActionAsync(PendingAction.Id, ct);
                yield return new(AgentEventType.TextDelta, Text: confirmRes.Message);
                yield return new(AgentEventType.Done);
                yield break;
            }
            if (IsNegative(text))
            {
                CancelPendingAction();
                const string msg = "Ação cancelada. O trabalho permanece apenas no preview da mesa. Diga o que deseja ajustar.";
                _history.Add(GeminiChatMessage.User(text));
                _history.Add(GeminiChatMessage.ModelText(msg));
                yield return new(AgentEventType.TextDelta, Text: msg);
                yield return new(AgentEventType.Done);
                yield break;
            }
            PendingAction = null;
        }

        var media = new List<GeminiMediaAttachment>();
        var snap = _ws.GetSnapshotInfo();

        if (snap.HasActiveImage && _lastVisionImageName != null &&
            !string.Equals(_lastVisionImageName, snap.ActiveImageName, StringComparison.OrdinalIgnoreCase))
        {
            // Active image changed outside NotifyNewFileLoaded — prune stale context from previous image
            NotifyNewFileLoaded(snap.ActiveImageName);
        }

        bool providerAllowsVision = _ws.Settings.Gemini.Provider == AiProviderKind.Gemini || _ws.Settings.Gemini.LocalModelSupportsVision;

        if (providerAllowsVision && includeActiveImage && _ws.Settings.Gemini.AllowImageVision && snap.HasActiveImage)
        {
            if (!_visionSentForImage || !string.Equals(_lastVisionImageName, snap.ActiveImageName, StringComparison.OrdinalIgnoreCase))
            {
                var imgBytes = _ws.GetActiveImageBytes();
                if (imgBytes != null && imgBytes.Length > 0)
                {
                    var thumb = PhotoStudioProcessor.CreateVisionThumbnailJpeg(imgBytes, _ws.Settings.Gemini.MaxVisionPx);
                    media.Add(new GeminiMediaAttachment("image/jpeg", Convert.ToBase64String(thumb)));
                    _visionSentForImage = true;
                    _lastVisionImageName = snap.ActiveImageName;
                }
            }
        }

        if (providerAllowsVision && includeCameraBed && _ws.Settings.Gemini.AllowCameraVision)
        {
            var camJpeg = _ws.GetLatestCameraBedJpeg();
            if (camJpeg != null && camJpeg.Length > 0)
                media.Add(new GeminiMediaAttachment("image/jpeg", Convert.ToBase64String(camJpeg)));
        }

        if (audioBytes != null && audioBytes.Length > 0)
        {
            media.Add(new GeminiMediaAttachment(string.IsNullOrWhiteSpace(audioMimeType) ? "audio/webm" : audioMimeType, Convert.ToBase64String(audioBytes)));
            if (text.Length == 0)
                text = "Ouça o áudio do usuário em português e execute exatamente o que ele pediu no LaserIA.";
        }

        var enrichedText = AppendUnitConversionHint(text);
        _history.Add(GeminiChatMessage.User(enrichedText, media.ToArray()));

        var gSettings = _ws.Settings.Gemini;
        bool useDual = gSettings.EnableDualModelOrchestration;
        var activeModel = gSettings.GetActiveModelId();
        string plannerModel = string.IsNullOrWhiteSpace(gSettings.PlannerModelId) ? activeModel : gSettings.PlannerModelId;
        string executorModel = string.IsNullOrWhiteSpace(gSettings.ExecutorModelId) ? activeModel : gSettings.ExecutorModelId;
        string? planText = null;

        // PHASE 1 (Dual Mode): single tool-less planning call on the stronger Planner model
        if (useDual)
        {
            var plannerSettings = gSettings.CloneWithOverride(plannerModel, gSettings.PlannerThinkingLevel);
            var plannerSysPrompt = BuildPlannerSystemPrompt();
            var plannerHistory = TrimHistory(_history, GetEffectiveHistoryWindow());
            var planBuf = new StringBuilder();
            GeminiUsageMetadata? planUsage = null;
            string? planErr = null;
            var planSw = Stopwatch.StartNew();

            IAsyncEnumerator<GeminiStreamEvent>? planEnum = null;
            try
            {
                planEnum = _gemini.StreamChatAsync(plannerSettings, plannerSysPrompt, plannerHistory, Array.Empty<GeminiToolDefinition>(), ct).GetAsyncEnumerator(ct);
                while (true)
                {
                    bool moved;
                    try { moved = await planEnum.MoveNextAsync(); }
                    catch (Exception ex) { planErr = ex.Message; break; }
                    if (!moved) break;

                    var ev = planEnum.Current;
                    if (ev.Kind == GeminiStreamEventKind.TextDelta && !string.IsNullOrEmpty(ev.TextDelta))
                        planBuf.Append(ev.TextDelta);
                    else if (ev.Kind == GeminiStreamEventKind.Usage && ev.Usage != null)
                        planUsage = ev.Usage;
                }
            }
            finally
            {
                planSw.Stop();
                if (planEnum != null) await planEnum.DisposeAsync();
            }

            if (planErr == null)
            {
                RecordUsage(planUsage, planSw.Elapsed.TotalMilliseconds, isPlanner: true);
                yield return new(AgentEventType.UsageUpdated, Usage: GetUsageStats());
                planText = planBuf.ToString().Trim();
                yield return new(AgentEventType.ToolCompleted, Text: $"Plano ({plannerModel} • {FormatLevelPt(gSettings.PlannerThinkingLevel)}) pronto", ToolName: "planner");
            }
            else
            {
                yield return new(AgentEventType.ToolCompleted, Text: $"Planner ({plannerModel}) indisponível ({planErr}) — executando direto", ToolName: "planner");
            }
        }

        bool useHybridLocal = ShouldUseLocalHybridRoute(gSettings, text, media);
        var activeExecSettings = useHybridLocal
            ? gSettings.CloneWithOverride(gSettings.LocalModelId, AiThinkingLevel.Off)
            : (useDual
                ? gSettings.CloneWithOverride(executorModel, gSettings.ExecutorThinkingLevel)
                : gSettings.CloneWithOverride(activeModel, gSettings.ThinkingLevel));
        if (useHybridLocal)
        {
            activeExecSettings.Provider = gSettings.HybridLocalProvider;
            _lastRouteUsed = "Local";
        }
        else
        {
            _lastRouteUsed = gSettings.Provider == AiProviderKind.Gemini ? "Cloud" : "Local";
        }

        // PHASE 2 (or Single Mode): tool-calling execution loop
        for (int iter = 0; iter < MaxIterationsPerTurn; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var sysPrompt = BuildSystemPrompt(planText);
            var payloadHistory = TrimHistory(_history, GetEffectiveHistoryWindow());

            var turnText = new StringBuilder();
            var turnCalls = new List<GeminiToolCall>();
            string? streamErr = null;
            GeminiUsageMetadata? iterUsage = null;
            var sw = Stopwatch.StartNew();

            IAsyncEnumerator<GeminiStreamEvent>? enumerator = null;
            try
            {
                enumerator = _gemini.StreamChatAsync(activeExecSettings, sysPrompt, payloadHistory, _tools, ct).GetAsyncEnumerator(ct);
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync();
                    }
                    catch (Exception ex)
                    {
                        streamErr = ex.Message;
                        break;
                    }
                    if (!moved) break;

                    var ev = enumerator.Current;
                    if (ev.Kind == GeminiStreamEventKind.TextDelta && !string.IsNullOrEmpty(ev.TextDelta))
                    {
                        turnText.Append(ev.TextDelta);
                        yield return new(AgentEventType.TextDelta, Text: ev.TextDelta);
                    }
                    else if (ev.Kind == GeminiStreamEventKind.ToolCall && ev.ToolCall != null)
                    {
                        turnCalls.Add(ev.ToolCall);
                    }
                    else if (ev.Kind == GeminiStreamEventKind.Usage && ev.Usage != null)
                    {
                        iterUsage = ev.Usage;
                    }
                }
            }
            finally
            {
                sw.Stop();
                if (enumerator != null) await enumerator.DisposeAsync();
            }

            if (streamErr != null && useHybridLocal && iter == 0 && turnText.Length == 0)
            {
                // Transparent fallback to Cloud Gemini if local model is offline/unreachable
                useHybridLocal = false;
                _lastRouteUsed = "Cloud (Fallback)";
                activeExecSettings = gSettings.CloneWithOverride(gSettings.ModelId, gSettings.ThinkingLevel);
                activeExecSettings.Provider = AiProviderKind.Gemini;
                yield return new(AgentEventType.ToolCompleted, Text: "Modelo local indisponível — usando Gemini na nuvem automaticamente", ToolName: "hybrid_router");
                iter--;
                continue;
            }

            if (streamErr != null)
            {
                yield return new(AgentEventType.Error, Text: streamErr);
                yield break;
            }

            RecordUsage(iterUsage, sw.Elapsed.TotalMilliseconds, isPlanner: false);
            yield return new(AgentEventType.UsageUpdated, Usage: GetUsageStats());

            if (turnCalls.Count == 0)
            {
                _history.Add(GeminiChatMessage.ModelText(turnText.ToString()));
                yield return new(AgentEventType.Done, PendingAction: PendingAction);
                yield break;
            }

            _history.Add(GeminiChatMessage.ModelToolCalls(turnText.Length > 0 ? turnText.ToString() : null, turnCalls));

            foreach (var tc in turnCalls)
            {
                yield return new(AgentEventType.ToolStarted, ToolName: tc.Name);
                var outcome = await _executor.ExecuteAsync(tc, ct);
                yield return new(AgentEventType.ToolCompleted, Text: outcome.HumanSummary, ToolName: tc.Name);

                if (outcome.PendingAction != null)
                {
                    PendingAction = outcome.PendingAction;
                    yield return new(AgentEventType.SafetyConfirmationRequired, PendingAction: outcome.PendingAction);
                }

                _history.Add(GeminiChatMessage.ToolResult(tc.Name, outcome.ResultJson));
                if (outcome.CapturedMedia != null)
                {
                    _history.Add(GeminiChatMessage.User("[SISTEMA: Segue a foto atual capturada da câmera da mesa para sua análise visual.]", outcome.CapturedMedia));
                }
            }
        }

        yield return new(AgentEventType.Done, PendingAction: PendingAction);
    }

    private void RecordUsage(GeminiUsageMetadata? usage, double latencyMs, bool isPlanner)
    {
        _sessionRequests++;
        _lastLatencyMs = latencyMs;
        _lastRequestUtc = DateTime.UtcNow;

        if (isPlanner) _plannerRequests++;
        else _executorRequests++;

        if (usage != null)
        {
            _sessionPromptTokens += usage.PromptTokens;
            _sessionOutputTokens += usage.OutputTokens;
            _sessionThoughtsTokens += usage.ThoughtsTokens;
            _sessionTotalTokens += usage.TotalTokens;
            _lastPromptTokens = usage.PromptTokens;
            _lastOutputTokens = usage.OutputTokens;
            _lastThoughtsTokens = usage.ThoughtsTokens;
            _lastTotalTokens = usage.TotalTokens;

            if (isPlanner) _plannerTotalTokens += usage.TotalTokens;
            else _executorTotalTokens += usage.TotalTokens;
        }
    }

    private string BuildPlannerSystemPrompt()
    {
        var sb = new StringBuilder();
        sb.Append(BuildSystemPrompt(planText: null));
        sb.AppendLine();
        sb.AppendLine("MODO PLANEJADOR (SEM EXECUÇÃO DIRETA):");
        sb.AppendLine("Produza apenas um plano numerado conciso (máximo 10 linhas) dizendo exatamente quais ferramentas chamar e com quais parâmetros numéricos exatos (em mm, mm/min, %, passes, cross_hatch, separate_parts, part_merge_gap_mm, margin_mm). Para imagem SOMENTE DE CORTE, priorize tool='Vectorize', M3, 150 mm/min, 98%, passes=1, air_assist=true, preserve_cut_around=false e mantenha tamanho/posição existentes. Não escreva resposta longa ao usuário.");
        return sb.ToString();
    }

    private string BuildSystemPrompt(string? planText = null)
    {
        var snap = _ws.GetSnapshotInfo();
        var mp = _ws.Settings.Machine;
        var t = _ws.Machine.Telemetry;

        var sb = new StringBuilder();
        var programGuide = ProgramGuideBuilder.BuildGuide(_ws.Settings.Gemini, mp, _tools);
        if (!string.IsNullOrWhiteSpace(programGuide))
        {
            sb.AppendLine(programGuide);
            sb.AppendLine();
        }
        sb.AppendLine("Você é o Copiloto IA-First do LaserIA (sucessor moderno do LaserGRBL), especialista em gravação e corte a laser.");
        sb.AppendLine("Responda sempre em português do Brasil, de forma clara, prática e segura.");
        sb.AppendLine();
        sb.AppendLine("PERFIL DA MÁQUINA E MESA:");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Máquina: {0} | Tipo: {1} ({2:0.#}W) | Firmware: {3} | Air Assist: {4}",
            mp.MachineName, mp.LaserType, mp.OpticalPowerWatts, mp.Firmware, mp.HasAirAssist ? "Sim" : "Não"));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Mesa: {0:0} x {1:0} mm ({2:0.#} x {3:0.#} cm) | MaxPWM: S{4} | Conectado: {5} ({6})",
            mp.BedWidthMm, mp.BedHeightMm, mp.BedWidthMm / 10.0, mp.BedHeightMm / 10.0, mp.MaxPwm, t.IsConnected ? "Sim" : "Não", t.RawState));
        sb.AppendLine(snap.HasActiveImage
            ? $"- Imagem raster ativa: {snap.ActiveImageName} ({snap.ImageWidthPx}x{snap.ImageHeightPx} px)"
            : "- Nenhuma imagem raster carregada.");
        if (snap.HasActiveSvg)
            sb.AppendLine($"- Vetor SVG/DXF ativo: {snap.ActiveSvgName} ({snap.Layers.Count} camadas)");
        if (snap.HasJob)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "- Trabalho na mesa: {0} | {1} linhas | Área {2:0.1}x{3:0.1}mm ({4:0.2}x{5:0.2}cm) em X{6:0.1} Y{7:0.1}",
                snap.JobName, snap.LineCount, snap.DrawingBounds.Width, snap.DrawingBounds.Height, snap.DrawingBounds.Width / 10.0, snap.DrawingBounds.Height / 10.0, snap.DrawingBounds.MinX, snap.DrawingBounds.MinY));
            var ca = snap.CutAround;
            sb.AppendLine(ca.Enabled
                ? string.Format(CultureInfo.InvariantCulture,
                    "  * CutAround ATIVO: Formato={0} | SeparateParts={1} | PartMergeGapMm={2:0.#} | Internos={3} | Peças={4} | Margem={5:0.#}mm | Vel={6}mm/min | Pot={7}% | Passadas={8}",
                    ca.Shape, ca.SeparateParts, ca.PartMergeGapMm, _ws.Document.CutAroundInnerCount, Math.Max(0, _ws.Document.CutAroundPolygons.Count - _ws.Document.CutAroundInnerCount), ca.MarginMm, ca.SpeedMmMin, ca.PowerPercent, ca.Passes)
                : "  * CutAround: Desligado");
        }
        if (snap.LastRasterConfig != null)
        {
            var rc = snap.LastRasterConfig;
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "- Config Raster Atual: Modo={0} | Laser={1} | Vel={2}mm/min | Pot={3}% | Passadas={4} | CrossHatch={5} | Relevo={6} | Limpeza={7} | ZStep={8:0.##}mm | AirAssist={9} | Qualidade={10:0.#} L/mm | Invert={11}",
                rc.Tool, rc.LaserMode, rc.SpeedMmMin, rc.MaxPowerPct, rc.Passes, rc.CrossHatch, rc.ReliefMode, rc.CleanupPass, rc.ZStepMm, rc.AirAssist, rc.QualityLinesPerMm, rc.PhotoOptions.Invert));
        }
        if (snap.ActiveJig != null)
        {
            sb.AppendLine($"- Gabarito Ativo: {snap.ActiveJig.Name} ({snap.ActiveJig.GridCols}x{snap.ActiveJig.GridRows} = {snap.ActiveJig.GridCols * snap.ActiveJig.GridRows} slots, folga {snap.ActiveJig.ClearanceMm:0.##}mm)");
        }
        sb.AppendLine($"- Câmera Wi-Fi: {(snap.CameraHasFrame ? (snap.CameraIsCalibrated ? "Frame disponível (Calibrada em mm)" : "Frame disponível (Não calibrada)") : "Sem frame ainda")}");

        var recent = _materials.GetRecentHistory(3);
        if (recent.Count > 0)
        {
            sb.AppendLine("- Últimos aprendizados do usuário:");
            foreach (var h in recent)
                sb.AppendLine($"  * {h.MaterialName} ({h.Operation}): {h.Outcome} @ {h.UsedSpeedMmMin}mm/min {h.UsedPowerPct}% -> {h.AppliedAdjustment}");
        }

        sb.AppendLine();
        sb.AppendLine("REGRAS OPERACIONAIS, PRECISÃO E SEGURANÇA:");
        sb.AppendLine("1. Ao citar um material (MDF, compensado, acrílico, couro, etc.), chame 'list_materials' primeiro para consultar os parâmetros e aprendizados locais.");
        sb.AppendLine("2. NUNCA diga que alterou velocidade, potência, passadas, baixo relevo ou corte sem antes chamar a ferramenta correspondente e receber 'ok: true' NESTE turno. Cite exatamente os números retornados pela ferramenta.");
        sb.AppendLine("3. Para gravação em 'baixo relevo' / profunda: chame 'configure_image_engraving' com velocidade mais baixa (ex: 800-1800 mm/min), potência alta (ex: 75-95%), passes de 2 a 4, cross_hatch=true e air_assist=true (e z_step_mm se o usuário pedir descida de foco/Z).");
        sb.AppendLine("4. Para peças separadas ou vários caracteres/palavras na mesma imagem (ex: kanjis, letras, adesivos separados por espaço em branco): chame 'configure_cut_around' com shape='Contour', separate_parts=true, include_inner_cuts=false (evite auto-corte cego em detalhes decorativos/letras como '0' e '6'!) e margin_mm=0 (corte justo/exato para encaixes; só use margin_mm > 0 se o usuário pedir borda externa estilo adesivo). Quando o usuário quiser cortes internos específicos (rasgos de encaixe, furos, janelas), adicione-os explicitamente via 'add_inner_cuts' (com x_pct/y_pct/width_pct/height_pct ou coordenadas em mm) ou oriente-o a clicar no botão '✂️ Cortes Internos' da barra inferior para selecionar áreas candidatas ou inserir retângulo/círculo diretamente sobre a imagem. Se um caractere tiver traços próximos que devem ficar juntos na mesma peça (como radicais de kanji), use part_merge_gap_mm entre 1.5 e 3.0 mm.");
        sb.AppendLine("5. Se o usuário pedir para criar chaveiro/tag/plaquinha por texto, use 'create_custom_craft' (aplicando velocidades/potências do material citado).");
        sb.AppendLine("6. Para gravar uma imagem e cortar em volta: chame 'configure_image_engraving' (M4) e depois 'configure_cut_around' (M3, margin_mm=0 por padrão e include_inner_cuts=false salvo se o usuário pedir explicitamente detecção automática). Explique que a ordem é 1º Gravação -> 2º Cortes internos (se adicionados) -> 3º Corte externo.");
        sb.AppendLine("6b. IMAGEM SOMENTE DE CORTE (SEM GRAVAÇÃO): Quando o usuário pedir apenas corte (sem gravação), priorize 'configure_image_engraving' com tool='Vectorize', laser_mode='M3', speed_mm_min=150, max_power_pct=98, passes=1, air_assist=true, preserve_cut_around=false (salvo se o usuário especificar outros valores). NÃO faça gravação Line2Line/Dithering antes, NÃO chame 'configure_cut_around' por cima (para não cortar 2 vezes) e NÃO altere o tamanho nem a posição já colocados na mesa (omita width_mm/height_mm/offset_x_mm/offset_y_mm e não chame position_transform_job se o usuário não pediu para mover ou redimensionar).");
        sb.AppendLine("7. Se o usuário pedir para olhar a mesa ou posicionar sobre uma peça física visível, chame 'capture_camera_view' e use as coordenadas da imagem calibrada.");
        sb.AppendLine("8. Se o usuário relatar que um corte/gravação ficou claro, escuro ou não cortou, use 'record_material_feedback' para aprender e ajustar o preset.");
        sb.AppendLine("9. CONVERSÃO DE MEDIDAS (OBRIGATÓRIO): 1 cm = 10 mm e 1 pol = 25,4 mm. Sempre que o usuário informar medidas em cm ou pol, converta exatamente antes de chamar as ferramentas (ou use os campos *_cm). Se o usuário especificar apenas ALTURA, passe somente height_mm/height_cm (sem width_mm conflitante) para manter a proporção. Sempre informe o tamanho final em mm e cm.");
        sb.AppendLine("10. NUNCA execute movimento físico ou disparo de laser direto. Após preparar na mesa, ofereça 'request_framing' para mostrar a área e aguarde confirmação.");
        if (!string.IsNullOrWhiteSpace(planText))
        {
            sb.AppendLine();
            sb.AppendLine("PLANO DO MODELO PENSADOR (SIGA FIELMENTE COM AS FERRAMENTAS):");
            sb.AppendLine(planText);
        }
        return sb.ToString();
    }

    private static readonly System.Text.RegularExpressions.Regex UnitMentionRegex = new(
        @"(?<![\w.,])(?<val>\d+(?:[.,]\d+)?)\s*(?<unit>cent[ií]metros?|cm|polegadas?|pol|inches|inch)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string AppendUnitConversionHint(string userText)
    {
        if (string.IsNullOrWhiteSpace(userText)) return userText;
        var matches = UnitMentionRegex.Matches(userText);
        if (matches.Count == 0) return userText;

        var hints = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            var raw = m.Value.Trim();
            if (!seen.Add(raw)) continue;
            var mm = AiToolExecutor.ParseLengthToMm(raw);
            if (!mm.HasValue) continue;
            hints.Add(string.Format(CultureInfo.InvariantCulture, "{0} = {1:0.##} mm", raw, mm.Value));
        }

        if (hints.Count == 0) return userText;
        return $"{userText}\n[CONVERSÃO EXATA DE MEDIDAS: {string.Join("; ", hints)} — passe sempre os valores exatos em mm (ou *_cm) nas ferramentas.]";
    }

    private static List<GeminiChatMessage> TrimHistory(List<GeminiChatMessage> src, int max = MaxHistoryWindow)
    {
        int start = 0;
        if (src.Count > max)
        {
            start = src.Count - max;
            // Always start on a plain user message (never mid tool-call/tool-result turn)
            while (start < src.Count && !(src[start].Role == "user" && src[start].ToolCalls.Count == 0))
                start++;
            if (start >= src.Count)
            {
                start = src.FindLastIndex(m => m.Role == "user" && m.ToolCalls.Count == 0);
                if (start < 0) start = 0;
            }
        }

        var slice = src.Skip(start).ToList();
        int keepAttachmentsFrom = Math.Max(0, slice.Count - 4);
        var trimmed = new List<GeminiChatMessage>(slice.Count);
        for (int i = 0; i < slice.Count; i++)
        {
            var m = slice[i];
            if (i < keepAttachmentsFrom && m.Attachments.Count > 0)
            {
                trimmed.Add(new GeminiChatMessage
                {
                    Role = m.Role,
                    Text = m.Text,
                    ToolCalls = m.ToolCalls,
                    ToolResponseName = m.ToolResponseName,
                    ToolResponseJson = m.ToolResponseJson
                });
            }
            else
            {
                trimmed.Add(m);
            }
        }
        return trimmed;
    }

    private static bool IsAffirmative(string text)
    {
        var norm = text.Trim().ToLowerInvariant().TrimEnd('.', '!', '?');
        return norm is "sim" or "s" or "ok" or "pode" or "pode sim" or "pode mostrar" or "pode comecar" or "pode começar" or "pode iniciar" or "confirmo" or "confirmar" or "vai" or "executar";
    }

    private static bool IsNegative(string text)
    {
        var norm = text.Trim().ToLowerInvariant().TrimEnd('.', '!', '?');
        return norm is "nao" or "não" or "n" or "cancelar" or "cancela" or "parar" or "abortar" or "nao agora" or "não agora";
    }
}
