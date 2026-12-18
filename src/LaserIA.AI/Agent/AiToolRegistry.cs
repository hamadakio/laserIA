using LaserIA.AI.Gemini;

namespace LaserIA.AI.Agent;

public static class AiToolRegistry
{
    public static List<GeminiToolDefinition> GetAll() => new()
    {
        Tool("get_workspace_state", "Retorna estado completo da mesa: conexão, coordenadas da máquina, dimensões da mesa, imagem/SVG ativos, camadas, trabalho atual, limites, estimativa de tempo, CutAround e status da câmera.", Obj(new(), Array.Empty<string>())),
        Tool("capture_camera_view", "Captura o último frame calibrado da câmera da mesa e envia na visão para análise de posicionamento ou identificação do material.", Obj(new(), Array.Empty<string>())),
        Tool("list_materials", "Consulta biblioteca local de materiais e histórico recente de aprendizados por nome/categoria/espessura (ex: 'MDF 3mm', 'acrílico', 'couro').", Obj(new()
        {
            ["query"] = Prop("string", "Termo de busca (vazio retorna todos).")
        }, Array.Empty<string>())),
        Tool("save_material_preset", "Salva ou atualiza um preset de material na biblioteca local.", Obj(new()
        {
            ["name"] = Prop("string", "Nome do material (ex: 'MDF 3mm')."),
            ["category"] = Prop("string", "Madeira, Acrílico, Couro, Papel, Metal, Pedra ou Outro."),
            ["thickness_mm"] = Prop("number", "Espessura em mm."),
            ["engrave_speed"] = Prop("integer", "Velocidade de gravação mm/min."),
            ["engrave_max_power_pct"] = Prop("integer", "Potência máxima gravação % (1..100)."),
            ["engrave_min_power_pct"] = Prop("integer", "Potência mínima gravação % (0..100)."),
            ["engrave_mode"] = Prop("string", "M4 ou M3."),
            ["cut_speed"] = Prop("integer", "Velocidade de corte mm/min."),
            ["cut_power_pct"] = Prop("integer", "Potência de corte % (1..100)."),
            ["cut_passes"] = Prop("integer", "Número de passadas de corte."),
            ["cut_air_assist"] = Prop("boolean", "Ativar Air Assist no corte."),
            ["notes"] = Prop("string", "Notas de foco e acabamento.")
        }, new[] { "name" })),
        Tool("record_material_feedback", "Registra o resultado de um teste ou trabalho real para aprendizado contínuo e ajusta automaticamente o preset se solicitado.", Obj(new()
        {
            ["material_name"] = Prop("string", "Nome do material testado."),
            ["operation"] = Prop("string", "Engrave ou Cut."),
            ["outcome"] = Prop("string", "Perfect, TooLight, TooDark, DidNotCutThrough ou Charred."),
            ["used_speed"] = Prop("integer", "Velocidade utilizada mm/min."),
            ["used_power_pct"] = Prop("integer", "Potência utilizada %."),
            ["used_passes"] = Prop("integer", "Passadas utilizadas."),
            ["note"] = Prop("string", "Observação do usuário."),
            ["auto_adjust"] = Prop("boolean", "Se true (padrão), ajusta automaticamente o preset.")
        }, new[] { "material_name", "outcome" })),
        Tool("enhance_active_image", "Ajusta brilho, contraste, gama, white clip, nitidez, inversão, rotação ou AutoEnhance da imagem raster carregada e regenera o preview.", Obj(new()
        {
            ["brightness"] = Prop("integer", "0..200 (100 padrão)."),
            ["contrast"] = Prop("integer", "0..200 (100 padrão)."),
            ["gamma"] = Prop("number", "0.2..3.0 (1.0 padrão)."),
            ["white_clip"] = Prop("integer", "150..255 (248 padrão)."),
            ["sharpen"] = Prop("number", "0..3."),
            ["invert"] = Prop("boolean", "Inverter cores."),
            ["auto_enhance"] = Prop("boolean", "Auto contraste de histograma."),
            ["circle_mask"] = Prop("boolean", "Aplicar recorte circular."),
            ["rotate_deg"] = Prop("integer", "0, 90, 180 ou 270.")
        }, Array.Empty<string>())),
        Tool("configure_image_engraving", "Configura e gera no preview da mesa a gravação OU corte vetorial da imagem ativa (Line2Line, Dithering, Vectorize ou Centerline). Para imagem SOMENTE DE CORTE ('só corte'), use tool='Vectorize', laser_mode='M3', speed_mm_min=150, max_power_pct=98, passes=1, air_assist=true, preserve_cut_around=false, e OMITA width_mm/height_mm/offset_x_mm/offset_y_mm se o usuário não pediu para redimensionar ou mover.", Obj(new()
        {
            ["speed_mm_min"] = Prop("integer", "Velocidade mm/min."),
            ["max_power_pct"] = Prop("integer", "Potência máxima % (1..100)."),
            ["min_power_pct"] = Prop("integer", "Potência mínima % (0..100)."),
            ["laser_mode"] = Prop("string", "M4 (dinâmico, fotos) ou M3 (constante)."),
            ["tool"] = Prop("string", "Line2Line, Dithering, Vectorize ou Centerline."),
            ["dithering"] = Prop("string", "FloydSteinberg, Atkinson, Stucki, JarvisJudiceNinke, Burkes, Sierra ou Bayer4x4."),
            ["quality_lines_mm"] = Prop("number", "Resolução em linhas/mm (1..20, padrão 8)."),
            ["width_mm"] = Prop("number", "Largura desejada na mesa em mm (1 cm = 10 mm). Se o usuário informar apenas altura, omita ou passe 0."),
            ["width_cm"] = Prop("number", "Largura desejada em centímetros (alternativa a width_mm; convertido automaticamente ×10 para mm)."),
            ["height_mm"] = Prop("number", "Altura desejada em mm (0 = proporcional à largura). Se o usuário informar apenas altura, passe somente height_mm/height_cm."),
            ["height_cm"] = Prop("number", "Altura desejada em centímetros (alternativa a height_mm; convertido automaticamente ×10 para mm)."),
            ["offset_x_mm"] = Prop("number", "Posição X inicial na mesa em mm."),
            ["offset_x_cm"] = Prop("number", "Posição X inicial na mesa em cm."),
            ["offset_y_mm"] = Prop("number", "Posição Y inicial na mesa em mm."),
            ["offset_y_cm"] = Prop("number", "Posição Y inicial na mesa em cm."),
            ["passes"] = Prop("integer", "Número de passadas (1 = normal; 2 a 4 = baixo relevo / gravação profunda)."),
            ["cross_hatch"] = Prop("boolean", "Alternar varredura horizontal e vertical entre passadas para baixo relevo uniforme."),
            ["z_step_mm"] = Prop("number", "Descida em Z por passada em mm (opcional, 0 = foco fixo)."),
            ["air_assist"] = Prop("boolean", "Ativar Air Assist (M8/M9) durante a gravação."),
            ["preserve_cut_around"] = Prop("boolean", "Manter corte em volta ativo se houver.")
        }, new[] { "speed_mm_min", "max_power_pct" })),
        Tool("configure_svg_layers", "Atualiza parâmetros das camadas SVG/vetoriais (velocidade, potência, modo Line/Fill, passadas, Z-step, air assist) e regenera o G-code.", Obj(new()
        {
            ["layer_code"] = Prop("string", "Código da camada (ex: 'C00', 'C01') ou 'ALL' para todas."),
            ["mode"] = Prop("string", "Line ou Fill."),
            ["speed_mm_min"] = Prop("integer", "Velocidade mm/min."),
            ["max_power_pct"] = Prop("integer", "Potência máxima %."),
            ["passes"] = Prop("integer", "Número de passadas."),
            ["z_step_mm"] = Prop("number", "Descida em Z por passada."),
            ["air_assist"] = Prop("boolean", "Ligar/desligar Air Assist."),
            ["enabled"] = Prop("boolean", "Habilitar ou desabilitar camada.")
        }, new[] { "layer_code" })),
        Tool("configure_cut_around", "Ativa, ajusta ou desativa o corte em volta do trabalho (sempre executado após a gravação).", Obj(new()
        {
            ["enabled"] = Prop("boolean", "true para habilitar, false para desabilitar."),
            ["shape"] = Prop("string", "Rectangle, RoundedRectangle, Circle, Ellipse ou Contour."),
            ["margin_mm"] = Prop("number", "Margem ao redor em mm (0 = corte justo/exato para encaixes (padrão); 1 cm = 10 mm)."),
            ["margin_cm"] = Prop("number", "Margem ao redor em centímetros (alternativa a margin_mm)."),
            ["corner_radius_mm"] = Prop("number", "Raio de canto (RoundedRectangle)."),
            ["speed_mm_min"] = Prop("integer", "Velocidade de corte mm/min."),
            ["power_pct"] = Prop("integer", "Potência de corte %."),
            ["passes"] = Prop("integer", "Número de passadas."),
            ["laser_mode"] = Prop("string", "M3 ou M4."),
            ["z_step_mm"] = Prop("number", "Descida Z por passada."),
            ["air_assist"] = Prop("boolean", "Air assist M8/M9."),
            ["separate_parts"] = Prop("boolean", "Se true (padrão), detecta espaços em branco e corta cada peça/caractere separadamente; se false, une tudo em uma única peça."),
            ["part_merge_gap_mm"] = Prop("number", "Distância máxima em mm para agrupar traços próximos da mesma peça (ex: 2.0 para agrupar radicais de um kanji mantendo caracteres separados; 0 = automático)."),
            ["include_inner_cuts"] = Prop("boolean", "Se true (padrão no Contour), detecta e corta também recortes internos/rasgos de encaixe/furos (cortados ANTES do contorno externo)."),
            ["min_inner_cut_area_mm2"] = Prop("number", "Área mínima em mm² para detectar recortes internos (0 = automático proporcional ao tamanho da peça; ou valor explícito em mm²)."),
            ["clear_manual_inner_cuts"] = Prop("boolean", "Se true, limpa recortes internos manuais antes de aplicar."),
            ["add_inner_cuts"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["description"] = "Lista opcional de recortes internos manuais (furos, janelas, rasgos de encaixe). Aceita coordenadas normalizadas em porcentagem relativa à caixa da peça (x_pct/y_pct/width_pct/height_pct de 0 a 100, y_pct=0 embaixo e 100 em cima) OU coordenadas exatas em mm (center_x_mm, center_y_mm, width_mm, height_mm, diameter_mm).",
                ["items"] = Obj(new()
                {
                    ["shape"] = Prop("string", "Rectangle, Circle ou RoundedRectangle."),
                    ["x_pct"] = Prop("number", "Centro X em % da largura da peça (0..100)."),
                    ["y_pct"] = Prop("number", "Centro Y em % da altura da peça (0=base..100=topo)."),
                    ["width_pct"] = Prop("number", "Largura em % da largura da peça (0..100)."),
                    ["height_pct"] = Prop("number", "Altura em % da altura da peça (0..100)."),
                    ["center_x_mm"] = Prop("number", "Centro X absoluto na mesa em mm."),
                    ["center_y_mm"] = Prop("number", "Centro Y absoluto na mesa em mm."),
                    ["width_mm"] = Prop("number", "Largura em mm."),
                    ["height_mm"] = Prop("number", "Altura em mm."),
                    ["diameter_mm"] = Prop("number", "Diâmetro em mm (para Circle).")
                }, Array.Empty<string>())
            }
        }, new[] { "enabled" })),
        Tool("position_transform_job", "Move, centraliza na mesa, leva à origem (0,0), translada, rotaciona ou redimensiona proporcionalmente o trabalho atual (aceita medidas em mm ou cm; 1 cm = 10 mm).", Obj(new()
        {
            ["center_on_bed"] = Prop("boolean", "Centralizar na mesa."),
            ["reset_to_origin"] = Prop("boolean", "Mover para X0 Y0."),
            ["move_to_x_mm"] = Prop("number", "Posicionar canto inferior esquerdo em X (mm)."),
            ["move_to_x_cm"] = Prop("number", "Posicionar canto inferior esquerdo em X (cm)."),
            ["move_to_y_mm"] = Prop("number", "Posicionar canto inferior esquerdo em Y (mm)."),
            ["move_to_y_cm"] = Prop("number", "Posicionar canto inferior esquerdo em Y (cm)."),
            ["translate_dx_mm"] = Prop("number", "Deslocamento relativo X (mm)."),
            ["translate_dy_mm"] = Prop("number", "Deslocamento relativo Y (mm)."),
            ["rotate_deg"] = Prop("number", "Rotação em graus."),
            ["scale_factor"] = Prop("number", "Fator de escala uniforme (ex: 1.5 ou 0.5)."),
            ["target_width_mm"] = Prop("number", "Redimensionar proporcionalmente para esta largura exata em mm."),
            ["target_width_cm"] = Prop("number", "Redimensionar proporcionalmente para esta largura exata em cm."),
            ["target_height_mm"] = Prop("number", "Redimensionar proporcionalmente para esta altura exata em mm."),
            ["target_height_cm"] = Prop("number", "Redimensionar proporcionalmente para esta altura exata em cm."),
            ["keep_aspect_ratio"] = Prop("boolean", "Manter proporção ao redimensionar (padrão true).")
        }, Array.Empty<string>())),
        Tool("create_quick_shape", "Cria forma vetorial rápida (Rectangle, Circle, Polygon, Star ou Text) com grade opcional N×M (1 cm = 10 mm).", Obj(new()
        {
            ["shape"] = Prop("string", "Rectangle, Circle, Polygon, Star ou Text."),
            ["width_mm"] = Prop("number", "Largura em mm."),
            ["width_cm"] = Prop("number", "Largura em cm."),
            ["height_mm"] = Prop("number", "Altura em mm."),
            ["height_cm"] = Prop("number", "Altura em cm."),
            ["diameter_mm"] = Prop("number", "Diâmetro em mm (Circle)."),
            ["diameter_cm"] = Prop("number", "Diâmetro em cm (Circle)."),
            ["inner_hole_diameter_mm"] = Prop("number", "Diâmetro do furo interno opcional (Circle)."),
            ["radius_mm"] = Prop("number", "Raio (Polygon/Star)."),
            ["sides"] = Prop("integer", "Lados ou pontas."),
            ["text"] = Prop("string", "Texto vetorial (Text)."),
            ["text_height_mm"] = Prop("number", "Altura do texto em mm."),
            ["grid_cols"] = Prop("integer", "Colunas (padrão 1)."),
            ["grid_rows"] = Prop("integer", "Linhas (padrão 1)."),
            ["speed_mm_min"] = Prop("integer", "Velocidade mm/min."),
            ["power_pct"] = Prop("integer", "Potência %."),
            ["passes"] = Prop("integer", "Passadas."),
            ["laser_mode"] = Prop("string", "M3 ou M4.")
        }, new[] { "shape", "speed_mm_min", "power_pct" })),
        Tool("create_custom_craft", "Cria peças completas por linguagem natural (chaveiros, tags, plaquinhas, medalhas) com gravação de texto, furo de argola e corte externo em camadas.", Obj(new()
        {
            ["shape"] = Prop("string", "Circle, RoundedRectangle, Rectangle, Hexagon, Heart ou Tag."),
            ["width_mm"] = Prop("number", "Largura ou diâmetro em mm (1 cm = 10 mm)."),
            ["width_cm"] = Prop("number", "Largura ou diâmetro em cm."),
            ["height_mm"] = Prop("number", "Altura em mm."),
            ["height_cm"] = Prop("number", "Altura em cm."),
            ["text"] = Prop("string", "Texto principal gravado."),
            ["sub_text"] = Prop("string", "Subtexto opcional abaixo."),
            ["include_hole"] = Prop("boolean", "Incluir furo para argola (padrão true)."),
            ["hole_diameter_mm"] = Prop("number", "Diâmetro do furo em mm (padrão 4.0)."),
            ["include_inner_border"] = Prop("boolean", "Incluir moldura interna gravada."),
            ["engrave_speed"] = Prop("integer", "Velocidade gravação."),
            ["engrave_power_pct"] = Prop("integer", "Potência gravação %."),
            ["cut_speed"] = Prop("integer", "Velocidade corte."),
            ["cut_power_pct"] = Prop("integer", "Potência corte %."),
            ["cut_passes"] = Prop("integer", "Passadas de corte."),
            ["grid_cols"] = Prop("integer", "Quantidade de colunas na grade."),
            ["grid_rows"] = Prop("integer", "Quantidade de linhas na grade.")
        }, new[] { "shape", "text" })),
        Tool("create_keychain_jig", "Gera gabarito multi-peças (Keychain Jig) para posicionar e gravar lotes de chaveiros.", Obj(new()
        {
            ["shape"] = Prop("string", "Circle, Square ou Rectangle."),
            ["diameter_mm"] = Prop("number", "Diâmetro (Circle)."),
            ["width_mm"] = Prop("number", "Largura."),
            ["height_mm"] = Prop("number", "Altura."),
            ["cols"] = Prop("integer", "Colunas."),
            ["rows"] = Prop("integer", "Linhas."),
            ["spacing_mm"] = Prop("number", "Espaçamento entre peças em mm."),
            ["hole_diameter_mm"] = Prop("number", "Diâmetro do furo guia.")
        }, new[] { "cols", "rows" })),
        Tool("create_material_test_grid", "Gera matriz de teste Velocidade x Potência (ou teste de corte/shake) para calibrar um material.", Obj(new()
        {
            ["test_kind"] = Prop("string", "Grid (padrão), CuttingTest ou ShakeTest."),
            ["title"] = Prop("string", "Título gravado acima da grade."),
            ["mode"] = Prop("string", "Fill (gravação) ou Line (corte)."),
            ["columns"] = Prop("integer", "Colunas 2..10."),
            ["rows"] = Prop("integer", "Linhas 2..10."),
            ["min_speed"] = Prop("integer", "Velocidade mínima."),
            ["max_speed"] = Prop("integer", "Velocidade máxima."),
            ["min_power_pct"] = Prop("integer", "Potência mínima %."),
            ["max_power_pct"] = Prop("integer", "Potência máxima %."),
            ["passes"] = Prop("integer", "Passadas.")
        }, Array.Empty<string>())),
        Tool("configure_rotary_axis", "Calcula o novo valor de $101 (passos/mm em Y) para eixo rotativo Roller ou Chuck e gera G-code de teste 360°.", Obj(new()
        {
            ["mechanism"] = Prop("string", "Roller ou Chuck."),
            ["object_diameter_mm"] = Prop("number", "Diâmetro da garrafa/copo em mm."),
            ["roller_diameter_mm"] = Prop("number", "Diâmetro do rolo (para Roller)."),
            ["motor_steps_per_rev"] = Prop("number", "Passos por volta do motor (ex: 3200)."),
            ["gear_ratio"] = Prop("number", "Relação de transmissão (padrão 1.0).")
        }, new[] { "mechanism", "object_diameter_mm" })),
        Tool("read_grbl_settings", "Lê os parâmetros $$ atuais da controladora conectada.", Obj(new(), Array.Empty<string>())),
        Tool("export_gcode", "Salva o G-code do trabalho atual em arquivo .nc na pasta de exportação.", Obj(new()
        {
            ["file_name"] = Prop("string", "Nome do arquivo (opcional).")
        }, Array.Empty<string>())),
        Tool("clear_workspace", "Limpa o trabalho e preview atual da mesa.", Obj(new(), Array.Empty<string>())),
        Tool("simulate_job_summary", "Retorna relatório detalhado de tempo estimado, distância queimando vs deslocamento, limites e avisos do trabalho atual.", Obj(new(), Array.Empty<string>())),

        // SafetyGate Protected Physical Actions
        Tool("request_framing", "SOLICITA CONFIRMAÇÃO do usuário para mover o laser ao redor da área do trabalho com feixe guia fraco. Nunca executa imediatamente.", Obj(new()
        {
            ["mode"] = Prop("string", "BoundingBox ou RubberBand."),
            ["speed_mm_min"] = Prop("integer", "Velocidade do enquadramento."),
            ["guide_power_s"] = Prop("integer", "Potência guia S (limitada com segurança)."),
            ["loops"] = Prop("integer", "Número de voltas.")
        }, Array.Empty<string>())),
        Tool("request_start_job", "SOLICITA CONFIRMAÇÃO do usuário para iniciar a gravação/corte real na máquina. Nunca inicia imediatamente.", Obj(new(), Array.Empty<string>())),
        Tool("request_machine_action", "SOLICITA CONFIRMAÇÃO do usuário para movimento ou comando físico: Home ($H), Unlock ($X), GoOrigin, GoCenter, SetOriginZero (G92) ou Jog.", Obj(new()
        {
            ["action"] = Prop("string", "Home, Unlock, GoOrigin, GoCenter, SetOriginZero ou Jog."),
            ["dx_mm"] = Prop("number", "Deslocamento X para Jog."),
            ["dy_mm"] = Prop("number", "Deslocamento Y para Jog."),
            ["dz_mm"] = Prop("number", "Deslocamento Z para Jog."),
            ["feed_mm_min"] = Prop("integer", "Velocidade do Jog.")
        }, new[] { "action" })),
        Tool("request_job_control", "SOLICITA CONFIRMAÇÃO do usuário para pausar (Pause), retomar (Resume) ou abortar (Abort) o trabalho em execução.", Obj(new()
        {
            ["command"] = Prop("string", "Pause, Resume ou Abort.")
        }, new[] { "command" })),
        Tool("request_update_grbl_setting", "SOLICITA CONFIRMAÇÃO do usuário para gravar um parâmetro $N=Valor na EEPROM da controladora (ex: $101 do eixo rotativo).", Obj(new()
        {
            ["setting_number"] = Prop("integer", "Número do parâmetro GRBL (ex: 101)."),
            ["value"] = Prop("number", "Novo valor numérico.")
        }, new[] { "setting_number", "value" }))
    };

    private static GeminiToolDefinition Tool(string name, string desc, object schema) =>
        new() { Name = name, Description = desc, ParametersSchema = schema };

    private static Dictionary<string, object> Obj(Dictionary<string, object> props, string[] required)
    {
        var d = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = props
        };
        if (required.Length > 0)
            d["required"] = required;
        return d;
    }

    private static Dictionary<string, object> Prop(string type, string desc) => new()
    {
        ["type"] = type,
        ["description"] = desc
    };
}
