export class ManualDock {
  constructor(app) {
    this.app = app;
    this.drawer = document.getElementById('manualDrawer');
    this.titleEl = document.getElementById('drawerTitle');
    this.bodyEl = document.getElementById('drawerBody');
    this.activeTab = null;
    this.consoleLines = [];

    document.querySelectorAll('.dock-tab').forEach((btn) => {
      btn.onclick = () => this.toggleTab(btn.dataset.panel);
    });
    document.getElementById('btnCloseDrawer').onclick = () => this.close();
  }

  close() {
    this.activeTab = null;
    this.drawer.classList.add('collapsed');
    document.querySelectorAll('.dock-tab').forEach((b) => b.classList.remove('active'));
  }

  toggleTab(panel) {
    if (this.activeTab === panel && !this.drawer.classList.contains('collapsed')) {
      this.close();
      return;
    }
    this.activeTab = panel;
    this.drawer.classList.remove('collapsed');
    document.querySelectorAll('.dock-tab').forEach((b) => b.classList.toggle('active', b.dataset.panel === panel));
    this.renderPanel(panel);
  }

  appendConsoleLine(line) {
    this.consoleLines.push(line);
    if (this.consoleLines.length > 180) this.consoleLines.shift();
    const box = document.getElementById('machineConsoleBox');
    if (box) {
      box.textContent = this.consoleLines.join('\n');
      box.scrollTop = box.scrollHeight;
    }
  }

  async renderPanel(panel) {
    const titles = {
      files: '📁 Arquivos & PhotoStudio',
      layers: '🎨 Camadas & Vetor SVG',
      cutaround: '✂️ Corte em Volta (CutAround)',
      shapes: '⭐ Formas, Chaveiros & Jig',
      tests: '🧪 Matriz de Teste & Rotativo',
      machine: '🎮 Máquina, Jog & Console',
      camera: '📷 Câmera Wi-Fi & Calibração',
      materials: '📚 Materiais & Aprendizado'
    };
    this.titleEl.textContent = titles[panel] || 'Ferramentas';

    if (panel === 'files') return this._renderFiles();
    if (panel === 'layers') return this._renderLayers();
    if (panel === 'cutaround') return this._renderCutAround();
    if (panel === 'shapes') return this._renderShapes();
    if (panel === 'tests') return this._renderTests();
    if (panel === 'machine') return this._renderMachine();
    if (panel === 'camera') return this._renderCamera();
    if (panel === 'materials') return this._renderMaterials();
  }

  _renderFiles() {
    const snap = this.app.workspaceState?.snapshot;
    const cfg = snap?.lastRasterConfig || {};
    const po = cfg.photoOptions || {};

    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Importar Imagem / SVG / DXF / G-Code</h4>
        <input type="file" id="dockFileInput" accept="image/*,.svg,.dxf,.nc,.gcode,.gc,.tap" />
        <button class="btn btn-xs btn-ghost" id="btnClearWs">🗑 Limpar Mesa</button>
      </div>
      <div class="form-card">
        <h4>PhotoStudio (Ajuste de Imagem)</h4>
        <div class="two-col">
          <label>Brilho (${po.brightness ?? 100})<input type="range" min="0" max="200" id="psBright" value="${po.brightness ?? 100}" /></label>
          <label>Contraste (${po.contrast ?? 100})<input type="range" min="0" max="200" id="psContrast" value="${po.contrast ?? 100}" /></label>
          <label>White Clip<input type="number" id="psWhiteClip" value="${po.whiteClip ?? 248}" /></label>
          <label>Gama<input type="number" step="0.1" id="psGamma" value="${po.gamma ?? 1.0}" /></label>
        </div>
        <div class="inline-row">
          <label class="inline-check"><input type="checkbox" id="psAuto" ${po.autoEnhance ? 'checked' : ''} /> Auto</label>
          <label class="inline-check"><input type="checkbox" id="psInvert" ${po.invert ? 'checked' : ''} /> Inverter</label>
          <label class="inline-check"><input type="checkbox" id="psCircle" ${po.circleMask ? 'checked' : ''} /> Círculo</label>
          <label class="inline-check"><input type="checkbox" id="psAutoTrim" ${po.autoTrimMargins !== false ? 'checked' : ''} /> Recortar margens brancas (Auto-Trim)</label>
        </div>
      </div>
      <div class="form-card">
        <h4>Conversor Raster para G-Code</h4>
        <div class="two-col">
          <label>Modo:
            <select id="rcTool">
              <option value="0" ${cfg.tool === 0 ? 'selected' : ''}>Line2Line</option>
              <option value="1" ${cfg.tool === 1 ? 'selected' : ''}>Dithering</option>
              <option value="2" ${cfg.tool === 2 ? 'selected' : ''}>Vectorize</option>
              <option value="3" ${cfg.tool === 3 ? 'selected' : ''}>Centerline</option>
            </select>
          </label>
          <label>Qualidade (L/mm): <input type="number" step="0.5" id="rcQual" value="${cfg.qualityLinesPerMm ?? 8}" /></label>
          <label>Largura (mm): <input type="number" id="rcWidth" value="${cfg.widthMm ?? 80}" /></label>
          <label>Velocidade (mm/min): <input type="number" id="rcSpeed" value="${cfg.speedMmMin ?? 3500}" /></label>
          <label>Potência Máx (%): <input type="number" id="rcMaxP" value="${cfg.maxPowerPct ?? 45}" /></label>
          <label>Modo Laser:
            <select id="rcMode">
              <option value="M4" ${cfg.laserMode !== 'M3' ? 'selected' : ''}>M4 (Dinâmico)</option>
              <option value="M3" ${cfg.laserMode === 'M3' ? 'selected' : ''}>M3 (Constante)</option>
            </select>
          </label>
          <label>Passadas: <input type="number" min="1" max="20" id="rcPasses" value="${cfg.passes ?? 1}" /></label>
          <label>Z-Step (mm): <input type="number" step="0.1" min="0" max="10" id="rcZStep" value="${cfg.zStepMm ?? 0}" /></label>
        </div>
        <div class="inline-row">
          <label class="inline-check"><input type="checkbox" id="rcCrossHatch" ${cfg.crossHatch ? 'checked' : ''} /> Cross-Hatch (Baixo Relevo)</label>
          <label class="inline-check"><input type="checkbox" id="rcAirAssist" ${cfg.airAssist ? 'checked' : ''} /> Air Assist</label>
        </div>
        <button class="btn btn-primary" id="btnApplyRaster">⚡ Gerar Gravação na Mesa</button>
      </div>`;

    document.getElementById('dockFileInput').onchange = (e) => {
      if (e.target.files[0]) this.app.uploadFile(e.target.files[0]);
    };
    document.getElementById('btnClearWs').onclick = async () => {
      await fetch('/api/workspace/clear', { method: 'POST' });
      this.app.refreshWorkspace();
    };
    document.getElementById('btnApplyRaster').onclick = async () => {
      const payload = {
        tool: Number(document.getElementById('rcTool').value),
        qualityLinesPerMm: Number(document.getElementById('rcQual').value),
        widthMm: Number(document.getElementById('rcWidth').value),
        speedMmMin: Number(document.getElementById('rcSpeed').value),
        maxPowerPct: Number(document.getElementById('rcMaxP').value),
        laserMode: document.getElementById('rcMode').value,
        passes: Number(document.getElementById('rcPasses').value) || 1,
        zStepMm: Number(document.getElementById('rcZStep').value) || 0,
        crossHatch: document.getElementById('rcCrossHatch').checked,
        airAssist: document.getElementById('rcAirAssist').checked,
        photoOptions: {
          brightness: Number(document.getElementById('psBright').value),
          contrast: Number(document.getElementById('psContrast').value),
          whiteClip: Number(document.getElementById('psWhiteClip').value),
          gamma: Number(document.getElementById('psGamma').value),
          autoEnhance: document.getElementById('psAuto').checked,
          invert: document.getElementById('psInvert').checked,
          circleMask: document.getElementById('psCircle').checked,
          autoTrimMargins: document.getElementById('psAutoTrim').checked
        }
      };
      await fetch('/api/cam/raster', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
      this.app.refreshWorkspace();
    };
  }

  _renderLayers() {
    const snap = this.app.workspaceState?.snapshot;
    const layers = snap?.layers || [];
    if (!snap?.hasActiveSvg || layers.length === 0) {
      this.bodyEl.innerHTML = `<div class="form-card"><p class="muted">Importe um arquivo SVG ou DXF para editar camadas individuais estilo LightBurn.</p></div>`;
      return;
    }

    this.bodyEl.innerHTML = layers.map((l, idx) => `
      <div class="form-card" data-layer-idx="${idx}">
        <div class="inline-row" style="justify-content:space-between">
          <strong><span style="color:${l.colorHex}">■</span> ${l.code} — ${l.name}</strong>
          <label class="inline-check"><input type="checkbox" class="lyr-en" ${l.enabled ? 'checked' : ''} /> Ativa</label>
        </div>
        <div class="two-col">
          <label>Modo:
            <select class="lyr-mode">
              <option value="0" ${l.mode === 0 ? 'selected' : ''}>Line (Corte)</option>
              <option value="1" ${l.mode === 1 ? 'selected' : ''}>Fill (Preencher)</option>
            </select>
          </label>
          <label>Velocidade:<input type="number" class="lyr-spd" value="${l.speedMmMin}" /></label>
          <label>Potência (%):<input type="number" class="lyr-pwr" value="${l.maxPowerPct}" /></label>
          <label>Passadas:<input type="number" class="lyr-pas" value="${l.passes}" /></label>
        </div>
      </div>`).join('') + `<button class="btn btn-primary" id="btnApplyLayers">Aplicar Camadas</button>`;

    document.getElementById('btnApplyLayers').onclick = async () => {
      const updated = layers.map((l, idx) => {
        const card = this.bodyEl.querySelector(`[data-layer-idx="${idx}"]`);
        return {
          ...l,
          enabled: card.querySelector('.lyr-en').checked,
          mode: Number(card.querySelector('.lyr-mode').value),
          speedMmMin: Number(card.querySelector('.lyr-spd').value),
          maxPowerPct: Number(card.querySelector('.lyr-pwr').value),
          passes: Number(card.querySelector('.lyr-pas').value)
        };
      });
      await fetch('/api/cam/layers', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(updated) });
      this.app.refreshWorkspace();
    };
  }

  _renderCutAround() {
    const ca = this.app.workspaceState?.snapshot?.cutAround || {};
    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Corte em Volta (sempre após gravação)</h4>
        <label class="inline-check"><input type="checkbox" id="caEnabled" ${ca.enabled ? 'checked' : ''} /> Habilitar Corte em Volta</label>
        <div class="two-col">
          <label>Formato:
            <select id="caShape">
              <option value="0" ${ca.shape === 0 ? 'selected' : ''}>Retângulo</option>
              <option value="1" ${ca.shape === 1 ? 'selected' : ''}>Retângulo Arredondado</option>
              <option value="2" ${ca.shape === 2 ? 'selected' : ''}>Círculo</option>
              <option value="3" ${ca.shape === 3 ? 'selected' : ''}>Elipse</option>
              <option value="4" ${ca.shape === 4 ? 'selected' : ''}>Contorno Real (Clipper)</option>
            </select>
          </label>
          <label>Margem (mm): <input type="number" step="0.2" min="0" id="caMargin" value="${ca.marginMm ?? 0}" /></label>
          <label>Velocidade (mm/min): <input type="number" id="caSpeed" value="${ca.speedMmMin ?? 200}" /></label>
          <label>Potência (%): <input type="number" id="caPower" value="${ca.powerPercent ?? 95}" /></label>
          <label>Passadas: <input type="number" id="caPasses" value="${ca.passes ?? 1}" /></label>
          <label>Z-Step (mm): <input type="number" step="0.2" id="caZStep" value="${ca.zStepMm ?? 0}" /></label>
          <label>Agrupar lacunas até (mm): <input type="number" step="0.5" min="0" max="20" id="caMergeGap" value="${ca.partMergeGapMm ?? 0}" /></label>
          <label>Área mín. interno (mm², 0=auto): <input type="number" step="0.5" min="0" max="5000" id="caMinInnerArea" value="${ca.minInnerCutAreaMm2 ?? 0}" /></label>
        </div>
        <div class="inline-row" style="flex-wrap:wrap">
          <label class="inline-check"><input type="checkbox" id="caSeparateParts" ${ca.separateParts !== false ? 'checked' : ''} /> Separar peças individuais</label>
          <label class="inline-check"><input type="checkbox" id="caIncludeInnerCuts" ${ca.includeInnerCuts === true ? 'checked' : ''} /> Detectar cortes internos automaticamente (opcional)</label>
          <label class="inline-check"><input type="checkbox" id="caAir" ${ca.airAssist !== false ? 'checked' : ''} /> Air Assist (M8/M9)</label>
        </div>
        ${(ca.manualInnerCuts?.length ? `
          <div class="form-card" style="padding:7px">
            <strong style="font-size:11px;color:#fb7185">Cortes internos selecionados (${ca.manualInnerCuts.length})</strong>
            ${ca.manualInnerCuts.map((c) => `
              <div class="inline-row" style="justify-content:space-between;font-size:11px">
                <span class="mono">${c.shape === 1 ? '◯ Círculo' : (c.shape === 3 ? '◆ Polígono' : '▭ Retângulo')} X${Math.round(c.normX * 100)}% Y${Math.round(c.normY * 100)}% (${Math.round(c.normWidth * 100)}×${Math.round(c.normHeight * 100)}%)</span>
                <button type="button" class="btn btn-xs btn-ghost ca-del-inner" data-id="${c.id}">✕</button>
              </div>`).join('')}
          </div>` : '')}
        <div class="inline-row">
          <button type="button" class="btn btn-xs btn-ghost" id="btnDockDrawInnerCut">✂️ Selecionar / Inserir</button>
          <button class="btn btn-primary" id="btnApplyCutAround" style="flex:1">Aplicar Corte em Volta</button>
        </div>
      </div>`;

    const btnDraw = document.getElementById('btnDockDrawInnerCut');
    if (btnDraw) btnDraw.onclick = () => this.app.setInnerCutDrawMode?.(true);

    this.bodyEl.querySelectorAll('.ca-del-inner').forEach((btn) => {
      btn.onclick = async () => {
        await fetch(`/api/cam/cutaround/inner-cut/${encodeURIComponent(btn.dataset.id)}`, { method: 'DELETE' });
        await this.app.refreshWorkspace();
        this._renderCutAround();
      };
    });

    document.getElementById('btnApplyCutAround').onclick = async () => {
      const payload = {
        enabled: document.getElementById('caEnabled').checked,
        shape: Number(document.getElementById('caShape').value),
        marginMm: Number(document.getElementById('caMargin').value),
        speedMmMin: Number(document.getElementById('caSpeed').value),
        powerPercent: Number(document.getElementById('caPower').value),
        passes: Number(document.getElementById('caPasses').value),
        zStepMm: Number(document.getElementById('caZStep').value),
        airAssist: document.getElementById('caAir').checked,
        separateParts: document.getElementById('caSeparateParts').checked,
        includeInnerCuts: document.getElementById('caIncludeInnerCuts').checked,
        minInnerCutAreaMm2: Number(document.getElementById('caMinInnerArea').value) || 0,
        partMergeGapMm: Number(document.getElementById('caMergeGap').value) || 0,
        manualInnerCuts: ca.manualInnerCuts || [],
        laserMode: 'M3'
      };
      await fetch('/api/cam/cutaround', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
      this.app.refreshWorkspace();
    };
  }

  _renderShapes() {
    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Criador Paramétrico (Chaveiro / Tag / Placa)</h4>
        <div class="two-col">
          <label>Formato:
            <select id="crShape">
              <option value="0">Círculo</option>
              <option value="1">Retângulo Arred.</option>
              <option value="3">Hexágono</option>
              <option value="4">Coração</option>
              <option value="5">Tag / Etiqueta</option>
            </select>
          </label>
          <label>Tamanho / Larg. (mm): <input type="number" id="crW" value="45" /></label>
          <label>Texto Principal: <input type="text" id="crText" value="LASERIA" /></label>
          <label>Furo Argola (mm): <input type="number" step="0.5" id="crHole" value="4" /></label>
          <label>Colunas: <input type="number" id="crCols" value="1" /></label>
          <label>Linhas: <input type="number" id="crRows" value="1" /></label>
        </div>
        <button class="btn btn-primary" id="btnGenCraft">✨ Criar Peça na Mesa</button>
      </div>
      <div class="form-card">
        <h4>Gabarito Keychain Jig (Multi-Peças)</h4>
        <div class="two-col">
          <label>Diâmetro/Largura (mm): <input type="number" id="jgSize" value="40" /></label>
          <label>Espaçamento (mm): <input type="number" id="jgSpace" value="5" /></label>
          <label>Colunas: <input type="number" id="jgCols" value="3" /></label>
          <label>Linhas: <input type="number" id="jgRows" value="2" /></label>
        </div>
        <button class="btn btn-ghost" id="btnGenJig">Gerar Gabarito Jig</button>
      </div>`;

    document.getElementById('btnGenCraft').onclick = async () => {
      await fetch('/api/cam/craft', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          shape: Number(document.getElementById('crShape').value),
          widthMm: Number(document.getElementById('crW').value),
          heightMm: Number(document.getElementById('crW').value) * 0.75,
          text: document.getElementById('crText').value,
          holeDiameterMm: Number(document.getElementById('crHole').value),
          gridCols: Number(document.getElementById('crCols').value),
          gridRows: Number(document.getElementById('crRows').value)
        })
      });
      this.app.refreshWorkspace();
    };
    document.getElementById('btnGenJig').onclick = async () => {
      await fetch('/api/cam/jig', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          diameterMm: Number(document.getElementById('jgSize').value),
          spacingXMm: Number(document.getElementById('jgSpace').value),
          spacingYMm: Number(document.getElementById('jgSpace').value),
          gridCols: Number(document.getElementById('jgCols').value),
          gridRows: Number(document.getElementById('jgRows').value)
        })
      });
      this.app.refreshWorkspace();
    };
  }

  _renderTests() {
    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Matriz de Teste (Velocidade × Potência)</h4>
        <div class="two-col">
          <label>Título: <input type="text" id="mtTitle" value="MDF 3MM" /></label>
          <label>Modo: <select id="mtMode"><option value="Fill">Fill (Gravação)</option><option value="Line">Line (Corte)</option></select></label>
          <label>Vel. Mín: <input type="number" id="mtMinS" value="500" /></label>
          <label>Vel. Máx: <input type="number" id="mtMaxS" value="4000" /></label>
          <label>Pot. Mín %: <input type="number" id="mtMinP" value="20" /></label>
          <label>Pot. Máx %: <input type="number" id="mtMaxP" value="100" /></label>
        </div>
        <button class="btn btn-primary" id="btnGenTest">Gerar Matriz</button>
        <button class="btn btn-xs btn-ghost" id="btnGenShake">Teste Mecânico (Shake/Backlash)</button>
      </div>
      <div class="form-card">
        <h4>Eixo Rotativo (Rotary Setup)</h4>
        <div class="two-col">
          <label>Tipo: <select id="rotMech"><option value="0">Rolos (Roller)</option><option value="1">Mandril (Chuck)</option></select></label>
          <label>Diâmetro Objeto (mm): <input type="number" id="rotObj" value="75" /></label>
          <label>Diâmetro Rolo (mm): <input type="number" id="rotRoll" value="20" /></label>
          <label>Passos/Volta: <input type="number" id="rotSteps" value="3200" /></label>
        </div>
        <button class="btn btn-ghost" id="btnCalcRot">Calcular $101</button>
        <div id="rotResult" class="mono muted"></div>
      </div>`;

    document.getElementById('btnGenTest').onclick = async () => {
      await fetch('/api/cam/material-test', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          title: document.getElementById('mtTitle').value,
          mode: document.getElementById('mtMode').value,
          minSpeed: Number(document.getElementById('mtMinS').value),
          maxSpeed: Number(document.getElementById('mtMaxS').value),
          minPowerPct: Number(document.getElementById('mtMinP').value),
          maxPowerPct: Number(document.getElementById('mtMaxP').value)
        })
      });
      this.app.refreshWorkspace();
    };
    document.getElementById('btnGenShake').onclick = async () => {
      await fetch('/api/cam/shake-test', { method: 'POST' });
      this.app.refreshWorkspace();
    };
    document.getElementById('btnCalcRot').onclick = async () => {
      const r = await fetch('/api/machine/rotary-calc', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          mechanism: Number(document.getElementById('rotMech').value),
          objectDiameterMm: Number(document.getElementById('rotObj').value),
          rollerDiameterMm: Number(document.getElementById('rotRoll').value),
          motorStepsPerRev: Number(document.getElementById('rotSteps').value),
          gearRatio: 1
        })
      });
      const data = await r.json();
      document.getElementById('rotResult').innerHTML = `$101 = <b>${data.recommendedYStepsPerMm}</b> passos/mm (Circ: ${data.objectCircumferenceMm}mm)`;
    };
  }

  async _renderMachine() {
    const res = await fetch('/api/machine/ports');
    const data = await res.json();
    const portOpts = data.ports.map((p) => `<option value="${p.portName}">${p.portName}</option>`).join('');

    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Conexão com Laser</h4>
        <select id="mcMode">
          <option value="emulator">Emulador GRBL Virtual</option>
          <option value="serial">USB Serial (COM)</option>
          <option value="telnet">Wi-Fi Telnet (TCP)</option>
          <option value="esp8266">Wi-Fi ESP8266 / FluidNC WS</option>
        </select>
        <div class="two-col">
          <label>Porta / IP:<input type="text" id="mcHost" value="${data.ports[0]?.portName || 'COM3'}" list="comList" /></label>
          <datalist id="comList">${portOpts}</datalist>
          <label>Baud:<input type="number" id="mcBaud" value="115200" /></label>
        </div>
        <div class="inline-row">
          <button class="btn btn-emerald" id="btnMcConnect">Conectar</button>
          <button class="btn btn-ghost" id="btnMcDisconnect">Desconectar</button>
          <button class="btn btn-xs btn-ghost" id="btnWifiScan">🔍 Wi-Fi</button>
        </div>
      </div>
      <div class="form-card">
        <h4>Jog & Controles Rápidos</h4>
        <div class="inline-row">
          <label>Passo (mm): <input type="number" id="jogStep" value="10" /></label>
          <label>Vel: <input type="number" id="jogFeed" value="2500" /></label>
        </div>
        <div class="jog-grid">
          <button class="btn btn-xs" id="jHome">🏠 $H</button>
          <button class="btn btn-xs" data-jog="0,1">▲ Y+</button>
          <button class="btn btn-xs" id="jUnlock">🔓 $X</button>
          <button class="btn btn-xs" data-jog="-1,0">◀ X-</button>
          <button class="btn btn-xs" id="jZero">⌖ Zerar</button>
          <button class="btn btn-xs" data-jog="1,0">▶ X+</button>
          <button class="btn btn-xs" id="jGo0">X0Y0</button>
          <button class="btn btn-xs" data-jog="0,-1">▼ Y-</button>
          <button class="btn btn-xs" id="jCenter">Centro</button>
        </div>
        <div class="inline-row">
          <button class="btn btn-xs" data-ov="feed,-10">Vel -10%</button>
          <button class="btn btn-xs" data-ov="feed,0">100%</button>
          <button class="btn btn-xs" data-ov="feed,10">Vel +10%</button>
          <button class="btn btn-xs" data-ov="power,-10">Pot -10%</button>
          <button class="btn btn-xs" data-ov="power,10">Pot +10%</button>
        </div>
      </div>
      <div class="form-card">
        <h4>Console & GRBL $$</h4>
        <div class="console-box mono" id="machineConsoleBox">${this.consoleLines.join('\n')}</div>
        <div class="inline-row">
          <input type="text" id="rawGcodeInput" placeholder="Ex: $$ ou G0 X50 Y50" />
          <button class="btn btn-xs btn-primary" id="btnSendRaw">Enviar</button>
        </div>
      </div>`;

    document.getElementById('btnMcConnect').onclick = async () => {
      await fetch('/api/machine/connect', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          mode: document.getElementById('mcMode').value,
          portOrHost: document.getElementById('mcHost').value,
          baudRate: Number(document.getElementById('mcBaud').value)
        })
      });
    };
    document.getElementById('btnMcDisconnect').onclick = () => fetch('/api/machine/disconnect', { method: 'POST' });
    document.getElementById('btnWifiScan').onclick = async () => {
      this.appendConsoleLine('[WIFI] Escaneando rede local...');
      const r = await fetch('/api/machine/wifi-scan');
      const list = await r.json();
      this.appendConsoleLine(list.length ? `[WIFI] Encontrados: ${list.map((d) => `${d.ipAddress}:${d.port}`).join(', ')}` : '[WIFI] Nenhum dispositivo encontrado.');
    };
    this.bodyEl.querySelectorAll('[data-jog]').forEach((b) => {
      b.onclick = () => {
        const [sx, sy] = b.dataset.jog.split(',').map(Number);
        const step = Number(document.getElementById('jogStep').value) || 10;
        const feed = Number(document.getElementById('jogFeed').value) || 2500;
        fetch('/api/machine/jog', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ dx: sx * step, dy: sy * step, dz: 0, feed }) });
      };
    });
    document.getElementById('jHome').onclick = () => fetch('/api/machine/action/home', { method: 'POST' });
    document.getElementById('jUnlock').onclick = () => fetch('/api/machine/action/unlock', { method: 'POST' });
    document.getElementById('jZero').onclick = () => fetch('/api/machine/action/origin', { method: 'POST' });
    document.getElementById('jGo0').onclick = () => fetch('/api/machine/action/goorigin', { method: 'POST' });
    document.getElementById('jCenter').onclick = () => fetch('/api/machine/action/gocenter', { method: 'POST' });
    this.bodyEl.querySelectorAll('[data-ov]').forEach((b) => {
      b.onclick = () => {
        const [target, delta] = b.dataset.ov.split(',');
        fetch('/api/machine/override', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ target, delta: Number(delta) }) });
      };
    });
    document.getElementById('btnSendRaw').onclick = () => {
      const val = document.getElementById('rawGcodeInput').value;
      if (!val.trim()) return;
      document.getElementById('rawGcodeInput').value = '';
      fetch('/api/machine/command', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ command: val }) });
    };
  }

  async _renderCamera() {
    const res = await fetch('/api/camera/status');
    const st = await res.json();
    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Câmera do Celular (Wi-Fi)</h4>
        <div class="mono muted">${st.mobileCameraUrl}</div>
        <button class="btn btn-xs btn-primary" id="btnDockQr">Abrir QR Code</button>
        <label>Opacidade do Overlay na Mesa (${Math.round((st.overlayOpacity || 0.45) * 100)}%):
          <input type="range" min="0" max="100" id="camOpacityRange" value="${Math.round((st.overlayOpacity || 0.45) * 100)}" />
        </label>
      </div>
      <div class="form-card">
        <h4>Calibração 4 Pontos (Normalizados 0..1)</h4>
        <p class="muted" style="margin:0;font-size:11px">Clique na imagem abaixo na ordem: 1º Canto Inf. Esquerdo (0,0), 2º Inf. Direito, 3º Sup. Direito, 4º Sup. Esquerdo.</p>
        <div style="position:relative;background:#000;border-radius:6px;overflow:hidden">
          <img id="calRawImg" src="/api/camera/frame.jpg?raw=true&t=${Date.now()}" style="width:100%;display:block;cursor:crosshair" />
        </div>
        <div id="calPtsLabel" class="mono muted">Pontos: 0/4</div>
        <button class="btn btn-xs btn-emerald" id="btnSaveCal" disabled>Salvar Calibração</button>
      </div>`;

    document.getElementById('btnDockQr').onclick = () => this.app.openCameraModal();
    document.getElementById('camOpacityRange').oninput = (e) => {
      this.app.canvas2d.cameraOpacity = Number(e.target.value) / 100;
      this.app.canvas2d.render();
    };

    const pts = [];
    const img = document.getElementById('calRawImg');
    const lbl = document.getElementById('calPtsLabel');
    const saveBtn = document.getElementById('btnSaveCal');

    img.onclick = (e) => {
      if (pts.length >= 4) pts.length = 0;
      const r = img.getBoundingClientRect();
      const nx = Math.max(0, Math.min(1, (e.clientX - r.left) / r.width));
      const ny = Math.max(0, Math.min(1, (e.clientY - r.top) / r.height));
      pts.push(nx, ny);
      lbl.textContent = `Pontos: ${pts.length / 2}/4`;
      saveBtn.disabled = pts.length !== 8;
    };

    saveBtn.onclick = async () => {
      await fetch('/api/camera/calibrate', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ sourcePointsNorm: pts, overlayOpacity: this.app.canvas2d.cameraOpacity, isCalibrated: true })
      });
      this.app.canvas2d.refreshCameraFrame();
      lbl.textContent = 'Calibração aplicada à mesa!';
    };
  }

  async _renderMaterials() {
    const res = await fetch('/api/materials');
    const data = await res.json();
    const listHtml = (data.materials || []).map((m) => `
      <div class="form-card">
        <div class="inline-row" style="justify-content:space-between">
          <strong>${m.name}</strong>
          <small class="muted">${m.category} • ${m.thicknessMm}mm</small>
        </div>
        <small>Gravação: ${m.engraveSpeedMmMin}mm/min @ ${m.engraveMaxPowerPct}% (${m.engraveLaserMode})</small>
        <small>Corte: ${m.cutSpeedMmMin}mm/min @ ${m.cutPowerPct}% (${m.cutPasses}x)</small>
        <small class="muted">${m.notes || ''}</small>
      </div>`).join('');

    this.bodyEl.innerHTML = `
      <div class="form-card">
        <h4>Registrar Aprendizado de Teste</h4>
        <div class="two-col">
          <label>Material:<input type="text" id="fbMat" value="MDF 3mm" /></label>
          <label>Resultado:
            <select id="fbOut">
              <option value="0">Perfeito</option>
              <option value="1">Ficou claro demais</option>
              <option value="2">Ficou escuro demais</option>
              <option value="3">Não cortou até o fim</option>
              <option value="4">Carbonizou borda</option>
            </select>
          </label>
        </div>
        <button class="btn btn-xs btn-primary" id="btnSendFb">Salvar Aprendizado & Ajustar</button>
      </div>${listHtml}`;

    document.getElementById('btnSendFb').onclick = async () => {
      await fetch('/api/materials/feedback', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          materialName: document.getElementById('fbMat').value,
          operation: 'Engrave',
          outcome: Number(document.getElementById('fbOut').value),
          usedSpeed: 0, usedPowerPct: 0, usedPasses: 1, note: 'Feedback manual', autoAdjust: true
        })
      });
      this._renderMaterials();
    };
  }
}
