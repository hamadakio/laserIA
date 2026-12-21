# ⚡ LaserIA — Estúdio Laser CNC Industrial & AI-First

O **LaserIA** é um estúdio CNC laser moderno, modular e **AI-First**, construído em **C# / .NET 8**, **ASP.NET Core 8**, **WPF + Microsoft Edge WebView2** e **Visualizador GPU 2D/3D (Canvas HiDPI + WebGL)**.

Opere todo o fluxo de criação, calibração, posicionamento, inspeção visual e gravação/corte por **linguagem natural (texto, voz PT-BR e visão multimodal)** usando **Google Gemini**, **modelos locais (Ollama / LM Studio / OpenAI-compatible)** ou **Roteamento Híbrido Local ↔ Nuvem** — mantendo **100% das ferramentas manuais e o painel ⚡ Pro Studio** sempre à mão.

> **Licença 100% livre de dependências pagas**: processamento gráfico migrado integralmente para **SkiaSharp 3.119.4** (MIT), geometria booleana com **Clipper2 1.4.0** e códigos com **QRCoder 1.6.0**.

---

## Sumário

- [Arquitetura do Sistema](#arquitetura-do-sistema)
- [Estrutura da Solução](#estrutura-da-solução)
- [Pro Studio — 5 Pilares Industriais](#pro-studio--5-pilares-industriais)
- [IA Guardiã da TTS-10 Pro & Catálogo de 12 Máquinas](#ia-guardiã-da-tts-10-pro--catálogo-de-12-máquinas)
- [IA Híbrida, Voz Mãos-Livres & 44 Tools](#ia-híbrida-voz-mãos-livres--44-tools)
- [Monitoramento Mobile (`/monitor.html`) & Segurança](#monitoramento-mobile-monitorhtml--segurança)
- [Pré-requisitos e Execução](#pré-requisitos-e-execução)
- [API REST & WebSocket](#api-rest--websocket)
- [Testes Automatizados](#testes-automatizados)

---

## Arquitetura do Sistema

```mermaid
flowchart TB
    subgraph UI["Apresentação (Desktop + LAN + Celular)"]
        Desktop["LaserIA.Desktop\n(WPF + WebView2 Nativo)"]
        Browser["Navegador / Tablet Wi-Fi\n(http://IP-LAN:5078)"]
        Monitor["Monitor Mobile ao Vivo\n(/monitor.html)"]
        PhoneCam["Câmera Wi-Fi QR Code\n(/camera.html)"]
    end

    subgraph Server["LaserIA.Server (ASP.NET Core 8 — Kestrel)"]
        REST["Minimal APIs REST & SSE\nWorkspace, CAM, Machine, AI,\nAdvancedRoutes, Tts10AiRoutes"]
        WS["WebSocket Hub (/ws)\nTelemetria, Progresso, Sentinela,\nFoco Manual & Câmera"]
        Front["Frontend ES2022 (wwwroot/)\nCanvas 2D + WebGL 3D (Cilindro/Cone) +\nPro Studio + Bancada Voz + Copiloto IA"]
    end

    subgraph AI["LaserIA.AI (Híbrido Local ↔ Nuvem)"]
        Unified["UnifiedAiClient\n(Gemini + Ollama + OpenAI-compat)"]
        Agent["LaserAiAgent (44 Tools)\n+ Roteamento Híbrido + ProgramGuide"]
        Agents["VisionAutoCalibrator, MachineVisualDoctor,\nPhotoStudioAutoCurator, OrderToBatchParser,\nMaterialScientistService"]
        Safety["SafetyGate + MaterialPhysicsGuard\n(Bloqueio Tóxico + Confirmação Física)"]
    end

    subgraph CAM["LaserIA.Cam & LaserIA.Camera"]
        Raster["SkiaSharp: PhotoStudio (RemoveBG),\nStampRamp, SpotOptimizer, Mockups"]
        Vector["Clipper2 + QRCoder: CutAround (Lead-In/Out,\nOvercut, Picote), Rotary Cone/Split, Box,\nLivingHinge, Inlay, Slicer 3D, Nesting, Sketch"]
        Cam["ScrapDetector, PrintAndCutAligner,\nAutoRework, OrientationPCA, ObjectToCutout,\nVisualSafetySentinel"]
    end

    subgraph Machine["LaserIA.Machine & LaserIA.Core"]
        Core["GCodeDocument (X/Y/Z/A), Layers (M7/M8/M9),\nMachineProfileCatalog (12 máquinas),\nHourMeter, LensHealth, Recovery, History"]
        Drivers["GRBL 1.1/HAL, Marlin,\nSmoothieware, VigoWork"]
        Transports["Serial USB, Telnet, ESP8266 WS,\nESP32 TF Card HTTP, Emulador GRBL Virtual"]
    end

    Desktop --> Front
    Browser --> Front
    Monitor <--> WS
    PhoneCam --> REST
    Front <--> REST
    Front <--> WS
    REST --> Agent
    Agent <--> Unified
    Agent --> Safety
    Agent --> Agents
    Agent --> CAM
    CAM --> Core
    Safety --> Drivers
    Drivers --> Transports
    Cam --> WS
```

---

## Estrutura da Solução

| Projeto | Target | Responsabilidade |
|---|---|---|
| `src/LaserIA.Core` | `net8.0` | `GCodeDocument`/`Parser` (eixos `X/Y/Z/A`), `LaserLayer` (`AirAssistLevel` `Off`/`M7`/`M8`, `LeadIn/Out`, `Overcut`, `Perforation`, `ZOffsetMm`), `MaterialLibraryService`, **`MaterialPhysicsGuard`** (`450 nm`), **`MachineProfileCatalog`** (12 máquinas), `RotaryProfileSettings`, `VisualSentinelSettings`, `LaserHourMeterService`, `LensHealthHistoryService`, `JobHistoryService`, `JobRecoveryService`, `JobCostEstimate`, `LaserProjectPackage` (`.laseria`) e `SecretStore` (DPAPI). |
| `src/LaserIA.Machine` | `net8.0` | Transportes (`SerialTransport`, `TelnetTransport`, `Esp8266WebSocketTransport`, **`Esp32SdCardClient`** `/upload` + `[ESP220]`, `VirtualGrblEmulatorTransport`), drivers (`GRBL`, `Marlin`, `Smoothie`, `VigoWork`), `MachineController` (streaming `Buffered`/`Sync`, retorno automático `0,0`, pós-exaustão e pausa assistida `@MANUAL_Z_STEP`), **`RotaryProfileService`** (`$$` backup/restore + 4º eixo `A` em graus/mm), `RotaryCalculator` (Full-Wrap 360°) e `WifiDiscoveryService`. |
| `src/LaserIA.Cam` | `net8.0` | **`SkiaSharp 3.119.4`** + **`Clipper2 1.4.0`** + **`QRCoder 1.6.0`**: `PhotoStudioProcessor` (`RemoveBackground`), `SpotAndKinematicsOptimizer` (`0,08 mm` + Dual-Y), `StampRampGenerator`, `ProductMockupRenderer`, `RotaryGeometryEngine` (Cone Warp & Split-Marking), `VectorPathOptimizer` (Lead-In/Out, Overcut, Picote, Kerf, Tabs), `CutAroundGenerator`, `SvgImporter`, `DxfImporter`, `TrueTypeFontEngine`, `BoxFingerJointGenerator`, `LivingHingeGenerator`, `PuzzleAndMandalaGenerator`, `InlayGenerator`, `StlObjSlicer`, `TrueShapeNester`, `PassThroughSplitter`, `BatchCodeGenerator` (QR URL/Pix/Wi-Fi, Code 128B, Serial), `KeychainJigGenerator` (2 etapas + Zig-Zag + CSV), `SketchToLaserConverter`, `MaterialTestGenerator` (Matriz, Corte, Shake, Rampa, Desfoque Z×Vel, Micro-Calibração `3×3 cm`) e `FramingGenerator` (`BoundingBox`, `RubberBand`, `RotaryCenterline`). |
| `src/LaserIA.Camera` | `net8.0` | `CameraStateService`, `PerspectiveCalibrator` (homografia 4 pontos), `ScrapDetector` (Otsu bimodal), `PrintAndCutAligner` (cruzes fiduciais 2D), `VisualSafetySentinel` (chama/fumaça/deslocamento), `AutoReworkAnalyzer`, `WorkpieceOrientationDetector` (PCA) e `ObjectToCutoutExtractor` (`Clipper2`). |
| `src/LaserIA.AI` | `net8.0` | `UnifiedAiClient` (Gemini + Ollama + OpenAI-compat), `ProgramGuideBuilder` (`Complete`/`Compact`/`Custom`), `AiToolRegistry` (**44 tools**), `AiToolExecutor` (modularizado em parciais `.Cam`, `.System`, `.Advanced`, `.Tts10`), `SafetyGate`, `LaserAiAgent` (Orquestração Dual + **Roteamento Híbrido Local ↔ Nuvem**), `VisionAutoCalibrator`, `MachineVisualDoctor`, `PhotoStudioAutoCurator`, `OrderToBatchParser` e `MaterialScientistService`. |
| `src/LaserIA.Server` | `net8.0` | Host ASP.NET Core 8 (`LaserIaHostBuilder`), Minimal APIs (`WorkspaceRoutes`, `CamRoutes`, `MachineRoutes`, `AiRoutes`, `MonitorAndSettingsRoutes`, `AdvancedRoutes`, `Tts10AiRoutes`), `WebSocketHub`, `NotificationService` (ntfy/Telegram/Webhook), `JobLifecycleTracker` e frontend ES2022 (`index.html`, `monitor.html`, `camera.html`, `canvas2d.js`, `canvas3d.js`, `advanced-ui.js`, `workbench-voice.js`, `ai-copilot.js`, `manual-dock.js`, `app.js`). |
| `src/LaserIA.Desktop` | `net8.0-windows` | Aplicação WPF nativa com WebView2 hospedando o servidor em-processo e desligamento seguro do laser ao fechar. |
| `tests/LaserIA.Tests` | `net8.0` | **108 testes xUnit** em 12 suítes cobrindo todo o ecossistema CAM, visão, máquina, IA e segurança. |

---

## Pro Studio — 5 Pilares Industriais

Clique em **⚡ Pro Studio** na barra superior para acessar:

1. **🔄 Rotativo Pro**
   - Alternância em 1 clique **Perfil Mesa Plana ↔ Perfil Rotativo** com backup e restauração automática dos parâmetros GRBL (`$20, $21, $22, $101, $111, $121`).
   - Suporte a **4º eixo `A`** (grblHAL / FluidNC) em **graus** (padrão) ou `mm`.
   - **Cone / Taper Warp** (projeção cônica em arco para vetores e imagens raster), **Split-Marking** antideslizamento em faixas monotônicas, **X-Scan vs. Y-Scan**, cálculo **Full-Wrap 360°** ($C = \pi D + \text{overlap}$) e **`Framing` de Linha Central**.
   - **Preview 3D WebGL** interativo de cilindro/tronco de cone com toolpath curvado e **marcador visual da alça/logo original (`0°–360°`)**.
2. **✂ Acabamento CAM**
   - **Lead-In / Lead-Out** pelo lado do descarte, **Overcut**, **Modo Picote / Vinco**, **Defocus Z**, **Kerf**, **Tabs de retenção** e **Air Assist por camada (`Off`/`M7`/`M8`)**.
   - **Baixo Relevo real em Madeira/MDF** (`DeepUniform` e `DepthMap3D` com `CrossHatch` e `CleanupPass`).
   - **Modo Rampa para Carimbos de Borracha** (Distance Transform 2D euclidiano + espelhamento horizontal + inversão + `CutAround`).
   - **Matriz Desfoque Z × Velocidade** + presets especiais (Aço Inox térmico/spray, Acrílico Fosco `+2 mm`, Vidro, Azulejo NWT e Espelho traseiro).
3. **🧩 Geradores & 3D**
   - **Caixas Finger-Joint** (Aberta, Tampa Encaixe, Deslizante, Dobradiça Articulada, Display) com divisórias internas, espessura real do paquímetro e kerf automático.
   - **Dobradiças Flexíveis (`Living Hinges`)** (Intercalada, Wave, Diamante) com cálculo de **raio mínimo seguro** e alerta de fratura.
   - **Quebra-Cabeças (`Jigsaw`)**, **Pinos-Guia Mandala** e **Modo Marchetaria (`Auto-Inlay`)** (base fêmea + inserto macho espelhado com kerf invertido).
   - **QR Codes vetoriais** (URL, **Pix EMV CRC16**, Wi-Fi), **Código de Barras Code 128B** e **Numeração Serial** integrados ao CSV de gabaritos de chaveiros.
   - **Slicer 3D (`STL` Binário/ASCII e `OBJ`)** em **Camadas Empilháveis** ou **Grade Waffle** com numeração de montagem, **True-Shape Nesting** multi-ângulo (`Clipper2`) e **Pass-Through Automático**.
4. **👁 Visão & Sentinela**
   - **Retalhos (`Scrap-Aware Placement`)** via câmera retificada.
   - **Print & Cut Óptico** (cruzes fiduciais + transformação afim/similaridade 2D).
   - **Auto-Calibração Pós-Teste** via visão multimodal atualizando a biblioteca de materiais.
   - **Sentinela Visual de Segurança**: monitora chama persistente multi-frame, fumaça densa (queda de Laplaciano) e deslocamento da peça — ação padrão **`EmergencyStop` (`M5 + Reset`)**, configurável para `Pause` ou `AlertOnly`, com banner crítico no Studio, `/monitor.html` e push.
5. **🛠 Oficina & Manutenção**
   - **Pós-Exaustão configurável** (`0/15/30/60 s`, comandos `M7`/`M9` customizáveis) com contagem regressiva ao vivo.
   - **Horímetro Ponderado do Laser** (`maintenance.json`): horas reais ponderadas não-linearmente pela potência média, alertas preventivos de **Limpeza da Lente**, **Verificação de Correias** e **Lubrificação de Guias**.
   - **Recuperação de Trabalho** (*Retomar da linha N*), **Histórico de Produção**, **Estimador de Custos/Energia** e **Salvar/Abrir Projeto (`.laseria`)**.

---

## IA Guardiã da TTS-10 Pro & Catálogo de 12 Máquinas

Na 6ª aba **🤖 IA TTS-10** do Pro Studio:

- **Catálogo de 12 Máquinas (1 clique)**: `TwoTrees TTS-10 Pro (300×300, 10W, spot 0,08 mm, foco manual 23 mm)`, `TTS-55 Pro`, `TS2 20W`, `Sculpfun S9`, `S30 Pro 10W`, `S30 Pro Max 20W`, `Atomstack A10 Pro`, `A20 Pro`, `Ortur Laser Master 3`, `xTool D1 Pro 20W`, `Creality Falcon2 22W` e `K40 CO2 40W`. Preserva seus custos financeiros e IP ESP32.
- **Escudo Físico `450 nm` (`MaterialPhysicsGuard`)**: bloqueia imediatamente via `SafetyGate` materiais tóxicos/perigosos (`PVC`, `vinil`, `policarbonato/Lexan`, `ABS`, `PTFE/Teflon`, `isopor`, `fibra de vidro`); em diodo azul orienta preparo obrigatório para vidro, acrílico cristal/branco, espelho e azulejo.
- **Co-Piloto de Foco Manual (`23 mm` / Z-Step Humano)**: diretiva `; @MANUAL_Z_STEP` pausa entre passadas (`WaitingManualFocus`), desliga o laser e avisa por voz TTS, Studio e `/monitor.html` (com botão **✓ Confirmar Foco**).
- **Otimizador do Spot `0,08 mm` & Anti-Ringing Dual-Y**: calcula passo ideal (`L/mm` e `mm`) conforme detalhe da imagem e sensibilidade térmica do material, limitando aceleração `$121`.
- **Visão Closed-Loop**: **Retoque Cirúrgico (`Auto-Rework`)**, **Posicionamento Semântico por inclinação PCA**, **Objeto Real → Berço (`Object-to-Cutout`)**, **Médico Visual** e **Histórico de Saúde da Lente (`lens_health.json`)**.
- **IA Criativa & Comercial**: **Auto-Curadoria PhotoStudio** (com remoção de fundo `RemoveBackground`), **Sketch no Papel → SVG Multi-Camadas (`Sketch-to-Laser`)**, **Parser de Pedidos WhatsApp → Orçamento + Lote** e **Estúdio de Mockups Fotorrealistas** (renderização instantânea local em `SkiaSharp` para MDF, Pinus, Couro Marrom/Preto, Ardósia, Acrílico Preto e Copo Térmico Preto + legenda comercial opcional via Gemini).
- **ESP32 Cartão TF Offline**: analisa o peso do job (`≥ 50.000` linhas ou `≥ 20 min`), faz upload multipart (`/upload`) e inicia execução autônoma (`[ESP220]/arquivo.nc`).
- **Agente Cientista de Materiais (`3×3 cm`)**: mini-matriz ultracompacta posicionada no canto escolhido da mesa para economizar chapa.

---

## IA Híbrida, Voz Mãos-Livres & 44 Tools

- **Multi-Provedor**: Google Gemini (`gemini-3.5-flash-lite` padrão), **Ollama** (`/api/tags` + `/api/chat`) e endpoints **OpenAI-compatible** (LM Studio, vLLM, etc.).
- **Orquestrador Híbrido Local ↔ Nuvem**: comandos curtos/texto vão para o modelo local (custo zero); visão, fotos, `Auto-Rework`, `Médico Visual`, `Sketch` e `Mockup` vão direto para o Gemini na nuvem — com **fallback transparente para Gemini** se o servidor local estiver offline.
- **Pré-Configuração do Guia do Programa**: perfis `Complete`, `Compact` ou `Custom` com manifesto automático de ferramentas.
- **Modo Bancada Contínuo por Voz PT-BR (`🎙 Bancada Voz`)**: atalhos locais sem latência (*"parar tudo"*, *"sobe/desce/direita/esquerda X mm"*, *"marca origem"*, *"framing contorno"*, *"velocidade menos 10%"*, *"pausar"*, *"retomar"*, *"foco ajustado"*) com confirmação vocal curta no `SafetyGate`.
- **44 Ferramentas Tipadas**: leitura/visão, geração CAM, gabaritos, rotativo, caixas/hinges/jigsaw/inlay, códigos vetoriais, Pass-Through, escudo físico, spot optimizer, micro-calibração `3×3 cm`, mockups, ESP32 TF, saúde da lente, horímetro e ações físicas protegidas pelo `SafetyGate`.

---

## Monitoramento Mobile (`/monitor.html`) & Segurança

- Acesse `http://IP-LOCAL:5078/monitor.html` pelo QR Code no topo do app para acompanhar `%`, ETA, linha G-code atual, **mini-mapa 2D com overlay da câmera**, contagem de **pós-exaustão**, alertas de **manutenção**, banner crítico da **Sentinela Visual**, botão **✓ Confirmar Foco** e controles remotos protegidos por **PIN opcional** (`X-LaserIA-Pin`).
- Notificações externas opcionais via **ntfy**, **Telegram** ou **Webhook**.
- Credenciais (chave Gemini, chave local, token Telegram) criptografadas com **Windows DPAPI (`CurrentUser`)** em `%APPDATA%\LaserIA\settings.json`.
- Parada de Emergência (`🛑 STOP`, `ESC`, voz `"parar tudo"` ou fechamento da janela desktop) envia `M5` + Soft-Reset `0x18` imediatamente e **nunca** executa retorno para `0,0`.

---

## Pré-requisitos e Execução

- **Windows 10/11**, **.NET 8 SDK** e **Microsoft Edge WebView2 Runtime**.

### Desktop Nativo (Recomendado)
```powershell
dotnet run --project src/LaserIA.Desktop
```

### Servidor Web (Headless)
```powershell
dotnet run --project src/LaserIA.Server
```
Acesse `http://127.0.0.1:5078` no navegador (ou clique em **🧪 Emulador** para testar sem hardware).

---

## API REST & WebSocket

| Área | Endpoints Principais |
|---|---|
| **Workspace & Projetos** | `GET /api/workspace/state`, `POST /api/workspace/upload`, `GET /api/workspace/project/export`, `POST /api/workspace/project/import`, `GET /api/workspace/export-gcode`, `POST /api/workspace/transform`, `POST /api/workspace/clear` |
| **CAM & Geradores** | `POST /api/cam/raster`, `/photostudio`, `/layers`, `/cutaround`, `/quickshape`, `/craft`, `/jig/*` (incl. `parse-csv`, `engrave-batch`), `/material-test`, `/cutting-test`, `/shake-test`, `/ramp-test`, `/defocus-test`, `/micro-calibrate`, `/optimize-spot`, `/box-generator`, `/living-hinge`, `/puzzle`, `/mandala-pins`, `/inlay`, `/stamp-ramp`, `/batch-code`, `/slice-3d`, `/nest`, `/pass-through/split`, `/sketch-to-laser`, `/mockup`, `GET /api/cam/fonts` |
| **Máquina, Rotativo & ESP32** | `GET /api/machine/ports`, `/status`, `/catalog`, `POST /api/machine/catalog/apply/{id}`, `/connect`, `/disconnect`, `/jog`, `/command`, `/action/{action}`, `/override`, `/manual-focus/confirm`, `GET/POST /api/machine/grbl-settings`, `/rotary/profile`, `POST /api/machine/rotary/frame-centerline`, `/cam/rotary/transform`, `/recovery`, `/resume-checkpoint`, `GET /api/machine/esp32-sd/check`, `/files`, `POST /upload`, `/run` |
| **IA, Visão & Segurança** | `POST /api/ai/chat-stream`, `/confirm/{actionId}`, `/cancel`, `/reset`, `/models`, `/test-key`, `/vision-calibrate-test`, `/visual-doctor`, `/curate-photostudio`, `/parse-order`, `POST /api/safety/check-material`, `/api/camera/scrap-detect`, `/scrap-place`, `/print-cut/align`, `/auto-rework`, `/semantic-place`, `/object-to-cutout`, `GET/POST /api/camera/sentinel/*` |
| **Monitor, Manutenção & Config** | `GET /api/monitor/status`, `/preview`, `/qrcode`, `POST /api/monitor/action/{action}`, `/api/notifications/test`, `GET /api/maintenance/status`, `/lens-health`, `POST /api/maintenance/reset/{taskId}`, `/lens-health/sample`, `GET/POST /api/settings`, `GET/POST/DELETE /api/materials`, `/api/history`, `WS /ws` |

---

## Testes Automatizados

```powershell
dotnet build LaserIA.sln -c Release --nologo
dotnet test LaserIA.sln -c Release --no-build --nologo --verbosity normal
```

Resultado atual em `Release`: **0 avisos, 0 erros** e **108/108 testes xUnit aprovados** (`GCodeDocumentTests`, `MachineEmulatorAndDriversTests`, `CamGeneratorsTests`, `CameraHomographyTests`, `MaterialMemoryTests`, `GeminiAndSafetyGateTests`, `NewFeaturesTests`, `ExtraImprovementsTests`, `RotaryProTests`, `IndustrialProcessesTests`, `StructuralGeneratorsTests`, `VisionAndWorkshopTests`, `Tts10PhysicsTests`, `ClosedLoopVisionTests`, `CreativeCommerceTests`, `Esp32HybridOrchestratorTests`).
