export class AiCopilot {
  constructor(onWorkspaceMaybeChanged) {
    this.onWorkspaceMaybeChanged = onWorkspaceMaybeChanged;
    this.messagesEl = document.getElementById('chatMessages');
    this.inputEl = document.getElementById('chatInput');
    this.sendBtn = document.getElementById('btnSendChat');
    this.voiceBtn = document.getElementById('btnVoiceMic');
    this.voiceLabelEl = this.voiceBtn?.querySelector('.voice-label') || null;
    this.attachCamChk = document.getElementById('chkAttachCamera');
    this.speakChk = document.getElementById('chkSpeakReplies');
    this.statusDot = document.getElementById('aiStatusDot');
    this.usageBar = document.getElementById('aiUsageBar');
    this.usageTotalEl = document.getElementById('aiUsageTotal');
    this.usageReqsEl = document.getElementById('aiUsageReqs');
    this.usageLatencyEl = document.getElementById('aiUsageLatency');
    this.usageInEl = document.getElementById('aiUsageIn');
    this.usageOutEl = document.getElementById('aiUsageOut');
    this.usageCtxEl = document.getElementById('aiUsageCtx');
    this.ctxBarEl = document.getElementById('aiCtxBar');
    this.modelBadgeEl = document.getElementById('aiModelBadge');
    this.usageTierEl = document.getElementById('aiUsageTier');
    this.levelPickerEl = document.getElementById('aiLevelPicker');
    this.dualToggleBtn = document.getElementById('btnToggleDualOrch');
    this.dualPanelEl = document.getElementById('aiDualPanel');
    this.chatPlannerSel = document.getElementById('chatPlannerModel');
    this.chatExecutorSel = document.getElementById('chatExecutorModel');
    this.dualSplitEl = document.getElementById('aiDualSplit');
    this.dualEnabled = false;
    this.availableModels = [];
    this.quickPrompts = [];
    this.suggestionsEl = document.getElementById('aiSuggestions');
    this.qpModal = document.getElementById('quickPromptsModal');
    this.qpListEl = document.getElementById('qpList');
    this.qpFormTitleEl = document.getElementById('qpFormTitle');
    this.qpIdEl = document.getElementById('qpId');
    this.qpTitleEl = document.getElementById('qpTitle');
    this.qpIconEl = document.getElementById('qpIcon');
    this.qpPromptEl = document.getElementById('qpPrompt');
    this.qpMsgEl = document.getElementById('qpMsg');
    this.qpDeleteBtn = document.getElementById('btnQpDelete');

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
    this.loadModels();
    this.loadUsage();
    this.loadQuickPrompts();
  }

  async loadModels() {
    try {
      const resp = await fetch('/api/ai/models');
      if (resp.ok) {
        const data = await resp.json();
        this.setAvailableModels(data.models || []);
      }
    } catch { }
  }

  setAvailableModels(models) {
    this.availableModels = models || [];
    const fill = (sel) => {
      if (!sel || !this.availableModels.length) return;
      const prev = sel.value;
      sel.innerHTML = this.availableModels.map((m) => `<option value="${escapeHtml(m.id)}">${escapeHtml(m.displayName || m.id)}</option>`).join('');
      if (prev && this.availableModels.some((m) => m.id === prev)) sel.value = prev;
    };
    fill(this.chatPlannerSel);
    fill(this.chatExecutorSel);
    if (this.lastStats) this.updateUsage(this.lastStats);
  }

  async updateOrchestration(payload) {
    try {
      const resp = await fetch('/api/ai/orchestration', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      if (resp.ok) {
        const data = await resp.json();
        if (data?.usage) this.updateUsage(data.usage);
      }
    } catch { }
  }

  async loadUsage() {
    try {
      const resp = await fetch('/api/ai/usage');
      if (resp.ok) {
        const stats = await resp.json();
        this.updateUsage(stats);
      }
    } catch { }
  }

  setBusy(isBusy) {
    if (this.statusDot)
      this.statusDot.classList.toggle('busy', !!isBusy);
  }

  updateUsage(stats) {
    if (!stats) return;
    this.lastStats = stats;
    const fmtTok = (n) => {
      const v = Number(n || 0);
      return v >= 1000 ? `${(v / 1000).toFixed(v >= 10000 ? 0 : 1)}k` : `${v}`;
    };
    const fmtLat = (ms) => {
      const v = Number(ms || 0);
      if (v <= 0) return '—';
      return v >= 1000 ? `${(v / 1000).toFixed(1)}s` : `${Math.round(v)}ms`;
    };
    const shortModel = (id) => String(id || '').replace(/^gemini-/i, '');

    this.dualEnabled = !!stats.dualModeEnabled;
    if (this.modelBadgeEl) {
      const provPrefix = stats.provider === 'Ollama' ? 'Ollama • '
        : stats.provider === 'OpenAiCompatible' ? 'Local • ' : '';
      this.modelBadgeEl.textContent = this.dualEnabled
        ? `${provPrefix}${shortModel(stats.plannerModelId)} → ${shortModel(stats.executorModelId)}`
        : `${provPrefix}${stats.modelId || '—'}`;
    }

    if (this.usageTierEl) {
      const tier = stats.usageTier || 'Baixo';
      this.usageTierEl.textContent = tier;
      this.usageTierEl.className = 'usage-tier ' + (
        tier === 'Muito Alto' ? 'tier-very-high' :
        tier === 'Alto' ? 'tier-high' :
        tier === 'Médio' ? 'tier-medium' : 'tier-low'
      );
    }

    const levelMap = { Off: 0, Low: 1, Medium: 2, High: 3 };
    const activeLvl = levelMap[stats.thinkingLevel] ?? (Number(stats.thinkingLevel) || 1);
    if (this.levelPickerEl) {
      this.levelPickerEl.querySelectorAll('.lvl-btn').forEach((btn) => {
        btn.classList.toggle('active', Number(btn.dataset.level) === activeLvl);
      });
    }

    if (this.dualToggleBtn) this.dualToggleBtn.classList.toggle('active', this.dualEnabled);
    if (this.dualPanelEl) this.dualPanelEl.classList.toggle('hidden', !this.dualEnabled);

    const ensureOption = (sel, val) => {
      if (!sel || !val) return;
      if (![...sel.options].some((o) => o.value === val)) {
        const opt = document.createElement('option');
        opt.value = val;
        opt.textContent = val;
        sel.appendChild(opt);
      }
      sel.value = val;
    };
    ensureOption(this.chatPlannerSel, stats.plannerModelId);
    ensureOption(this.chatExecutorSel, stats.executorModelId);

    if (this.dualSplitEl) {
      this.dualSplitEl.textContent =
        `Pensar: ${stats.plannerRequests || 0} req / ${fmtTok(stats.plannerTotalTokens)} tok · ` +
        `Executar: ${stats.executorRequests || 0} req / ${fmtTok(stats.executorTotalTokens)} tok`;
    }

    if (this.usageTotalEl)
      this.usageTotalEl.textContent = `${fmtTok(stats.sessionTotalTokens)} tok`;
    if (this.usageReqsEl)
      this.usageReqsEl.textContent = `${stats.requests || 0} req`;
    if (this.usageLatencyEl)
      this.usageLatencyEl.textContent = fmtLat(stats.lastLatencyMs);
    if (this.usageInEl)
      this.usageInEl.textContent = fmtTok(stats.sessionPromptTokens);
    if (this.usageOutEl)
      this.usageOutEl.textContent = fmtTok(stats.sessionOutputTokens);

    const ctxCount = Number(stats.historyMessageCount || 0);
    const ctxMax = Math.max(1, Number(stats.maxHistoryMessages || 18));
    if (this.usageCtxEl)
      this.usageCtxEl.textContent = `${ctxCount}/${ctxMax}`;
    if (this.ctxBarEl) {
      const pct = Math.min(100, (ctxCount / ctxMax) * 100);
      this.ctxBarEl.style.width = `${pct.toFixed(0)}%`;
      this.ctxBarEl.style.background = pct >= 85
        ? 'linear-gradient(90deg, #f59e0b, #ef4444)'
        : 'linear-gradient(90deg, var(--emerald), var(--accent))';
    }

    if (this.usageBar) {
      const thinkLine = stats.sessionThoughtsTokens > 0
        ? `\nThinking: ${stats.sessionThoughtsTokens} tok (último: ${stats.lastThoughtsTokens})`
        : '';
      const modeLine = this.dualEnabled
        ? `\nOrquestração Dual: ${stats.plannerModelId} (${stats.plannerThinkingLevel}) → ${stats.executorModelId} (${stats.executorThinkingLevel})`
        : `\nNível de raciocínio: ${stats.thinkingLevel || 'Low'}`;
      this.usageBar.title =
        `Modelo: ${stats.modelId || '—'} • Consumo: ${stats.usageTier || 'Baixo'}${modeLine}\n` +
        `Sessão: ${stats.sessionTotalTokens || 0} tok (In ${stats.sessionPromptTokens || 0} / Out ${stats.sessionOutputTokens || 0})\n` +
        `Último turno: ${stats.lastTotalTokens || 0} tok (In ${stats.lastPromptTokens || 0} / Out ${stats.lastOutputTokens || 0})${thinkLine}\n` +
        `Requisições: ${stats.requests || 0} • Latência: ${fmtLat(stats.lastLatencyMs)} • Contexto: ${ctxCount}/${ctxMax}`;
    }
  }

  _setVoiceLabel(text) {
    if (this.voiceLabelEl) this.voiceLabelEl.textContent = text;
    else this.voiceBtn.textContent = text;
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
      const resp = await fetch('/api/ai/reset', { method: 'POST' });
      if (resp.ok) {
        const data = await resp.json().catch(() => null);
        if (data?.usage) this.updateUsage(data.usage);
      }
      this.messagesEl.innerHTML = '';
      this.hideSafetyCard();
      this.appendMessage('assistant', 'Conversa reiniciada. Como posso ajudar no seu próximo projeto a laser?');
    };

    const btnQpNew = document.getElementById('btnQpNew');
    if (btnQpNew) btnQpNew.onclick = () => this._loadQuickPromptIntoForm(null);
    const btnQpSave = document.getElementById('btnQpSave');
    if (btnQpSave) btnQpSave.onclick = () => this._saveQuickPrompt();
    if (this.qpDeleteBtn) this.qpDeleteBtn.onclick = () => this._deleteQuickPrompt();
    const btnQpReset = document.getElementById('btnQpReset');
    if (btnQpReset) btnQpReset.onclick = () => this._resetQuickPrompts();
    if (this.qpModal) {
      this.qpModal.addEventListener('click', (e) => {
        if (e.target === this.qpModal) this.qpModal.classList.add('hidden');
      });
    }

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

    if (this.levelPickerEl) {
      this.levelPickerEl.querySelectorAll('.lvl-btn').forEach((btn) => {
        btn.onclick = () => this.updateOrchestration({ thinkingLevel: Number(btn.dataset.level) });
      });
    }
    if (this.dualToggleBtn) {
      this.dualToggleBtn.onclick = () => this.updateOrchestration({ enableDualModelOrchestration: !this.dualEnabled });
    }
    if (this.chatPlannerSel) {
      this.chatPlannerSel.onchange = () => this.updateOrchestration({ plannerModelId: this.chatPlannerSel.value });
    }
    if (this.chatExecutorSel) {
      this.chatExecutorSel.onchange = () => this.updateOrchestration({ executorModelId: this.chatExecutorSel.value });
    }
  }

  async loadQuickPrompts() {
    try {
      const resp = await fetch('/api/ai/quick-prompts');
      if (resp.ok) {
        const data = await resp.json();
        this.quickPrompts = Array.isArray(data.items) ? data.items : [];
        this.renderQuickPrompts();
      }
    } catch { }
  }

  renderQuickPrompts() {
    if (!this.suggestionsEl) return;
    this.suggestionsEl.innerHTML = '';

    for (const item of this.quickPrompts) {
      const wrap = document.createElement('div');
      wrap.className = 'chip-wrap';

      const mainBtn = document.createElement('button');
      mainBtn.type = 'button';
      mainBtn.className = 'chip-main';
      mainBtn.title = item.prompt || item.title;
      mainBtn.innerHTML = `${QUICK_PROMPT_ICONS[item.icon] || QUICK_PROMPT_ICONS.sparkles}<span>${escapeHtml(item.title)}</span>`;
      mainBtn.onclick = () => this.sendText(item.prompt || '');

      const editBtn = document.createElement('button');
      editBtn.type = 'button';
      editBtn.className = 'chip-edit';
      editBtn.title = 'Editar opção rápida';
      editBtn.textContent = '✎';
      editBtn.onclick = (e) => {
        e.stopPropagation();
        this.openQuickPromptsModal(item.id);
      };

      wrap.appendChild(mainBtn);
      wrap.appendChild(editBtn);
      this.suggestionsEl.appendChild(wrap);
    }

    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.className = 'chip chip-add';
    addBtn.title = 'Adicionar nova opção rápida';
    addBtn.textContent = '+ Novo';
    addBtn.onclick = () => this.openQuickPromptsModal(null);
    this.suggestionsEl.appendChild(addBtn);
  }

  openQuickPromptsModal(selectedId = null) {
    if (!this.qpModal) return;
    this.qpModal.classList.remove('hidden');
    const selected = selectedId ? this.quickPrompts.find((q) => q.id === selectedId) : null;
    this._renderQuickPromptsModalList(selected?.id || null);
    this._loadQuickPromptIntoForm(selected || null);
  }

  _renderQuickPromptsModalList(activeId) {
    if (!this.qpListEl) return;
    this.qpListEl.innerHTML = '';
    if (!this.quickPrompts.length) {
      this.qpListEl.innerHTML = '<small class="muted">Nenhum prompt salvo. Crie um abaixo.</small>';
      return;
    }
    for (const item of this.quickPrompts) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `qp-item${item.id === activeId ? ' active' : ''}`;
      btn.innerHTML =
        `<span class="qp-item-title">${QUICK_PROMPT_ICONS[item.icon] || QUICK_PROMPT_ICONS.sparkles}${escapeHtml(item.title)}</span>` +
        `<span class="qp-item-preview">${escapeHtml(item.prompt)}</span>`;
      btn.onclick = () => {
        this._renderQuickPromptsModalList(item.id);
        this._loadQuickPromptIntoForm(item);
      };
      this.qpListEl.appendChild(btn);
    }
  }

  _loadQuickPromptIntoForm(item) {
    if (this.qpMsgEl) this.qpMsgEl.textContent = '';
    if (item) {
      this.qpIdEl.value = item.id || '';
      this.qpTitleEl.value = item.title || '';
      this.qpIconEl.value = item.icon || 'sparkles';
      this.qpPromptEl.value = item.prompt || '';
      if (this.qpFormTitleEl) this.qpFormTitleEl.textContent = 'Editar Opção Rápida';
      if (this.qpDeleteBtn) this.qpDeleteBtn.classList.remove('hidden');
    } else {
      this.qpIdEl.value = '';
      this.qpTitleEl.value = '';
      this.qpIconEl.value = 'sparkles';
      this.qpPromptEl.value = '';
      if (this.qpFormTitleEl) this.qpFormTitleEl.textContent = 'Nova Opção Rápida';
      if (this.qpDeleteBtn) this.qpDeleteBtn.classList.add('hidden');
      this._renderQuickPromptsModalList(null);
      if (this.qpTitleEl) this.qpTitleEl.focus();
    }
  }

  async _saveQuickPrompt() {
    const payload = {
      id: (this.qpIdEl?.value || '').trim(),
      title: (this.qpTitleEl?.value || '').trim(),
      icon: this.qpIconEl?.value || 'sparkles',
      prompt: (this.qpPromptEl?.value || '').trim()
    };
    if (!payload.title || !payload.prompt) {
      if (this.qpMsgEl) this.qpMsgEl.textContent = 'Preencha título e prompt antes de salvar.';
      return;
    }
    try {
      const resp = await fetch('/api/ai/quick-prompts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const data = await resp.json();
      if (!resp.ok || !data.ok) {
        if (this.qpMsgEl) this.qpMsgEl.textContent = data.error || 'Falha ao salvar.';
        return;
      }
      this.quickPrompts = Array.isArray(data.items) ? data.items : [];
      this.renderQuickPrompts();
      const saved = data.item || null;
      this._renderQuickPromptsModalList(saved?.id || null);
      this._loadQuickPromptIntoForm(saved);
      if (this.qpMsgEl) this.qpMsgEl.textContent = '✓ Opção rápida salva!';
    } catch (err) {
      if (this.qpMsgEl) this.qpMsgEl.textContent = `Erro: ${err.message}`;
    }
  }

  async _deleteQuickPrompt() {
    const id = (this.qpIdEl?.value || '').trim();
    if (!id) return;
    try {
      const resp = await fetch(`/api/ai/quick-prompts/${encodeURIComponent(id)}`, { method: 'DELETE' });
      const data = await resp.json();
      if (resp.ok && data.ok) {
        this.quickPrompts = Array.isArray(data.items) ? data.items : [];
        this.renderQuickPrompts();
        this._loadQuickPromptIntoForm(null);
        if (this.qpMsgEl) this.qpMsgEl.textContent = 'Opção removida.';
      }
    } catch (err) {
      if (this.qpMsgEl) this.qpMsgEl.textContent = `Erro: ${err.message}`;
    }
  }

  async _resetQuickPrompts() {
    try {
      const resp = await fetch('/api/ai/quick-prompts/reset', { method: 'POST' });
      const data = await resp.json();
      if (resp.ok && data.ok) {
        this.quickPrompts = Array.isArray(data.items) ? data.items : [];
        this.renderQuickPrompts();
        this._loadQuickPromptIntoForm(null);
        if (this.qpMsgEl) this.qpMsgEl.textContent = 'Prompts padrão restaurados.';
      }
    } catch (err) {
      if (this.qpMsgEl) this.qpMsgEl.textContent = `Erro: ${err.message}`;
    }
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
    this.setBusy(true);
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
            this.appendToolPill(`✓ ${ev.text}`);
            if (this.onWorkspaceMaybeChanged) this.onWorkspaceMaybeChanged();
          } else if (ev.type === 'UsageUpdated' && ev.usage) {
            this.updateUsage(ev.usage);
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
      this.setBusy(false);
      this.loadUsage();
      this._scrollBottom();
    }
  }

  toggleVoice() {
    // Prefer MediaRecorder -> Gemini native audio understanding if recording, or Web Speech API
    if (this.mediaRecorder && this.mediaRecorder.state === 'recording') {
      this.mediaRecorder.stop();
      this.voiceBtn.classList.remove('recording');
      this._setVoiceLabel('Falar');
      return;
    }

    const SpeechRec = window.SpeechRecognition || window.webkitSpeechRecognition;
    if (SpeechRec) {
      if (this.speechRec) {
        this.speechRec.stop();
        this.speechRec = null;
        this.voiceBtn.classList.remove('recording');
        this._setVoiceLabel('Falar');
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
        this._setVoiceLabel('Falar');
      };
      this.speechRec = rec;
      this.voiceBtn.classList.add('recording');
      this._setVoiceLabel('Ouvindo...');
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
      this._setVoiceLabel('Parar');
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

const QUICK_PROMPT_ICONS = {
  tag: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2H2v10l9.29 9.29a1 1 0 0 0 1.42 0l8.58-8.58a1 1 0 0 0 0-1.42L12 2z"/><circle cx="7" cy="7" r="1.5"/></svg>',
  cut: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3v18"/><path d="M5 12h14"/><rect x="3" y="3" width="18" height="18" rx="3"/></svg>',
  camera: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>',
  grid: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/></svg>',
  sparkles: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3l1.9 5.8a2 2 0 0 0 1.3 1.3L21 12l-5.8 1.9a2 2 0 0 0-1.3 1.3L12 21l-1.9-5.8a2 2 0 0 0-1.3-1.3L3 12l5.8-1.9a2 2 0 0 0 1.3-1.3L12 3z"/></svg>',
  bolt: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>',
  ruler: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21.3 8.7L8.7 21.3a1 1 0 0 1-1.4 0l-4.6-4.6a1 1 0 0 1 0-1.4L15.3 2.7a1 1 0 0 1 1.4 0l4.6 4.6a1 1 0 0 1 0 1.4z"/><path d="M7.5 10.5l2 2"/><path d="M10.5 7.5l2 2"/><path d="M13.5 4.5l2 2"/></svg>',
  star: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/></svg>',
  flame: '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M8.5 14.5A2.5 2.5 0 0 0 11 12c0-1.38-.5-2-1-3-1.07-2.14-.22-4.05 2-6 .5 2.5 2 4.9 4 6.5 2 1.6 3 3.5 3 5.5a7 7 0 1 1-14 0c0-1.15.43-2.29 1-3a2.5 2.5 0 0 0 2.5 2.5z"/></svg>'
};

function escapeHtml(s) {
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function renderSimpleMarkdown(text) {
  const inlineFmt = (s) => s
    .replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>')
    .replace(/(^|[^*])\*([^*]+)\*(?!\*)/g, '$1<em>$2</em>')
    .replace(/`([^`]+)`/g, '<code class="mono md-code">$1</code>');

  const lines = escapeHtml(text || '').replace(/\r\n/g, '\n').split('\n');
  const out = [];
  let inList = false;
  const closeList = () => {
    if (inList) {
      out.push('</ul>');
      inList = false;
    }
  };

  for (const rawLine of lines) {
    const trimmed = rawLine.trim();
    if (/^-{3,}$/.test(trimmed)) {
      closeList();
      out.push('<hr class="md-hr"/>');
    } else if (/^#{1,4}\s+/.test(trimmed)) {
      closeList();
      out.push(`<div class="md-h">${inlineFmt(trimmed.replace(/^#{1,4}\s+/, ''))}</div>`);
    } else if (/^[-*]\s+/.test(trimmed)) {
      if (!inList) {
        out.push('<ul class="md-list">');
        inList = true;
      }
      out.push(`<li>${inlineFmt(trimmed.replace(/^[-*]\s+/, ''))}</li>`);
    } else if (trimmed.length === 0) {
      closeList();
      out.push('<br/>');
    } else {
      closeList();
      out.push(`${inlineFmt(rawLine)}<br/>`);
    }
  }
  closeList();
  return out.join('').replace(/(<br\/>)+$/, '');
}
