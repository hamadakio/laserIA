import { Canvas2DRenderer } from './canvas2d.js?v=20261218e';
import { Canvas3DRenderer } from './canvas3d.js?v=20261218e';
import { AiCopilot } from './ai-copilot.js?v=20261218e';
import { ManualDock } from './manual-dock.js?v=20261218e';

class LaserIaApp {
  constructor() {
    this.workspaceState = null;
    this.isJobRunning = false;
    this.canvas2dEl = document.getElementById('canvas2d');
    this.canvas3dEl = document.getElementById('canvas3d');

    this.canvas2d = new Canvas2DRenderer(
      this.canvas2dEl,
      (dx, dy) => this.moveJobBy(dx, dy),
      (payload) => this.transformJob(payload),
      (rect) => this.addManualInnerCut(rect),
      (x, y) => this.removeManualInnerCutAt(x, y)
    );
    this.canvas3d = new Canvas3DRenderer(this.canvas3dEl);
    this.copilot = new AiCopilot(() => this.refreshWorkspace());
    this.dock = new ManualDock(this);

    this._bindTopbarAndViewport();
    this._connectWebSocket();
    this.loadSettings();
    this.loadMachineStatus();
    this.refreshWorkspace();
  }

  _bindTopbarAndViewport() {
    document.getElementById('btnMode2D').onclick = () => this.setViewMode('2d');
    document.getElementById('btnMode3D').onclick = () => this.setViewMode('3d');
    document.getElementById('chkShowCameraOverlay').onchange = (e) => { this.canvas2d.showCamera = e.target.checked; this.canvas2d.render(); };
    document.getElementById('chkShowTravels').onchange = (e) => { this.canvas2d.showTravels = e.target.checked; this.canvas2d.render(); };

    document.getElementById('btnFitView').onclick = () => this.canvas2d.fitToBed();
    document.getElementById('btnCenterJob').onclick = () => this.transformJob({ centerOnBed: true });
    document.getElementById('btnOriginJob').onclick = () => this.transformJob({ resetToOrigin: true });
    document.getElementById('btnRotate90').onclick = () => this.transformJob({ rotateDeg: 90 });

    // Transform Popover (Scale & Rotate with aspect-ratio lock)
    const tfPop = document.getElementById('transformPopover');
    const tfW = document.getElementById('tfWidthMm');
    const tfH = document.getElementById('tfHeightMm');
    const chkAspect = document.getElementById('chkKeepAspect');
    const tfCm = document.getElementById('tfCmPreview');
    const updateCmPreview = () => {
      const w = Number(tfW.value) || 0;
      const h = Number(tfH.value) || 0;
      tfCm.textContent = w > 0 && h > 0 ? `${(w / 10).toFixed(1)}×${(h / 10).toFixed(1)} cm` : '—';
    };

    document.getElementById('btnToggleTransformPop').onclick = () => {
      this._syncTransformInputs();
      tfPop.classList.toggle('hidden');
    };
    document.getElementById('btnCloseTransformPop').onclick = () => tfPop.classList.add('hidden');

    tfW.addEventListener('input', () => {
      const b = this.workspaceState?.snapshot?.drawingBounds;
      if (chkAspect.checked && b?.isValid && b.width > 0.01) {
        const w = Number(tfW.value);
        if (w > 0) tfH.value = (w * (b.height / b.width)).toFixed(1);
      }
      updateCmPreview();
    });
    tfH.addEventListener('input', () => {
      const b = this.workspaceState?.snapshot?.drawingBounds;
      if (chkAspect.checked && b?.isValid && b.height > 0.01) {
        const h = Number(tfH.value);
        if (h > 0) tfW.value = (h * (b.width / b.height)).toFixed(1);
      }
      updateCmPreview();
    });

    document.getElementById('btnApplyScale').onclick = () => {
      const w = Number(tfW.value);
      const h = Number(tfH.value);
      if (!(w > 0) && !(h > 0)) return;
      this.transformJob({
        targetWidthMm: w > 0 ? w : null,
        targetHeightMm: h > 0 ? h : null,
        keepAspectRatio: chkAspect.checked
      });
    };
    tfPop.querySelectorAll('[data-scale]').forEach((btn) => {
      btn.onclick = () => this.transformJob({ scaleFactor: Number(btn.dataset.scale) });
    });
    tfPop.querySelectorAll('[data-rot]').forEach((btn) => {
      btn.onclick = () => this.transformJob({ rotateDeg: Number(btn.dataset.rot) });
    });
    document.getElementById('btnApplyRotate').onclick = () => {
      const deg = Number(document.getElementById('tfRotateDeg').value);
      if (Number.isFinite(deg) && Math.abs(deg) > 0.01)
        this.transformJob({ rotateDeg: deg });
    };

    // Inner Cut Select & Insert Mode Popover
    const innerPop = document.getElementById('innerCutPopover');
    const btnInner = document.getElementById('btnToggleInnerCut');
    const icSelectHint = document.getElementById('icSelectHint');
    const icStampRow = document.getElementById('icStampRow');
    const icStampW = document.getElementById('icStampW');
    const icStampH = document.getElementById('icStampH');
    const icStampWLabel = document.getElementById('icStampWLabel');
    const icStampHLabel = document.getElementById('icStampHLabel');
    let selectedInnerMode = 'select';

    const syncStampInputs = () => {
      const w = Number(icStampW?.value || 0);
      const h = Number(icStampH?.value || 0);
      this.canvas2d.stampSizeMm = selectedInnerMode === 'circle'
        ? { w, h: w }
        : { w, h };
    };
    if (icStampW) icStampW.addEventListener('input', syncStampInputs);
    if (icStampH) icStampH.addEventListener('input', syncStampInputs);

    const applyInnerMode = async (mode) => {
      selectedInnerMode = mode || null;
      const on = !!selectedInnerMode;
      if (btnInner) btnInner.classList.toggle('active', on);
      if (innerPop) innerPop.classList.toggle('hidden', !on);
      if (on) {
        tfPop.classList.add('hidden');
        innerPop.querySelectorAll('[data-inner-mode]').forEach((b) =>
          b.classList.toggle('active', b.dataset.innerMode === selectedInnerMode));
        const isSelect = selectedInnerMode === 'select';
        if (icSelectHint) icSelectHint.classList.toggle('hidden', !isSelect);
        if (icStampRow) icStampRow.classList.toggle('hidden', isSelect);
        if (icStampWLabel && icStampHLabel) {
          const isCircle = selectedInnerMode === 'circle';
          icStampWLabel.firstChild.textContent = isCircle ? 'Diâmetro Ø (mm, opc.)' : 'Largura (mm, opc.)';
          icStampHLabel.classList.toggle('hidden', isCircle);
        }
        syncStampInputs();
        if (isSelect) {
          this.canvas2d.setInnerCutMode('select');
          await this.loadInnerCutCandidates();
        } else {
          this.canvas2d.setInnerCutMode(selectedInnerMode);
        }
      } else {
        this.canvas2d.setInnerCutMode(null, []);
      }
    };

    this.setInnerCutDrawMode = (on, shape = 0) => applyInnerMode(on ? (shape === 1 ? 'circle' : 'select') : null);
    if (btnInner) btnInner.onclick = () => applyInnerMode(this.canvas2d.innerCutMode ? null : 'select');
    const btnCloseInner = document.getElementById('btnCloseInnerCutPop');
    if (btnCloseInner) btnCloseInner.onclick = () => applyInnerMode(null);
    const btnDoneInner = document.getElementById('btnDoneInnerCutPop');
    if (btnDoneInner) btnDoneInner.onclick = () => applyInnerMode(null);
    const btnClearInner = document.getElementById('btnClearManualInnerCuts');
    if (btnClearInner) btnClearInner.onclick = () => this.clearManualInnerCuts();
    if (innerPop) {
      innerPop.querySelectorAll('[data-inner-mode]').forEach((btn) => {
        btn.onclick = () => applyInnerMode(btn.dataset.innerMode);
      });
    }

    document.getElementById('btnQuickFraming').onclick = () => {
      this.canvas2d.clearTrail();
      fetch('/api/machine/action/framing', { method: 'POST' });
    };
    document.getElementById('btnContourFraming').onclick = () => {
      this.canvas2d.clearTrail();
      fetch('/api/machine/action/framing-contour', { method: 'POST' });
    };
    document.getElementById('btnQuickStart').onclick = () => {
      this.canvas2d.clearTrail();
      fetch('/api/machine/action/start', { method: 'POST' });
    };
    document.getElementById('btnExportGCode').onclick = () => { window.location.href = '/api/workspace/export-gcode'; };

    document.getElementById('btnEmergencyStop').onclick = () => fetch('/api/machine/action/stop', { method: 'POST' });
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') {
        if (this.canvas2d.innerCutMode) {
          this.setInnerCutDrawMode?.(false);
          return;
        }
        fetch('/api/machine/action/stop', { method: 'POST' });
      }
    });

    document.getElementById('machinePill').onclick = () => this.openConnectModal();
    document.getElementById('btnOpenConnectModal').onclick = () => this.openConnectModal();
    document.getElementById('cmMode').onchange = () => this._syncConnectModeFields();
    document.getElementById('btnRefreshComPorts').onclick = () => this.refreshConnectPorts();
    document.getElementById('btnModalConnect').onclick = () => this.connectFromModal();
    document.getElementById('btnModalDisconnect').onclick = () => this.disconnectMachine();
    document.getElementById('btnModalWifiScan').onclick = () => this.scanWifiDevicesInModal();

    document.getElementById('btnQuickEmulator').onclick = async () => {
      await fetch('/api/machine/connect', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ mode: 'emulator', portOrHost: 'EMULATOR', baudRate: 115200 })
      });
      this.loadMachineStatus();
    };

    document.getElementById('btnPauseResume').onclick = async (e) => {
      const paused = e.target.dataset.paused === '1';
      await fetch(`/api/machine/action/${paused ? 'resume' : 'pause'}`, { method: 'POST' });
    };

    // File Upload & Drag-and-Drop
    document.getElementById('fileUploadInput').onchange = (e) => {
      if (e.target.files[0]) this.uploadFile(e.target.files[0]);
      e.target.value = '';
    };

    const dropZone = document.getElementById('dropZone');
    const dropOverlay = document.getElementById('dropOverlay');
    dropZone.addEventListener('dragover', (e) => { e.preventDefault(); dropOverlay.classList.remove('hidden'); });
    dropZone.addEventListener('dragleave', () => dropOverlay.classList.add('hidden'));
    dropZone.addEventListener('drop', (e) => {
      e.preventDefault();
      dropOverlay.classList.add('hidden');
      if (e.dataTransfer.files[0]) this.uploadFile(e.dataTransfer.files[0]);
    });

    // Modals
    document.querySelectorAll('[data-close-modal]').forEach((b) => {
      b.onclick = () => document.getElementById(b.dataset.closeModal).classList.add('hidden');
    });
    document.getElementById('btnOpenCameraModal').onclick = () => this.openCameraModal();
    document.getElementById('btnOpenSettingsModal').onclick = () => this.openSettingsModal();
    document.getElementById('btnSaveSettings').onclick = () => this.saveSettings();
    document.getElementById('btnTestGeminiKey').onclick = () => this.testGeminiKey();
    document.getElementById('btnRefreshModels').onclick = () => this.loadGeminiModels();
    document.getElementById('setGeminiKey').addEventListener('change', () => {
      if (document.getElementById('setGeminiKey').value.trim()) this.loadGeminiModels();
    });
  }

  setViewMode(mode) {
    const is2d = mode === '2d';
    this.canvas2dEl.classList.toggle('hidden', !is2d);
    this.canvas3dEl.classList.toggle('hidden', is2d);
    document.getElementById('btnMode2D').classList.toggle('active', is2d);
    document.getElementById('btnMode3D').classList.toggle('active', !is2d);
    if (is2d) this.canvas2d.render();
    else this.canvas3d.render();
  }

  async uploadFile(file) {
    const fd = new FormData();
    fd.append('file', file);
    const resp = await fetch('/api/workspace/upload', { method: 'POST', body: fd });
    if (resp.ok) {
      await this.refreshWorkspace();
      await this.copilot.loadUsage();
      this.copilot.appendMessage('assistant', `Arquivo **${file.name}** carregado na mesa! Diga em que material deseja gravar/cortar (em mm ou cm) ou ajuste manualmente no menu à esquerda.`);
    }
  }

  async moveJobBy(dx, dy) {
    this.canvas2d.clearTrail();
    await this.transformJob({ translateDx: dx, translateDy: dy });
  }

  async transformJob(payload) {
    this.canvas2d.clearTrail();
    await fetch('/api/workspace/transform', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    await this.refreshWorkspace();
  }

  async loadInnerCutCandidates() {
    try {
      const resp = await fetch('/api/cam/cutaround/inner-candidates');
      if (resp.ok) {
        const data = await resp.json();
        this.canvas2d.setInnerCutCandidates(data.candidates || []);
      }
    } catch { }
  }

  async addManualInnerCut(rect) {
    const resp = await fetch('/api/cam/cutaround/inner-cut', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(rect)
    });
    if (resp.ok) {
      await this.refreshWorkspace();
      if (this.canvas2d.innerCutMode === 'select') await this.loadInnerCutCandidates();
    }
  }

  async removeManualInnerCutAt(x, y) {
    const resp = await fetch('/api/cam/cutaround/inner-cut/toggle-at', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ x, y })
    });
    if (resp.ok) {
      await this.refreshWorkspace();
      if (this.canvas2d.innerCutMode === 'select') await this.loadInnerCutCandidates();
    }
  }

  async clearManualInnerCuts() {
    await fetch('/api/cam/cutaround/inner-cuts', { method: 'DELETE' });
    await this.refreshWorkspace();
    if (this.canvas2d.innerCutMode === 'select') await this.loadInnerCutCandidates();
  }

  async refreshWorkspace() {
    const resp = await fetch('/api/workspace/state');
    const data = await resp.json();
    this.workspaceState = data;
    this.canvas2d.setWorkspace(data);
    this.canvas3d.setWorkspace(data);

    const s = data.snapshot;
    const meta = document.getElementById('jobMetaLabel');
    if (s?.hasJob && s.drawingBounds?.isValid) {
      const b = s.drawingBounds;
      meta.textContent = `${s.jobName} • ${b.width.toFixed(1)}×${b.height.toFixed(1)}mm (${(b.width / 10).toFixed(2)}×${(b.height / 10).toFixed(2)}cm) @ X${b.minX.toFixed(1)} Y${b.minY.toFixed(1)} • ${s.lineCount} linhas${s.cutAround?.enabled ? ` • +CutAround (${s.cutAround.marginMm}mm)` : ''}`;
    } else {
      meta.textContent = 'Mesa vazia — arraste foto, SVG, DXF ou G-code, ou peça à IA →';
    }
    this._syncTransformInputs();
    if (this.canvas2d.innerCutMode === 'select') this.loadInnerCutCandidates();
  }

  _syncTransformInputs() {
    const tfW = document.getElementById('tfWidthMm');
    const tfH = document.getElementById('tfHeightMm');
    const tfCm = document.getElementById('tfCmPreview');
    if (!tfW || !tfH || !tfCm) return;
    const b = this.workspaceState?.snapshot?.drawingBounds;
    if (b?.isValid) {
      if (document.activeElement !== tfW) tfW.value = b.width.toFixed(1);
      if (document.activeElement !== tfH) tfH.value = b.height.toFixed(1);
      tfCm.textContent = `${(b.width / 10).toFixed(1)}×${(b.height / 10).toFixed(1)} cm`;
    } else {
      tfW.value = '';
      tfH.value = '';
      tfCm.textContent = '—';
    }
  }

  _connectWebSocket() {
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    const ws = new WebSocket(`${proto}://${location.host}/ws`);
    ws.onmessage = (e) => {
      const msg = JSON.parse(e.data);
      if (msg.type === 'telemetry') this._updateTelemetry(msg.payload);
      else if (msg.type === 'progress') this._updateProgress(msg.payload);
      else if (msg.type === 'console') this.dock.appendConsoleLine(msg.payload.line);
      else if (msg.type === 'workspace_updated') this.refreshWorkspace();
      else if (msg.type === 'camera_frame') this.canvas2d.refreshCameraFrame();
    };
    ws.onclose = () => setTimeout(() => this._connectWebSocket(), 2000);
  }

  async loadMachineStatus() {
    try {
      const s = await (await fetch('/api/machine/status')).json();
      if (s?.telemetry) {
        this._updateTelemetry({ ...s.telemetry, transport: s.transport });
      }
    } catch { }
  }

  _updateTelemetry(t) {
    const dot = document.getElementById('connDot');
    const lbl = document.getElementById('connLabel');
    const portLbl = document.getElementById('connPortLabel');
    const coords = document.getElementById('coordsLabel');
    const connectBtn = document.getElementById('btnOpenConnectModal');

    const connected = !!t.isConnected;
    const transportName = connected ? (t.transport || 'Conectado') : 'Sem porta';
    this.lastTelemetry = { ...t, transport: transportName };

    dot.className = 'dot ' + (!connected ? 'offline' : t.rawState?.startsWith('Alarm') ? 'alarm' : t.rawState === 'Run' ? 'run' : 'online');
    lbl.textContent = connected ? `Conectado • ${t.rawState}` : 'Desconectado';
    portLbl.textContent = transportName;
    portLbl.classList.toggle('active', connected);

    connectBtn.textContent = connected ? '🔌 Conectado • Trocar' : '🔌 Conectar Laser';
    connectBtn.classList.toggle('btn-emerald', !connected);
    connectBtn.classList.toggle('btn-connected', connected);

    coords.textContent = `X:${Number(t.workX || 0).toFixed(1)} Y:${Number(t.workY || 0).toFixed(1)} Z:${Number(t.workZ || 0).toFixed(1)}`;
    this.canvas2d.setLaserPosition(t.workX || 0, t.workY || 0, this.isJobRunning && t.rawState === 'Run');
    this.canvas3d.setLaserPosition(t.workX || 0, t.workY || 0, t.workZ || 0);
    this._syncConnectModalBanner();
  }

  _syncConnectModalBanner() {
    const banner = document.getElementById('connectModalStatusBanner');
    if (!banner) return;
    const t = this.lastTelemetry || {};
    const connected = !!t.isConnected;
    banner.className = `status-banner ${connected ? 'online' : 'offline'}`;
    document.getElementById('cmBannerTitle').textContent = connected
      ? `Conectado (${t.rawState || 'Idle'})`
      : 'Desconectado';
    document.getElementById('cmBannerSub').textContent = connected
      ? `Porta / Transporte ativo: ${t.transport}`
      : 'Escolha abaixo USB Serial (COM), Wi-Fi ou Emulador GRBL.';
    document.getElementById('btnModalDisconnect').classList.toggle('hidden', !connected);
  }

  _syncConnectModeFields() {
    const mode = document.getElementById('cmMode').value;
    document.getElementById('cmSerialGroup').classList.toggle('hidden', mode !== 'serial');
    document.getElementById('cmWifiGroup').classList.toggle('hidden', mode !== 'telnet' && mode !== 'esp8266');
    if (mode === 'telnet') document.getElementById('cmWifiPort').value = '23';
    if (mode === 'esp8266') document.getElementById('cmWifiPort').value = '81';
  }

  async openConnectModal() {
    document.getElementById('connectModalMsg').textContent = '';
    this._syncConnectModalBanner();
    await this.refreshConnectPorts();
    this._syncConnectModeFields();
    document.getElementById('connectModal').classList.remove('hidden');
  }

  async refreshConnectPorts() {
    const sel = document.getElementById('cmComPort');
    const hint = document.getElementById('cmSerialHint');
    const res = await fetch('/api/machine/ports');
    const data = await res.json();
    const ports = data.ports || [];

    if (ports.length === 0) {
      sel.innerHTML = '<option value="">Nenhuma porta COM detectada</option>';
      hint.textContent = 'Conecte o cabo USB do laser e clique em "↻ Atualizar Portas", ou use Wi-Fi / Emulador.';
    } else {
      sel.innerHTML = ports.map((p) => `<option value="${p.portName}">${p.portName} — ${p.description}</option>`).join('');
      if (data.lastPort && ports.some((p) => p.portName === data.lastPort)) {
        sel.value = data.lastPort;
      }
      hint.textContent = `${ports.length} porta(s) serial(is) detectada(s).`;
    }

    if (data.lastBaud) {
      const baudSel = document.getElementById('cmBaudRate');
      if ([...baudSel.options].some((o) => Number(o.value) === data.lastBaud))
        baudSel.value = String(data.lastBaud);
    }
    if (data.defaultFirmware) {
      document.getElementById('cmFirmware').value = data.defaultFirmware;
    }
  }

  async connectFromModal() {
    const msgEl = document.getElementById('connectModalMsg');
    const mode = document.getElementById('cmMode').value;
    const firmware = document.getElementById('cmFirmware').value;
    let portOrHost = 'EMULATOR';
    let port = 23;
    let baudRate = Number(document.getElementById('cmBaudRate').value) || 115200;

    if (mode === 'serial') {
      portOrHost = document.getElementById('cmComPort').value;
      if (!portOrHost) {
        msgEl.textContent = '✕ Nenhuma porta COM selecionada. Conecte o USB e atualize as portas.';
        return;
      }
    } else if (mode === 'telnet' || mode === 'esp8266') {
      portOrHost = document.getElementById('cmWifiHost').value.trim();
      port = Number(document.getElementById('cmWifiPort').value) || (mode === 'telnet' ? 23 : 81);
      if (!portOrHost) {
        msgEl.textContent = '✕ Informe o endereço IP da controladora Wi-Fi.';
        return;
      }
    }

    msgEl.textContent = 'Conectando...';
    const resp = await fetch('/api/machine/connect', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ mode, portOrHost, port, baudRate, firmware })
    });
    const data = await resp.json();
    if (!resp.ok || !data.ok) {
      msgEl.textContent = `✕ Falha ao conectar: ${data.error || 'Erro desconhecido'}`;
      return;
    }

    msgEl.textContent = `✓ Conectado em ${data.transport}`;
    await this.loadMachineStatus();
    setTimeout(() => document.getElementById('connectModal').classList.add('hidden'), 450);
  }

  async disconnectMachine() {
    await fetch('/api/machine/disconnect', { method: 'POST' });
    document.getElementById('connectModalMsg').textContent = 'Máquina desconectada.';
    await this.loadMachineStatus();
  }

  async scanWifiDevicesInModal() {
    const box = document.getElementById('cmWifiList');
    box.textContent = 'Escaneando rede local...';
    const r = await fetch('/api/machine/wifi-scan');
    const list = await r.json();
    if (!list.length) {
      box.textContent = 'Nenhum dispositivo Telnet/ESP8266 encontrado na rede local.';
      return;
    }
    box.innerHTML = 'Encontrados: ' + list.map((d) =>
      `<button type="button" class="chip" data-ip="${d.ipAddress}" data-port="${d.port}">${d.ipAddress}:${d.port} (${d.protocol})</button>`
    ).join(' ');
    box.querySelectorAll('button').forEach((b) => {
      b.onclick = () => {
        document.getElementById('cmWifiHost').value = b.dataset.ip;
        document.getElementById('cmWifiPort').value = b.dataset.port;
      };
    });
  }

  _updateProgress(p) {
    this.isJobRunning = !!p.isRunning;
    const pill = document.getElementById('jobProgressPill');
    const bar = document.getElementById('jobProgressBar');
    const txt = document.getElementById('jobProgressText');
    const btn = document.getElementById('btnPauseResume');

    pill.classList.toggle('hidden', !p.isRunning);
    bar.style.width = `${p.percent || 0}%`;
    txt.textContent = `${(p.percent || 0).toFixed(0)}%`;
    btn.textContent = p.isPaused ? '▶' : '⏸';
    btn.dataset.paused = p.isPaused ? '1' : '0';
  }

  async openCameraModal() {
    const st = await (await fetch('/api/camera/status')).json();
    document.getElementById('qrCodeImg').src = `/api/camera/qrcode?t=${Date.now()}`;
    document.getElementById('cameraUrlBox').textContent = st.mobileCameraUrl;
    document.getElementById('cameraModal').classList.remove('hidden');
  }

  async loadSettings() {
    const s = await (await fetch('/api/settings')).json();
    document.getElementById('aiModelBadge').textContent = s.gemini?.modelId || 'gemini-3.5-flash-lite';
    document.getElementById('chkSpeakReplies').checked = !!s.gemini?.voiceAutoSpeakReplies;
    this.canvas2d.cameraOpacity = s.cameraCalibration?.overlayOpacity ?? 0.45;
    await this.copilot.loadUsage();
  }

  async openSettingsModal() {
    const s = await (await fetch('/api/settings')).json();
    document.getElementById('setGeminiKey').value = '';
    document.getElementById('setGeminiKey').placeholder = s.gemini.hasApiKey ? '•••••••• (chave salva; digite para trocar)' : 'AIza...';
    document.getElementById('testKeyResult').textContent = s.gemini.hasApiKey ? 'Chave configurada.' : 'Nenhuma chave configurada.';

    await this.loadGeminiModels(s.gemini.modelId, s.gemini.plannerModelId, s.gemini.executorModelId);

    document.getElementById('setThinkingLevel').value = String(s.gemini.thinkingLevel ?? 1);
    const dualChk = document.getElementById('setDualOrch');
    dualChk.checked = !!s.gemini.enableDualModelOrchestration;
    document.getElementById('setPlannerThinking').value = String(s.gemini.plannerThinkingLevel ?? 2);
    document.getElementById('setExecutorThinking').value = String(s.gemini.executorThinkingLevel ?? 1);
    const syncDualVis = () => document.getElementById('setDualGrid').classList.toggle('hidden', !dualChk.checked);
    dualChk.onchange = syncDualVis;
    syncDualVis();

    const m = s.machine;
    document.getElementById('setMachineName').value = m.machineName;
    document.getElementById('setLaserType').value = String(m.laserType);
    document.getElementById('setOpticalWatts').value = m.opticalPowerWatts;
    document.getElementById('setFirmware').value = String(m.firmware);
    document.getElementById('setBedWidth').value = m.bedWidthMm;
    document.getElementById('setBedHeight').value = m.bedHeightMm;
    document.getElementById('setMaxPwm').value = m.maxPwm;
    document.getElementById('setMaxSpeed').value = m.maxSpeedMmMin;
    document.getElementById('setAirAssist').checked = !!m.hasAirAssist;

    document.getElementById('settingsModal').classList.remove('hidden');
  }

  async loadGeminiModels(selectedId = null, plannerId = null, executorId = null) {
    const sel = document.getElementById('setGeminiModel');
    const plannerSel = document.getElementById('setPlannerModel');
    const executorSel = document.getElementById('setExecutorModel');
    const typedKey = document.getElementById('setGeminiKey')?.value?.trim() || null;
    const current = selectedId || sel.value || 'gemini-3.5-flash-lite';
    const resp = await fetch('/api/ai/models', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ apiKey: typedKey })
    });
    const data = await resp.json();
    const models = data.models || [];
    const hasCurrent = models.some((m) => m.id === current);
    const activeId = (!hasCurrent && models.length > 0) ? models[0].id : current;
    const renderOpts = (targetId) => models.map((m) => `<option value="${m.id}" ${m.id === targetId ? 'selected' : ''}>${m.displayName || m.id}</option>`).join('');
    sel.innerHTML = renderOpts(activeId);
    if (plannerSel) {
      const targetP = plannerId || plannerSel.value || activeId;
      plannerSel.innerHTML = renderOpts(models.some((m) => m.id === targetP) ? targetP : activeId);
    }
    if (executorSel) {
      const targetE = executorId || executorSel.value || activeId;
      executorSel.innerHTML = renderOpts(models.some((m) => m.id === targetE) ? targetE : activeId);
    }
    this.copilot.setAvailableModels(models);
    if (data.warning) {
      document.getElementById('testKeyResult').textContent = `⚠ ${data.warning}`;
    }
    return data;
  }

  async testGeminiKey() {
    const resEl = document.getElementById('testKeyResult');
    resEl.textContent = 'Listando modelos e testando conexão com Gemini...';
    const modelsData = await this.loadGeminiModels();
    if (modelsData?.warning) return;
    const r = await fetch('/api/ai/test-key', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        apiKey: document.getElementById('setGeminiKey').value,
        modelId: document.getElementById('setGeminiModel').value
      })
    });
    const data = await r.json();
    resEl.textContent = data.ok ? `✓ Conectado (${document.getElementById('setGeminiModel').value})! Resposta: ${data.reply}` : `✕ ${data.error}`;
  }

  async saveSettings() {
    const payload = {
      geminiApiKey: document.getElementById('setGeminiKey').value || null,
      geminiModelId: document.getElementById('setGeminiModel').value,
      thinkingLevel: Number(document.getElementById('setThinkingLevel').value),
      enableDualModelOrchestration: document.getElementById('setDualOrch').checked,
      plannerModelId: document.getElementById('setPlannerModel').value,
      executorModelId: document.getElementById('setExecutorModel').value,
      plannerThinkingLevel: Number(document.getElementById('setPlannerThinking').value),
      executorThinkingLevel: Number(document.getElementById('setExecutorThinking').value),
      voiceAutoSpeakReplies: document.getElementById('chkSpeakReplies').checked,
      machine: {
        machineName: document.getElementById('setMachineName').value,
        laserType: Number(document.getElementById('setLaserType').value),
        opticalPowerWatts: Number(document.getElementById('setOpticalWatts').value),
        firmware: Number(document.getElementById('setFirmware').value),
        bedWidthMm: Number(document.getElementById('setBedWidth').value),
        bedHeightMm: Number(document.getElementById('setBedHeight').value),
        maxPwm: Number(document.getElementById('setMaxPwm').value),
        maxSpeedMmMin: Number(document.getElementById('setMaxSpeed').value),
        hasAirAssist: document.getElementById('setAirAssist').checked,
        enforceBedLimits: true
      }
    };
    await fetch('/api/settings', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
    document.getElementById('settingsModal').classList.add('hidden');
    await this.loadSettings();
    await this.refreshWorkspace();
  }
}

window.addEventListener('DOMContentLoaded', () => {
  window.laserIa = new LaserIaApp();
});
