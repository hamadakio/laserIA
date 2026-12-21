using System.Globalization;
using System.Text;
using LaserIA.Core.Settings;

namespace LaserIA.Core.Materials;

public enum MaterialSafetyVerdict
{
    Safe = 0,
    RequiresSurfacePrep = 1,
    BlockedToxic = 2
}

public sealed record MaterialSafetyReport(
    MaterialSafetyVerdict Verdict,
    string DetectedMaterial,
    string Reason,
    string RecommendedAction,
    string? SuggestedPresetId,
    List<string> PrepSteps);

public static class MaterialPhysicsGuard
{
    private static readonly (string Keyword, string Label, string Reason)[] ToxicRules =
    {
        ("pvc", "PVC (Policloreto de Vinila)", "Libera gás cloro (HCl) altamente tóxico e corrosivo que destrói a lente, guias metálicas e causa intoxicação grave."),
        ("vinil", "Vinil / Adesivo Vinílico", "Contém PVC clorado — libera gás cloro tóxico e corrosivo ao ser aquecido pelo laser."),
        ("vinyl", "Vinyl / PVC", "Contém PVC clorado — libera gás cloro tóxico e corrosivo."),
        ("courino pvc", "Courino PVC", "Libera ácido clorídrico (gás cloro) tóxico e danifica a ótica."),
        ("policarbonato", "Policarbonato / Lexan", "Escurece, derrete e libera vapores tóxicos com alto risco de incêndio."),
        ("polycarbonate", "Polycarbonate / Lexan", "Escurece, derrete e libera vapores tóxicos com alto risco de incêndio."),
        ("lexan", "Lexan (Policarbonato)", "Alto risco de chama e liberação de vapores tóxicos."),
        ("teflon", "PTFE / Teflon", "Libera vapores fluorados extremamente tóxicos (febre por polímeros)."),
        ("ptfe", "PTFE / Teflon", "Libera vapores fluorados extremamente tóxicos."),
        ("fibra de vidro", "Fibra de Vidro / Epóxi", "Resina epóxi e fibras geram fumaça altamente nociva e não cortam em laser diodo."),
        ("fiberglass", "Fiberglass / Epóxi", "Gera fumaça altamente tóxica e pó abrasivo."),
        ("isopor", "Isopor / Poliestireno Expandido", "Derrete instantaneamente com risco severo de incêndio e fumaça tóxica."),
        ("poliestireno", "Poliestireno / EPS", "Derrete e incendeia facilmente liberando vapores tóxicos."),
        ("abs", "Plástico ABS", "Libera gás cianeto (HCN) tóxico, derrete deixando rebarba oleosa e risco de chama.")
    };

    private static readonly (string Keyword, string Label, string PresetId, string Reason, string[] Steps)[] DiodeTransparentRules =
    {
        ("acrilico cristal", "Acrílico Cristal / Transparente", "acrilico-fosco-defocus",
            "O feixe azul de 450 nm atravessa acrílico transparente/cristal sem absorção térmica.",
            new[] { "Aplique camada fina de tinta guache preta lavável ou papel carbono preto.", "Ajuste o foco manual (23 mm na TTS-10 Pro) sobre a superfície pintada.", "Use baixa velocidade e Air Assist moderado; após gravar, lave com água." }),
        ("acrilico transparente", "Acrílico Transparente", "acrilico-fosco-defocus",
            "Laser diodo 450 nm atravessa acrílico transparente sem gravar.",
            new[] { "Cubra com tinta tempera/guache preta fosca ou fita escura opaca.", "Foque sobre a camada absorvedora e faça teste em retalho antes." }),
        ("acrilico branco", "Acrílico Branco / Claro", "acrilico-fosco-defocus",
            "Acrílico branco reflete a maior parte da luz azul 450 nm.",
            new[] { "Use tinta guache preta fosca para absorver o feixe 450 nm.", "Considere acrílico preto/escuro opaco para corte limpo em diodo." }),
        ("vidro", "Vidro Transparente", "vidro-tinta-preta",
            "O feixe azul de 450 nm atravessa o vidro transparente diretamente sem absorção.",
            new[] { "Aplique tinta tempera/guache preta lavável ou papel transfer preto.", "Evite Air Assist forte para não espalhar pó de vidro.", "Lave a tinta após gravar; defocus Z +1 mm reduz microfissuras." }),
        ("glass", "Vidro Transparente", "vidro-tinta-preta",
            "O feixe azul de 450 nm atravessa o vidro transparente diretamente.",
            new[] { "Aplique tinta tempera preta lavável ou papel carbono preto.", "Use preset Vidro (Tinta Tempura) com foco preciso." }),
        ("espelho", "Espelho", "espelho-traseiro",
            "Na frente, o vidro deixa a luz 450 nm passar e a superfície refletora pode devolver o feixe.",
            new[] { "ESPELHE a arte horizontalmente antes de gerar o G-code.", "Posicione o espelho virado para baixo e grave pela camada traseira de tinta/prata.", "Use óculos de proteção 450 nm o tempo todo." }),
        ("azulejo", "Azulejo Branco (NWT)", "azulejo-nwt",
            "Esmalte branco brilhante reflete o feixe azul 450 nm.",
            new[] { "Aplique método Norton White Tile (camada fina e uniforme de tinta branca fosca com TiO2).", "Deixe secar totalmente antes de gravar.", "Após concluir, limpe o excesso de tinta com solvente." })
    };

    public static MaterialSafetyReport Evaluate(string? materialOrPrompt, LaserType laserType = LaserType.Diode)
    {
        if (string.IsNullOrWhiteSpace(materialOrPrompt))
            return new(MaterialSafetyVerdict.Safe, "Não especificado", "Nenhum material de risco identificado.", "Prosseguir normalmente.", null, new());

        string norm = Normalize(materialOrPrompt);

        // 1. Always block toxic / chlorine-bearing / extreme fire-risk materials regardless of laser type
        foreach (var (kw, label, reason) in ToxicRules)
        {
            if (MatchesWholeTokenOrPhrase(norm, kw))
            {
                return new(
                    MaterialSafetyVerdict.BlockedToxic,
                    label,
                    reason,
                    "BLOQUEADO pelo SafetyGate: não grave nem corte este material. Substitua por madeira, MDF, couro vegetal, papel, acrílico opaco (diodo) ou acrílico fundido (CO2).",
                    null,
                    new List<string> { "Remover imediatamente o material da mesa.", "Não iniciar disparo do laser." });
            }
        }

        // 2. Diode 450 nm transparent/reflective surface prep checks
        if (laserType == LaserType.Diode)
        {
            foreach (var (kw, label, presetId, reason, steps) in DiodeTransparentRules)
            {
                if (norm.Contains(kw, StringComparison.Ordinal))
                {
                    return new(
                        MaterialSafetyVerdict.RequiresSurfacePrep,
                        label,
                        reason,
                        $"Aplique o preparo obrigatório antes de gravar com diodo 450 nm e use o preset '{presetId}'.",
                        presetId,
                        steps.ToList());
                }
            }
        }

        return new(
            MaterialSafetyVerdict.Safe,
            materialOrPrompt.Trim(),
            "Material compatível com o comprimento de onda da máquina.",
            "Seguro para gravação/corte com exaustão normal e óculos de proteção.",
            null,
            new());
    }

    private static bool MatchesWholeTokenOrPhrase(string haystack, string keyword)
    {
        if (keyword.Contains(' '))
            return haystack.Contains(keyword, StringComparison.Ordinal);

        int idx = 0;
        while ((idx = haystack.IndexOf(keyword, idx, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
            int end = idx + keyword.Length;
            bool rightOk = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
            if (leftOk && rightOk) return true;
            idx = end;
        }
        return false;
    }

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
}
