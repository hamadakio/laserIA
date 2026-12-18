import { Canvas2DRenderer } from './canvas2d.js';
import { Canvas3DRenderer } from './canvas3d.js';
import { AiCopilot } from './ai-copilot.js';
import { ManualDock } from './manual-dock.js';

class LaserIaApp {
  constructor() {
    this.workspaceState = null;
    this.canvas2dEl = document.getElementById('canvas2d');
    this.canvas3dEl = document.getElementById('canvas3d');

    this.canvas2d = new Canvas2DRenderer(this.canvas2dEl, (dx, dy) => this.moveJobBy(dx, dy));
    this.canvas3d = new Canvas3DRenderer(this.canvas3dEl);
    this.copilot = new AiCopilot(() => this.refreshWorkspace());
    this.dock = new ManualDock(this);

    this._bindTopbarAndViewport();
    this._connectWebSocket();
    this.loadSettings();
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

    document.getElementById('btnQuickFraming').onclick = () => fetch('/api/machine/action/framing', { method: 'POST' });
    document.getElementById('btnQuickStart').onclick = () => {
      this.canvas2d.clearTrail();
      fetch('/api/machine/action/start', { method: 'POST' });
    };
    document.getElementById('btnExportGCode').onclick = () => { window.location.href = '/api/workspace/export-gcode'; };

    document.getElementById('btnEmergencyStop').onclick = () => fetch('/api/machine/action/stop', { method: 'POST' });
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') fetch('/api/machine/action/stop', { method: 'POST' });
    });

    document.getElementById('btnQuickEmulator').onclick = async () => {
      await fetch('/api/machine/connect', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ mode: 'emulator', portOrHost: 'EMULATOR', baudRate: 115200 })
      });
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
      this.copilot.appendMessage('assistant', `Arquivo **${file.name}** carregado na mesa! Diga em que material deseja gravar/cortar ou ajuste manualmente no menu à esquerda.`);
    }
  }

  async moveJobBy(dx, dy) {
    await this.transformJob({ translateDx: dx, translateDy: dy });
  }

  async transformJob(payload) {
    await fetch('/api/workspace/transform', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    await this.refreshWorkspace();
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
      meta.textContent = `${s.jobName} • ${b.width.toFixed(1)}×${b.height.toFixed(1)}mm @ X${b.minX.toFixed(1)} Y${b.minY.toFixed(1)} • ${s.lineCount} linhas${s.cutAround?.enabled ? ' • +CutAround' : ''}`;
    } else {
      meta.textContent = 'Mesa vazia — arraste foto, SVG, DXF ou G-code, ou peça à IA →';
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

  _updateTelemetry(t) {
    const dot = document.getElementById('connDot');
    const lbl = document.getElementById('connLabel');
    const coords = document.getElementById('coordsLabel');

    dot.className = 'dot ' + (!t.isConnected ? 'offline' : t.rawState?.startsWith('Alarm') ? 'alarm' : t.rawState === 'Run' ? 'run' : 'online');
    lbl.textContent = t.isConnected ? t.rawState : 'Desconectado';
    coords.textContent = `X:${Number(t.workX).toFixed(1)} Y:${Number(t.workY).toFixed(1)} Z:${Number(t.workZ).toFixed(1)}`;
    this.canvas2d.setLaserPosition(t.workX, t.workY, t.rawState === 'Run');
    this.canvas3d.setLaserPosition(t.workX, t.workY, t.workZ);
  }

  _updateProgress(p) {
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
  }

  async openSettingsModal() {
    const s = await (await fetch('/api/settings')).json();
    document.getElementById('setGeminiKey').value = '';
    document.getElementById('setGeminiKey').placeholder = s.gemini.hasApiKey ? '•••••••• (chave salva; digite para trocar)' : 'AIza...';
    document.getElementById('testKeyResult').textContent = s.gemini.hasApiKey ? 'Chave configurada.' : 'Nenhuma chave configurada.';

    await this.loadGeminiModels(s.gemini.modelId);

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

  async loadGeminiModels(selectedId = null) {
    const sel = document.getElementById('setGeminiModel');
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
    sel.innerHTML = models.map((m) => `<option value="${m.id}" ${m.id === activeId ? 'selected' : ''}>${m.displayName || m.id}</option>`).join('');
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
