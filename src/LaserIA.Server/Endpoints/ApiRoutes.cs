using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.Server.Endpoints;

public static class ApiRoutes
{
    public static void MapLaserIaApis(this WebApplication app)
    {
        WorkspaceRoutes.Map(app);
        CamRoutes.Map(app);
        MachineRoutes.Map(app);
        AiRoutes.Map(app);
        MonitorAndSettingsRoutes.Map(app);
        AdvancedRoutes.Map(app);
        Tts10AiRoutes.Map(app);
    }

    public sealed record SaveJigDto(JigPreset Jig, bool SetActive = true);
    public sealed record JigCutDto(JigPreset Jig, bool SavePreset = true);
    public sealed record ParseJigCsvDto(string? CsvText, int MaxSlots = 900);
    public sealed record RampTestDto(double LengthMm = 120.0, int LineCount = 5, double SpacingMm = 3.0, int SpeedMmMin = 1500, int PowerPct = 35);
    public sealed record ResumeCheckpointDto(int? FromLine = null);
    public sealed record TransformRequestDto(double? MoveToX, double? MoveToY, bool CenterOnBed, bool ResetToOrigin, double? TranslateDx, double? TranslateDy, double? RotateDeg, double? ScaleFactor, double? TargetWidthMm = null, double? TargetHeightMm = null, bool KeepAspectRatio = true);
    public sealed record Point2Dto(double X, double Y);
    public sealed record AddInnerCutDto(InnerCutShape Shape, double MinX, double MinY, double MaxX, double MaxY, double CornerRadiusMm = 0, List<Point2Dto>? Points = null);
    public sealed record ToggleInnerCutAtDto(double X, double Y);
    public sealed record CuttingTestDto(int MinSpeed, int MaxSpeed, int Steps, int PowerPct, int Passes);
    public sealed record ConnectRequestDto(string? Mode, string? PortOrHost, int Port, int BaudRate, string? Firmware);
    public sealed record JogDto(double Dx, double Dy, double Dz, int Feed);
    public sealed record RawCommandDto(string Command);
    public sealed record OverrideDto(string Target, int Delta);
    public sealed record GrblSettingWriteDto(int Key, double Value);
    public sealed record RotaryCalcDto(RotaryMechanism Mechanism, double ObjectDiameterMm, double RollerDiameterMm, double MotorStepsPerRev, double GearRatio);
    public sealed record MaterialFeedbackDto(string MaterialName, string Operation, FeedbackOutcome Outcome, int UsedSpeed, int UsedPowerPct, int UsedPasses, string Note, bool AutoAdjust = true);
    public sealed record CameraCalibrateDto(double[] SourcePointsNorm, double OverlayOpacity, bool IsCalibrated = true);
    public sealed record AiChatDto(string? Message, bool IncludeCamera);
    public sealed record TestApiKeyDto(string? ApiKey, string? ModelId, AiProviderKind? Provider = null, string? LocalEndpointUrl = null, string? LocalApiKey = null);
    public sealed record ListModelsDto(string? ApiKey, AiProviderKind? Provider = null, string? LocalEndpointUrl = null, string? LocalApiKey = null);
    public sealed record NotificationUpdateDto(
        bool EnableExternalNotifications,
        string? Provider,
        string? NtfyServerUrl,
        string? NtfyTopic,
        string? TelegramBotToken,
        string? TelegramChatId,
        string? WebhookUrl,
        bool NotifyOnComplete,
        bool NotifyOnAlarm,
        int NotifyMilestonePct,
        string? RemoteControlPin = null);
    public sealed record AiOrchestrationDto(
        AiThinkingLevel? ThinkingLevel = null,
        bool? EnableDualModelOrchestration = null,
        string? PlannerModelId = null,
        string? ExecutorModelId = null,
        AiThinkingLevel? PlannerThinkingLevel = null,
        AiThinkingLevel? ExecutorThinkingLevel = null);
    public sealed record SettingsUpdateDto(
        MachineProfile? Machine,
        string? GeminiApiKey,
        string? GeminiModelId,
        double? Temperature,
        bool? AllowImageVision,
        bool? AllowCameraVision,
        bool? VoiceAutoSpeakReplies,
        AiThinkingLevel? ThinkingLevel = null,
        bool? EnableDualModelOrchestration = null,
        string? PlannerModelId = null,
        string? ExecutorModelId = null,
        AiThinkingLevel? PlannerThinkingLevel = null,
        AiThinkingLevel? ExecutorThinkingLevel = null,
        AiProviderKind? Provider = null,
        string? LocalEndpointUrl = null,
        string? LocalModelId = null,
        string? LocalApiKey = null,
        bool? LocalModelSupportsTools = null,
        bool? LocalModelSupportsVision = null,
        int? LocalContextLength = null,
        bool? IncludeProgramGuide = null,
        string? ProgramGuideProfile = null,
        bool? AutoGenerateCapabilityManifest = null,
        string? CustomSystemInstructions = null,
        NotificationUpdateDto? Notifications = null,
        bool? EnableHybridLocalCloudRouting = null,
        AiProviderKind? HybridLocalProvider = null);
}
