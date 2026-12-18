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
    }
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
    public string EncryptedApiKey { get; set; } = string.Empty;
    public string ModelId { get; set; } = "gemini-3.5-flash-lite";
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

    public string GetApiKey() => SecretStore.Unprotect(EncryptedApiKey);
    public void SetApiKey(string? plainKey) => EncryptedApiKey = SecretStore.Protect(plainKey);

    public GeminiSettings CloneWithOverride(string modelId, AiThinkingLevel thinkingLevel) => new()
    {
        EncryptedApiKey = EncryptedApiKey,
        ModelId = string.IsNullOrWhiteSpace(modelId) ? ModelId : modelId.Trim(),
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
        VoiceAutoSpeakReplies = VoiceAutoSpeakReplies
    };

    public void ValidateAndClamp()
    {
        if (string.IsNullOrWhiteSpace(ModelId)) ModelId = "gemini-3.5-flash-lite";
        PlannerModelId = (PlannerModelId ?? string.Empty).Trim();
        ExecutorModelId = (ExecutorModelId ?? string.Empty).Trim();
        Temperature = Math.Clamp(Temperature, 0.0, 1.5);
        if (!Enum.IsDefined(typeof(AiThinkingLevel), ThinkingLevel)) ThinkingLevel = AiThinkingLevel.Low;
        if (!Enum.IsDefined(typeof(AiThinkingLevel), PlannerThinkingLevel)) PlannerThinkingLevel = AiThinkingLevel.Medium;
        if (!Enum.IsDefined(typeof(AiThinkingLevel), ExecutorThinkingLevel)) ExecutorThinkingLevel = AiThinkingLevel.Low;
        MaxVisionPx = Math.Clamp(MaxVisionPx, 256, 1536);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 15, 300);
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
    public CameraCalibrationSettings CameraCalibration { get; set; } = new();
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
        CameraCalibration ??= new CameraCalibrationSettings();
        Machine.ValidateAndClamp();
        Gemini.ValidateAndClamp();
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
