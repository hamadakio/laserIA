using System.Globalization;
using System.Text;
using LaserIA.AI.Gemini;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public static class ProgramGuideBuilder
{
    public static int EstimateTokens(string text) =>
        string.IsNullOrEmpty(text) ? 0 : Math.Max(1, text.Length / 4);

    public static string BuildGuide(
        GeminiSettings aiSettings,
        MachineProfile machine,
        IReadOnlyList<GeminiToolDefinition> tools)
    {
        var custom = (aiSettings.CustomSystemInstructions ?? string.Empty).Trim();
        if (!aiSettings.IncludeProgramGuide)
            return custom;

        var profile = (aiSettings.ProgramGuideProfile ?? "Complete").Trim();
        if (profile.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            var sbCustom = new StringBuilder();
            if (custom.Length > 0) sbCustom.AppendLine(custom);
            if (aiSettings.AutoGenerateCapabilityManifest && tools.Count > 0)
            {
                if (sbCustom.Length > 0) sbCustom.AppendLine();
                sbCustom.AppendLine(BuildCompactManifest(tools));
            }
            return sbCustom.ToString().Trim();
        }

        if (profile.Equals("Compact", StringComparison.OrdinalIgnoreCase))
            return BuildCompactGuide(aiSettings, machine, tools, custom);

        return BuildCompleteGuide(aiSettings, machine, tools, custom);
    }

    private static string BuildCompactGuide(
        GeminiSettings aiSettings,
        MachineProfile machine,
        IReadOnlyList<GeminiToolDefinition> tools,
        string custom)
    {
        var sb = new StringBuilder();
        sb.AppendLine("GUIA RÁPIDO DO PROGRAMA LASERIA (MODO COMPACTO):");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Mesa: {0:0}x{1:0}mm | Origem (X0,Y0) canto inferior esquerdo | 1 cm = 10 mm | 1 pol = 25,4 mm.",
            machine.BedWidthMm, machine.BedHeightMm));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Máquina: {0} ({1} {2:0.#}W, Firmware {3}, MaxPWM S{4}, Retorno automático 0,0={5}).",
            machine.MachineName, machine.LaserType, machine.OpticalPowerWatts, machine.Firmware, machine.MaxPwm,
            machine.ReturnToOriginOnJobComplete ? "ATIVO" : "DESLIGADO"));
        sb.AppendLine("- Ordem de execução: 1º Gravação -> 2º Cortes internos -> 3º Corte externo -> Retorno automático para 0,0 (se ativo).");
        sb.AppendLine("- Baixo relevo madeira/MDF: chame configure_image_engraving com relief_mode='DeepUniform' (uniforme) ou 'DepthMap3D' (profundidade 3D), passes=3..4, cross_hatch=true, air_assist=true e cleanup_pass=true (remove fuligem).");
        sb.AppendLine("- Gabarito de chaveiros em lote (2 etapas): 1) create_keychain_jig (corta/salva os slots com folga clearance_mm); 2) engrave_keychain_jig_batch (grava imagem, lista de nomes ou imagem+nomes nos slots).");
        sb.AppendLine("- Segurança: NUNCA dispare laser ou mova eixos diretamente — use sempre request_framing, request_start_job, request_machine_action, request_job_control ou request_update_grbl_setting.");
        sb.AppendLine("- Monitor mobile ao vivo: disponível em /monitor.html na rede local (progresso, ETA, linha atual, pausa/stop).");
        if (aiSettings.AutoGenerateCapabilityManifest && tools.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(BuildCompactManifest(tools));
        }
        if (custom.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("INSTRUÇÕES DA OFICINA:");
            sb.AppendLine(custom);
        }
        return sb.ToString().Trim();
    }

    private static string BuildCompleteGuide(
        GeminiSettings aiSettings,
        MachineProfile machine,
        IReadOnlyList<GeminiToolDefinition> tools,
        string custom)
    {
        var sb = new StringBuilder();
        sb.AppendLine("MANUAL DO PROGRAMA LASERIA (PRÉ-CONFIGURAÇÃO DO SISTEMA):");
        sb.AppendLine("Você opera o LaserIA — um estúdio CNC laser AI-First que controla preparação de imagens (CAM), vetores SVG/DXF, corte em volta (Clipper2), gabaritos de chaveiros em lote, biblioteca de materiais com aprendizado contínuo, câmera Wi-Fi calibrada e controladora física (GRBL/Marlin/Smoothie/VigoWork).");
        sb.AppendLine();
        sb.AppendLine("COMO O PROGRAMA FUNCIONA:");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Coordenadas: X crescente para a direita, Y crescente para cima. Origem (X0, Y0) no canto inferior esquerdo da mesa ({0:0} x {1:0} mm).",
            machine.BedWidthMm, machine.BedHeightMm));
        sb.AppendLine("- Conversão obrigatória: 1 cm = 10 mm; 1 polegada = 25,4 mm. Sempre confirme e comunique dimensões em mm e cm.");
        sb.AppendLine("- Ordem fixa de fabricação: 1º Gravação base (M4/M3) -> 2º Cortes internos (furos/rasgos) -> 3º Corte externo (CutAround, M3) -> 4º Retorno automático para 0,0 (quando ativado).");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- Retorno ao finalizar: {0} (destino X{1:0.##} Y{2:0.##}). Você pode ligar/desligar isso via ferramenta configure_app_settings.",
            machine.ReturnToOriginOnJobComplete ? "ATIVADO" : "DESATIVADO", machine.ReturnOriginXMm, machine.ReturnOriginYMm));
        sb.AppendLine("- Monitoramento no celular: o usuário pode acompanhar em tempo real (%, tempo restante/ETA, linha G-code atual, controles de pausa/stop e alertas sonoros/vibração) acessando http://IP-LOCAL:PORTA/monitor.html.");
        sb.AppendLine("- Segurança (SafetyGate): nenhuma ação física ocorre sem confirmação explícita do usuário no card de segurança.");
        sb.AppendLine();
        sb.AppendLine("FLUXO DE BAIXO RELEVO EM MADEIRA / MDF:");
        sb.AppendLine("- Gravação normal (superficial): Line2Line ou Dithering, 1 passada, velocidade alta (3000-4500 mm/min), potência moderada (25-45%).");
        sb.AppendLine("- Baixo relevo uniforme (DeepUniform): entalha a peça inteira mais fundo. Use passes=2..4, speed_mm_min=1200..1800, max_power_pct=75..95, cross_hatch=true (nivela o fundo e compensa os veios), air_assist=true e cleanup_pass=true (passada rápida em menor potência para remover fuligem).");
        sb.AppendLine("- Baixo relevo 3D progressivo (DepthMap3D): cada passada aumenta o limiar de profundidade baseado na luminosidade da imagem (escuras queimam em todas as passadas, médias apenas nas primeiras), criando relevo esculpido em camadas.");
        sb.AppendLine("- Alto relevo (reverso): ative invert=true em enhance_active_image junto com DeepUniform para cavar o fundo e deixar letras/logos salientes.");
        sb.AppendLine("- Dica de material: MDF solta muita fuligem densa -> sempre ligue air_assist=true e cleanup_pass=true. Madeira maciça/Pinus tem veios com densidades diferentes -> cross_hatch=true é essencial para profundidade homogênea.");
        sb.AppendLine();
        sb.AppendLine("FLUXO DE GABARITO DE CHAVEIROS EM LOTE (2 ETAPAS):");
        sb.AppendLine("- Etapa 1 — Montar/Cortar Gabarito: use create_keychain_jig (shape, diameter_mm/width_mm/height_mm, cols, rows, spacing_mm, clearance_mm padrão 0.3mm para encaixe justo, hole_diameter_mm, cut_pockets=true/false, show_slot_numbers=true, save_preset=true). O gabarito é salvo na biblioteca e definido como ativo.");
        sb.AppendLine("- Etapa 2 — Gravar Chaveiros no Gabarito: depois de encaixar as peças físicas nos furos do gabarito, use engrave_keychain_jig_batch com source_mode='ActiveImage' (repete a imagem ativa), 'TextList' (grava uma lista de nomes individuais, 1 por slot) ou 'ImageAndText' (imagem em cima + nome embaixo), respeitando automaticamente a margem do furo da argola.");
        sb.AppendLine("- Você pode consultar gabaritos salvos com list_keychain_jigs.");
        sb.AppendLine();
        sb.AppendLine("RECURSOS INDUSTRIAIS & AVANÇADOS (5 PILARES):");
        sb.AppendLine("- Rotativo Pro: apply_rotary_transform (Cone/Taper Warp, Split-Marking em faixas antideslizamento, Full-Wrap 360° e 4º eixo A em graus).");
        sb.AppendLine("- Engenharia Paramétrica: generate_finger_joint_box (caixas, tampas, divisórias, display com espessura real e kerf), generate_living_hinge (dobradiças flexíveis com raio mínimo), generate_jigsaw_overlay (quebra-cabeças), generate_auto_inlay (marchetaria base fêmea + macho espelhado).");
        sb.AppendLine("- Códigos Vetoriais: generate_batch_code (QR Code URL/Pix/Wi-Fi, Code 128B e numeração serial em gabaritos CSV).");
        sb.AppendLine("- Acabamento CAM: Lead-In/Out, Overcut, Modo Picote, Defocus Z e Air Assist por camada (Off/M7/M8) + pós-exaustão configurável.");
        sb.AppendLine("- Pass-Through & Manutenção: split_passthrough_job (peças maiores que a mesa com marcas de registro) e get_maintenance_hour_meter (horímetro ponderado por potência).");
        sb.AppendLine("- Guardião Físico TTS-10 Pro (450nm) & Catálogo: check_material_safety (BLOQUEIA PVC/vinil/ABS/PTFE e alerta vidro/acrílico claro/espelho/azulejo), optimize_laser_spot (spot 0,08mm e aceleração Y segura), apply_machine_catalog_preset (12 máquinas populares), generate_micro_calibration (matriz econômica 3×3 cm), generate_product_mockup (MDF/Pinus/Couro/Ardósia/Copo Preto), check_esp32_sd_dispatch (envio offline ao cartão TF ESP32) e get_lens_health_status.");
        sb.AppendLine();
        sb.AppendLine("O QUE VOCÊ PODE CONFIGURAR NAS CONFIGURAÇÕES DO APP:");
        sb.AppendLine("- Via configure_app_settings: ativar/desativar retorno automático para 0,0, coordenadas X/Y de estacionamento, velocidade e potência guia do framing, flag de Air Assist e alerta ao concluir trabalho.");
        sb.AppendLine("- Via list_materials / save_material_preset / record_material_feedback: consultar, criar e aprimorar presets de materiais (incluindo parâmetros de baixo relevo).");

        if (aiSettings.AutoGenerateCapabilityManifest && tools.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(BuildFullManifest(tools));
        }

        if (custom.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("INSTRUÇÕES EXTRAS DA OFICINA DO USUÁRIO:");
            sb.AppendLine(custom);
        }

        return sb.ToString().Trim();
    }

    private static string BuildCompactManifest(IReadOnlyList<GeminiToolDefinition> tools)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"FERRAMENTAS DISPONÍVEIS ({tools.Count}):");
        sb.AppendLine(string.Join(", ", tools.Select(t => t.Name)));
        return sb.ToString().Trim();
    }

    private static string BuildFullManifest(IReadOnlyList<GeminiToolDefinition> tools)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"MANIFESTO COMPLETO DE FERRAMENTAS ({tools.Count}):");
        foreach (var t in tools)
        {
            var shortDesc = t.Description.Length > 130 ? t.Description[..127] + "..." : t.Description;
            sb.AppendLine($"- {t.Name}: {shortDesc}");
        }
        return sb.ToString().Trim();
    }
}
