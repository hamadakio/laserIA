using System.Text;
using System.Text.Json;

namespace LaserIA.Core.Settings;

public enum LaserType
{
    Diode = 0,
    CO2 = 1,
    Fiber = 2,
    Infrared = 3
}

public enum FirmwareKind
{
    Grbl = 0,
    Marlin = 1,
    Smoothie = 2,
    VigoWork = 3
}

public sealed class MachineProfile
{
    public string MachineName { get; set; } = "Laser Diodo 10W";
    public LaserType LaserType { get; set; } = LaserType.Diode;
    public double OpticalPowerWatts { get; set; } = 10.0;
    public double BedWidthMm { get; set; } = 400.0;
    public double BedHeightMm { get; set; } = 400.0;
    public int MaxPwm { get; set; } = 1000;
    public int MaxSpeedMmMin { get; set; } = 10000;
    public bool HasAirAssist { get; set; } = true;
    public bool EnforceBedLimits { get; set; } = true;
    public FirmwareKind Firmware { get; set; } = FirmwareKind.Grbl;
    public int DefaultFramingSpeed { get; set; } = 2400;
    public int DefaultFramingPowerS { get; set; } = 10;
    public int DefaultFramingLoops { get; set; } = 1;
    public bool ReturnToOriginOnJobComplete { get; set; } = true;
    public double ReturnOriginXMm { get; set; } = 0.0;
    public double ReturnOriginYMm { get; set; } = 0.0;
    public string CurrencySymbol { get; set; } = "R$";
    public double ElectricityCostPerKwh { get; set; } = 0.95;
    public double MachinePowerDrawWatts { get; set; } = 120.0;
    public double MaterialCostPerM2 { get; set; } = 45.0;
    public double MachineHourlyRate { get; set; } = 0.0;
    public int ExhaustPostJobSeconds { get; set; } = 0;
    public string ExhaustOnCommand { get; set; } = "M7";
    public string ExhaustOffCommand { get; set; } = "M9";
    public bool UseM7ForLowAir { get; set; } = true;
    public bool HasMotorizedZ { get; set; } = false;
    public double ManualFocusDistanceMm { get; set; } = 23.0;
    public double LaserSpotMm { get; set; } = 0.08;
    public int SafeDualYMaxAccelMmSec2 { get; set; } = 400;
    public string Esp32Host { get; set; } = string.Empty;
    public int Esp32HttpPort { get; set; } = 80;
    public int SdAutoSuggestMinLines { get; set; } = 50000;
    public int SdAutoSuggestMinMinutes { get; set; } = 20;

    public void ValidateAndClamp()
    {
        if (string.IsNullOrWhiteSpace(MachineName)) MachineName = "Laser GRBL";
        OpticalPowerWatts = Math.Clamp(OpticalPowerWatts, 0.5, 500.0);
        BedWidthMm = Math.Clamp(BedWidthMm, 50.0, 3000.0);
        BedHeightMm = Math.Clamp(BedHeightMm, 50.0, 3000.0);
        MaxPwm = Math.Clamp(MaxPwm, 100, 100000);
        MaxSpeedMmMin = Math.Clamp(MaxSpeedMmMin, 500, 60000);
        DefaultFramingSpeed = Math.Clamp(DefaultFramingSpeed, 100, 20000);
        DefaultFramingPowerS = Math.Clamp(DefaultFramingPowerS, 0, 200);
        DefaultFramingLoops = Math.Clamp(DefaultFramingLoops, 1, 10);
        ReturnOriginXMm = double.IsFinite(ReturnOriginXMm) ? Math.Clamp(ReturnOriginXMm, 0.0, BedWidthMm) : 0.0;
        ReturnOriginYMm = double.IsFinite(ReturnOriginYMm) ? Math.Clamp(ReturnOriginYMm, 0.0, BedHeightMm) : 0.0;
        CurrencySymbol = string.IsNullOrWhiteSpace(CurrencySymbol) ? "R$" : CurrencySymbol.Trim();
        if (CurrencySymbol.Length > 6) CurrencySymbol = CurrencySymbol[..6];
        ElectricityCostPerKwh = double.IsFinite(ElectricityCostPerKwh) ? Math.Clamp(ElectricityCostPerKwh, 0.0, 50.0) : 0.95;
        MachinePowerDrawWatts = double.IsFinite(MachinePowerDrawWatts) ? Math.Clamp(MachinePowerDrawWatts, 5.0, 10000.0) : 120.0;
        MaterialCostPerM2 = double.IsFinite(MaterialCostPerM2) ? Math.Clamp(MaterialCostPerM2, 0.0, 5000.0) : 45.0;
        MachineHourlyRate = double.IsFinite(MachineHourlyRate) ? Math.Clamp(MachineHourlyRate, 0.0, 5000.0) : 0.0;
        ExhaustPostJobSeconds = Math.Clamp(ExhaustPostJobSeconds, 0, 300);
        ExhaustOnCommand = string.IsNullOrWhiteSpace(ExhaustOnCommand) ? "M7" : ExhaustOnCommand.Trim();
        ExhaustOffCommand = string.IsNullOrWhiteSpace(ExhaustOffCommand) ? "M9" : ExhaustOffCommand.Trim();
        ManualFocusDistanceMm = double.IsFinite(ManualFocusDistanceMm) ? Math.Clamp(ManualFocusDistanceMm, 1.0, 150.0) : 23.0;
        LaserSpotMm = double.IsFinite(LaserSpotMm) ? Math.Clamp(LaserSpotMm, 0.02, 0.50) : 0.08;
        SafeDualYMaxAccelMmSec2 = Math.Clamp(SafeDualYMaxAccelMmSec2, 50, 5000);
        Esp32Host = (Esp32Host ?? string.Empty).Trim();
        Esp32HttpPort = Math.Clamp(Esp32HttpPort <= 0 ? 80 : Esp32HttpPort, 1, 65535);
        SdAutoSuggestMinLines = Math.Clamp(SdAutoSuggestMinLines <= 0 ? 50000 : SdAutoSuggestMinLines, 1000, 1000000);
        SdAutoSuggestMinMinutes = Math.Clamp(SdAutoSuggestMinMinutes <= 0 ? 20 : SdAutoSuggestMinMinutes, 1, 600);
    }
}

public enum AiProviderKind
{
    Gemini = 0,
    Ollama = 1,
    OpenAiCompatible = 2
}

public enum AiThinkingLevel
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3
}

public sealed class GeminiSettings
{
    public AiProviderKind Provider { get; set; } = AiProviderKind.Gemini;
    public string EncryptedApiKey { get; set; } = string.Empty;
    public string ModelId { get; set; } = "gemini-3.5-flash-lite";
    public string LocalEndpointUrl { get; set; } = "http://127.0.0.1:11434";
    public string LocalModelId { get; set; } = "qwen2.5:7b";
    public string EncryptedLocalApiKey { get; set; } = string.Empty;
    public bool LocalModelSupportsTools { get; set; } = true;
    public bool LocalModelSupportsVision { get; set; } = false;
    public int LocalContextLength { get; set; } = 8192;
    public bool IncludeProgramGuide { get; set; } = true;
    public string ProgramGuideProfile { get; set; } = "Complete"; // Complete | Compact | Custom
    public bool AutoGenerateCapabilityManifest { get; set; } = true;
    public string CustomSystemInstructions { get; set; } = string.Empty;
    public double Temperature { get; set; } = 0.2;
    public AiThinkingLevel ThinkingLevel { get; set; } = AiThinkingLevel.Low;
    public bool EnableDualModelOrchestration { get; set; } = false;
    public string PlannerModelId { get; set; } = string.Empty;
    public string ExecutorModelId { get; set; } = string.Empty;
    public AiThinkingLevel PlannerThinkingLevel { get; set; } = AiThinkingLevel.Medium;
    public AiThinkingLevel ExecutorThinkingLevel { get; set; } = AiThinkingLevel.Low;
    public bool AllowImageVision { get; set; } = true;
    public bool AllowCameraVision { get; set; } = true;
    public int MaxVisionPx { get; set; } = 768;
    public int TimeoutSeconds { get; set; } = 90;
    public bool VoiceAutoSpeakReplies { get; set; } = false;
    public bool EnableHybridLocalCloudRouting { get; set; } = false;
    public AiProviderKind HybridLocalProvider { get; set; } = AiProviderKind.Ollama;

    public string GetApiKey() => SecretStore.Unprotect(EncryptedApiKey);
    public void SetApiKey(string? plainKey) => EncryptedApiKey = SecretStore.Protect(plainKey);
    public string GetLocalApiKey() => SecretStore.Unprotect(EncryptedLocalApiKey);
    public void SetLocalApiKey(string? plainKey) => EncryptedLocalApiKey = SecretStore.Protect(plainKey);
    public string GetActiveModelId() => Provider == AiProviderKind.Gemini
        ? (string.IsNullOrWhiteSpace(ModelId) ? "gemini-3.5-flash-lite" : ModelId)
        : (string.IsNullOrWhiteSpace(LocalModelId) ? "qwen2.5:7b" : LocalModelId);

    public GeminiSettings CloneWithOverride(string modelId, AiThinkingLevel thinkingLevel) => new()
    {
        Provider = Provider,
        EncryptedApiKey = EncryptedApiKey,
        ModelId = Provider == AiProviderKind.Gemini
            ? (string.IsNullOrWhiteSpace(modelId) ? ModelId : modelId.Trim())
            : ModelId,
        LocalEndpointUrl = LocalEndpointUrl,
        LocalModelId = Provider != AiProviderKind.Gemini
            ? (string.IsNullOrWhiteSpace(modelId) ? LocalModelId : modelId.Trim())
            : LocalModelId,
        EncryptedLocalApiKey = EncryptedLocalApiKey,
        LocalModelSupportsTools = LocalModelSupportsTools,
        LocalModelSupportsVision = LocalModelSupportsVision,
        LocalContextLength = LocalContextLength,
        IncludeProgramGuide = IncludeProgramGuide,
        ProgramGuideProfile = ProgramGuideProfile,
        AutoGenerateCapabilityManifest = AutoGenerateCapabilityManifest,
        CustomSystemInstructions = CustomSystemInstructions,
        Temperature = Temperature,
        ThinkingLevel = Enum.IsDefined(typeof(AiThinkingLevel), thinkingLevel) ? thinkingLevel : ThinkingLevel,
        EnableDualModelOrchestration = EnableDualModelOrchestration,
        PlannerModelId = PlannerModelId,
        ExecutorModelId = ExecutorModelId,
        PlannerThinkingLevel = PlannerThinkingLevel,
        ExecutorThinkingLevel = ExecutorThinkingLevel,
        AllowImageVision = AllowImageVision,
        AllowCameraVision = AllowCameraVision,
        MaxVisionPx = MaxVisionPx,
        TimeoutSeconds = TimeoutSeconds,
        VoiceAutoSpeakReplies = VoiceAutoSpeakReplies,
        EnableHybridLocalCloudRouting = EnableHybridLocalCloudRouting,
        HybridLocalProvider = HybridLocalProvider
    };

    public void ValidateAndClamp()
    {
        if (!Enum.IsDefined(typeof(AiProviderKind), Provider)) Provider = AiProviderKind.Gemini;
        if (string.IsNullOrWhiteSpace(ModelId)) ModelId = "gemini-3.5-flash-lite";
        LocalEndpointUrl = string.IsNullOrWhiteSpace(LocalEndpointUrl)
            ? (Provider == AiProviderKind.OpenAiCompatible ? "http://127.0.0.1:1234/v1" : "http://127.0.0.1:11434")
            : LocalEndpointUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(LocalModelId)) LocalModelId = "qwen2.5:7b";
        LocalContextLength = Math.Clamp(LocalContextLength, 2048, 131072);
        var profileNorm = (ProgramGuideProfile ?? "Complete").Trim();
        ProgramGuideProfile = profileNorm.Equals("Compact", StringComparison.OrdinalIgnoreCase)
            ? "Compact"
            : profileNorm.Equals("Custom", StringComparison.OrdinalIgnoreCase)
                ? "Custom"
                : "Complete";
        CustomSystemInstructions ??= string.Empty;
        PlannerModelId = (PlannerModelId ?? string.Empty).Trim();
        ExecutorModelId = (ExecutorModelId ?? string.Empty).Trim();
        Temperature = Math.Clamp(Temperature, 0.0, 1.5);
        if (!Enum.IsDefined(typeof(AiThinkingLevel), ThinkingLevel)) ThinkingLevel = AiThinkingLevel.Low;
        if (!Enum.IsDefined(typeof(AiThinkingLevel), PlannerThinkingLevel)) PlannerThinkingLevel = AiThinkingLevel.Medium;
        if (!Enum.IsDefined(typeof(AiThinkingLevel), ExecutorThinkingLevel)) ExecutorThinkingLevel = AiThinkingLevel.Low;
        MaxVisionPx = Math.Clamp(MaxVisionPx, 256, 1536);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 15, 300);
        if (!Enum.IsDefined(typeof(AiProviderKind), HybridLocalProvider) || HybridLocalProvider == AiProviderKind.Gemini)
            HybridLocalProvider = AiProviderKind.Ollama;
    }
}

public sealed class NotificationSettings
{
    public bool EnableExternalNotifications { get; set; } = false;
    public string Provider { get; set; } = "Ntfy"; // None | Ntfy | Telegram | Webhook
    public string NtfyServerUrl { get; set; } = "https://ntfy.sh";
    public string NtfyTopic { get; set; } = string.Empty;
    public string EncryptedTelegramBotToken { get; set; } = string.Empty;
    public string TelegramChatId { get; set; } = string.Empty;
    public string WebhookUrl { get; set; } = string.Empty;
    public bool NotifyOnComplete { get; set; } = true;
    public bool NotifyOnAlarm { get; set; } = true;
    public int NotifyMilestonePct { get; set; } = 0; // 0 = off, 25, 50
    public string RemoteControlPin { get; set; } = string.Empty;

    public string GetTelegramBotToken() => SecretStore.Unprotect(EncryptedTelegramBotToken);
    public void SetTelegramBotToken(string? token) => EncryptedTelegramBotToken = SecretStore.Protect(token);

    public void ValidateAndClamp()
    {
        var p = (Provider ?? "Ntfy").Trim();
        Provider = p.Equals("None", StringComparison.OrdinalIgnoreCase) ? "None"
            : p.Equals("Telegram", StringComparison.OrdinalIgnoreCase) ? "Telegram"
            : p.Equals("Webhook", StringComparison.OrdinalIgnoreCase) ? "Webhook"
            : "Ntfy";
        NtfyServerUrl = string.IsNullOrWhiteSpace(NtfyServerUrl) ? "https://ntfy.sh" : NtfyServerUrl.Trim().TrimEnd('/');
        NtfyTopic = (NtfyTopic ?? string.Empty).Trim();
        TelegramChatId = (TelegramChatId ?? string.Empty).Trim();
        WebhookUrl = (WebhookUrl ?? string.Empty).Trim();
        if (NotifyMilestonePct is not (0 or 25 or 50)) NotifyMilestonePct = 0;
        RemoteControlPin = (RemoteControlPin ?? string.Empty).Trim();
        if (RemoteControlPin.Length > 16) RemoteControlPin = RemoteControlPin[..16];
    }
}

public sealed class CameraCalibrationSettings
{
    public bool IsCalibrated { get; set; } = false;
    /// <summary>4 normalized image coordinates (0..1) corresponding to Bed corners: BottomLeft (0,0), BottomRight (W,0), TopRight (W,H), TopLeft (0,H).</summary>
    public double[] SourcePointsNorm { get; set; } = new double[] { 0.1, 0.9, 0.9, 0.9, 0.9, 0.1, 0.1, 0.1 };
    public double OverlayOpacity { get; set; } = 0.45;
}

public sealed class QuickPromptItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public string Icon { get; set; } = "sparkles";
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly HashSet<string> ValidIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        "tag", "cut", "camera", "grid", "sparkles", "bolt", "ruler", "star", "flame"
    };

    public int ServerPort { get; set; } = 5078;
    public string LastConnectionPort { get; set; } = "EMULATOR";
    public int LastBaudRate { get; set; } = 115200;
    public MachineProfile Machine { get; set; } = new();
    public GeminiSettings Gemini { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public CameraCalibrationSettings CameraCalibration { get; set; } = new();
    public RotaryProfileSettings Rotary { get; set; } = new();
    public VisualSentinelSettings VisualSentinel { get; set; } = new();
    public List<QuickPromptItem> QuickPrompts { get; set; } = CreateDefaultQuickPrompts();

    public static List<QuickPromptItem> CreateDefaultQuickPrompts() => new()
    {
        new()
        {
            Id = "keychain",
            Title = "Criar chaveiro",
            Prompt = "Crie um chaveiro redondo de 45mm com o texto Akio e furo de 4mm para MDF 3mm",
            Icon = "tag"
        },
        new()
        {
            Id = "engrave-cut-mdf",
            Title = "Gravar + Cortar MDF",
            Prompt = "Prepare esta imagem para gravar em MDF 3mm com 8 cm centralizada e corte contorno separado em volta com margem 0mm incluindo cortes internos",
            Icon = "cut"
        },
        new()
        {
            Id = "analyze-bed",
            Title = "Analisar mesa",
            Prompt = "Olhe a mesa pela câmera e me diga onde posicionar a peça",
            Icon = "camera"
        },
        new()
        {
            Id = "test-matrix",
            Title = "Matriz teste",
            Prompt = "Gere uma matriz de teste de velocidade e potência para calibrar MDF 3mm",
            Icon = "grid"
        }
    };

    public void ValidateAndClamp()
    {
        ServerPort = Math.Clamp(ServerPort, 1024, 65535);
        LastBaudRate = LastBaudRate <= 0 ? 115200 : LastBaudRate;
        Machine ??= new MachineProfile();
        Gemini ??= new GeminiSettings();
        Notifications ??= new NotificationSettings();
        CameraCalibration ??= new CameraCalibrationSettings();
        Rotary ??= new RotaryProfileSettings();
        VisualSentinel ??= new VisualSentinelSettings();
        Machine.ValidateAndClamp();
        Gemini.ValidateAndClamp();
        Notifications.ValidateAndClamp();
        Rotary.ValidateAndClamp();
        VisualSentinel.ValidateAndClamp();
        CameraCalibration.OverlayOpacity = Math.Clamp(CameraCalibration.OverlayOpacity, 0.0, 1.0);

        if (QuickPrompts == null)
        {
            QuickPrompts = CreateDefaultQuickPrompts();
        }
        else
        {
            for (int i = 0; i < QuickPrompts.Count; i++)
            {
                var q = QuickPrompts[i] ?? new QuickPromptItem();
                if (string.IsNullOrWhiteSpace(q.Id))
                    q.Id = Guid.NewGuid().ToString("N")[..8];
                q.Title = (q.Title ?? string.Empty).Trim();
                q.Prompt = (q.Prompt ?? string.Empty).Trim();
                q.Icon = !string.IsNullOrWhiteSpace(q.Icon) && ValidIcons.Contains(q.Icon.Trim())
                    ? q.Icon.Trim().ToLowerInvariant()
                    : "sparkles";
                QuickPrompts[i] = q;
            }
        }
    }

    public static string GetDefaultPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.json");
    }

    public static AppSettings Load(string? path = null)
    {
        var file = path ?? GetDefaultPath();
        if (!File.Exists(file))
        {
            var fresh = new AppSettings();
            fresh.ValidateAndClamp();
            return fresh;
        }

        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file, Encoding.UTF8), JsonOpts) ?? new AppSettings();
            s.ValidateAndClamp();
            return s;
        }
        catch
        {
            var fresh = new AppSettings();
            fresh.ValidateAndClamp();
            return fresh;
        }
    }

    public void Save(string? path = null)
    {
        ValidateAndClamp();
        var file = path ?? GetDefaultPath();
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(file, JsonSerializer.Serialize(this, JsonOpts), Encoding.UTF8);
    }
}
