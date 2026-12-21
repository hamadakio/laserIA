using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LaserIA.Core.Materials;

public sealed class MaterialLibraryService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _materialsPath;
    private readonly string _historyPath;
    private readonly object _gate = new();
    private readonly List<MaterialPreset> _presets = new();
    private readonly List<MaterialFeedbackEntry> _history = new();

    public string MaterialsFilePath => _materialsPath;

    public MaterialLibraryService(string? customDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA")
            : customDirectory;
        Directory.CreateDirectory(dir);
        _materialsPath = Path.Combine(dir, "materials.json");
        _historyPath = Path.Combine(dir, "material_history.json");
        Load();
    }

    public void Load()
    {
        lock (_gate)
        {
            _presets.Clear();
            _history.Clear();

            if (File.Exists(_materialsPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<MaterialPreset>>(File.ReadAllText(_materialsPath, Encoding.UTF8), JsonOpts);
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
                SaveMaterialsUnsafe();
            }

            if (File.Exists(_historyPath))
            {
                try
                {
                    var loadedHist = JsonSerializer.Deserialize<List<MaterialFeedbackEntry>>(File.ReadAllText(_historyPath, Encoding.UTF8), JsonOpts);
                    if (loadedHist != null)
                        _history.AddRange(loadedHist);
                }
                catch { }
            }
        }
    }

    public List<MaterialPreset> GetAll()
    {
        lock (_gate)
            return _presets.Select(p => p.Clone()).ToList();
    }

    public List<MaterialPreset> Search(string? query)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(query))
                return _presets.Select(p => p.Clone()).ToList();

            var norm = Normalize(query);
            var tokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var scored = new List<(int Score, MaterialPreset Preset)>();

            foreach (var p in _presets)
            {
                var hay = Normalize($"{p.Name} {p.Category} {p.ThicknessMm.ToString("0.#", CultureInfo.InvariantCulture)}mm {p.LaserProfileTag} {p.Notes}");
                int score = 0;
                if (hay.Contains(norm)) score += 10;
                foreach (var t in tokens)
                    if (hay.Contains(t)) score += 3;

                if (score > 0)
                    scored.Add((score, p.Clone()));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Preset.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Preset)
                .ToList();
        }
    }

    public MaterialPreset Upsert(MaterialPreset preset)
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

            SaveMaterialsUnsafe();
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
                SaveMaterialsUnsafe();
                return true;
            }
            return false;
        }
    }

    public IReadOnlyList<MaterialFeedbackEntry> GetRecentHistory(int limit = 20)
    {
        lock (_gate)
            return _history.OrderByDescending(h => h.TimestampUtc).Take(limit).ToList();
    }

    public (MaterialFeedbackEntry Entry, MaterialPreset? UpdatedPreset) RecordFeedback(
        string materialName,
        string operation,
        FeedbackOutcome outcome,
        int usedSpeedMmMin,
        int usedPowerPct,
        int usedPasses,
        string note,
        bool autoAdjustPreset = true)
    {
        lock (_gate)
        {
            MaterialPreset? target = _presets.FirstOrDefault(p => string.Equals(p.Name, materialName, StringComparison.OrdinalIgnoreCase))
                ?? Search(materialName).FirstOrDefault();

            if (target != null)
                target = _presets.FirstOrDefault(p => p.Id == target.Id);

            string adjustmentText = "Sem alteração automática no preset.";
            bool isCut = string.Equals(operation?.Trim(), "Cut", StringComparison.OrdinalIgnoreCase)
                || string.Equals(operation?.Trim(), "Corte", StringComparison.OrdinalIgnoreCase);

            if (autoAdjustPreset && target != null)
            {
                if (!isCut)
                {
                    switch (outcome)
                    {
                        case FeedbackOutcome.TooLight:
                            target.EngraveMaxPowerPct = Math.Min(100, (usedPowerPct > 0 ? usedPowerPct : target.EngraveMaxPowerPct) + 10);
                            target.EngraveSpeedMmMin = Math.Max(300, (int)Math.Round((usedSpeedMmMin > 0 ? usedSpeedMmMin : target.EngraveSpeedMmMin) * 0.88));
                            adjustmentText = $"Gravação ajustada: {target.EngraveSpeedMmMin} mm/min, {target.EngraveMaxPowerPct}% (+potência / -velocidade).";
                            break;
                        case FeedbackOutcome.TooDark:
                        case FeedbackOutcome.Charred:
                            target.EngraveMaxPowerPct = Math.Max(5, (usedPowerPct > 0 ? usedPowerPct : target.EngraveMaxPowerPct) - 10);
                            target.EngraveSpeedMmMin = Math.Min(12000, (int)Math.Round((usedSpeedMmMin > 0 ? usedSpeedMmMin : target.EngraveSpeedMmMin) * 1.15));
                            adjustmentText = $"Gravação suavizada: {target.EngraveSpeedMmMin} mm/min, {target.EngraveMaxPowerPct}% (-potência / +velocidade).";
                            break;
                        case FeedbackOutcome.Perfect:
                            if (usedSpeedMmMin > 0) target.EngraveSpeedMmMin = usedSpeedMmMin;
                            if (usedPowerPct > 0) target.EngraveMaxPowerPct = usedPowerPct;
                            target.SuccessfulRuns++;
                            adjustmentText = $"Preset confirmado como ideal ({target.EngraveSpeedMmMin} mm/min, {target.EngraveMaxPowerPct}%).";
                            break;
                    }
                }
                else
                {
                    switch (outcome)
                    {
                        case FeedbackOutcome.DidNotCutThrough:
                        case FeedbackOutcome.TooLight:
                            if (usedPowerPct >= 95 || target.CutPowerPct >= 95)
                            {
                                target.CutSpeedMmMin = Math.Max(40, (int)Math.Round((usedSpeedMmMin > 0 ? usedSpeedMmMin : target.CutSpeedMmMin) * 0.82));
                                if (target.CutSpeedMmMin < 100)
                                    target.CutPasses = Math.Min(10, Math.Max(1, usedPasses) + 1);
                            }
                            else
                            {
                                target.CutPowerPct = Math.Min(100, (usedPowerPct > 0 ? usedPowerPct : target.CutPowerPct) + 10);
                            }
                            adjustmentText = $"Corte reforçado: {target.CutSpeedMmMin} mm/min, {target.CutPowerPct}%, {target.CutPasses} passada(s).";
                            break;
                        case FeedbackOutcome.Charred:
                        case FeedbackOutcome.TooDark:
                            target.CutSpeedMmMin = Math.Min(5000, (int)Math.Round((usedSpeedMmMin > 0 ? usedSpeedMmMin : target.CutSpeedMmMin) * 1.15));
                            target.CutAirAssist = true;
                            adjustmentText = $"Corte acelerado para reduzir queima: {target.CutSpeedMmMin} mm/min, {target.CutPowerPct}% com Air Assist.";
                            break;
                        case FeedbackOutcome.Perfect:
                            if (usedSpeedMmMin > 0) target.CutSpeedMmMin = usedSpeedMmMin;
                            if (usedPowerPct > 0) target.CutPowerPct = usedPowerPct;
                            if (usedPasses > 0) target.CutPasses = usedPasses;
                            target.SuccessfulRuns++;
                            adjustmentText = $"Preset de corte confirmado ({target.CutSpeedMmMin} mm/min, {target.CutPowerPct}%, {target.CutPasses}x).";
                            break;
                    }
                }

                target.UpdatedUtc = DateTime.UtcNow;
                target.ValidateAndClamp();
                SaveMaterialsUnsafe();
            }

            var entry = new MaterialFeedbackEntry
            {
                MaterialName = target?.Name ?? materialName,
                Operation = isCut ? "Cut" : "Engrave",
                Outcome = outcome,
                UsedSpeedMmMin = usedSpeedMmMin,
                UsedPowerPct = usedPowerPct,
                UsedPasses = Math.Max(1, usedPasses),
                UserNote = note ?? string.Empty,
                AppliedAdjustment = adjustmentText
            };
            _history.Add(entry);
            if (_history.Count > 300)
                _history.RemoveAt(0);
            SaveHistoryUnsafe();

            return (entry, target?.Clone());
        }
    }

    private void SaveMaterialsUnsafe() =>
        File.WriteAllText(_materialsPath, JsonSerializer.Serialize(_presets, JsonOpts), Encoding.UTF8);

    private void SaveHistoryUnsafe() =>
        File.WriteAllText(_historyPath, JsonSerializer.Serialize(_history, JsonOpts), Encoding.UTF8);

    private static string Normalize(string input)
    {
        var formD = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private void SeedStarterPresets()
    {
        _presets.AddRange(new[]
        {
            new MaterialPreset { Id = "mdf-3mm", Name = "MDF 3mm", Category = "Madeira", ThicknessMm = 3.0, EngraveSpeedMmMin = 4000, EngraveMaxPowerPct = 40, EngraveLaserMode = "M4", CutSpeedMmMin = 180, CutPowerPct = 98, CutPasses = 1, CutAirAssist = true, ReliefSpeedMmMin = 1400, ReliefPowerPct = 85, ReliefPasses = 3, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DeepUniform, Notes = "Gravar antes de cortar. Air assist reduz fuligem na borda." },
            new MaterialPreset { Id = "mdf-3mm-baixo-relevo", Name = "MDF 3mm — Baixo Relevo", Category = "Madeira", ThicknessMm = 3.0, EngraveSpeedMmMin = 1400, EngraveMaxPowerPct = 85, EngraveLaserMode = "M4", QualityLinesPerMm = 8.0, CutSpeedMmMin = 180, CutPowerPct = 98, CutPasses = 1, CutAirAssist = true, ReliefSpeedMmMin = 1400, ReliefPowerPct = 85, ReliefPasses = 3, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DeepUniform, Notes = "Baixo relevo uniforme ou 3D. CrossHatch nivela o fundo e a passada de limpeza remove a fuligem densa do MDF." },
            new MaterialPreset { Id = "mdf-6mm", Name = "MDF 6mm", Category = "Madeira", ThicknessMm = 6.0, EngraveSpeedMmMin = 3500, EngraveMaxPowerPct = 45, EngraveLaserMode = "M4", CutSpeedMmMin = 120, CutPowerPct = 100, CutPasses = 3, CutZStepMm = 1.5, CutAirAssist = true, ReliefSpeedMmMin = 1300, ReliefPowerPct = 90, ReliefPasses = 4, ReliefZStepMm = 0.4, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DeepUniform, Notes = "Múltiplas passadas com Z-step evitam carbonização." },
            new MaterialPreset { Id = "compensado-3mm", Name = "Compensado 3mm", Category = "Madeira", ThicknessMm = 3.0, EngraveSpeedMmMin = 3800, EngraveMaxPowerPct = 35, EngraveLaserMode = "M4", CutSpeedMmMin = 240, CutPowerPct = 95, CutPasses = 1, CutAirAssist = true, ReliefSpeedMmMin = 1500, ReliefPowerPct = 82, ReliefPasses = 3, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DeepUniform, Notes = "Se houver cola densa entre lâminas, usar 2 passadas." },
            new MaterialPreset { Id = "pinus-madeira-macica", Name = "Madeira Pinus / Maciça", Category = "Madeira", ThicknessMm = 5.0, EngraveSpeedMmMin = 3600, EngraveMaxPowerPct = 50, EngraveLaserMode = "M4", CutSpeedMmMin = 140, CutPowerPct = 100, CutPasses = 2, CutAirAssist = true, ReliefSpeedMmMin = 1200, ReliefPowerPct = 90, ReliefPasses = 4, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DepthMap3D, Notes = "Veios mais escuros queimam mais rápido; teste rápido recomendado." },
            new MaterialPreset { Id = "pinus-baixo-relevo", Name = "Madeira Pinus / Maciça — Baixo Relevo", Category = "Madeira", ThicknessMm = 5.0, EngraveSpeedMmMin = 1200, EngraveMaxPowerPct = 90, EngraveLaserMode = "M4", QualityLinesPerMm = 9.0, CutSpeedMmMin = 140, CutPowerPct = 100, CutPasses = 2, CutAirAssist = true, ReliefSpeedMmMin = 1200, ReliefPowerPct = 90, ReliefPasses = 4, ReliefCrossHatch = true, ReliefCleanupPass = true, DefaultReliefMode = ReliefMode.DepthMap3D, Notes = "CrossHatch obrigatório em madeira maciça para compensar os veios. Air Assist ligado e passada de limpeza para acabamento limpo." },
            new MaterialPreset { Id = "acrilico-preto-3mm", Name = "Acrílico Preto 3mm", Category = "Acrílico", ThicknessMm = 3.0, EngraveSpeedMmMin = 3000, EngraveMaxPowerPct = 30, EngraveLaserMode = "M4", QualityLinesPerMm = 9.0, CutSpeedMmMin = 150, CutPowerPct = 100, CutPasses = 2, CutAirAssist = true, Notes = "Laser diodo azul corta apenas acrílicos opacos escuros." },
            new MaterialPreset { Id = "couro-2mm", Name = "Couro 2mm", Category = "Couro", ThicknessMm = 2.0, EngraveSpeedMmMin = 3200, EngraveMaxPowerPct = 28, EngraveTool = RasterToolMode.Dithering, CutSpeedMmMin = 320, CutPowerPct = 85, CutPasses = 1, CutAirAssist = true, Notes = "Usar exaustão adequada." },
            new MaterialPreset { Id = "papelao-kraft-2mm", Name = "Papelão / Kraft 2mm", Category = "Papel", ThicknessMm = 2.0, EngraveSpeedMmMin = 4500, EngraveMaxPowerPct = 22, CutSpeedMmMin = 600, CutPowerPct = 70, CutPasses = 1, CutAirAssist = true, Notes = "Cuidado com risco de chama sem air assist." },
            new MaterialPreset { Id = "cortica-3mm", Name = "Cortiça 3mm", Category = "Madeira", ThicknessMm = 3.0, EngraveSpeedMmMin = 4000, EngraveMaxPowerPct = 25, CutSpeedMmMin = 450, CutPowerPct = 80, CutPasses = 1, CutAirAssist = true, Notes = "Gravação com excelente contraste mesmo em baixa potência." },
            new MaterialPreset { Id = "ardosia-pedra", Name = "Ardósia / Pedra", Category = "Pedra", ThicknessMm = 5.0, EngraveSpeedMmMin = 2200, EngraveMaxPowerPct = 55, EngraveTool = RasterToolMode.Dithering, QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "Apenas gravação superficial clara (diodo não corta pedra)." },
            new MaterialPreset { Id = "aluminio-anodizado", Name = "Alumínio Anodizado / Cartão", Category = "Metal", ThicknessMm = 0.8, EngraveSpeedMmMin = 2000, EngraveMaxPowerPct = 85, QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "Remove a camada anodizada deixando marca branca nítida." },
            new MaterialPreset { Id = "inox-marcacao-termica", Name = "Aço Inox (Térmico / Spray)", Category = "Metal", ThicknessMm = 1.0, EngraveSpeedMmMin = 600, EngraveMaxPowerPct = 100, EngraveLaserMode = "M3", QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "Usar spray marcador metálico ou desfoque Z +1 a +2mm para marcação térmica preta/escura. Baixa velocidade e alta potência." },
            new MaterialPreset { Id = "acrilico-fosco-defocus", Name = "Acrílico Fosco (Defocus +2mm)", Category = "Acrílico", ThicknessMm = 3.0, EngraveSpeedMmMin = 2800, EngraveMaxPowerPct = 45, EngraveLaserMode = "M4", QualityLinesPerMm = 9.0, CutSpeedMmMin = 150, CutPowerPct = 100, CutPasses = 2, CutAirAssist = true, Notes = "Aplicar Defocus Z +2mm na gravação para acabamento acetinado uniforme sem linhas visíveis." },
            new MaterialPreset { Id = "vidro-tinta-preta", Name = "Vidro (Tinta Tempura / Papel)", Category = "Vidro", ThicknessMm = 3.0, EngraveSpeedMmMin = 1800, EngraveMaxPowerPct = 75, EngraveLaserMode = "M3", QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "Cobrir com tinta lavável preta ou papel carbono. Desfoque Z +1mm suaviza microfissuras no vidro." },
            new MaterialPreset { Id = "azulejo-nwt", Name = "Azulejo (Norton White Tile)", Category = "Cerâmica", ThicknessMm = 6.0, EngraveSpeedMmMin = 1500, EngraveMaxPowerPct = 80, EngraveTool = RasterToolMode.Dithering, EngraveLaserMode = "M4", QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "Aplicar camada fina de tinta branca fosca (dióxido de titânio). Após gravar, remover excesso com solvente. Defocus Z +0.5 a +1.5mm melhora contraste." },
            new MaterialPreset { Id = "espelho-traseiro", Name = "Espelho (Gravação Traseira)", Category = "Vidro", ThicknessMm = 3.0, EngraveSpeedMmMin = 2400, EngraveMaxPowerPct = 55, EngraveLaserMode = "M4", QualityLinesPerMm = 10.0, CutSpeedMmMin = 100, CutPowerPct = 100, CutPasses = 1, CutAirAssist = false, Notes = "ESPELHAR arte horizontalmente e gravar pelo lado traseiro (removendo a tinta/prata do fundo). Não requer tinta prévia." }
        });
    }
}
