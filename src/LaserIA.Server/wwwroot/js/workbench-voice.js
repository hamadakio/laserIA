export class WorkbenchVoiceController {
  constructor(app) {
    this.app = app;
    this.active = false;
    this.recognition = null;
    this.btn = null;
    this._bindButton();
  }

  _bindButton() {
    this.btn = document.getElementById('btnWorkbenchVoice');
    if (this.btn) this.btn.onclick = () => this.toggle();
  }

  speak(text) {
    try {
      if (!('speechSynthesis' in window)) return;
      window.speechSynthesis.cancel();
      const u = new SpeechSynthesisUtterance(text);
      u.lang = 'pt-BR';
      u.rate = 1.05;
      window.speechSynthesis.speak(u);
    } catch { }
  }

  toggle() {
    if (this.active) this.stop();
    else this.start();
  }

  start() {
    const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
    if (!SR) {
      this.speak('Reconhecimento de voz não suportado neste navegador.');
      return;
    }

    this.active = true;
    this._updateBtn();
    this.recognition = new SR();
    this.recognition.lang = 'pt-BR';
    this.recognition.continuous = true;
    this.recognition.interimResults = false;

    this.recognition.onresult = async (ev) => {
      const last = ev.results[ev.results.length - 1];
      if (!last || !last.isFinal) return;
      const phrase = String(last[0].transcript || '').trim();
      if (!phrase) return;
      await this.handlePhrase(phrase);
    };

    this.recognition.onend = () => {
      if (this.active) {
        try { this.recognition.start(); } catch { }
      }
    };

    try {
      this.recognition.start();
      this.speak('Modo bancada por voz ativado.');
    } catch {
      this.active = false;
      this._updateBtn();
    }
  }

  stop() {
    this.active = false;
    if (this.recognition) {
      try { this.recognition.onend = null; this.recognition.stop(); } catch { }
      this.recognition = null;
    }
    this._updateBtn();
    this.speak('Modo bancada desativado.');
  }

  _updateBtn() {
    if (!this.btn) return;
    this.btn.textContent = this.active ? '🎙 Voz ATIVA' : '🎙 Bancada Voz';
    this.btn.classList.toggle('btn-emerald', this.active);
    this.btn.classList.toggle('btn-ghost', !this.active);
  }

  async handlePhrase(raw) {
    const low = raw.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');

    // 1. Immediate Emergency Stop
    if (low.includes('parar tudo') || low.includes('emergencia') || low === 'stop' || low === 'pare') {
      await fetch('/api/machine/action/stop', { method: 'POST' });
      this.speak('Parada de emergência acionada.');
      return;
    }

    // 2. Manual Focus confirmation
    if (low.includes('foco ajustado') || low.includes('confirma foco') || low.includes('foco pronto')) {
      await fetch('/api/machine/manual-focus/confirm', { method: 'POST' });
      this.speak('Foco confirmado. Retomando trabalho.');
      return;
    }

    // 3. Vocal confirmation for SafetyGate
    if (this.app.copilot?.pendingActionId) {
      if (low === 'confirmar' || low.includes('sim confirmar') || low === 'pode iniciar') {
        document.getElementById('btnConfirmSafety')?.click();
        this.speak('Ação confirmada.');
        return;
      }
      if (low.includes('cancelar')) {
        document.getElementById('btnCancelSafety')?.click();
        this.speak('Ação cancelada.');
        return;
      }
    }

    // 4. Zero-latency Jog commands ("sobe 2 mm", "desce 5 mm", "direita 10 mm", "esquerda 3 mm")
    const numMatch = low.match(/(\d+(?:[.,]\d+)?)/);
    const dist = numMatch ? Math.min(100, Math.max(0.1, Number(numMatch[1].replace(',', '.')))) : 2.0;
    if (low.includes('sobe') || low.includes('subir')) {
      await this._post('/api/machine/jog', { dx: 0, dy: dist, dz: 0, feed: 2000 });
      this.speak(`Subindo ${dist} milímetros.`);
      return;
    }
    if (low.includes('desce') || low.includes('descer')) {
      await this._post('/api/machine/jog', { dx: 0, dy: -dist, dz: 0, feed: 2000 });
      this.speak(`Descendo ${dist} milímetros.`);
      return;
    }
    if (low.includes('direita')) {
      await this._post('/api/machine/jog', { dx: dist, dy: 0, dz: 0, feed: 2000 });
      this.speak(`Direita ${dist} milímetros.`);
      return;
    }
    if (low.includes('esquerda')) {
      await this._post('/api/machine/jog', { dx: -dist, dy: 0, dz: 0, feed: 2000 });
      this.speak(`Esquerda ${dist} milímetros.`);
      return;
    }

    // 5. Origin, Home, Framing, Pause/Resume & Overrides
    if (low.includes('marca') && low.includes('origem') || low.includes('zerar origem')) {
      await fetch('/api/machine/action/origin', { method: 'POST' });
      this.speak('Origem marcada aqui.');
      return;
    }
    if (low.includes('vai pra origem') || low.includes('voltar para origem')) {
      await fetch('/api/machine/action/goorigin', { method: 'POST' });
      this.speak('Indo para a origem.');
      return;
    }
    if (low.includes('framing') && low.includes('contorno')) {
      await fetch('/api/machine/action/framing-contour', { method: 'POST' });
      this.speak('Iniciando framing de contorno.');
      return;
    }
    if (low.includes('framing')) {
      await fetch('/api/machine/action/framing-box', { method: 'POST' });
      this.speak('Iniciando framing.');
      return;
    }
    if (low.includes('pausar') || low.includes('pausa')) {
      await fetch('/api/machine/action/pause', { method: 'POST' });
      this.speak('Trabalho pausado.');
      return;
    }
    if (low.includes('retomar') || low.includes('continuar')) {
      await fetch('/api/machine/action/resume', { method: 'POST' });
      this.speak('Retomando trabalho.');
      return;
    }
    if (low.includes('baixa') && low.includes('velocidade') || low.includes('velocidade menos')) {
      await this._post('/api/machine/override', { target: 'feed', delta: -10 });
      this.speak('Velocidade reduzida em 10 por cento.');
      return;
    }
    if (low.includes('aumenta') && low.includes('velocidade') || low.includes('velocidade mais')) {
      await this._post('/api/machine/override', { target: 'feed', delta: 10 });
      this.speak('Velocidade aumentada em 10 por cento.');
      return;
    }

    // 6. Fallback: send complex instruction to AI Copilot
    if (this.app.copilot?.inputEl) {
      this.app.copilot.inputEl.value = raw;
      document.getElementById('btnSendChat')?.click();
    }
  }

  async _post(url, body) {
    try {
      await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    } catch { }
  }
}
