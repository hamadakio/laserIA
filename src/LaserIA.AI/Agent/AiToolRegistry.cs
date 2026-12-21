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
            ["relief_mode"] = Prop("string", "None (normal), DeepUniform (baixo relevo uniforme fundo) ou DepthMap3D (baixo relevo 3D progressivo por tonalidade)."),
            ["relief_depth"] = Prop("string", "Opcional: 'Leve', 'Medio' ou 'Profundo' para preencher automaticamente passadas/velocidade/potência proporcionais ao laser."),
            ["cleanup_pass"] = Prop("boolean", "Se true, executa 1 passada final rápida em menor potência para remover fuligem (ótimo em MDF/madeira)."),
            ["z_step_mm"] = Prop("number", "Descida em Z por passada em mm (opcional, 0 = foco fixo)."),
            ["overscan_mm"] = Prop("number", "Margem de aceleração/desaceleração (overscan) em mm antes e depois da queima (ex: 2.0 a 3.0 em gravação rápida)."),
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
            ["kerf_mm"] = Prop("number", "Compensação de largura do feixe (kerf) em mm (0..2.0)."),
            ["tab_count"] = Prop("integer", "Quantidade de pontes de retenção (tabs) por contorno fechado."),
            ["tab_width_mm"] = Prop("number", "Largura de cada tab em mm (padrão 2.0)."),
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
            ["kerf_mm"] = Prop("number", "Compensação de largura do feixe (kerf) em mm (expande corte externo e encolhe interno)."),
            ["tab_count"] = Prop("integer", "Pontes de retenção (tabs) por peça fechada para não cair durante o corte (0 = desligado)."),
            ["tab_width_mm"] = Prop("number", "Largura de cada tab em mm (padrão 2.0)."),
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
            ["font_family"] = Prop("string", "Nome da fonte (ex: 'Hershey (Traço Único)', 'Arial', 'Segoe UI')."),
            ["font_fill"] = Prop("boolean", "Se true e for fonte TrueType, preenche as letras com scanline."),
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
            ["font_family"] = Prop("string", "Nome da fonte (ex: 'Hershey (Traço Único)', 'Arial', 'Georgia')."),
            ["font_fill"] = Prop("boolean", "Se true e for fonte TrueType, preenche o texto com scanline."),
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
        Tool("create_keychain_jig", "Etapa 1 do Gabarito Multi-Peças (Keychain Jig): gera o gabarito de cavidades para encaixar vários chaveiros com folga (clearance_mm), numeração de slots e moldura de alinhamento, salvando como gabarito ativo.", Obj(new()
        {
            ["name"] = Prop("string", "Nome do gabarito para salvar (ex: 'Chaveiro Redondo 45mm 3x2')."),
            ["shape"] = Prop("string", "Circle, Square, Rectangle, RoundedRectangle ou Hexagon."),
            ["diameter_mm"] = Prop("number", "Diâmetro (Circle/Hexagon)."),
            ["width_mm"] = Prop("number", "Largura."),
            ["height_mm"] = Prop("number", "Altura."),
            ["corner_radius_mm"] = Prop("number", "Raio de canto (RoundedRectangle)."),
            ["clearance_mm"] = Prop("number", "Folga de encaixe da cavidade em mm (padrão 0.3)."),
            ["cols"] = Prop("integer", "Colunas."),
            ["rows"] = Prop("integer", "Linhas."),
            ["spacing_mm"] = Prop("number", "Espaçamento entre peças em mm."),
            ["origin_x_mm"] = Prop("number", "Origem X do gabarito na mesa em mm (padrão 10)."),
            ["origin_y_mm"] = Prop("number", "Origem Y do gabarito na mesa em mm (padrão 10)."),
            ["hole_diameter_mm"] = Prop("number", "Diâmetro do furo guia da argola."),
            ["cut_pockets"] = Prop("boolean", "true = cortar cavidades vazadas (padrão); false = apenas marcar contorno leve."),
            ["cut_speed"] = Prop("integer", "Velocidade de corte do gabarito mm/min."),
            ["cut_power_pct"] = Prop("integer", "Potência de corte %."),
            ["cut_passes"] = Prop("integer", "Passadas de corte do gabarito."),
            ["show_slot_numbers"] = Prop("boolean", "Gravar números dos slots 1, 2, 3..."),
            ["include_frame"] = Prop("boolean", "Incluir moldura externa de alinhamento."),
            ["save_preset"] = Prop("boolean", "Salvar gabarito na biblioteca local (padrão true).")
        }, new[] { "cols", "rows" })),
        Tool("list_keychain_jigs", "Lista todos os gabaritos de chaveiros salvos e qual está ativo no momento com quantidade de slots.", Obj(new(), Array.Empty<string>())),
        Tool("engrave_keychain_jig_batch", "Etapa 2 do Gabarito Multi-Peças: grava a imagem ativa, uma lista de nomes individuais ou imagem+nomes exatamente dentro de cada slot do gabarito ativo/salvo, respeitando o furo da argola.", Obj(new()
        {
            ["jig_name_or_id"] = Prop("string", "Nome ou ID do gabarito salvo (opcional; usa o gabarito ativo se omitido)."),
            ["source_mode"] = Prop("string", "ActiveImage (repete imagem ativa), TextList (lista de nomes por slot) ou ImageAndText (imagem em cima + nome embaixo)."),
            ["texts"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["description"] = "Lista de textos/nomes por slot (ex: ['Ana', 'Bruno', 'Carla']). Se tiver só 1 item, repete em todos os slots ativos.",
                ["items"] = Prop("string", "Texto do slot")
            },
            ["sub_texts"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["description"] = "Lista opcional de subtextos abaixo do texto principal.",
                ["items"] = Prop("string", "Subtexto do slot")
            },
            ["enabled_slots"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["description"] = "Números dos slots (base 1) a gravar, ex: [1, 2, 5]. Omitido = todos.",
                ["items"] = Prop("integer", "Número do slot (1..N)")
            },
            ["csv_text"] = Prop("string", "Conteúdo CSV/TXT opcional (ex: 'Nome;Subtexto' ou 'Slot;Nome;Subtexto', 1 linha por chaveiro)."),
            ["optimize_slot_order"] = Prop("boolean", "Se true (padrão), ordena os slots em Zig-Zag (serpentina) para reduzir deslocamentos G0."),
            ["padding_mm"] = Prop("number", "Margem interna de segurança dentro de cada slot em mm (padrão 3)."),
            ["speed_mm_min"] = Prop("integer", "Velocidade de gravação mm/min."),
            ["max_power_pct"] = Prop("integer", "Potência máxima %."),
            ["passes"] = Prop("integer", "Número de passadas."),
            ["relief_mode"] = Prop("string", "None, DeepUniform ou DepthMap3D."),
            ["cross_hatch"] = Prop("boolean", "Alternar horizontal/vertical entre passadas."),
            ["cleanup_pass"] = Prop("boolean", "Executar passada de limpeza contra fuligem."),
            ["air_assist"] = Prop("boolean", "Ligar Air Assist (M8/M9)."),
            ["z_step_mm"] = Prop("number", "Descida em Z por passada em mm."),
            ["font_family"] = Prop("string", "Nome da fonte (ex: 'Hershey (Traço Único)', 'Arial')."),
            ["font_fill"] = Prop("boolean", "Se true e for fonte TrueType, preenche o texto com scanline.")
        }, new[] { "source_mode" })),
        Tool("configure_app_settings", "Altera configurações seguras do LaserIA solicitadas pelo usuário (retorno automático para 0,0 ao finalizar, coordenadas X/Y de estacionamento, framing padrão, Air Assist e notificação ao concluir).", Obj(new()
        {
            ["return_to_origin_on_complete"] = Prop("boolean", "Se true, o laser volta automaticamente para X0 Y0 (ou coordenadas configuradas) ao concluir."),
            ["return_origin_x_mm"] = Prop("number", "Posição X de retorno ao concluir (mm, padrão 0)."),
            ["return_origin_y_mm"] = Prop("number", "Posição Y de retorno ao concluir (mm, padrão 0)."),
            ["default_framing_speed"] = Prop("integer", "Velocidade padrão do framing (mm/min)."),
            ["default_framing_power_s"] = Prop("integer", "Potência guia padrão do framing (S)."),
            ["has_air_assist"] = Prop("boolean", "Define se a máquina possui Air Assist."),
            ["notify_on_complete"] = Prop("boolean", "Ativar notificação externa ao concluir trabalho."),
            ["electricity_cost_per_kwh"] = Prop("number", "Custo da energia elétrica por kWh (para estimativa de orçamento)."),
            ["material_cost_per_m2"] = Prop("number", "Custo do material por m² (para estimativa de orçamento)."),
            ["machine_power_draw_watts"] = Prop("number", "Consumo médio da máquina em Watts (para estimativa de energia)."),
            ["machine_hourly_rate"] = Prop("number", "Custo/hora de uso da máquina (opcional).")
        }, Array.Empty<string>())),
        Tool("create_material_test_grid", "Gera matriz de teste Velocidade x Potência, teste de corte, teste mecânico ou rampa de foco (RampTest) para calibrar um material.", Obj(new()
        {
            ["test_kind"] = Prop("string", "Grid (padrão), CuttingTest, ShakeTest ou RampTest."),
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
        Tool("simulate_job_summary", "Retorna relatório detalhado de tempo estimado, distância queimando vs deslocamento, limites, estimativa de custo/energia/material e avisos do trabalho atual.", Obj(new(), Array.Empty<string>())),
        Tool("get_job_history", "Consulta o histórico recente de trabalhos concluídos/interrompidos e estatísticas de produção (tempo total, área, custo e calibração de tempo).", Obj(new()
        {
            ["limit"] = Prop("integer", "Quantidade de registros recentes (padrão 20).")
        }, Array.Empty<string>())),
        Tool("request_resume_last_job", "SOLICITA CONFIRMAÇÃO do usuário para retomar o último trabalho interrompido a partir da linha salva (ou linha escolhida). Nunca executa imediatamente.", Obj(new()
        {
            ["from_line"] = Prop("integer", "Linha G-code inicial (base 1). Omitido = retoma exatamente da próxima linha após a parada.")
        }, Array.Empty<string>())),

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
        }, new[] { "setting_number", "value" })),
        Tool("apply_rotary_transform", "Aplica compensação cônica (Cone Warp), fatiamento antideslizamento (Split-Marking), cálculo Full-Wrap 360° e tradução para 4º eixo A no trabalho atual.", Obj(new()
        {
            ["diameter_large_mm"] = Prop("number", "Diâmetro maior em mm."),
            ["diameter_small_mm"] = Prop("number", "Diâmetro menor em mm (igual ao maior para cilindro)."),
            ["cone_length_mm"] = Prop("number", "Comprimento do trecho cônico em mm."),
            ["split_strip_mm"] = Prop("number", "Largura da faixa Split-Marking em mm (0 = desligado; 2..5 recomendado)."),
            ["overlap_mm"] = Prop("number", "Sobreposição Full-Wrap 360° em mm (padrão 0.15)."),
            ["translate_to_axis_a"] = Prop("boolean", "Traduzir Y para 4º eixo A."),
            ["axis_a_in_degrees"] = Prop("boolean", "Eixo A em graus (true padrão) ou mm.")
        }, Array.Empty<string>())),
        Tool("generate_finger_joint_box", "Gera caixa paramétrica com encaixes Finger-Joint (OpenTop, ClosedLid, SlidingLid, HingedLid, DisplayStand), divisórias internas e compensação de kerf usando espessura real medida.", Obj(new()
        {
            ["style"] = Prop("string", "OpenTop, ClosedLid, SlidingLid, HingedLid ou DisplayStand."),
            ["inner_width_mm"] = Prop("number", "Largura interna mm."),
            ["inner_depth_mm"] = Prop("number", "Profundidade interna mm."),
            ["inner_height_mm"] = Prop("number", "Altura interna mm."),
            ["thickness_mm"] = Prop("number", "Espessura real do material (ex: 2.85)."),
            ["finger_width_mm"] = Prop("number", "Largura aproximada do dente mm."),
            ["kerf_mm"] = Prop("number", "Compensação de kerf mm (padrão 0.12)."),
            ["divider_cols"] = Prop("integer", "Divisórias verticais."),
            ["divider_rows"] = Prop("integer", "Divisórias horizontais."),
            ["include_labels"] = Prop("boolean", "Gravar nomes das peças.")
        }, new[] { "inner_width_mm", "inner_depth_mm", "inner_height_mm" })),
        Tool("generate_living_hinge", "Gera dobradiça flexível paramétrica (StraightInterleaved, Wave, DiamondLattice) com cálculo de raio mínimo seguro.", Obj(new()
        {
            ["pattern"] = Prop("string", "StraightInterleaved, Wave ou DiamondLattice."),
            ["width_mm"] = Prop("number", "Largura mm."),
            ["height_mm"] = Prop("number", "Altura mm."),
            ["thickness_mm"] = Prop("number", "Espessura mm."),
            ["material"] = Prop("string", "MDF, Plywood ou Acrylic."),
            ["target_bend_radius_mm"] = Prop("number", "Raio de curvatura desejado mm.")
        }, Array.Empty<string>())),
        Tool("generate_jigsaw_overlay", "Gera grade de corte de quebra-cabeça (Jigsaw) em curvas orgânicas.", Obj(new()
        {
            ["rows"] = Prop("integer", "Número de linhas."),
            ["cols"] = Prop("integer", "Número de colunas."),
            ["width_mm"] = Prop("number", "Largura mm."),
            ["height_mm"] = Prop("number", "Altura mm."),
            ["seed"] = Prop("integer", "Semente aleatória.")
        }, Array.Empty<string>())),
        Tool("generate_auto_inlay", "Modo Marchetaria: gera base fêmea + inserto macho espelhado com kerf invertido.", Obj(new()
        {
            ["kerf_mm"] = Prop("number", "Kerf mm."),
            ["tolerance_mm"] = Prop("number", "Tolerância extra macho mm."),
            ["mirror_male"] = Prop("boolean", "Espelhar inserto macho."),
            ["pocket_fill"] = Prop("boolean", "Incluir gravação de bolso na base fêmea.")
        }, Array.Empty<string>())),
        Tool("generate_batch_code", "Gera QR Code vetorial (URL, Pix, Wi-Fi) ou código de barras Code 128B na mesa.", Obj(new()
        {
            ["kind"] = Prop("string", "qr, pix, wifi ou barcode."),
            ["payload"] = Prop("string", "Texto, link ou código."),
            ["pix_key"] = Prop("string", "Chave Pix."),
            ["merchant_name"] = Prop("string", "Nome recebedor Pix."),
            ["merchant_city"] = Prop("string", "Cidade Pix."),
            ["ssid"] = Prop("string", "Nome rede Wi-Fi."),
            ["password"] = Prop("string", "Senha Wi-Fi."),
            ["size_mm"] = Prop("number", "Largura/tamanho em mm.")
        }, new[] { "kind" })),
        Tool("split_passthrough_job", "Fatia trabalho maior que a mesa em seções Pass-Through com marcas de registro.", Obj(new()
        {
            ["usable_bed_height_mm"] = Prop("number", "Altura útil da mesa mm."),
            ["margin_mm"] = Prop("number", "Margem de segurança mm.")
        }, Array.Empty<string>())),
        Tool("get_maintenance_hour_meter", "Consulta o horímetro ponderado do laser e alertas preventivos (lente, correias, guias).", Obj(new(), Array.Empty<string>())),
        Tool("check_material_safety", "Verifica no Escudo Físico (450 nm) se um material é tóxico (PVC/vinil/ABS/PTFE), requer preparo (vidro/acrílico claro/azulejo/espelho) ou é seguro.", Obj(new()
        {
            ["material"] = Prop("string", "Nome do material informado pelo usuário.")
        }, new[] { "material" })),
        Tool("optimize_laser_spot", "Calcula o passo de varredura ideal (L/mm e mm) para o spot da máquina (ex: 0,08 mm na TTS-10 Pro) e limite de aceleração Y ($121).", Obj(new()
        {
            ["material"] = Prop("string", "Material alvo (MDF, Ardósia, Inox, Couro, Acrílico).")
        }, new[] { "material" })),
        Tool("generate_micro_calibration", "Gera mini-matriz econômica 3×3 cm no canto da mesa para calibrar um material novo gastando quase zero chapa.", Obj(new()
        {
            ["material_name"] = Prop("string", "Nome do material novo."),
            ["corner"] = Prop("string", "BottomLeft, BottomRight, TopLeft ou TopRight.")
        }, new[] { "material_name" })),
        Tool("check_esp32_sd_dispatch", "Avalia o peso do trabalho atual e recomenda envio offline ao cartão TF da TTS-10 Pro (ESP32) quando for longo/pesado.", Obj(new(), Array.Empty<string>())),
        Tool("get_lens_health_status", "Consulta o histórico de contraste óptico da lente C-Lens e alerta queda de potência efetiva.", Obj(new()
        {
            ["preset_id"] = Prop("string", "Preset opcional.")
        }, Array.Empty<string>())),
        Tool("generate_product_mockup", "Gera mockup fotorrealista local do trabalho atual em MDF, Pinus, Couro, Ardósia, Acrílico Preto ou Copo Térmico Preto.", Obj(new()
        {
            ["material"] = Prop("string", "MdfRaw, PineWood, LeatherBrown, LeatherBlack, SlateStone, BlackAcrylic ou BlackThermalTumbler.")
        }, Array.Empty<string>())),
        Tool("apply_machine_catalog_preset", "Aplica um dos 12 perfis de máquinas conhecidas do mercado (ex: twotrees-tts10-pro, sculpfun-s30-pro-10w, xtool-d1-pro-20w, k40-co2-40w).", Obj(new()
        {
            ["machine_id"] = Prop("string", "ID da máquina do catálogo.")
        }, new[] { "machine_id" }))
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
