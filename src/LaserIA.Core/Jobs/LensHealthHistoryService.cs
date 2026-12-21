using System.Text;
using System.Text.Json;

namespace LaserIA.Core.Jobs;

public sealed class LensHealthSample
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string PresetId { get; set; } = "default";
    public double ContrastScore01 { get; set; }
    public double MeanBurnLuma { get; set; }
    public string? Note { get; set; }
}

public sealed record LensHealthReport(
    int SampleCount,
    double BaselineContrast01,
    double RecentContrast01,
    double DropPercent,
    bool IsDegrading,
    string Message,
    List<LensHealthSample> RecentSamples);

public sealed class LensHealthHistoryService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<LensHealthSample> _samples = new();

    public LensHealthHistoryService(string? customFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            _filePath = customFilePath;
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        else
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "lens_health.json");
        }
        Load();
    }

    public LensHealthSample RecordSample(string presetId, double contrastScore01, double meanBurnLuma, string? note = null)
    {
        var sample = new LensHealthSample
        {
            TimestampUtc = DateTime.UtcNow,
            PresetId = string.IsNullOrWhiteSpace(presetId) ? "default" : presetId.Trim(),
            ContrastScore01 = Math.Clamp(contrastScore01, 0.0, 1.0),
            MeanBurnLuma = Math.Clamp(meanBurnLuma, 0.0, 255.0),
            Note = note
        };
        lock (_lock)
        {
            _samples.Add(sample);
            if (_samples.Count > 200) _samples.RemoveAt(0);
            SaveUnsafe();
        }
        return sample;
    }

    public LensHealthReport AnalyzeTrend(string? presetId = null)
    {
        lock (_lock)
        {
            var subset = string.IsNullOrWhiteSpace(presetId)
                ? _samples
                : _samples.Where(s => string.Equals(s.PresetId, presetId.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            if (subset.Count == 0)
                return new(0, 0, 0, 0, false, "Nenhuma amostra óptica registrada ainda.", new());

            int baseCount = Math.Min(3, subset.Count);
            double baseline = subset.Take(baseCount).Average(s => s.ContrastScore01);
            int recCount = Math.Min(3, subset.Count);
            double recent = subset.TakeLast(recCount).Average(s => s.ContrastScore01);
            double dropPct = baseline > 0.05 ? ((baseline - recent) / baseline) * 100.0 : 0.0;
            bool degrading = subset.Count >= 2 && dropPct >= 15.0;

            string msg = degrading
                ? $"Atenção: contraste efetivo caiu {dropPct:0.1}% em relação à referência. Limpe a lente C-Lens / verifique o foco manual de 23 mm."
                : $"Saúde óptica estável (contraste recente: {recent * 100:0}% vs referência {baseline * 100:0}%).";

            return new(
                subset.Count,
                Math.Round(baseline, 3),
                Math.Round(recent, 3),
                Math.Round(dropPct, 1),
                degrading,
                msg,
                subset.TakeLast(10).ToList());
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath)) return;
            try
            {
                _samples = JsonSerializer.Deserialize<List<LensHealthSample>>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts) ?? new();
            }
            catch { _samples = new(); }
        }
    }

    private void SaveUnsafe() =>
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_samples, JsonOpts), Encoding.UTF8);
}
