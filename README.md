# ⚡ LaserIA — Estúdio Laser CNC AI-First

O **LaserIA** é uma reescrita moderna, modular e **AI-First** do LaserGRBL, construída do zero em **C# / .NET 8**, **ASP.NET Core 8**, **WPF + Microsoft Edge WebView2** e **Visualizador GPU 2D/3D (Canvas HiDPI + WebGL)**.

O foco central é operar todo o fluxo de criação, calibração, posicionamento e gravação/corte por **linguagem natural (texto, voz PT-BR e visão multimodal)** usando a API oficial do **Google Gemini** com sua própria chave de API — mantendo **100% das ferramentas manuais** acessíveis em gavetas retráteis quando desejar controle fino.

---

## Sumário

- [Arquitetura do Sistema](#arquitetura-do-sistema)
- [Estrutura da Solução](#estrutura-da-solução)
- [Experiência AI-First com Google Gemini](#experiência-ai-first-com-google-gemini)
- [Segurança Física (`SafetyGate`) e Credenciais](#segurança-física-safetygate-e-credenciais)
- [Visualização 2D / 3D e Ferramentas Manuais](#visualização-2d--3d-e-ferramentas-manuais)
- [Máquinas, Firmwares e Câmera Wi-Fi](#máquinas-firmwares-e-câmera-wi-fi)
- [Pré-requisitos e Execução](#pré-requisitos-e-execução)
- [Primeiros Passos & Exemplos de Prompts](#primeiros-passos--exemplos-de-prompts)
- [API REST & WebSocket](#api-rest--websocket)
- [Testes Automatizados](#testes-automatizados)

---

## Arquitetura do Sistema

```mermaid
flowchart TB
    subgraph UI["Apresentação (Desktop + Rede Local + Celular)"]
        Desktop["LaserIA.Desktop\n(WPF + WebView2 Nativo)"]
        Browser["Navegador / Tablet na Wi-Fi\n(http://IP-LAN:5078)"]
        PhoneCam["Celular via QR Code\n(http://IP-LAN:5078/camera.html)"]
    end

    subgraph Server["LaserIA.Server (ASP.NET Core 8 — Kestrel)"]
        REST["Minimal APIs REST & SSE\n/api/ai, /api/cam, /api/workspace,\n/api/machine, /api/materials, /api/camera"]
        WS["WebSocket Hub (/ws)\nTelemetria, Progresso, Console,\nCanvas e Frames da Câmera"]
        Front["Frontend ES2022 (wwwroot/)\nCanvas 2D HiDPI + WebGL 3D +\nCopiloto Gemini + 8 Gavetas Manuais"]
    end

    subgraph AI["LaserIA.AI (Motor Gemini Nativo)"]
        Gemini["GeminiClient\n(REST + SSE Streaming + Visão +\nÁudio + ThoughtSignature)"]
        Agent["LaserAiAgent\n(Loop Agêntico + 24 Tools)"]
        Safety["SafetyGate\n(Confirmação Obrigatória +\nLimites da Mesa + Trava Framing)"]
    end

    subgraph CAM["LaserIA.Cam & LaserIA.Camera"]
        Raster["PhotoStudio + Raster\n(Line2Line, Dithering, Potrace, Centerline)"]
        Vector["SVG/DXF + Camadas LightBurn +\nCutAround (Clipper2) + QuickShapes +\nParametricCraft + Jig + TestGrid"]
        Cam["CameraStateService + QRCoder +\nPerspectiveCalibrator (Homografia 4 Pontos)"]
    end

    subgraph Machine["LaserIA.Machine & LaserIA.Core"]
        Core["GCodeDocument / Parser / Layers /\nMaterials + Memória / SecretStore DPAPI"]
        Drivers["Drivers: GRBL 1.1/HAL,\nMarlin, Smoothieware, VigoWork"]
        Transports["Transports: USB Serial, Wi-Fi Telnet,\nESP8266 WS, Emulador GRBL 1.1 Virtual"]
    end

    Desktop --> Front
    Browser --> Front
    PhoneCam --> REST
    Front <--> REST
    Front <--> WS
    REST --> Agent
    WS --> Agent
    Agent <--> Gemini
    Agent --> Safety
    Agent --> CAM
    Agent --> Core
    Safety --> Drivers
    CAM --> Core
    Core --> Drivers
    Drivers --> Transports
    Cam --> WS
    Cam -.->|"Snapshot calibrado"| Gemini
```

---

## Estrutura da Solução

| Projeto | Target | Responsabilidade |
|---|---|---|
| `src/LaserIA.Core` | `net8.0` | AST e parser G-code (`G0/G1/G2/G3`, arcos, bounds, estimativa de tempo, transformações e ordem `1º Gravação -> 2º CutAround`), `LaserLayer`, biblioteca e histórico de aprendizado de materiais (`MaterialLibraryService`), `AppSettings` e criptografia `SecretStore` (DPAPI). |
| `src/LaserIA.Machine` | `net8.0` | Transportes (`SerialTransport`, `TelnetTransport`, `Esp8266WebSocketTransport`, `VirtualGrblEmulatorTransport`), drivers (`GrblDriver`, `MarlinDriver`, `SmoothieDriver`, `VigoWorkDriver`), `MachineController` (`Buffered` 128B / `Synchronous` / `RepeatOnError`, overrides, jog, `$$`), `WifiDiscoveryService` e `RotaryCalculator`. |
| `src/LaserIA.Cam` | `net8.0` | Processamento com `SixLabors.ImageSharp` (`PhotoStudioProcessor`, `DitheringEngine`, `PotraceTracer`, `CenterlineTracer`, `RasterGCodeGenerator`), `SvgImporter` (camadas estilo LightBurn e scanline `Fill`), `DxfImporter`, `CutAroundGenerator` (`Clipper2`), `HersheyFontEngine` (com suporte a acentos PT-BR), `QuickShapesGenerator`, `ParametricCraftGenerator`, `KeychainJigGenerator`, `MaterialTestGenerator` e `FramingGenerator`. |
| `src/LaserIA.Camera` | `net8.0` | Recepção de frames da câmera do celular, geração de QR Code (`QRCoder`) e calibração de perspectiva por 4 pontos com matriz de homografia 3×3 (`PerspectiveCalibrator`). |
| `src/LaserIA.AI` | `net8.0` | Cliente nativo REST/SSE do Google Gemini (`GeminiClient` com suporte multimodal e preservação de `thoughtSignature`), `AiToolRegistry` (24 ferramentas tipadas), `AiToolExecutor`, `SafetyGate` e `LaserAiAgent`. |
| `src/LaserIA.Server` | `net8.0` | Host ASP.NET Core 8 (`LaserIaHostBuilder`), Minimal APIs REST/SSE, `WebSocketHub` (`/ws`), `WorkspaceStateService` e frontend modular em `wwwroot/`. |
| `src/LaserIA.Desktop` | `net8.0-windows` | Aplicação WPF nativa com `Microsoft.Web.WebView2` hospedando o servidor em-processo, exibindo URL Wi-Fi local e garantindo desligamento seguro do laser ao fechar. |
| `tests/LaserIA.Tests` | `net8.0` | Suíte xUnit cobrindo G-code, emulador e drivers, geradores CAM, homografia da câmera, biblioteca/aprendizado de materiais, DPAPI, cliente Gemini e `SafetyGate`. |

---

## Experiência AI-First com Google Gemini

- **Modelo padrão & seleção dinâmica**: configurado por padrão com `gemini-3.5-flash-lite` e listagem automática de todos os modelos compatíveis com `generateContent` disponíveis na sua chave via `POST /api/ai/models` (priorizando `gemini-3.5-*` e `gemini-3-*`).
- **Streaming em tempo real**: respostas entregues via SSE (`streamGenerateContent?alt=sse`) com preservação de `thoughtSignature` nos fluxos multi-tool.
- **Voz em PT-BR**: botão **🎤 Falar** usa Web Speech API com fallback para gravação de áudio (`MediaRecorder`) enviada diretamente como `inlineData` ao Gemini; opção **🔊** lê as respostas em voz alta.
- **Visão Multimodal**: o Gemini analisa automaticamente a imagem carregada na mesa e, quando marcado **📸 Incluir Câmera** (ou via tool `capture_camera_view`), inspeciona a foto calibrada da mesa real para sugerir posicionamento e ajustes.
- **Aprendizado Contínuo de Materiais**: feedbacks após testes (*Perfeito*, *Claro demais*, *Escuro demais*, *Não cortou*, *Carbonizou*) são gravados em `%APPDATA%\LaserIA\material_history.json` e ajustam automaticamente seus presets em `materials.json`.

### Ferramentas do Copiloto (24 Tools)

- **Leitura, Visão & Simulação**: `get_workspace_state`, `capture_camera_view`, `list_materials`, `read_grbl_settings`, `simulate_job_summary`.
- **Criação & CAM (preview imediato na mesa)**: `enhance_active_image`, `configure_image_engraving`, `configure_svg_layers`, `configure_cut_around`, `position_transform_job`, `create_quick_shape`, `create_custom_craft`, `create_keychain_jig`, `create_material_test_grid`, `configure_rotary_axis`, `save_material_preset`, `record_material_feedback`, `export_gcode`, `clear_workspace`.
- **Ações Físicas Protegidas (`SafetyGate`)**: `request_framing`, `request_start_job`, `request_machine_action`, `request_job_control`, `request_update_grbl_setting`.

---

## Segurança Física (`SafetyGate`) e Credenciais

- **Confirmação obrigatória**: a IA **nunca** move os eixos nem dispara o laser sem confirmação explícita do usuário no **Card de Segurança** (botão *Confirmar e Executar* ou confirmação explícita por texto/voz).
- **Verificações automáticas**: valida conexão ativa, estado `Idle`/`Check`, presença de trabalho válido e emite alertas caso o job ultrapasse `0..BedWidthMm × 0..BedHeightMm` ou corte sem Air Assist.
- **Trava de potência no Framing**: a potência guia do enquadramento é limitada por código em `<= min(50, 5% do MaxPWM)`.
- **Parada de Emergência**: o botão **🛑 STOP**, a tecla `ESC` e o fechamento da janela desktop executam `EmergencySafeShutdownAsync()` (`M5` + Soft-Reset `0x18`, encerrando o envio e fechando o transporte).
- **Proteção da Chave de API**: a chave do Google Gemini é criptografada via **Windows DPAPI (`ProtectedData`, `CurrentUser`)** em `%APPDATA%\LaserIA\settings.json`.

---

## Visualização 2D / 3D e Ferramentas Manuais

- **Canvas 2D HiDPI**: zoom no cursor, pan, grade adaptativa e réguas em mm, eixos de origem, cores por camada/intensidade PWM, destaque tracejado para `CutAround`, overlay da câmera calibrada, arrastar peça diretamente na mesa, cursor do laser ao vivo e rastro de execução.
- **Visualizador 3D WebGL**: rotação orbital, pan (`Shift+arrastar`), zoom, grade 3D e distinção espacial entre deslocamentos `G0` e queima/corte `G1`.
- **8 Gavetas Manuais (Dock Esquerdo)**:
  1. **📁 Img**: upload de imagens/SVG/DXF/G-code, PhotoStudio (brilho, contraste, gama, white clip, auto-contraste, inversão, máscara circular) e conversor Raster (`Line2Line`, `Dithering`, `Vectorize`, `Centerline`).
  2. **🎨 Camadas**: edição por camada estilo LightBurn (`Line`/`Fill`, velocidade, potência, passadas, ativar/desativar).
  3. **✂️ Corte**: `CutAround` (`Rectangle`, `RoundedRectangle`, `Circle`, `Ellipse`, `Contour` via Clipper2), margem, passadas, Z-step e Air Assist.
  4. **⭐ Formas**: criador paramétrico de chaveiros/tags/plaquinhas e gabarito multi-peças `Keychain Jig`.
  5. **🧪 Testes**: matriz Velocidade × Potência, teste de corte, teste mecânico (*Shake/Backlash*) e calculadora de Eixo Rotativo (`Roller` / `Chuck`).
  6. **🎮 Máquina**: conexão Serial COM / Wi-Fi Telnet / ESP8266 WS / Emulador, scanner Wi-Fi, Jog XY, overrides em tempo real, console G-code e `$$`.
  7. **📷 Câmera**: QR Code para celular, controle de opacidade do overlay e calibração de perspectiva em 4 pontos.
  8. **📚 Materiais**: biblioteca pesquisável e registro manual de feedback de testes.

---

## Máquinas, Firmwares e Câmera Wi-Fi

- **Firmwares suportados**: `GRBL` (`GRBL 1.1` / `grblHAL` / `Ortur` / `FluidNC`), `Marlin`, `Smoothieware` e `VigoWork`.
- **Transportes**: `SerialTransport` (`System.IO.Ports`), `TelnetTransport` (TCP), `Esp8266WebSocketTransport` (`ws://.../81`) e `VirtualGrblEmulatorTransport` (emulador completo integrado com buffer de 128 bytes, simulação cinemática em tempo real, `$H`, `$X`, `G92`, `$$` e overrides).
- **Câmera Wi-Fi**: abra `/camera.html` no celular via QR Code (na mesma rede Wi-Fi) para enviar fotos únicas ou streaming contínuo da mesa; calibre os 4 cantos na aba **📷 Câmera** para retificação de perspectiva exata em milímetros.

---

## Pré-requisitos e Execução

- **Windows 10/11** com **.NET 8 SDK** (ou superior) e **Microsoft Edge WebView2 Runtime**.

### Executar como App Desktop Nativo (Recomendado)
```powershell
dotnet run --project d:\Projetos\laserIA\src\LaserIA.Desktop
```
A janela nativa abre automaticamente e exibe na barra de título o endereço Wi-Fi local (ex.: `http://192.168.x.x:5078`) para acesso via navegador/tablet e pareamento da câmera do celular.

### Executar apenas o Servidor Web (Headless)
```powershell
dotnet run --project d:\Projetos\laserIA\src\LaserIA.Server
```
Acesse `http://127.0.0.1:5078` no navegador.

---

## Primeiros Passos & Exemplos de Prompts

1. Clique em **⚙ API & Máquina** no topo direito.
2. Cole sua chave de API do Google AI Studio (`AIza...`), clique em **Testar Chave** (a lista **Modelo Gemini** é carregada automaticamente pela sua conta), ajuste os dados da sua mesa/laser e clique em **Salvar Configurações**.
3. Clique em **🧪 Emulador** para testar instantaneamente sem hardware ligado (ou conecte sua controladora na gaveta **🎮 Máquina**).
4. Experimente comandos naturais no Copiloto Gemini:
   - *"Crie um chaveiro redondo de 45mm com o nome Maria e furo de 4mm para MDF 3mm"*
   - *"Prepare esta imagem para gravar em MDF 3mm com 80mm de largura, centralizada, e corte um retângulo arredondado em volta com 2mm de margem"*
   - *"Olhe a mesa pela câmera e posicione a gravação em cima da peça de madeira"*
   - *"O corte no compensado 3mm não atravessou no final, ajuste meu preset com mais uma passada"*
   - *"Mostre a área na mesa"* → confirme no card → *"Pode iniciar"* → confirme no card.

---

## API REST & WebSocket

| Área | Endpoints Principais |
|---|---|
| **Workspace & Arquivos** | `GET /api/workspace/state`, `POST /api/workspace/upload`, `GET /api/workspace/image-preview`, `GET /api/workspace/export-gcode`, `POST /api/workspace/transform`, `POST /api/workspace/clear` |
| **CAM** | `POST /api/cam/raster`, `POST /api/cam/photostudio`, `POST /api/cam/layers`, `POST /api/cam/cutaround`, `POST /api/cam/quickshape`, `POST /api/cam/craft`, `POST /api/cam/jig`, `POST /api/cam/material-test`, `POST /api/cam/cutting-test`, `POST /api/cam/shake-test` |
| **Máquina** | `GET /api/machine/ports`, `GET /api/machine/status`, `POST /api/machine/connect`, `POST /api/machine/disconnect`, `POST /api/machine/jog`, `POST /api/machine/command`, `POST /api/machine/action/{action}`, `POST /api/machine/override`, `GET/POST /api/machine/grbl-settings`, `GET /api/machine/wifi-scan`, `POST /api/machine/rotary-calc` |
| **IA Gemini** | `POST /api/ai/chat-stream`, `POST /api/ai/confirm/{actionId}`, `POST /api/ai/cancel`, `POST /api/ai/reset`, `GET/POST /api/ai/models`, `POST /api/ai/test-key` |
| **Materiais & Câmera** | `GET/POST/DELETE /api/materials`, `POST /api/materials/feedback`, `GET /api/camera/status`, `GET /api/camera/qrcode`, `POST /api/camera/frame`, `GET /api/camera/frame.jpg`, `POST /api/camera/calibrate` |
| **Configurações & Tempo Real** | `GET/POST /api/settings`, `WS /ws` |

---

## Testes Automatizados

```powershell
dotnet build d:\Projetos\laserIA\LaserIA.sln
dotnet test d:\Projetos\laserIA\tests\LaserIA.Tests\LaserIA.Tests.csproj --verbosity normal
```
