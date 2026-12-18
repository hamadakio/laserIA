export class AiCopilot {
  constructor(onWorkspaceMaybeChanged) {
    this.onWorkspaceMaybeChanged = onWorkspaceMaybeChanged;
    this.messagesEl = document.getElementById('chatMessages');
    this.inputEl = document.getElementById('chatInput');
    this.sendBtn = document.getElementById('btnSendChat');
    this.voiceBtn = document.getElementById('btnVoiceMic');
    this.attachCamChk = document.getElementById('chkAttachCamera');
    this.speakChk = document.getElementById('chkSpeakReplies');

    this.safetyCard = document.getElementById('safetyCard');
    this.safetyTitle = document.getElementById('safetyTitle');
    this.safetySummary = document.getElementById('safetySummary');
    this.safetyWarnings = document.getElementById('safetyWarnings');
    this.pendingActionId = null;

    this.isSending = false;
    this.mediaRecorder = null;
    this.audioChunks = [];
    this.speechRec = null;

    this._bindEvents();
  }

  _bindEvents() {
    this.sendBtn.onclick = () => this.sendText(this.inputEl.value);
    this.inputEl.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && !e.shiftKey) {
        e.preventDefault();
        this.sendText(this.inputEl.value);
      }
    });

    document.getElementById('btnResetChat').onclick = async () => {
      await fetch('/api/ai/reset', { method: 'POST' });
      this.messagesEl.innerHTML = '';
      this.hideSafetyCard();
      this.appendMessage('assistant', 'Conversa reiniciada. Como posso ajudar no seu próximo projeto a laser?');
    };

    document.querySelectorAll('#aiSuggestions .chip').forEach((btn) => {
      btn.onclick = () => this.sendText(btn.dataset.prompt || '');
    });

    document.getElementById('btnSafetyConfirm').onclick = async () => {
      if (!this.pendingActionId) return;
      const id = this.pendingActionId;
      this.hideSafetyCard();
      const resp = await fetch(`/api/ai/confirm/${encodeURIComponent(id)}`, { method: 'POST' });
      const res = await resp.json();
      this.appendMessage('assistant', res.message || (res.success ? 'Ação executada.' : 'Falha ao executar.'));
    };

    document.getElementById('btnSafetyCancel').onclick = async () => {
      this.hideSafetyCard();
      await fetch('/api/ai/cancel', { method: 'POST' });
      this.appendMessage('assistant', 'Ação física cancelada. O trabalho continua apenas no preview.');
    };

    this.voiceBtn.onclick = () => this.toggleVoice();
  }

  async sendText(rawText) {
    const text = (rawText || '').trim();
    if (!text || this.isSending) return;
    this.inputEl.value = '';
    this.appendMessage('user', text);
    await this._streamToAgent({ message: text, includeCamera: this.attachCamChk.checked });
  }

  async sendAudioBlob(blob) {
    if (this.isSending) return;
    this.appendMessage('user', '🎤 [Comando de voz enviado ao Gemini]');
    const fd = new FormData();
    fd.append('audio', blob, 'voice.webm');
    fd.append('includeCamera', String(this.attachCamChk.checked));
    await this._streamToAgent(null, fd);
  }

  async _streamToAgent(jsonBody, formData = null) {
    this.isSending = true;
    this.sendBtn.disabled = true;
    const bubble = this.appendMessage('assistant', '...');
    let accText = '';

    try {
      const resp = await fetch('/api/ai/chat-stream', formData
        ? { method: 'POST', body: formData }
        : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(jsonBody) });

      const reader = resp.body.getReader();
      const decoder = new TextDecoder();
      let buf = '';

      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        buf += decoder.decode(value, { stream: true });
        const chunks = buf.split('\n\n');
        buf = chunks.pop() || '';

        for (const chunk of chunks) {
          const line = chunk.trim();
          if (!line.startsWith('data:')) continue;
          const ev = JSON.parse(line.slice(5).trim());

          if (ev.type === 'TextDelta' && ev.text) {
            accText += ev.text;
            bubble.innerHTML = renderSimpleMarkdown(accText);
            this._scrollBottom();
          } else if (ev.type === 'ToolCompleted' && ev.text) {
            this.appendToolPill(`🛠 ${ev.text}`);
            if (this.onWorkspaceMaybeChanged) this.onWorkspaceMaybeChanged();
          } else if (ev.type === 'SafetyConfirmationRequired' && ev.pendingAction) {
            this.showSafetyCard(ev.pendingAction);
          } else if (ev.type === 'Error') {
            accText += `\n\n❌ **Erro:** ${ev.text}`;
            bubble.innerHTML = renderSimpleMarkdown(accText);
          }
        }
      }

      if (!accText.trim()) {
        bubble.innerHTML = '<span class="muted">Ação concluída.</span>';
      } else if (this.speakChk.checked && 'speechSynthesis' in window) {
        const utter = new SpeechSynthesisUtterance(accText.replace(/[*_`#]/g, ''));
        utter.lang = 'pt-BR';
        window.speechSynthesis.cancel();
        window.speechSynthesis.speak(utter);
      }
    } catch (err) {
      bubble.innerHTML = `❌ Falha na comunicação: ${escapeHtml(err.message)}`;
    } finally {
      this.isSending = false;
      this.sendBtn.disabled = false;
      this._scrollBottom();
    }
  }

  toggleVoice() {
    // Prefer MediaRecorder -> Gemini native audio understanding if recording, or Web Speech API
    if (this.mediaRecorder && this.mediaRecorder.state === 'recording') {
      this.mediaRecorder.stop();
      this.voiceBtn.classList.remove('recording');
      this.voiceBtn.textContent = '🎤 Falar';
      return;
    }

    const SpeechRec = window.SpeechRecognition || window.webkitSpeechRecognition;
    if (SpeechRec) {
      if (this.speechRec) {
        this.speechRec.stop();
        this.speechRec = null;
        this.voiceBtn.classList.remove('recording');
        this.voiceBtn.textContent = '🎤 Falar';
        return;
      }
      const rec = new SpeechRec();
      rec.lang = 'pt-BR';
      rec.interimResults = false;
      rec.onresult = (e) => {
        const transcript = e.results[0][0].transcript;
        if (transcript) this.sendText(transcript);
      };
      rec.onerror = () => this._startMediaRecorderAudio();
      rec.onend = () => {
        this.speechRec = null;
        this.voiceBtn.classList.remove('recording');
        this.voiceBtn.textContent = '🎤 Falar';
      };
      this.speechRec = rec;
      this.voiceBtn.classList.add('recording');
      this.voiceBtn.textContent = '⏹ Ouvindo...';
      rec.start();
      return;
    }

    this._startMediaRecorderAudio();
  }

  async _startMediaRecorderAudio() {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      this.audioChunks = [];
      this.mediaRecorder = new MediaRecorder(stream);
      this.mediaRecorder.ondataavailable = (e) => { if (e.data.size > 0) this.audioChunks.push(e.data); };
      this.mediaRecorder.onstop = async () => {
        stream.getTracks().forEach((t) => t.stop());
        const blob = new Blob(this.audioChunks, { type: 'audio/webm' });
        if (blob.size > 500) await this.sendAudioBlob(blob);
      };
      this.voiceBtn.classList.add('recording');
      this.voiceBtn.textContent = '⏹ Parar Áudio';
      this.mediaRecorder.start();
    } catch (e) {
      this.appendMessage('assistant', `Não foi possível acessar o microfone: ${e.message}`);
    }
  }

  showSafetyCard(action) {
    this.pendingActionId = action.id;
    this.safetyTitle.textContent = `⚠️ ${action.title}`;
    this.safetySummary.textContent = action.summary;
    this.safetyWarnings.innerHTML = '';
    (action.warnings || []).forEach((w) => {
      const li = document.createElement('li');
      li.textContent = w;
      this.safetyWarnings.appendChild(li);
    });
    this.safetyCard.classList.remove('hidden');
  }

  hideSafetyCard() {
    this.pendingActionId = null;
    this.safetyCard.classList.add('hidden');
  }

  appendMessage(role, text) {
    const wrap = document.createElement('div');
    wrap.className = `msg ${role}`;
    const bubble = document.createElement('div');
    bubble.className = 'msg-bubble';
    bubble.innerHTML = role === 'user' ? escapeHtml(text) : renderSimpleMarkdown(text);
    wrap.appendChild(bubble);
    this.messagesEl.appendChild(wrap);
    this._scrollBottom();
    return bubble;
  }

  appendToolPill(text) {
    const el = document.createElement('div');
    el.className = 'tool-pill';
    el.textContent = text;
    this.messagesEl.appendChild(el);
    this._scrollBottom();
  }

  _scrollBottom() {
    this.messagesEl.scrollTop = this.messagesEl.scrollHeight;
  }
}

function escapeHtml(s) {
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function renderSimpleMarkdown(text) {
  let h = escapeHtml(text || '');
  h = h.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
  h = h.replace(/`([^`]+)`/g, '<code class="mono">$1</code>');
  h = h.replace(/\n/g, '<br/>');
  return h;
}
