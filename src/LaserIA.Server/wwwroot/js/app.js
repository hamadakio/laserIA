import { Canvas2DRenderer } from './canvas2d.js?v=20261221e';
import { Canvas3DRenderer } from './canvas3d.js?v=20261221e';
import { AiCopilot } from './ai-copilot.js?v=20261221e';
import { ManualDock } from './manual-dock.js?v=20261221e';
import { AdvancedStudioUI } from './advanced-ui.js?v=20261221e';
import { WorkbenchVoiceController } from './workbench-voice.js?v=20261221e';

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
    this.advancedUi = new AdvancedStudioUI(this);
    this.voice = new WorkbenchVoiceController(this);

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
    document.getElementById('chkShowJigOverlay').onchange = (e) => { this.canvas2d.showJigOverlay = e.target.checked; this.canvas2d.render(); };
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
    document.getElementById('btnSaveProject').onclick = () => { window.location.href = '/api/workspace/project/export'; };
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
    document.getElementById('btnOpenMonitorModal').onclick = () => this.openMonitorModal();
    document.getElementById('btnOpenMonitorFromSettings').onclick = () => {
      document.getElementById('settingsModal').classList.add('hidden');
      this.openMonitorModal();
    };
    document.getElementById('btnCopyMonitorUrl').onclick = async () => {
      const url = document.getElementById('monitorUrlBox').textContent;
      try { await navigator.clipboard.writeText(url); } catch { }
      document.getElementById('btnCopyMonitorUrl').textContent = '✓ Copiado!';
      setTimeout(() => { document.getElementById('btnCopyMonitorUrl').textContent = '📋 Copiar Endereço'; }, 1800);
    };
    document.getElementById('btnOpenSettingsModal').onclick = () => this.openSettingsModal();
    document.getElementById('btnSaveSettings').onclick = () => this.saveSettings();
    document.getElementById('btnTestGeminiKey').onclick = () => this.testGeminiKey();
    document.getElementById('btnRefreshModels').onclick = () => this.loadGeminiModels();
    document.getElementById('setGeminiKey').addEventListener('change', () => {
      if (document.getElementById('setGeminiKey').value.trim()) this.loadGeminiModels();
    });

    // Settings tabs
    document.querySelectorAll('.modal-tab[data-stab]').forEach((tab) => {
      tab.onclick = () => this._switchSettingsTab(tab.dataset.stab);
    });
    document.getElementById('setAiProvider').onchange = () => this._syncProviderSections();
    document.getElementById('btnPresetOllama').onclick = () => {
      document.getElementById('setAiProvider').value = '1';
      document.getElementById('setLocalEndpoint').value = 'http://127.0.0.1:11434';
      this._syncProviderSections();
      this.loadLocalModels();
    };
    document.getElementById('btnPresetLmStudio').onclick = () => {
      document.getElementById('setAiProvider').value = '2';
      document.getElementById('setLocalEndpoint').value = 'http://127.0.0.1:1234/v1';
      this._syncProviderSections();
      this.loadLocalModels();
    };
    document.getElementById('btnRefreshLocalModels').onclick = () => this.loadLocalModels();
    document.getElementById('btnTestLocalModel').onclick = () => this.testLocalModel();
    document.getElementById('setLocalModelSelect').onchange = (e) => {
      if (e.target.value) document.getElementById('setLocalModelInput').value = e.target.value;
    };
    document.getElementById('btnRefreshGuidePreview').onclick = () => this.refreshGuidePreview();
    document.getElementById('setGuideProfile').onchange = () => this.refreshGuidePreview();
    document.getElementById('setIncludeGuide').onchange = () => this.refreshGuidePreview();
    document.getElementById('setAutoManifest').onchange = () => this.refreshGuidePreview();
    document.getElementById('setNotifProvider').onchange = () => this._syncNotificationSections();
    document.getElementById('btnTestNotification').onclick = () => this.testNotification();
  }

  _switchSettingsTab(tabName) {
    document.querySelectorAll('.modal-tab[data-stab]').forEach((b) =>
      b.classList.toggle('active', b.dataset.stab === tabName));
    document.querySelectorAll('.settings-tab-pane[data-spane]').forEach((p) =>
      p.classList.toggle('hidden', p.dataset.spane !== tabName));
    if (tabName === 'guide') this.refreshGuidePreview();
  }

  _syncProviderSections() {
    const provider = Number(document.getElementById('setAiProvider').value);
    const isGemini = provider === 0;
    document.getElementById('setGeminiSection').classList.toggle('hidden', !isGemini);
    document.getElementById('setLocalSection').classList.toggle('hidden', isGemini);
    const ep = document.getElementById('setLocalEndpoint');
    if (provider === 1 && !ep.value.trim()) ep.value = 'http://127.0.0.1:11434';
    if (provider === 2 && !ep.value.trim()) ep.value = 'http://127.0.0.1:1234/v1';
  }

  _syncNotificationSections() {
    const p = document.getElementById('setNotifProvider').value;
    document.getElementById('notifNtfyGroup').classList.toggle('hidden', p !== 'Ntfy');
    document.getElementById('notifTelegramGroup').classList.toggle('hidden', p !== 'Telegram');
    document.getElementById('notifWebhookGroup').classList.toggle('hidden', p !== 'Webhook');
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
      const c = data.costEstimate;
      const costStr = c && c.durationMinutes >= 0
        ? ` • ~${this._fmtMinutes(c.durationMinutes)} • Est. ${c.currencySymbol} ${Number(c.totalCost || 0).toFixed(2).replace('.', ',')}`
        : '';
      meta.textContent = `${s.jobName} • ${b.width.toFixed(1)}×${b.height.toFixed(1)}mm (${(b.width / 10).toFixed(2)}×${(b.height / 10).toFixed(2)}cm) @ X${b.minX.toFixed(1)} Y${b.minY.toFixed(1)} • ${s.lineCount} linhas${s.cutAround?.enabled ? ` • +CutAround (${s.cutAround.marginMm}mm)` : ''}${costStr}`;
    } else {
      meta.textContent = 'Mesa vazia — arraste foto, SVG, DXF ou G-code, ou peça à IA →';
    }
    this._syncTransformInputs();
    if (this.canvas2d.innerCutMode === 'select') this.loadInnerCutCandidates();
  }

  _fmtMinutes(min) {
    const totalSec = Math.max(0, Math.round(Number(min || 0) * 60));
    const m = Math.floor(totalSec / 60);
    const s = totalSec % 60;
    return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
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
      else if (msg.type === 'sentinel_alert') this.advancedUi.showSentinelAlert(msg.payload || {});
      else if (msg.type === 'manual_focus_required') this.advancedUi.showManualFocusPrompt(msg.payload || {});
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

  async openMonitorModal() {
    const st = await (await fetch('/api/monitor/status')).json();
    document.getElementById('monitorQrImg').src = `/api/monitor/qrcode?t=${Date.now()}`;
    document.getElementById('monitorUrlBox').textContent = st.monitorUrl;
    document.getElementById('monitorOpenLink').href = st.monitorUrl;
    document.getElementById('monitorModal').classList.remove('hidden');
  }

  async loadSettings() {
    const s = await (await fetch('/api/settings')).json();
    const g = s.gemini || {};
    const provider = Number(g.provider || 0);
    const activeModel = g.activeModelId || g.modelId || 'gemini-3.5-flash-lite';
    document.getElementById('aiModelBadge').textContent =
      provider === 1 ? `Ollama • ${activeModel}`
        : provider === 2 ? `Local • ${activeModel}`
          : activeModel;
    document.getElementById('chkSpeakReplies').checked = !!g.voiceAutoSpeakReplies;
    this.canvas2d.cameraOpacity = s.cameraCalibration?.overlayOpacity ?? 0.45;
    await this.copilot.loadUsage();
  }

  async openSettingsModal() {
    const s = await (await fetch('/api/settings')).json();
    const g = s.gemini || {};
    const provider = Number(g.provider || 0);
    document.getElementById('setAiProvider').value = String(provider);
    document.getElementById('setGeminiKey').value = '';
    document.getElementById('setGeminiKey').placeholder = g.hasApiKey ? '•••••••• (chave salva; digite para trocar)' : 'AIza...';
    document.getElementById('setLocalEndpoint').value = g.localEndpointUrl || (provider === 2 ? 'http://127.0.0.1:1234/v1' : 'http://127.0.0.1:11434');
    document.getElementById('setLocalApiKey').value = '';
    document.getElementById('setLocalApiKey').placeholder = g.hasLocalApiKey ? '•••••••• (salva)' : 'Opcional (LM Studio/Groq)';
    document.getElementById('setLocalModelInput').value = g.localModelId || 'qwen2.5:7b';
    document.getElementById('setLocalContext').value = String(g.localContextLength || 8192);
    document.getElementById('setLocalTools').checked = g.localModelSupportsTools !== false;
    document.getElementById('setLocalVision').checked = !!g.localModelSupportsVision;

    document.getElementById('setIncludeGuide').checked = g.includeProgramGuide !== false;
    document.getElementById('setGuideProfile').value = g.programGuideProfile || 'Complete';
    document.getElementById('setAutoManifest').checked = g.autoGenerateCapabilityManifest !== false;
    document.getElementById('setCustomInstructions').value = g.customSystemInstructions || '';

    document.getElementById('testKeyResult').textContent = provider === 0
      ? (g.hasApiKey ? 'Chave Gemini configurada.' : 'Nenhuma chave configurada.')
      : `Provedor local configurado: ${g.localModelId || 'qwen2.5:7b'}`;

    this._syncProviderSections();
    await this.loadGeminiModels(g.modelId, g.plannerModelId, g.executorModelId);
    if (provider !== 0) await this.loadLocalModels(g.localModelId);

    document.getElementById('setThinkingLevel').value = String(g.thinkingLevel ?? 1);
    const dualChk = document.getElementById('setDualOrch');
    dualChk.checked = !!g.enableDualModelOrchestration;
    document.getElementById('setPlannerThinking').value = String(g.plannerThinkingLevel ?? 2);
    document.getElementById('setExecutorThinking').value = String(g.executorThinkingLevel ?? 1);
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
    document.getElementById('setReturnOrigin').checked = m.returnToOriginOnJobComplete !== false;
    document.getElementById('setReturnX').value = m.returnOriginXMm ?? 0;
    document.getElementById('setReturnY').value = m.returnOriginYMm ?? 0;
    document.getElementById('setCurrency').value = m.currencySymbol || 'R$';
    document.getElementById('setElecKwh').value = m.electricityCostPerKwh ?? 0.95;
    document.getElementById('setPowerDrawW').value = m.machinePowerDrawWatts ?? 120;
    document.getElementById('setMatM2').value = m.materialCostPerM2 ?? 45;
    document.getElementById('setHourlyRate').value = m.machineHourlyRate ?? 0;

    const n = s.notifications || {};
    document.getElementById('setNotifEnabled').checked = !!n.enableExternalNotifications;
    document.getElementById('setNotifProvider').value = n.provider || 'Ntfy';
    document.getElementById('setNotifMilestone').value = String(n.notifyMilestonePct || 0);
    document.getElementById('setNtfyUrl').value = n.ntfyServerUrl || 'https://ntfy.sh';
    document.getElementById('setNtfyTopic').value = n.ntfyTopic || '';
    document.getElementById('setTgToken').value = '';
    document.getElementById('setTgToken').placeholder = n.hasTelegramBotToken ? '•••••••• (salvo)' : '123456:ABC...';
    document.getElementById('setTgChatId').value = n.telegramChatId || '';
    document.getElementById('setWebhookUrl').value = n.webhookUrl || '';
    document.getElementById('setNotifComplete').checked = n.notifyOnComplete !== false;
    document.getElementById('setNotifAlarm').checked = n.notifyOnAlarm !== false;
    document.getElementById('setRemotePin').value = '';
    document.getElementById('setRemotePin').placeholder = n.hasRemotePin ? '•••• (PIN salvo; deixe vazio para manter)' : 'Deixe vazio para sem PIN (ex: 1234)';
    document.getElementById('notifTestResult').textContent = '';
    this._syncNotificationSections();

    this._switchSettingsTab('ai');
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
      body: JSON.stringify({ apiKey: typedKey, provider: 0 })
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
    if (data.warning && Number(document.getElementById('setAiProvider').value) === 0) {
      document.getElementById('testKeyResult').textContent = `⚠ ${data.warning}`;
    }
    return data;
  }

  async loadLocalModels(selectedId = null) {
    const sel = document.getElementById('setLocalModelSelect');
    const inp = document.getElementById('setLocalModelInput');
    const resEl = document.getElementById('testKeyResult');
    const provider = Number(document.getElementById('setAiProvider').value);
    const endpoint = document.getElementById('setLocalEndpoint').value.trim();
    const localKey = document.getElementById('setLocalApiKey').value.trim() || null;

    resEl.textContent = 'Buscando modelos no servidor local...';
    const resp = await fetch('/api/ai/models', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ provider, localEndpointUrl: endpoint, localApiKey: localKey })
    });
    const data = await resp.json();
    const models = data.models || [];
    const current = selectedId || inp.value.trim() || '';
    if (models.length > 0) {
      sel.innerHTML = models.map((m) => `<option value="${m.id}" ${m.id === current ? 'selected' : ''}>${m.displayName || m.id}</option>`).join('');
      if (!inp.value.trim()) inp.value = models[0].id;
      resEl.textContent = `✓ ${models.length} modelo(s) encontrado(s) no servidor local.`;
      this.copilot.setAvailableModels(models);
    } else {
      sel.innerHTML = '<option value="">Nenhum modelo listado</option>';
      resEl.textContent = data.warning ? `⚠ ${data.warning}` : 'Nenhum modelo retornado pelo servidor local.';
    }
  }

  async testLocalModel() {
    const resEl = document.getElementById('testKeyResult');
    const provider = Number(document.getElementById('setAiProvider').value);
    const endpoint = document.getElementById('setLocalEndpoint').value.trim();
    const localKey = document.getElementById('setLocalApiKey').value.trim() || null;
    const modelId = document.getElementById('setLocalModelInput').value.trim() || document.getElementById('setLocalModelSelect').value;

    resEl.textContent = `Testando conexão com ${modelId}...`;
    const r = await fetch('/api/ai/test-key', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ provider, localEndpointUrl: endpoint, localApiKey: localKey, modelId })
    });
    const data = await r.json();
    resEl.textContent = data.ok ? `✓ Conectado (${modelId})! Resposta: ${data.reply}` : `✕ ${data.error}`;
  }

  async refreshGuidePreview() {
    const profile = document.getElementById('setGuideProfile').value;
    const includeGuide = document.getElementById('setIncludeGuide').checked;
    const autoManifest = document.getElementById('setAutoManifest').checked;
    const custom = document.getElementById('setCustomInstructions').value || '';
    const qs = new URLSearchParams({
      profile,
      includeGuide: String(includeGuide),
      autoManifest: String(autoManifest),
      custom
    });
    const r = await fetch(`/api/ai/system-guide?${qs.toString()}`);
    if (r.ok) {
      const data = await r.json();
      document.getElementById('guidePreviewBox').textContent = data.guideText || '(Guia desativado — nenhuma instrução adicional enviada)';
      document.getElementById('guideTokenBadge').textContent = `~${data.estimatedTokens} tok • ${data.toolCount} tools`;
    }
  }

  async testNotification() {
    const resEl = document.getElementById('notifTestResult');
    resEl.textContent = 'Salvando e enviando teste...';
    await this.saveSettings(false);
    const r = await fetch('/api/notifications/test', { method: 'POST' });
    const d = await r.json();
    resEl.textContent = r.ok && d.ok ? `✓ ${d.message}` : `✕ ${d.error || 'Falha ao enviar teste.'}`;
  }

  async testGeminiKey() {
    const resEl = document.getElementById('testKeyResult');
    resEl.textContent = 'Listando modelos e testando conexão com Gemini...';
    const modelsData = await this.loadGeminiModels();
    if (modelsData?.warning) return;
    const r = await fetch('/api/ai/test-key', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        provider: 0,
        apiKey: document.getElementById('setGeminiKey').value,
        modelId: document.getElementById('setGeminiModel').value
      })
    });
    const data = await r.json();
    resEl.textContent = data.ok ? `✓ Conectado (${document.getElementById('setGeminiModel').value})! Resposta: ${data.reply}` : `✕ ${data.error}`;
  }

  async saveSettings(closeModal = true) {
    const localModel = document.getElementById('setLocalModelInput').value.trim() || document.getElementById('setLocalModelSelect').value || 'qwen2.5:7b';
    const payload = {
      provider: Number(document.getElementById('setAiProvider').value),
      geminiApiKey: document.getElementById('setGeminiKey').value || null,
      geminiModelId: document.getElementById('setGeminiModel').value,
      localEndpointUrl: document.getElementById('setLocalEndpoint').value.trim(),
      localModelId: localModel,
      localApiKey: document.getElementById('setLocalApiKey').value || null,
      localModelSupportsTools: document.getElementById('setLocalTools').checked,
      localModelSupportsVision: document.getElementById('setLocalVision').checked,
      localContextLength: Number(document.getElementById('setLocalContext').value) || 8192,
      includeProgramGuide: document.getElementById('setIncludeGuide').checked,
      programGuideProfile: document.getElementById('setGuideProfile').value,
      autoGenerateCapabilityManifest: document.getElementById('setAutoManifest').checked,
      customSystemInstructions: document.getElementById('setCustomInstructions').value || '',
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
        enforceBedLimits: true,
        returnToOriginOnJobComplete: document.getElementById('setReturnOrigin').checked,
        returnOriginXMm: Number(document.getElementById('setReturnX').value) || 0,
        returnOriginYMm: Number(document.getElementById('setReturnY').value) || 0,
        currencySymbol: document.getElementById('setCurrency').value.trim() || 'R$',
        electricityCostPerKwh: Number(document.getElementById('setElecKwh').value) || 0,
        machinePowerDrawWatts: Number(document.getElementById('setPowerDrawW').value) || 120,
        materialCostPerM2: Number(document.getElementById('setMatM2').value) || 0,
        machineHourlyRate: Number(document.getElementById('setHourlyRate').value) || 0
      },
      notifications: {
        enableExternalNotifications: document.getElementById('setNotifEnabled').checked,
        provider: document.getElementById('setNotifProvider').value,
        ntfyServerUrl: document.getElementById('setNtfyUrl').value.trim(),
        ntfyTopic: document.getElementById('setNtfyTopic').value.trim(),
        telegramBotToken: document.getElementById('setTgToken').value || null,
        telegramChatId: document.getElementById('setTgChatId').value.trim(),
        webhookUrl: document.getElementById('setWebhookUrl').value.trim(),
        notifyOnComplete: document.getElementById('setNotifComplete').checked,
        notifyOnAlarm: document.getElementById('setNotifAlarm').checked,
        notifyMilestonePct: Number(document.getElementById('setNotifMilestone').value) || 0,
        remoteControlPin: document.getElementById('setRemotePin').value.trim() || null
      }
    };
    await fetch('/api/settings', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
    if (closeModal) document.getElementById('settingsModal').classList.add('hidden');
    await this.loadSettings();
    await this.refreshWorkspace();
  }
}

window.addEventListener('DOMContentLoaded', () => {
  window.laserIa = new LaserIaApp();
});
