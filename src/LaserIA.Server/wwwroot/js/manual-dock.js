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
        <h4>Importar Imagem / SVG / DXF / G-Code / Projeto</h4>
        <input type="file" id="dockFileInput" accept="image/*,.svg,.dxf,.nc,.gcode,.gc,.tap,.laseria" />
        <div class="inline-row" style="flex-wrap:wrap">
          <button type="button" class="btn btn-xs btn-primary" id="btnDockSaveProj">💾 Salvar Projeto (.laseria)</button>
          <button class="btn btn-xs btn-ghost" id="btnClearWs">🗑 Limpar Mesa</button>
        </div>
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
          <label>Overscan (mm): <input type="number" step="0.5" min="0" max="15" id="rcOverscan" value="${cfg.overscanMm ?? 0}" title="Margem de aceleração/desaceleração (ex: 2–3mm em gravação rápida)" /></label>
          <label>Baixo Relevo (Madeira/MDF):
            <select id="rcReliefMode">
              <option value="0" ${(cfg.reliefMode ?? 0) === 0 ? 'selected' : ''}>Desligado (normal)</option>
              <option value="1" ${cfg.reliefMode === 1 ? 'selected' : ''}>Uniforme (fundo nivelado)</option>
              <option value="2" ${cfg.reliefMode === 2 ? 'selected' : ''}>3D (profundidade por tom)</option>
            </select>
          </label>
        </div>
        <div class="inline-row" style="flex-wrap:wrap">
          <label class="inline-check"><input type="checkbox" id="rcCrossHatch" ${cfg.crossHatch ? 'checked' : ''} /> Cross-Hatch</label>
          <label class="inline-check"><input type="checkbox" id="rcCleanupPass" ${cfg.cleanupPass ? 'checked' : ''} /> Passada Limpeza</label>
          <label class="inline-check"><input type="checkbox" id="rcAirAssist" ${cfg.airAssist ? 'checked' : ''} /> Air Assist</label>
        </div>
        <button type="button" class="btn btn-xs btn-ghost" id="btnReliefPreset">🪵 Aplicar Preset Baixo Relevo MDF / Madeira</button>
        <button class="btn btn-primary" id="btnApplyRaster">⚡ Gerar Gravação na Mesa</button>
      </div>`;

    document.getElementById('btnReliefPreset').onclick = () => {
      document.getElementById('rcTool').value = '0';
      document.getElementById('rcMode').value = 'M4';
      document.getElementById('rcSpeed').value = '1400';
      document.getElementById('rcMaxP').value = '85';
      document.getElementById('rcPasses').value = '3';
      document.getElementById('rcReliefMode').value = '1';
      document.getElementById('rcCrossHatch').checked = true;
      document.getElementById('rcCleanupPass').checked = true;
      document.getElementById('rcAirAssist').checked = true;
    };

    document.getElementById('dockFileInput').onchange = (e) => {
      if (e.target.files[0]) this.app.uploadFile(e.target.files[0]);
    };
    document.getElementById('btnDockSaveProj').onclick = () => { window.location.href = '/api/workspace/project/export'; };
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
        overscanMm: Number(document.getElementById('rcOverscan').value) || 0,
        reliefMode: Number(document.getElementById('rcReliefMode').value) || 0,
        cleanupPass: document.getElementById('rcCleanupPass').checked,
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
          <label>Kerf (mm):<input type="number" step="0.05" min="0" max="2" class="lyr-kerf" value="${l.kerfMm ?? 0}" /></label>
          <label>Tabs (qtd):<input type="number" min="0" max="24" class="lyr-tabs" value="${l.tabCount ?? 0}" /></label>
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
          passes: Number(card.querySelector('.lyr-pas').value),
          kerfMm: Number(card.querySelector('.lyr-kerf').value) || 0,
          tabCount: Number(card.querySelector('.lyr-tabs').value) || 0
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
          <label>Kerf feixe (mm): <input type="number" step="0.05" min="0" max="2" id="caKerf" value="${ca.kerfMm ?? 0}" title="Compensa largura do corte (+externo / -interno)" /></label>
          <label>Tabs / Larg. (mm): <div class="inline-row"><input type="number" min="0" max="24" id="caTabs" value="${ca.tabCount ?? 0}" title="Pontes de retenção" /><input type="number" step="0.5" min="0.5" max="15" id="caTabW" value="${ca.tabWidthMm ?? 2}" style="width:56px" /></div></label>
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
        kerfMm: Number(document.getElementById('caKerf').value) || 0,
        tabCount: Number(document.getElementById('caTabs').value) || 0,
        tabWidthMm: Number(document.getElementById('caTabW').value) || 2.0,
        manualInnerCuts: ca.manualInnerCuts || [],
        laserMode: 'M3'
      };
      await fetch('/api/cam/cutaround', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
      this.app.refreshWorkspace();
    };
  }

  async _renderShapes() {
    let jigs = [];
    let activeJig = null;
    let fonts = ['Hershey (Traço Único)'];
    try {
      const [jr, fr] = await Promise.all([fetch('/api/jigs'), fetch('/api/cam/fonts')]);
      if (jr.ok) {
        const d = await jr.json();
        jigs = d.jigs || [];
        activeJig = d.activeJig || null;
      }
      if (fr.ok) {
        const fd = await fr.json();
        if (Array.isArray(fd.fonts) && fd.fonts.length > 0) fonts = fd.fonts;
      }
    } catch { }
    const fontOpts = fonts.map((f) => `<option value="${f}">${f}</option>`).join('');
    const selJig = activeJig || jigs[0] || {
      name: 'Chaveiro Redondo 45mm (3×2)', shape: 0, diameterMm: 45, widthMm: 45, heightMm: 45,
      clearanceMm: 0.3, gridCols: 3, gridRows: 2, spacingXMm: 6, spacingYMm: 8,
      originXMm: 12, originYMm: 12, holeDiameterMm: 4, holeMarginMm: 3.5,
      showSlotNumbers: true, includeAlignmentFrame: true, cutJigPockets: true,
      cutSpeedMmMin: 200, cutPowerPct: 95, cutPasses: 1
    };
    const jigOpts = jigs.map((j) => `<option value="${j.id}" ${selJig.id === j.id ? 'selected' : ''}>${j.name} (${j.gridCols}×${j.gridRows})</option>`).join('');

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
          <label style="grid-column:1 / -1">Fonte (Hershey ou TrueType do Windows):
            <select id="crFont">${fontOpts}</select>
          </label>
        </div>
        <label class="inline-check"><input type="checkbox" id="crFontFill" /> Preencher texto (fontes TrueType)</label>
        <button class="btn btn-primary" id="btnGenCraft">✨ Criar Peça na Mesa</button>
      </div>

      <div class="form-card">
        <h4>1️⃣ Gabarito de Chaveiros — Montar / Cortar</h4>
        <label>Gabaritos Salvos:
          <div class="inline-row">
            <select id="jgSavedSel" style="flex:1">${jigOpts || '<option value="">Nenhum salvo</option>'}</select>
            <button type="button" class="btn btn-xs btn-ghost" id="btnJgDelete" title="Excluir gabarito">🗑</button>
          </div>
        </label>
        <label>Nome do Gabarito:<input type="text" id="jgName" value="${selJig.name || 'Gabarito Chaveiro'}" /></label>
        <div class="two-col">
          <label>Formato:
            <select id="jgShape">
              <option value="0" ${selJig.shape === 0 ? 'selected' : ''}>Círculo</option>
              <option value="1" ${selJig.shape === 1 ? 'selected' : ''}>Quadrado</option>
              <option value="2" ${selJig.shape === 2 ? 'selected' : ''}>Retângulo</option>
              <option value="3" ${selJig.shape === 3 ? 'selected' : ''}>Retâng. Arred.</option>
              <option value="4" ${selJig.shape === 4 ? 'selected' : ''}>Hexágono</option>
            </select>
          </label>
          <label>Folga encaixe (mm): <input type="number" step="0.1" min="0" max="5" id="jgClearance" value="${selJig.clearanceMm ?? 0.3}" /></label>
          <label>Larg./Diâm. (mm): <input type="number" id="jgW" value="${selJig.shape === 0 || selJig.shape === 4 ? (selJig.diameterMm ?? 45) : (selJig.widthMm ?? 50)}" /></label>
          <label>Altura (mm): <input type="number" id="jgH" value="${selJig.heightMm ?? 30}" /></label>
          <label>Colunas: <input type="number" min="1" id="jgCols" value="${selJig.gridCols ?? 3}" /></label>
          <label>Linhas: <input type="number" min="1" id="jgRows" value="${selJig.gridRows ?? 2}" /></label>
          <label>Espaço X/Y (mm): <input type="number" id="jgSpace" value="${selJig.spacingXMm ?? 6}" /></label>
          <label>Furo argola (mm): <input type="number" step="0.5" id="jgHole" value="${selJig.holeDiameterMm ?? 4}" /></label>
          <label>Origem X (mm): <input type="number" id="jgOrgX" value="${selJig.originXMm ?? 12}" /></label>
          <label>Origem Y (mm): <input type="number" id="jgOrgY" value="${selJig.originYMm ?? 12}" /></label>
          <label>Vel. corte gabarito: <input type="number" id="jgCutSpd" value="${selJig.cutSpeedMmMin ?? 200}" /></label>
          <label>Pot. corte % / Pass.: <div class="inline-row"><input type="number" id="jgCutPwr" value="${selJig.cutPowerPct ?? 95}" /><input type="number" id="jgCutPass" value="${selJig.cutPasses ?? 1}" style="width:52px" /></div></label>
        </div>
        <div class="inline-row" style="flex-wrap:wrap">
          <label class="inline-check"><input type="checkbox" id="jgCutPockets" ${selJig.cutJigPockets !== false ? 'checked' : ''} /> Cortar cavidades</label>
          <label class="inline-check"><input type="checkbox" id="jgSlotNums" ${selJig.showSlotNumbers !== false ? 'checked' : ''} /> Numerar slots</label>
          <label class="inline-check"><input type="checkbox" id="jgFrame" ${selJig.includeAlignmentFrame !== false ? 'checked' : ''} /> Moldura</label>
        </div>
        <button class="btn btn-primary" id="btnGenJigCut">1️⃣ Gerar e Salvar Gabarito</button>
      </div>

      <div class="form-card">
        <div class="inline-row" style="justify-content:space-between">
          <h4>2️⃣ Gravar Chaveiros no Gabarito</h4>
          <span class="jig-step-badge ${activeJig ? '' : 'empty'}" id="jgActiveBadge">${activeJig ? `Ativo: ${activeJig.gridCols}×${activeJig.gridRows}` : 'Use o salvo acima'}</span>
        </div>
        <label>O que gravar em cada slot:
          <select id="jbSource">
            <option value="0">Imagem ativa (repetida em todos os slots)</option>
            <option value="1">Lista de nomes individuais (1 por linha)</option>
            <option value="2">Imagem ativa + Nome individual embaixo</option>
          </select>
        </label>
        <label id="jbTextsWrap">
          <div class="inline-row" style="justify-content:space-between">
            <span>Nomes / Textos (1 por linha — ou 1 para repetir):</span>
            <label class="btn btn-xs btn-ghost" style="cursor:pointer;padding:2px 6px;flex-direction:row;margin:0">
              📄 Importar CSV/TXT
              <input type="file" id="jbCsvInput" hidden accept=".csv,.txt" />
            </label>
          </div>
          <textarea id="jbTexts" rows="3" placeholder="Ana&#10;Bruno&#10;Carla&#10;Diego"></textarea>
        </label>
        <div class="two-col">
          <label>Slots específicos (opc.): <input type="text" id="jbSlots" placeholder="Ex: 1,2,3 (vazio = todos)" /></label>
          <label>Margem interna (mm): <input type="number" step="0.5" id="jbPad" value="3" /></label>
          <label>Velocidade (mm/min): <input type="number" id="jbSpd" value="3000" /></label>
          <label>Potência (%): <input type="number" id="jbPwr" value="45" /></label>
          <label>Passadas: <input type="number" min="1" id="jbPasses" value="1" /></label>
          <label>Baixo Relevo:
            <select id="jbRelief">
              <option value="0">Nenhum</option>
              <option value="1">Uniforme</option>
              <option value="2">3D (Profundidade)</option>
            </select>
          </label>
          <label style="grid-column:1 / -1">Fonte dos nomes:
            <select id="jbFont">${fontOpts}</select>
          </label>
        </div>
        <div class="inline-row" style="flex-wrap:wrap">
          <label class="inline-check"><input type="checkbox" id="jbZigZag" checked /> Ordem Zig-Zag</label>
          <label class="inline-check"><input type="checkbox" id="jbFontFill" /> Preencher fonte</label>
          <label class="inline-check"><input type="checkbox" id="jbCross" /> Cross-Hatch</label>
          <label class="inline-check"><input type="checkbox" id="jbClean" /> Limpeza</label>
          <label class="inline-check"><input type="checkbox" id="jbAir" /> Air Assist</label>
        </div>
        <button class="btn btn-emerald" id="btnGenJigBatch">2️⃣ Gerar Gravação em Lote</button>
        <small id="jgStatusMsg" class="muted"></small>
      </div>`;

    const readJigForm = () => {
      const shape = Number(document.getElementById('jgShape').value);
      const wVal = Number(document.getElementById('jgW').value) || 45;
      const hVal = Number(document.getElementById('jgH').value) || 30;
      return {
        name: document.getElementById('jgName').value.trim() || 'Gabarito Chaveiro',
        shape,
        diameterMm: wVal,
        widthMm: wVal,
        heightMm: shape === 0 || shape === 1 || shape === 4 ? wVal : hVal,
        cornerRadiusMm: 4,
        clearanceMm: Number(document.getElementById('jgClearance').value) || 0,
        gridCols: Number(document.getElementById('jgCols').value) || 1,
        gridRows: Number(document.getElementById('jgRows').value) || 1,
        spacingXMm: Number(document.getElementById('jgSpace').value) || 6,
        spacingYMm: Number(document.getElementById('jgSpace').value) || 6,
        originXMm: Number(document.getElementById('jgOrgX').value) || 10,
        originYMm: Number(document.getElementById('jgOrgY').value) || 10,
        holeDiameterMm: Number(document.getElementById('jgHole').value) || 0,
        holeMarginMm: 3.5,
        cutJigPockets: document.getElementById('jgCutPockets').checked,
        showSlotNumbers: document.getElementById('jgSlotNums').checked,
        includeAlignmentFrame: document.getElementById('jgFrame').checked,
        cutSpeedMmMin: Number(document.getElementById('jgCutSpd').value) || 200,
        cutPowerPct: Number(document.getElementById('jgCutPwr').value) || 95,
        cutPasses: Number(document.getElementById('jgCutPass').value) || 1,
        airAssist: true
      };
    };

    document.getElementById('jgSavedSel').onchange = async (e) => {
      const id = e.target.value;
      const chosen = jigs.find((j) => j.id === id);
      if (!chosen) return;
      await fetch('/api/jigs', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ jig: chosen, setActive: true })
      });
      this._renderShapes();
    };

    document.getElementById('btnJgDelete').onclick = async () => {
      const id = document.getElementById('jgSavedSel').value;
      if (!id) return;
      await fetch(`/api/jigs/${encodeURIComponent(id)}`, { method: 'DELETE' });
      this._renderShapes();
    };

    document.getElementById('btnGenCraft').onclick = async () => {
      await fetch('/api/cam/craft', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          shape: Number(document.getElementById('crShape').value),
          widthMm: Number(document.getElementById('crW').value),
          heightMm: Number(document.getElementById('crW').value) * 0.75,
          text: document.getElementById('crText').value,
          fontFamily: document.getElementById('crFont').value,
          fontFill: document.getElementById('crFontFill').checked,
          holeDiameterMm: Number(document.getElementById('crHole').value),
          gridCols: Number(document.getElementById('crCols').value),
          gridRows: Number(document.getElementById('crRows').value)
        })
      });
      this.app.refreshWorkspace();
    };

    document.getElementById('btnGenJigCut').onclick = async () => {
      const statusEl = document.getElementById('jgStatusMsg');
      const r = await fetch('/api/cam/jig/cut', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ jig: readJigForm(), savePreset: true })
      });
      const d = await r.json();
      if (r.ok && d.ok) {
        statusEl.textContent = `✓ Gabarito salvo (${d.slots?.length || 0} slots). Corte, encaixe os chaveiros e execute o passo 2!`;
        await this.app.refreshWorkspace();
      } else {
        statusEl.textContent = `✕ ${d.error || 'Erro ao gerar gabarito.'}`;
      }
    };

    let importedSubTexts = [];
    const csvInp = document.getElementById('jbCsvInput');
    if (csvInp) {
      csvInp.onchange = async (e) => {
        const file = e.target.files?.[0];
        if (!file) return;
        const statusEl = document.getElementById('jgStatusMsg');
        try {
          const text = await file.text();
          const maxSlots = (Number(document.getElementById('jgCols').value) || 3) * (Number(document.getElementById('jgRows').value) || 2);
          const r = await fetch('/api/cam/jig/parse-csv', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ csvText: text, maxSlots: Math.max(maxSlots, 900) })
          });
          const d = await r.json();
          if (r.ok && d.ok && d.result) {
            const res = d.result;
            document.getElementById('jbTexts').value = (res.slotTexts || []).join('\n');
            importedSubTexts = res.slotSubTexts || [];
            if (Array.isArray(res.enabledSlots) && res.enabledSlots.length > 0) {
              document.getElementById('jbSlots').value = res.enabledSlots.join(',');
            }
            if (document.getElementById('jbSource').value === '0') {
              document.getElementById('jbSource').value = '1';
            }
            statusEl.textContent = `✓ ${res.parsedRows || 0} item(ns) importado(s) de ${file.name}!`;
          } else {
            statusEl.textContent = '✕ Não foi possível ler o CSV.';
          }
        } catch (err) {
          statusEl.textContent = `✕ Erro ao importar CSV: ${err.message}`;
        } finally {
          e.target.value = '';
        }
      };
    }

    document.getElementById('btnGenJigBatch').onclick = async () => {
      const statusEl = document.getElementById('jgStatusMsg');
      const rawSlots = document.getElementById('jbSlots').value.trim();
      const enabledSlots = rawSlots
        ? rawSlots.split(/[,\s;]+/).map(Number).filter((n) => Number.isInteger(n) && n > 0)
        : null;
      const slotTexts = document.getElementById('jbTexts').value
        .split('\n')
        .map((s) => s.trim())
        .filter((s) => s.length > 0);
      const payload = {
        jigId: document.getElementById('jgSavedSel').value || null,
        sourceMode: Number(document.getElementById('jbSource').value),
        slotTexts,
        slotSubTexts: importedSubTexts,
        enabledSlots: enabledSlots && enabledSlots.length > 0 ? enabledSlots : null,
        optimizeSlotOrder: document.getElementById('jbZigZag').checked,
        fontFamily: document.getElementById('jbFont').value,
        fontFill: document.getElementById('jbFontFill').checked,
        paddingMm: Number(document.getElementById('jbPad').value) || 3,
        speedMmMin: Number(document.getElementById('jbSpd').value) || 3000,
        maxPowerPct: Number(document.getElementById('jbPwr').value) || 45,
        passes: Number(document.getElementById('jbPasses').value) || 1,
        reliefMode: Number(document.getElementById('jbRelief').value) || 0,
        crossHatch: document.getElementById('jbCross').checked,
        cleanupPass: document.getElementById('jbClean').checked,
        airAssist: document.getElementById('jbAir').checked
      };
      const r = await fetch('/api/cam/jig/engrave-batch', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const d = await r.json();
      if (r.ok && d.ok) {
        statusEl.textContent = `✓ Lote gerado na mesa para ${d.slotCount} slot(s)!`;
        await this.app.refreshWorkspace();
      } else {
        statusEl.textContent = `✕ ${d.error || 'Erro ao gerar lote.'}`;
      }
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
        <div class="inline-row" style="flex-wrap:wrap">
          <button class="btn btn-xs btn-ghost" id="btnGenShake">Teste Mecânico (Shake)</button>
          <button class="btn btn-xs btn-ghost" id="btnGenRamp">📐 Rampa de Foco</button>
        </div>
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
    document.getElementById('btnGenRamp').onclick = async () => {
      await fetch('/api/cam/ramp-test', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ lengthMm: 120, lineCount: 5, spacingMm: 3, speedMmMin: 1500, powerPct: 35 }) });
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
    const [res, recRes] = await Promise.all([fetch('/api/machine/ports'), fetch('/api/machine/recovery')]);
    const data = await res.json();
    const rec = recRes.ok ? await recRes.json() : { canResume: false };
    const portOpts = data.ports.map((p) => `<option value="${p.portName}">${p.portName}</option>`).join('');
    const recoveryHtml = rec.canResume ? `
      <div class="form-card" style="border-color:rgba(245,158,11,0.6);background:rgba(245,158,11,0.08)">
        <h4 style="color:#fbbf24">⏮ Retomar Último Trabalho Interrompido</h4>
        <small><b>${rec.jobName}</b> • Parou na linha ${rec.lastCompletedLine}/${rec.totalLines} (${rec.status})</small>
        <div class="inline-row">
          <label style="flex:1">Retomar da linha:<input type="number" min="1" max="${rec.totalLines}" id="recFromLine" value="${rec.nextLine}" /></label>
          <button type="button" class="btn btn-xs btn-amber" id="btnResumeCheckpoint">▶ Retomar</button>
          <button type="button" class="btn btn-xs btn-ghost" id="btnDiscardCheckpoint">✕</button>
        </div>
        <small id="recMsg" class="muted"></small>
      </div>` : '';

    this.bodyEl.innerHTML = recoveryHtml + `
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
    const btnResCp = document.getElementById('btnResumeCheckpoint');
    if (btnResCp) {
      btnResCp.onclick = async () => {
        const fromLine = Number(document.getElementById('recFromLine').value) || 1;
        const r = await fetch('/api/machine/resume-checkpoint', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ fromLine })
        });
        const d = await r.json();
        document.getElementById('recMsg').textContent = r.ok && d.ok ? `✓ Retomado da linha ${d.fromLine}/${d.totalLines}` : `✕ ${d.error || 'Erro ao retomar'}`;
      };
    }
    const btnDiscCp = document.getElementById('btnDiscardCheckpoint');
    if (btnDiscCp) {
      btnDiscCp.onclick = async () => {
        await fetch('/api/machine/recovery', { method: 'DELETE' });
        this._renderMachine();
      };
    }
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
    const [res, hRes] = await Promise.all([fetch('/api/materials'), fetch('/api/history?limit=15')]);
    const data = await res.json();
    const histData = hRes.ok ? await hRes.json() : { stats: { totalJobs: 0, completedJobs: 0, totalMinutesRun: 0, totalEstimatedCost: 0, timeCalibrationRatio: 1 }, items: [] };
    const st = histData.stats || {};
    const histHtml = (histData.items || []).map((h) => `
      <div style="border-top:1px solid rgba(148,163,184,0.16);padding-top:5px;font-size:11px">
        <div class="inline-row" style="justify-content:space-between">
          <strong>${h.jobName}</strong>
          <span class="mono" style="color:${h.status === 'Completed' ? '#34d399' : '#fbbf24'}">${h.status}</span>
        </div>
        <small class="muted mono">${h.completedLines}/${h.totalLines} lin • ${Number(h.actualSeconds || 0).toFixed(0)}s • ${h.currencySymbol || 'R$'} ${Number(h.estimatedCost || 0).toFixed(2).replace('.', ',')}</small>
      </div>`).join('');

    const listHtml = (data.materials || []).map((m) => `
      <div class="form-card">
        <div class="inline-row" style="justify-content:space-between">
          <strong>${m.name}</strong>
          <small class="muted">${m.category} • ${m.thicknessMm}mm</small>
        </div>
        <small>Gravação: ${m.engraveSpeedMmMin}mm/min @ ${m.engraveMaxPowerPct}% (${m.engraveLaserMode})</small>
        <small>Baixo Relevo: ${m.reliefSpeedMmMin ?? 1400}mm/min @ ${m.reliefPowerPct ?? 85}% (${m.reliefPasses ?? 3}x${m.reliefCrossHatch ? ' CrossHatch' : ''}${m.reliefCleanupPass ? ' +Limpeza' : ''})</small>
        <small>Corte: ${m.cutSpeedMmMin}mm/min @ ${m.cutPowerPct}% (${m.cutPasses}x)</small>
        <small class="muted">${m.notes || ''}</small>
      </div>`).join('');

    this.bodyEl.innerHTML = `
      <div class="form-card">
        <div class="inline-row" style="justify-content:space-between">
          <h4>📊 Histórico de Produção</h4>
          ${(histData.items?.length ? '<button type="button" class="btn btn-xs btn-ghost" id="btnClearHistory">Limpar</button>' : '')}
        </div>
        <small class="mono">Jobs: <b>${st.completedJobs || 0}/${st.totalJobs || 0}</b> • Tempo: <b>${Number(st.totalMinutesRun || 0).toFixed(1)}m</b> • Custo: <b>R$ ${Number(st.totalEstimatedCost || 0).toFixed(2).replace('.', ',')}</b></small>
        <small class="muted">Fator tempo real/est.: ${Number(st.timeCalibrationRatio || 1).toFixed(2)}×</small>
        ${histHtml || '<small class="muted">Nenhum trabalho registrado ainda.</small>'}
      </div>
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

    const btnClearHist = document.getElementById('btnClearHistory');
    if (btnClearHist) {
      btnClearHist.onclick = async () => {
        await fetch('/api/history', { method: 'DELETE' });
        this._renderMaterials();
      };
    }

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
