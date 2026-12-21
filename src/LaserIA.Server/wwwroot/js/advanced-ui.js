export class AdvancedStudioUI {
  constructor(app) {
    this.app = app;
    this._ensureBannerAndModal();
    this._bindEvents();
  }

  _ensureBannerAndModal() {
    if (!document.getElementById('sentinelAlertBanner')) {
      const banner = document.createElement('div');
      banner.id = 'sentinelAlertBanner';
      banner.className = 'hidden';
      banner.style.cssText = 'position:fixed;top:52px;left:50%;transform:translateX(-50%);z-index:2000;background:#991b1b;color:#fef2f2;border:1px solid #f87171;padding:10px 18px;border-radius:10px;display:flex;align-items:center;gap:12px;box-shadow:0 8px 30px rgba(0,0,0,0.55);font-size:13px;font-weight:600';
      banner.innerHTML = `<span id="sentinelAlertText">🚨 ALERTA CRÍTICO SENTINELA VISUAL</span><button type="button" id="btnDismissSentinelAlert" class="btn btn-xs" style="background:#7f1d1d;color:#fff;border:1px solid #fca5a5">Fechar</button>`;
      document.body.appendChild(banner);
    }

    if (!document.getElementById('proStudioModal')) {
      const modal = document.createElement('div');
      modal.id = 'proStudioModal';
      modal.className = 'modal hidden';
      modal.innerHTML = `
        <div class="modal-card" style="width:min(820px,95vw);max-height:90vh;display:flex;flex-direction:column">
          <div class="modal-header">
            <h3>⚡ Pro Studio — 5 Pilares Industriais</h3>
            <button type="button" class="btn btn-xs btn-ghost" data-close-modal="proStudioModal">✕</button>
          </div>
          <div style="display:flex;gap:6px;padding:8px 16px;border-bottom:1px solid #1f2d47;flex-wrap:wrap">
            <button type="button" class="btn btn-xs btn-primary pro-tab" data-ptab="rotary">🔄 Rotativo Pro</button>
            <button type="button" class="btn btn-xs btn-ghost pro-tab" data-ptab="finish">✂ Acabamento CAM</button>
            <button type="button" class="btn btn-xs btn-ghost pro-tab" data-ptab="gen">🧩 Geradores & 3D</button>
            <button type="button" class="btn btn-xs btn-ghost pro-tab" data-ptab="vision">👁 Visão & Sentinela</button>
            <button type="button" class="btn btn-xs btn-ghost pro-tab" data-ptab="maint">🛠 Oficina & Manutenção</button>
            <button type="button" class="btn btn-xs btn-ghost pro-tab" data-ptab="tts10">🤖 IA TTS-10</button>
          </div>
          <div class="modal-body" style="overflow-y:auto;padding:14px 16px;flex:1">
            <!-- TAB 1: ROTARY PRO -->
            <div class="pro-pane" data-ppane="rotary">
              <div class="form-card" style="margin-bottom:10px">
                <h4>Blindagem GRBL (1 Clique) & 4º Eixo A</h4>
                <div class="inline-row" style="gap:8px;flex-wrap:wrap;margin-bottom:8px">
                  <button type="button" class="btn btn-xs btn-emerald" id="proBtnRotaryOn">Ativar Perfil Rotativo (Backup $$)</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnRotaryOff">Restaurar Mesa Plana</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnFrameCenter">Framing Linha Central</button>
                </div>
                <div class="two-col">
                  <label class="inline-check"><input type="checkbox" id="proUseAxisA" /> Usar 4º Eixo A (grblHAL / FluidNC)</label>
                  <label class="inline-check"><input type="checkbox" id="proAxisADeg" checked /> Eixo A em Graus (padrão)</label>
                </div>
              </div>
              <div class="form-card">
                <h4>Cone / Taper Warp, Split-Marking & Preview 3D com Alça</h4>
                <div class="two-col">
                  <label>Diâmetro Maior (mm)<input type="number" id="proConeD1" value="75" step="0.5" min="5" /></label>
                  <label>Diâmetro Menor (mm)<input type="number" id="proConeD2" value="75" step="0.5" min="5" /></label>
                  <label>Comprimento Cone (mm)<input type="number" id="proConeLen" value="120" step="1" min="5" /></label>
                  <label>Split-Marking faixa (mm, 0=off)<input type="number" id="proSplitMm" value="3" step="0.5" min="0" /></label>
                  <label>Overlap 360° (mm)<input type="number" id="proWrapOverlap" value="0.15" step="0.05" min="0" max="2" /></label>
                  <label>Ângulo da Alça: <span id="proHandleVal" class="mono">0°</span>
                    <input type="range" id="proHandleAngle" min="0" max="360" value="0" />
                  </label>
                </div>
                <div class="inline-row" style="gap:6px;margin-top:8px;flex-wrap:wrap">
                  <button type="button" class="btn btn-xs btn-ghost pro-hbtn" data-ang="0">0°</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-hbtn" data-ang="90">90°</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-hbtn" data-ang="180">180°</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-hbtn" data-ang="270">270°</button>
                  <label class="inline-check" style="margin-left:auto"><input type="checkbox" id="proToggle3DRotary" /> Preview Cilindro/Cone 3D</label>
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnApplyRotary">Aplicar Transformação</button>
                </div>
              </div>
              <small id="proRotaryMsg" class="muted mono"></small>
            </div>

            <!-- TAB 2: INDUSTRIAL CAM FINISH -->
            <div class="pro-pane hidden" data-ppane="finish">
              <div class="form-card" style="margin-bottom:10px">
                <h4>Acabamento de Corte (CutAround Ativo)</h4>
                <div class="two-col">
                  <label>Lead-In (mm)<input type="number" id="proLeadIn" value="1.5" step="0.1" min="0" max="5" /></label>
                  <label>Lead-Out (mm)<input type="number" id="proLeadOut" value="1.0" step="0.1" min="0" max="5" /></label>
                  <label>Overcut (mm)<input type="number" id="proOvercut" value="0.3" step="0.1" min="0" max="3" /></label>
                  <label>Defocus Z (mm)<input type="number" id="proDefocusZ" value="0" step="0.5" min="-10" max="10" /></label>
                  <label>Picote Corte (mm)<input type="number" id="proPerfCut" value="0" step="0.5" min="0" max="20" /></label>
                  <label>Picote Espaço (mm)<input type="number" id="proPerfGap" value="0" step="0.5" min="0" max="20" /></label>
                </div>
                <div class="inline-row" style="gap:8px;margin-top:8px">
                  <label>Air Assist:
                    <select id="proAirLevel"><option value="0">Desligado (M9)</option><option value="1">Baixo (M7)</option><option value="2" selected>Alto (M8)</option></select>
                  </label>
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnApplyCutFinish">Aplicar ao CutAround</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnDefocusTest">Gerar Teste Desfoque Z×Vel</button>
                </div>
              </div>
              <div class="form-card">
                <h4>Carimbo de Borracha (Modo Rampa / Ombro)</h4>
                <div class="two-col">
                  <label>Largura Carimbo (mm)<input type="number" id="proStampW" value="45" step="1" min="5" /></label>
                  <label>Largura Rampa (mm)<input type="number" id="proStampRamp" value="1.5" step="0.1" min="0.3" max="6" /></label>
                </div>
                <div class="inline-row" style="gap:10px;margin-top:6px;flex-wrap:wrap">
                  <label class="inline-check"><input type="checkbox" id="proStampMirror" checked /> Espelhar Horizontal</label>
                  <label class="inline-check"><input type="checkbox" id="proStampInvert" checked /> Inverter Relevo</label>
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnStampRamp">Gerar Carimbo da Imagem Ativa</button>
                </div>
              </div>
              <small id="proFinishMsg" class="muted mono"></small>
            </div>

            <!-- TAB 3: STRUCTURAL GENERATORS & 3D -->
            <div class="pro-pane hidden" data-ppane="gen">
              <div class="form-card" style="margin-bottom:8px">
                <h4>Caixa Finger-Joint (Paquímetro + Kerf)</h4>
                <div class="two-col">
                  <label>Estilo<select id="proBoxStyle"><option value="0">Aberta</option><option value="1">Tampa Encaixe</option><option value="2">Tampa Deslizante</option><option value="3">Dobradiça Articulada</option><option value="4">Suporte Display</option></select></label>
                  <label>Espessura Real (mm)<input type="number" id="proBoxT" value="2.85" step="0.05" min="0.8" /></label>
                  <label>Largura Int. (mm)<input type="number" id="proBoxW" value="100" /></label>
                  <label>Profund. Int. (mm)<input type="number" id="proBoxD" value="70" /></label>
                  <label>Altura Int. (mm)<input type="number" id="proBoxH" value="50" /></label>
                  <label>Kerf (mm)<input type="number" id="proBoxKerf" value="0.12" step="0.01" /></label>
                </div>
                <button type="button" class="btn btn-xs btn-primary" style="margin-top:6px" id="proBtnGenBox">Gerar Caixa</button>
              </div>
              <div class="form-card" style="margin-bottom:8px">
                <h4>Dobradiça Flexível (Living Hinge) & Quebra-Cabeça & Marchetaria</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap">
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnHinge">Living Hinge 80×60mm</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnPuzzle">Quebra-Cabeça 5×4</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnMandalaPins">Pinos Mandala (2× Ø3mm)</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnInlay">Auto-Inlay (Base + Macho)</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnPassThrough">Fatiar Pass-Through</button>
                </div>
              </div>
              <div class="form-card" style="margin-bottom:8px">
                <h4>QR Code Vetorial (URL / Pix / Wi-Fi) & Código de Barras 128</h4>
                <div class="two-col">
                  <label>Tipo<select id="proCodeKind"><option value="qr">QR URL/Texto</option><option value="pix">QR Pix (BR Code)</option><option value="wifi">QR Wi-Fi</option><option value="barcode">Barcode Code 128</option></select></label>
                  <label>Tamanho (mm)<input type="number" id="proCodeSize" value="35" min="10" /></label>
                </div>
                <input type="text" id="proCodePayload" placeholder="URL, Chave Pix, Nome Wi-Fi ou Código..." style="width:100%;margin-top:6px" />
                <button type="button" class="btn btn-xs btn-primary" style="margin-top:6px" id="proBtnGenCode">Gerar Código Vetorial</button>
              </div>
              <div class="form-card">
                <h4>Slicer 3D (STL / OBJ — Camadas ou Grade Waffle)</h4>
                <div class="inline-row" style="gap:8px;flex-wrap:wrap">
                  <select id="proSliceMode"><option value="0">Camadas Empilháveis</option><option value="1">Grade Waffle</option></select>
                  <input type="number" id="proSliceT" value="3" step="0.1" style="width:70px" title="Espessura mm" />
                  <input type="file" id="proSliceFile" accept=".stl,.obj" />
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnSlice3D">Fatiar 3D</button>
                </div>
              </div>
              <small id="proGenMsg" class="muted mono"></small>
            </div>

            <!-- TAB 4: VISION & SENTINEL -->
            <div class="pro-pane hidden" data-ppane="vision">
              <div class="form-card" style="margin-bottom:10px">
                <h4>Superpoderes de Câmera & IA</h4>
                <div class="inline-row" style="gap:8px;flex-wrap:wrap">
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnScrapPlace">♻ Posicionar em Retalho</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnScrapDetect">Detectar Retalhos</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="proBtnVisionCalib">🧪 Auto-Calibrar Matriz (IA)</button>
                </div>
              </div>
              <div class="form-card">
                <h4>Sentinela Visual de Segurança (Chama / Fumaça / Deslocamento)</h4>
                <div class="two-col">
                  <label class="inline-check"><input type="checkbox" id="proSentEnabled" /> Ativar Sentinela em Trabalhos Ativos</label>
                  <label>Ação em Anomalia
                    <select id="proSentAction">
                      <option value="0">Parada de Emergência (M5 + Reset)</option>
                      <option value="1">Pausar Trabalho (!)</option>
                      <option value="2">Somente Alerta</option>
                    </select>
                  </label>
                  <label>Intervalo (ms)<input type="number" id="proSentInterval" value="1500" min="500" max="10000" step="100" /></label>
                  <label>Frames Consecutivos<input type="number" id="proSentFrames" value="2" min="1" max="10" /></label>
                </div>
                <button type="button" class="btn btn-xs btn-emerald" style="margin-top:8px" id="proBtnSaveSentinel">Salvar Sentinela</button>
              </div>
              <small id="proVisionMsg" class="muted mono"></small>
            </div>

            <!-- TAB 5: WORKSHOP & MAINTENANCE -->
            <div class="pro-pane hidden" data-ppane="maint">
              <div class="form-card" style="margin-bottom:10px">
                <h4>Automação de Pós-Exaustão</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <button type="button" class="btn btn-xs btn-ghost pro-exbtn" data-sec="0">0s (Off)</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-exbtn" data-sec="15">15s</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-exbtn" data-sec="30">30s</button>
                  <button type="button" class="btn btn-xs btn-ghost pro-exbtn" data-sec="60">60s</button>
                  <input type="number" id="proExhaustSec" value="0" min="0" max="300" style="width:72px" /> s
                  <input type="text" id="proExhaustOn" value="M7" style="width:60px" title="Comando Ligar" />
                  <input type="text" id="proExhaustOff" value="M9" style="width:60px" title="Comando Desligar" />
                  <button type="button" class="btn btn-xs btn-primary" id="proBtnSaveExhaust">Salvar</button>
                </div>
              </div>
              <div class="form-card">
                <h4>Horímetro Ponderado do Laser</h4>
                <div id="proMaintStats" class="mono" style="font-size:12px;margin-bottom:8px;color:#cbd5e1">Carregando...</div>
                <div id="proMaintTasks" style="display:flex;flex-direction:column;gap:8px"></div>
              </div>
              <small id="proMaintMsg" class="muted mono"></small>
            </div>

            <!-- TAB 6: TTS-10 PRO, CATALOG, CLOSED-LOOP VISION, MOCKUPS, ESP32 & HYBRID -->
            <div class="pro-pane hidden" data-ppane="tts10">
              <div class="form-card" style="margin-bottom:8px">
                <h4>Catálogo de Máquinas (12 Modelos) & Escudo Físico 450nm</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <select id="t10MachineSel" style="flex:1;min-width:220px"></select>
                  <button type="button" class="btn btn-xs btn-primary" id="t10BtnApplyMachine">Aplicar Máquina</button>
                </div>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap">
                  <input type="text" id="t10MatInput" placeholder="Ex: PVC, vidro, acrílico cristal, MDF..." style="flex:1" />
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnCheckMat">🛡 Checar Material</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnOptSpot">🎯 Otimizar Spot 0,08mm</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnMicroCal">🧪 Micro-Calibração 3×3 cm</button>
                </div>
              </div>

              <div class="form-card" style="margin-bottom:8px">
                <h4>Visão Closed-Loop & Médico Visual</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <button type="button" class="btn btn-xs btn-primary" id="t10BtnAutoRework">🔧 Auto-Rework Cirúrgico</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnObjCutout">✂ Objeto → Berço (+1,5mm)</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnSketch">✏ Sketch Papel → SVG</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnCurate">✨ Auto-Curar PhotoStudio</button>
                </div>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <input type="text" id="t10SemInstr" placeholder="Ex: centralize na parte superior acompanhando a inclinação" style="flex:1" />
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnSemPlace">📍 Posicionar</button>
                </div>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap">
                  <input type="text" id="t10DocSymptom" placeholder="Sintoma: linhas duplicadas, fraco, ondulação..." style="flex:1" />
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnDoctor">🩺 Médico Visual</button>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnLensHealth">🔍 Saúde Lente</button>
                </div>
              </div>

              <div class="form-card" style="margin-bottom:8px">
                <h4>Estúdio de Mockups (Local + Legenda Gemini) & Parser de Pedidos</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <select id="t10MockupMat">
                    <option value="0">MDF Cru</option>
                    <option value="1">Madeira Pinus</option>
                    <option value="2">Couro Marrom</option>
                    <option value="3">Couro Preto</option>
                    <option value="4">Ardósia</option>
                    <option value="5">Acrílico Preto</option>
                    <option value="6">Copo Térmico Preto</option>
                  </select>
                  <label class="inline-check"><input type="checkbox" id="t10MockupAi" /> Legenda Gemini</label>
                  <button type="button" class="btn btn-xs btn-primary" id="t10BtnMockup">📸 Gerar Mockup</button>
                </div>
                <div id="t10MockupBox" class="hidden" style="margin-bottom:6px;text-align:center">
                  <img id="t10MockupImg" style="max-width:100%;max-height:220px;border-radius:8px;border:1px solid #1f2d47" />
                  <div id="t10MockupCaption" class="muted" style="font-size:11.5px;margin-top:4px"></div>
                </div>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap">
                  <input type="text" id="t10OrderText" placeholder="Cole pedido WhatsApp: 15 chaveiros, 2 placas 20x10..." style="flex:1" />
                  <button type="button" class="btn btn-xs btn-emerald" id="t10BtnParseOrder">💰 Gerar Orçamento + Lote</button>
                </div>
              </div>

              <div class="form-card">
                <h4>ESP32 Cartão TF (Offline) & Roteamento Híbrido Local↔Nuvem</h4>
                <div class="inline-row" style="gap:6px;flex-wrap:wrap;margin-bottom:6px">
                  <input type="text" id="t10SdHost" placeholder="IP ESP32 (ex: 192.168.1.45)" style="width:170px" />
                  <input type="text" id="t10SdFile" value="laseria_job.nc" style="width:140px" />
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnSdCheck">Analisar Peso</button>
                  <button type="button" class="btn btn-xs btn-primary" id="t10BtnSdUpload">⬆ Enviar TF</button>
                  <button type="button" class="btn btn-xs btn-emerald" id="t10BtnSdRun">▶ Rodar TF</button>
                </div>
                <div class="inline-row" style="gap:8px;flex-wrap:wrap">
                  <label class="inline-check"><input type="checkbox" id="t10HybridOn" /> Roteamento Híbrido (Local comandos curtos ↔ Gemini visão/criativo)</label>
                  <button type="button" class="btn btn-xs btn-ghost" id="t10BtnSaveHybrid">Salvar Híbrido</button>
                </div>
              </div>
              <pre id="t10Msg" class="muted mono" style="white-space:pre-wrap;font-size:11.5px;margin-top:8px;max-height:140px;overflow:auto"></pre>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-ghost" data-close-modal="proStudioModal">Fechar</button>
          </div>
        </div>`;
      document.body.appendChild(modal);
    }

    if (!document.getElementById('manualFocusBanner')) {
      const fb = document.createElement('div');
      fb.id = 'manualFocusBanner';
      fb.className = 'hidden';
      fb.style.cssText = 'position:fixed;bottom:24px;left:50%;transform:translateX(-50%);z-index:2001;background:#1e3a8a;color:#eff6ff;border:1px solid #60a5fa;padding:12px 18px;border-radius:12px;display:flex;align-items:center;gap:14px;box-shadow:0 8px 30px rgba(0,0,0,0.55);font-size:13px';
      fb.innerHTML = `<span id="manualFocusText">🎯 Ajuste de foco manual necessário.</span><button type="button" id="btnConfirmManualFocus" class="btn btn-xs btn-emerald">✓ Foco Ajustado — Continuar</button>`;
      document.body.appendChild(fb);
    }
  }

  _bindEvents() {
    document.getElementById('btnDismissSentinelAlert')?.addEventListener('click', () => {
      document.getElementById('sentinelAlertBanner')?.classList.add('hidden');
    });

    const openBtn = document.getElementById('btnOpenProStudioModal');
    if (openBtn) openBtn.onclick = () => this.open();

    document.querySelectorAll('.pro-tab').forEach((btn) => {
      btn.onclick = () => {
        const target = btn.dataset.ptab;
        document.querySelectorAll('.pro-tab').forEach((b) => { b.classList.toggle('btn-primary', b === btn); b.classList.toggle('btn-ghost', b !== btn); });
        document.querySelectorAll('.pro-pane').forEach((p) => p.classList.toggle('hidden', p.dataset.ppane !== target));
        if (target === 'maint') this.refreshMaintenance();
        if (target === 'vision') this.refreshSentinel();
        if (target === 'tts10') this.refreshTts10Tab();
      };
    });

    document.getElementById('btnConfirmManualFocus')?.addEventListener('click', async () => {
      await this._post('/api/machine/manual-focus/confirm', {});
      document.getElementById('manualFocusBanner')?.classList.add('hidden');
    });

    // TAB 6: TTS-10 Pro & AI handlers
    const tMsg = (txt) => { const el = document.getElementById('t10Msg'); if (el) el.textContent = txt; };
    document.getElementById('t10BtnApplyMachine').onclick = async () => {
      const id = document.getElementById('t10MachineSel').value;
      const res = await this._post(`/api/machine/catalog/apply/${id}`, {});
      tMsg(res.ok ? `✓ Perfil aplicado: ${res.machine.machineName} (${res.machine.bedWidthMm}×${res.machine.bedHeightMm}mm, ${res.machine.opticalPowerWatts}W)\n${res.description}` : (res.error || 'Erro'));
    };
    document.getElementById('t10BtnCheckMat').onclick = async () => {
      const res = await this._post('/api/safety/check-material', { materialOrPrompt: document.getElementById('t10MatInput').value });
      tMsg(`[${res.verdict}] ${res.detectedMaterial}\n${res.reason}\n→ ${res.recommendedAction}`);
    };
    document.getElementById('t10BtnOptSpot').onclick = async () => {
      const res = await this._post('/api/cam/optimize-spot', { material: document.getElementById('t10MatInput').value });
      tMsg(res.reasoning || JSON.stringify(res));
    };
    document.getElementById('t10BtnMicroCal').onclick = async () => {
      const res = await this._post('/api/cam/micro-calibrate', { materialName: document.getElementById('t10MatInput').value || 'Material Novo', corner: 'BottomLeft', gridSize: 3 });
      tMsg(res.ok ? `✓ Micro-calibração 3×3 cm gerada no canto inferior esquerdo!` : (res.error || 'Erro'));
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnAutoRework').onclick = async () => {
      const res = await this._post('/api/camera/auto-rework', { loadToWorkspace: true });
      tMsg(res.summary || res.error || 'OK');
      if (res.needsRework) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnObjCutout').onclick = async () => {
      const res = await this._post('/api/camera/object-to-cutout', { clearanceMm: 1.5, loadToWorkspace: true });
      tMsg(res.summary || res.error || 'OK');
      if (res.success) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnSketch').onclick = async () => {
      const res = await this._post('/api/cam/sketch-to-laser', { targetWidthMm: 120, loadToWorkspace: true });
      tMsg(res.svgContent ? `✓ Sketch convertido: ${res.outerCutCount} corte(s) + ${res.innerEngraveCount} gravação(ões)!` : (res.error || 'Erro'));
      if (res.svgContent) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnCurate').onclick = async () => {
      const res = await this._post('/api/ai/curate-photostudio', { materialName: document.getElementById('t10MatInput').value || 'MDF 3mm' });
      tMsg(res.reasoning ? `✓ PhotoStudio curado (${res.recommendedTool} / ${res.recommendedDithering}, ${res.recommendedLinesPerMm} L/mm)\n${res.reasoning}` : (res.error || 'Erro'));
      if (res.photoOptions) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnSemPlace').onclick = async () => {
      const res = await this._post('/api/camera/semantic-place', { instruction: document.getElementById('t10SemInstr').value || 'centralize acompanhando inclinação', applyToWorkspace: true });
      tMsg(res.placement?.explanation || res.error || 'OK');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('t10BtnDoctor').onclick = async () => {
      const res = await this._post('/api/ai/visual-doctor', { symptomDescription: document.getElementById('t10DocSymptom').value || 'gravação fraca' });
      tMsg(`Severidade: ${res.severity}\n${res.summary}\nCausas: ${(res.probableCauses || []).join(' | ')}\nChecks: ${(res.checks || []).join(' | ')}`);
    };
    document.getElementById('t10BtnLensHealth').onclick = async () => {
      const res = await (await fetch('/api/maintenance/lens-health')).json();
      tMsg(res.message || JSON.stringify(res));
    };
    document.getElementById('t10BtnMockup').onclick = async () => {
      const res = await this._post('/api/cam/mockup', {
        material: Number(document.getElementById('t10MockupMat').value),
        askAiCaption: document.getElementById('t10MockupAi').checked
      });
      if (res.ok) {
        document.getElementById('t10MockupBox').classList.remove('hidden');
        document.getElementById('t10MockupImg').src = `data:image/png;base64,${res.imageBase64}`;
        document.getElementById('t10MockupCaption').textContent = res.aiCaption || `Mockup renderizado em ${res.material} (instantâneo local).`;
        tMsg(`✓ Mockup gerado em ${res.material}!`);
      } else tMsg(res.error || 'Erro ao gerar mockup.');
    };
    document.getElementById('t10BtnParseOrder').onclick = async () => {
      const res = await this._post('/api/ai/parse-order', { orderText: document.getElementById('t10OrderText').value });
      tMsg(res.formattedQuoteText || res.error || 'OK');
    };
    document.getElementById('t10BtnSdCheck').onclick = async () => {
      const res = await (await fetch('/api/machine/esp32-sd/check')).json();
      tMsg(res.reason || JSON.stringify(res));
    };
    document.getElementById('t10BtnSdUpload').onclick = async () => {
      const res = await this._post('/api/machine/esp32-sd/upload', { host: document.getElementById('t10SdHost').value.trim(), fileName: document.getElementById('t10SdFile').value.trim() });
      tMsg(res.message || res.error || 'OK');
    };
    document.getElementById('t10BtnSdRun').onclick = async () => {
      const res = await this._post('/api/machine/esp32-sd/run', { host: document.getElementById('t10SdHost').value.trim(), fileName: document.getElementById('t10SdFile').value.trim() });
      tMsg(res.message || res.error || 'OK');
    };
    document.getElementById('t10BtnSaveHybrid').onclick = async () => {
      const res = await this._post('/api/settings', { enableHybridLocalCloudRouting: document.getElementById('t10HybridOn').checked });
      tMsg(res.ok ? '✓ Roteamento Híbrido salvo!' : 'Erro ao salvar.');
    };

    const modal = document.getElementById('proStudioModal');
    modal.querySelectorAll('[data-close-modal="proStudioModal"]').forEach((b) => b.onclick = () => modal.classList.add('hidden'));

    // Rotary Preview live sync
    const sync3D = () => {
      const enabled = document.getElementById('proToggle3DRotary').checked;
      const d1 = Number(document.getElementById('proConeD1').value) || 75;
      const d2 = Number(document.getElementById('proConeD2').value) || 75;
      const len = Number(document.getElementById('proConeLen').value) || 120;
      const ang = Number(document.getElementById('proHandleAngle').value) || 0;
      document.getElementById('proHandleVal').textContent = `${ang}°`;
      if (this.app.canvas3d?.setRotaryPreview) {
        this.app.canvas3d.setRotaryPreview({ enabled, diameterLargeMm: d1, diameterSmallMm: d2, lengthMm: len, handleAngleDeg: ang });
        if (enabled) this.app.setViewMode('3d');
      }
    };
    ['proToggle3DRotary', 'proConeD1', 'proConeD2', 'proConeLen', 'proHandleAngle'].forEach((id) => {
      document.getElementById(id)?.addEventListener('input', sync3D);
    });
    modal.querySelectorAll('.pro-hbtn').forEach((b) => b.onclick = () => {
      document.getElementById('proHandleAngle').value = b.dataset.ang;
      sync3D();
    });

    document.getElementById('proBtnRotaryOn').onclick = async () => {
      const msg = document.getElementById('proRotaryMsg');
      const res = await this._post('/api/machine/rotary/profile', {
        enableRotary: true,
        settings: {
          useFourthAxisA: document.getElementById('proUseAxisA').checked,
          axisAInDegrees: document.getElementById('proAxisADeg').checked,
          diameterLargeMm: Number(document.getElementById('proConeD1').value) || 75,
          diameterSmallMm: Number(document.getElementById('proConeD2').value) || 75,
          coneLengthMm: Number(document.getElementById('proConeLen').value) || 120
        }
      });
      msg.textContent = res.message || res.error || 'OK';
    };
    document.getElementById('proBtnRotaryOff').onclick = async () => {
      const res = await this._post('/api/machine/rotary/profile', { enableRotary: false });
      document.getElementById('proRotaryMsg').textContent = res.message || res.error || 'OK';
    };
    document.getElementById('proBtnFrameCenter').onclick = async () => {
      const res = await this._post('/api/machine/rotary/frame-centerline', {});
      document.getElementById('proRotaryMsg').textContent = res.ok ? 'Framing linha central iniciado.' : (res.error || 'Erro');
    };
    document.getElementById('proBtnApplyRotary').onclick = async () => {
      const res = await this._post('/api/cam/rotary/transform', {
        diameterLargeMm: Number(document.getElementById('proConeD1').value) || 75,
        diameterSmallMm: Number(document.getElementById('proConeD2').value) || 75,
        coneLengthMm: Number(document.getElementById('proConeLen').value) || 120,
        splitStripWidthMm: Number(document.getElementById('proSplitMm').value) || 0,
        fullWrapOverlapMm: Number(document.getElementById('proWrapOverlap').value) || 0.15,
        translateToFourthAxisA: document.getElementById('proUseAxisA').checked,
        axisAInDegrees: document.getElementById('proAxisADeg').checked
      });
      document.getElementById('proRotaryMsg').textContent = res.ok ? `Aplicado! Full-Wrap 360° = ${res.fullWrapWidthMm} mm` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };

    // Finishing & Stamp
    document.getElementById('proBtnApplyCutFinish').onclick = async () => {
      const existing = this.app.workspaceState?.snapshot?.cutAround || {};
      const res = await this._post('/api/cam/cutaround', {
        ...existing,
        enabled: true,
        leadInMm: Number(document.getElementById('proLeadIn').value) || 0,
        leadOutMm: Number(document.getElementById('proLeadOut').value) || 0,
        overcutMm: Number(document.getElementById('proOvercut').value) || 0,
        perforationCutMm: Number(document.getElementById('proPerfCut').value) || 0,
        perforationGapMm: Number(document.getElementById('proPerfGap').value) || 0,
        zOffsetMm: Number(document.getElementById('proDefocusZ').value) || 0,
        airAssistLevel: Number(document.getElementById('proAirLevel').value) || 0,
        airAssist: Number(document.getElementById('proAirLevel').value) !== 0
      });
      document.getElementById('proFinishMsg').textContent = res.ok ? 'Acabamento industrial aplicado!' : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnDefocusTest').onclick = async () => {
      const res = await this._post('/api/cam/defocus-test', { columns: 5, rows: 5, minSpeed: 400, maxSpeed: 2400, minZOffsetMm: 0, maxZOffsetMm: 4, powerPct: 85 });
      document.getElementById('proFinishMsg').textContent = res.ok ? 'Matriz Desfoque Z × Velocidade gerada!' : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnStampRamp').onclick = async () => {
      const res = await this._post('/api/cam/stamp-ramp', {
        widthMm: Number(document.getElementById('proStampW').value) || 45,
        rampWidthMm: Number(document.getElementById('proStampRamp').value) || 1.5,
        mirrorHorizontal: document.getElementById('proStampMirror').checked,
        invertArtwork: document.getElementById('proStampInvert').checked
      });
      document.getElementById('proFinishMsg').textContent = res.ok ? `Carimbo Rampa gerado (${res.widthMm}×${res.heightMm}mm)` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };

    // Structural Generators
    document.getElementById('proBtnGenBox').onclick = async () => {
      const res = await this._post('/api/cam/box-generator', {
        style: Number(document.getElementById('proBoxStyle').value),
        innerWidthMm: Number(document.getElementById('proBoxW').value),
        innerDepthMm: Number(document.getElementById('proBoxD').value),
        innerHeightMm: Number(document.getElementById('proBoxH').value),
        materialThicknessMm: Number(document.getElementById('proBoxT').value),
        kerfMm: Number(document.getElementById('proBoxKerf').value)
      });
      document.getElementById('proGenMsg').textContent = res.ok ? `Caixa gerada (${res.panelCount} painéis)!` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnHinge').onclick = async () => {
      const res = await this._post('/api/cam/living-hinge', { widthMm: 80, heightMm: 60, materialThicknessMm: 3, materialKind: 'MDF' });
      document.getElementById('proGenMsg').textContent = res.ok ? `Living Hinge gerada (Rmin=${res.minBendRadiusMm}mm) ${res.warningMessage || ''}` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnPuzzle').onclick = async () => {
      const res = await this._post('/api/cam/puzzle', { widthMm: 120, heightMm: 90, rows: 4, cols: 5 });
      document.getElementById('proGenMsg').textContent = res.ok ? 'Quebra-cabeça 5×4 gerado!' : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnMandalaPins').onclick = async () => {
      const res = await this._post('/api/cam/mandala-pins', { outerRadiusMm: 70, centerXMm: 80, centerYMm: 80, pinCount: 2, pinDiameterMm: 3.0 });
      document.getElementById('proGenMsg').textContent = res.ok ? 'Pinos-guia mandala gerados!' : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnInlay').onclick = async () => {
      const res = await this._post('/api/cam/inlay', { kerfMm: 0.15, mirrorMaleInsert: true });
      document.getElementById('proGenMsg').textContent = res.ok ? 'Auto-Inlay (Base Fêmea + Inserto Macho) gerado!' : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnPassThrough').onclick = async () => {
      const res = await this._post('/api/cam/pass-through/split', {});
      document.getElementById('proGenMsg').textContent = res.ok ? `Fatiado em ${res.res.sectionCount} seções Pass-Through!` : (res.error || 'Erro');
    };
    document.getElementById('proBtnGenCode').onclick = async () => {
      const kind = document.getElementById('proCodeKind').value;
      const val = document.getElementById('proCodePayload').value.trim() || 'https://laseria.local';
      const sizeMm = Number(document.getElementById('proCodeSize').value) || 35;
      const body = kind === 'pix' ? { kind, pixKey: val, sizeMm } : kind === 'wifi' ? { kind, wifiSsid: val, sizeMm } : { kind, payload: val, sizeMm };
      const res = await this._post('/api/cam/batch-code', body);
      document.getElementById('proGenMsg').textContent = res.ok ? `Código ${kind.toUpperCase()} gerado!` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnSlice3D').onclick = async () => {
      const file = document.getElementById('proSliceFile').files[0];
      if (!file) { document.getElementById('proGenMsg').textContent = 'Selecione um arquivo .stl ou .obj.'; return; }
      const buf = await file.arrayBuffer();
      let bin = ''; const bytes = new Uint8Array(buf);
      for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
      const res = await this._post('/api/cam/slice-3d', {
        fileName: file.name, base64Data: btoa(bin),
        mode: Number(document.getElementById('proSliceMode').value),
        materialThicknessMm: Number(document.getElementById('proSliceT').value) || 3
      });
      document.getElementById('proGenMsg').textContent = res.ok ? `Slicer 3D concluído: ${res.sliceCount} peças (${res.triangleCount} triângulos)!` : (res.error || 'Erro');
      if (res.ok) await this.app.refreshWorkspace();
    };

    // Vision & Sentinel
    document.getElementById('proBtnScrapDetect').onclick = async () => {
      const res = await this._post('/api/camera/scrap-detect', {});
      document.getElementById('proVisionMsg').textContent = res.ok ? `${res.count} retalho(s) íntegro(s) detectado(s).` : (res.error || 'Erro');
    };
    document.getElementById('proBtnScrapPlace').onclick = async () => {
      const res = await this._post('/api/camera/scrap-place', { marginMm: 3, allowRotate90: true });
      document.getElementById('proVisionMsg').textContent = res.placement?.message || res.error || 'OK';
      if (res.ok) await this.app.refreshWorkspace();
    };
    document.getElementById('proBtnVisionCalib').onclick = async () => {
      document.getElementById('proVisionMsg').textContent = 'Analisando matriz via IA...';
      const res = await this._post('/api/ai/vision-calibrate-test', { materialName: 'MDF 3mm', operation: 'Engrave', rows: 5, columns: 5, minSpeed: 500, maxSpeed: 4000, minPowerPct: 10, maxPowerPct: 100 });
      document.getElementById('proVisionMsg').textContent = res.success ? `Preset calibrado: ${res.recommendedSpeedMmMin} mm/min, ${res.recommendedPowerPct}% (${res.reasoning})` : (res.reasoning || res.error || 'Erro');
    };
    document.getElementById('proBtnSaveSentinel').onclick = async () => {
      const res = await this._post('/api/camera/sentinel/config', {
        enabled: document.getElementById('proSentEnabled').checked,
        actionOnAnomaly: Number(document.getElementById('proSentAction').value),
        intervalMs: Number(document.getElementById('proSentInterval').value) || 1500,
        consecutiveFramesRequired: Number(document.getElementById('proSentFrames').value) || 2
      });
      document.getElementById('proVisionMsg').textContent = res.ok ? 'Sentinela Visual salva!' : 'Erro ao salvar.';
    };

    // Exhaust & Maintenance
    modal.querySelectorAll('.pro-exbtn').forEach((b) => b.onclick = () => { document.getElementById('proExhaustSec').value = b.dataset.sec; });
    document.getElementById('proBtnSaveExhaust').onclick = async () => {
      const cur = await (await fetch('/api/settings')).json();
      const machine = cur.machine || {};
      machine.exhaustPostJobSeconds = Number(document.getElementById('proExhaustSec').value) || 0;
      machine.exhaustOnCommand = document.getElementById('proExhaustOn').value.trim() || 'M7';
      machine.exhaustOffCommand = document.getElementById('proExhaustOff').value.trim() || 'M9';
      const res = await this._post('/api/settings', { machine });
      document.getElementById('proMaintMsg').textContent = res.ok ? `Pós-exaustão salva (${machine.exhaustPostJobSeconds}s)!` : 'Erro ao salvar.';
    };
  }

  async open() {
    document.getElementById('proStudioModal').classList.remove('hidden');
    try {
      const r = await (await fetch('/api/machine/rotary/profile')).json();
      if (r.rotary) {
        document.getElementById('proConeD1').value = r.rotary.diameterLargeMm;
        document.getElementById('proConeD2').value = r.rotary.diameterSmallMm;
        document.getElementById('proConeLen').value = r.rotary.coneLengthMm;
        document.getElementById('proSplitMm').value = r.rotary.splitStripWidthMm;
        document.getElementById('proWrapOverlap').value = r.rotary.fullWrapOverlapMm;
        document.getElementById('proUseAxisA').checked = !!r.rotary.useFourthAxisA;
        document.getElementById('proAxisADeg').checked = r.rotary.axisAInDegrees !== false;
        document.getElementById('proHandleAngle').value = r.rotary.handleAngleDeg || 0;
        document.getElementById('proHandleVal').textContent = `${r.rotary.handleAngleDeg || 0}°`;
      }
      const s = await (await fetch('/api/settings')).json();
      if (s.machine) {
        document.getElementById('proExhaustSec').value = s.machine.exhaustPostJobSeconds || 0;
        document.getElementById('proExhaustOn').value = s.machine.exhaustOnCommand || 'M7';
        document.getElementById('proExhaustOff').value = s.machine.exhaustOffCommand || 'M9';
      }
    } catch { }
    await this.refreshSentinel();
    await this.refreshMaintenance();
  }

  async refreshSentinel() {
    try {
      const d = await (await fetch('/api/camera/sentinel/status')).json();
      if (d.settings) {
        document.getElementById('proSentEnabled').checked = !!d.settings.enabled;
        document.getElementById('proSentAction').value = String(d.settings.actionOnAnomaly ?? 0);
        document.getElementById('proSentInterval').value = d.settings.intervalMs || 1500;
        document.getElementById('proSentFrames').value = d.settings.consecutiveFramesRequired || 2;
      }
    } catch { }
  }

  async refreshMaintenance() {
    try {
      const st = await (await fetch('/api/maintenance/status')).json();
      document.getElementById('proMaintStats').textContent =
        `Máquina: ${st.totalRunHours.toFixed(2)}h | Laser ligado: ${st.totalLaserOnHours.toFixed(2)}h | Ponderadas: ${st.totalWeightedHours.toFixed(2)}h (${st.jobsRecorded} trabalhos)`;
      const list = document.getElementById('proMaintTasks');
      list.innerHTML = (st.tasks || []).map((t) => `
        <div style="display:flex;align-items:center;justify-content:space-between;gap:10px;padding:6px 8px;border:1px solid ${t.isDue ? '#ef4444' : '#1f2d47'};border-radius:8px">
          <div>
            <strong style="font-size:12.5px">${t.isDue ? '⚠ ' : ''}${t.title}</strong>
            <div class="mono" style="font-size:11px;color:${t.isDue ? '#fca5a5' : '#94a3b8'}">${t.hoursSinceReset}h / ${t.intervalHours}h (${t.percentUsed}%)</div>
          </div>
          <button type="button" class="btn btn-xs btn-emerald pro-mreset" data-tid="${t.id}">✓ Concluída</button>
        </div>`).join('');
      list.querySelectorAll('.pro-mreset').forEach((b) => b.onclick = async () => {
        await this._post(`/api/maintenance/reset/${b.dataset.tid}`, { note: 'Registrado no Pro Studio' });
        await this.refreshMaintenance();
      });
    } catch { }
  }

  showSentinelAlert(payload) {
    const banner = document.getElementById('sentinelAlertBanner');
    const txt = document.getElementById('sentinelAlertText');
    if (banner && txt) {
      txt.textContent = `🚨 SENTINELA VISUAL (${payload.kind || 'Alerta'}): ${payload.summary || 'Anomalia detectada'} — Ação: ${payload.actionTaken || 'EmergencyStop'}`;
      banner.classList.remove('hidden');
    }
  }

  showManualFocusPrompt(prompt) {
    const fb = document.getElementById('manualFocusBanner');
    const txt = document.getElementById('manualFocusText');
    if (fb && txt && prompt?.instruction) {
      txt.textContent = `🎯 ${prompt.instruction}`;
      fb.classList.remove('hidden');
      this.app.voice?.speak(prompt.instruction);
    }
  }

  async refreshTts10Tab() {
    try {
      const cat = await (await fetch('/api/machine/catalog')).json();
      const sel = document.getElementById('t10MachineSel');
      if (sel && sel.options.length === 0) {
        sel.innerHTML = (cat.machines || []).map((m) => `<option value="${m.id}">${m.brand} — ${m.model} (${m.profile.bedWidthMm}×${m.profile.bedHeightMm}mm)</option>`).join('');
      }
      const s = await (await fetch('/api/settings')).json();
      if (s.gemini) document.getElementById('t10HybridOn').checked = !!s.gemini.enableHybridLocalCloudRouting;
      if (s.machine?.esp32Host) document.getElementById('t10SdHost').value = s.machine.esp32Host;
    } catch { }
  }

  async _post(url, body) {
    const resp = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body || {})
    });
    return await resp.json();
  }
}
