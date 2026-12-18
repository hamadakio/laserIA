using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Raster;
using LaserIA.Core.Materials;

namespace LaserIA.AI.Agent;

public enum AgentEventType
{
    TextDelta = 0,
    ToolStarted = 1,
    ToolCompleted = 2,
    SafetyConfirmationRequired = 3,
    Done = 4,
    Error = 5
}

public sealed record AgentStreamEvent(
    AgentEventType Type,
    string? Text = null,
    string? ToolName = null,
    PendingSafetyAction? PendingAction = null);

public sealed class LaserAiAgent
{
    private const int MaxIterationsPerTurn = 10;

    private readonly IGeminiClient _gemini;
    private readonly IWorkspaceContext _ws;
    private readonly MaterialLibraryService _materials;
    private readonly SafetyGate _safety;
    private readonly AiToolExecutor _executor;
    private readonly List<GeminiChatMessage> _history = new();
    private readonly List<GeminiToolDefinition> _tools = AiToolRegistry.GetAll();

    private string? _lastVisionImageName;
    private bool _visionSentForImage;

    public PendingSafetyAction? PendingAction { get; private set; }

    public LaserAiAgent(
        IGeminiClient gemini,
        IWorkspaceContext ws,
        MaterialLibraryService materials,
        SafetyGate? safety = null)
    {
        _gemini = gemini;
        _ws = ws;
        _materials = materials;
        _safety = safety ?? new SafetyGate();
        _executor = new AiToolExecutor(ws, materials, _safety);
    }

    public void ResetConversation()
    {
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
            _history.Add(GeminiChatMessage.User("[SISTEMA: Enquadramento (framing) executado com sucesso na mesa. Pergunte se o alinhamento está bom e ofereça request_start_job se desejar iniciar.]"));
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

        if (includeActiveImage && _ws.Settings.Gemini.AllowImageVision && snap.HasActiveImage)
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

        if (includeCameraBed && _ws.Settings.Gemini.AllowCameraVision)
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

        _history.Add(GeminiChatMessage.User(text, media.ToArray()));

        for (int iter = 0; iter < MaxIterationsPerTurn; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var sysPrompt = BuildSystemPrompt();
            var payloadHistory = TrimHistory(_history);

            var turnText = new StringBuilder();
            var turnCalls = new List<GeminiToolCall>();
            string? streamErr = null;

            IAsyncEnumerator<GeminiStreamEvent>? enumerator = null;
            try
            {
                enumerator = _gemini.StreamChatAsync(_ws.Settings.Gemini, sysPrompt, payloadHistory, _tools, ct).GetAsyncEnumerator(ct);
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
                }
            }
            finally
            {
                if (enumerator != null) await enumerator.DisposeAsync();
            }

            if (streamErr != null)
            {
                yield return new(AgentEventType.Error, Text: streamErr);
                yield break;
            }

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

    private string BuildSystemPrompt()
    {
        var snap = _ws.GetSnapshotInfo();
        var mp = _ws.Settings.Machine;
        var t = _ws.Machine.Telemetry;

        var sb = new StringBuilder();
        sb.AppendLine("Você é o Copiloto IA-First do LaserIA (sucessor moderno do LaserGRBL), especialista em gravação e corte a laser.");
        sb.AppendLine("Responda sempre em português do Brasil, de forma clara, prática e segura.");
        sb.AppendLine();
        sb.AppendLine("PERFIL DA MÁQUINA E MESA:");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Máquina: {0} | Tipo: {1} ({2:0.#}W) | Firmware: {3} | Air Assist: {4}",
            mp.MachineName, mp.LaserType, mp.OpticalPowerWatts, mp.Firmware, mp.HasAirAssist ? "Sim" : "Não"));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Mesa: {0:0} x {1:0} mm | MaxPWM: S{2} | Conectado: {3} ({4})",
            mp.BedWidthMm, mp.BedHeightMm, mp.MaxPwm, t.IsConnected ? "Sim" : "Não", t.RawState));
        sb.AppendLine(snap.HasActiveImage
            ? $"- Imagem raster ativa: {snap.ActiveImageName} ({snap.ImageWidthPx}x{snap.ImageHeightPx} px)"
            : "- Nenhuma imagem raster carregada.");
        if (snap.HasActiveSvg)
            sb.AppendLine($"- Vetor SVG/DXF ativo: {snap.ActiveSvgName} ({snap.Layers.Count} camadas)");
        if (snap.HasJob)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "- Trabalho na mesa: {0} | {1} linhas | Área {2:0.1}x{3:0.1}mm em X{4:0.1} Y{5:0.1} | CutAround: {6}",
                snap.JobName, snap.LineCount, snap.DrawingBounds.Width, snap.DrawingBounds.Height, snap.DrawingBounds.MinX, snap.DrawingBounds.MinY,
                snap.CutAround.Enabled ? snap.CutAround.Shape.ToString() : "Desligado"));
        sb.AppendLine($"- Câmera Wi-Fi: {(snap.CameraHasFrame ? (snap.CameraIsCalibrated ? "Frame disponível (Calibrada em mm)" : "Frame disponível (Não calibrada)") : "Sem frame ainda")}");

        var recent = _materials.GetRecentHistory(3);
        if (recent.Count > 0)
        {
            sb.AppendLine("- Últimos aprendizados do usuário:");
            foreach (var h in recent)
                sb.AppendLine($"  * {h.MaterialName} ({h.Operation}): {h.Outcome} @ {h.UsedSpeedMmMin}mm/min {h.UsedPowerPct}% -> {h.AppliedAdjustment}");
        }

        sb.AppendLine();
        sb.AppendLine("REGRAS OPERACIONAIS E DE SEGURANÇA:");
        sb.AppendLine("1. Ao citar um material (MDF, compensado, acrílico, couro, etc.), chame 'list_materials' primeiro para consultar os parâmetros e aprendizados locais.");
        sb.AppendLine("2. Se o usuário pedir para criar chaveiro/tag/plaquinha por texto, use 'create_custom_craft' (aplicando velocidades/potências do material citado).");
        sb.AppendLine("3. Para gravar uma imagem e cortar em volta: chame 'configure_image_engraving' (M4) e depois 'configure_cut_around' (M3). Explique que a ordem é 1º Gravação -> 2º Corte.");
        sb.AppendLine("4. Se o usuário pedir para olhar a mesa ou posicionar sobre uma peça física visível, chame 'capture_camera_view' e use as coordenadas da imagem calibrada.");
        sb.AppendLine("5. Se o usuário relatar que um corte/gravação ficou claro, escuro ou não cortou, use 'record_material_feedback' para aprender e ajustar o preset.");
        sb.AppendLine("6. NUNCA execute movimento físico ou disparo de laser direto. Após preparar na mesa, ofereça 'request_framing' para mostrar a área e aguarde confirmação.");
        return sb.ToString();
    }

    private static List<GeminiChatMessage> TrimHistory(List<GeminiChatMessage> src)
    {
        const int max = 36;
        if (src.Count <= max) return new List<GeminiChatMessage>(src);
        int start = src.Count - max;
        while (start < src.Count && src[start].Role != "user")
            start++;
        return src.Skip(start).ToList();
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
