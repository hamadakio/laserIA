using System.Text;
using System.Text.Json;

namespace LaserIA.Cam.Vector;

public sealed class JigLibraryService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _filePath;
    private readonly object _gate = new();
    private readonly List<JigPreset> _presets = new();

    public string FilePath => _filePath;

    public JigLibraryService(string? customDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA")
            : customDirectory;
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "jigs.json");
        Load();
    }

    public void Load()
    {
        lock (_gate)
        {
            _presets.Clear();
            if (File.Exists(_filePath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<JigPreset>>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts);
                    if (loaded != null)
                    {
                        foreach (var p in loaded)
                        {
                            p.ValidateAndClamp();
                            _presets.Add(p);
                        }
                    }
                }
                catch { }
            }

            if (_presets.Count == 0)
            {
                SeedStarterPresets();
                SaveUnsafe();
            }
        }
    }

    public List<JigPreset> GetAll()
    {
        lock (_gate)
            return _presets.Select(p => p.Clone()).ToList();
    }

    public JigPreset? GetByIdOrName(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        var q = idOrName.Trim();
        lock (_gate)
        {
            var found = _presets.FirstOrDefault(p => string.Equals(p.Id, q, StringComparison.OrdinalIgnoreCase))
                        ?? _presets.FirstOrDefault(p => string.Equals(p.Name, q, StringComparison.OrdinalIgnoreCase))
                        ?? _presets.FirstOrDefault(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            return found?.Clone();
        }
    }

    public JigPreset Upsert(JigPreset preset)
    {
        lock (_gate)
        {
            var copy = preset.Clone();
            copy.UpdatedUtc = DateTime.UtcNow;
            copy.ValidateAndClamp();

            var idx = _presets.FindIndex(p => string.Equals(p.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                idx = _presets.FindIndex(p => string.Equals(p.Name, copy.Name, StringComparison.OrdinalIgnoreCase));

            if (idx >= 0)
            {
                copy.Id = _presets[idx].Id;
                _presets[idx] = copy;
            }
            else
            {
                _presets.Add(copy);
            }

            SaveUnsafe();
            return copy.Clone();
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var removed = _presets.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveUnsafe();
                return true;
            }
            return false;
        }
    }

    private void SaveUnsafe() =>
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_presets, JsonOpts), Encoding.UTF8);

    private void SeedStarterPresets()
    {
        _presets.AddRange(new[]
        {
            new JigPreset
            {
                Id = "chaveiro-redondo-45mm-3x2",
                Name = "Chaveiro Redondo 45mm (3×2)",
                Shape = JigShape.Circle,
                DiameterMm = 45.0,
                WidthMm = 45.0,
                HeightMm = 45.0,
                ClearanceMm = 0.3,
                GridCols = 3,
                GridRows = 2,
                SpacingXMm = 6.0,
                SpacingYMm = 8.0,
                OriginXMm = 12.0,
                OriginYMm = 12.0,
                HoleDiameterMm = 4.0,
                HoleMarginMm = 3.5,
                ShowSlotNumbers = true,
                IncludeAlignmentFrame = true,
                CutJigPockets = true,
                CutSpeedMmMin = 200,
                CutPowerPct = 95,
                CutPasses = 1
            },
            new JigPreset
            {
                Id = "chaveiro-retangular-50x30-2x3",
                Name = "Chaveiro Retangular 50×30mm (2×3)",
                Shape = JigShape.RoundedRectangle,
                DiameterMm = 50.0,
                WidthMm = 50.0,
                HeightMm = 30.0,
                CornerRadiusMm = 4.0,
                ClearanceMm = 0.3,
                GridCols = 2,
                GridRows = 3,
                SpacingXMm = 8.0,
                SpacingYMm = 8.0,
                OriginXMm = 12.0,
                OriginYMm = 12.0,
                HoleDiameterMm = 4.0,
                HoleMarginMm = 3.0,
                ShowSlotNumbers = true,
                IncludeAlignmentFrame = true,
                CutJigPockets = true,
                CutSpeedMmMin = 200,
                CutPowerPct = 95,
                CutPasses = 1
            }
        });
    }
}
