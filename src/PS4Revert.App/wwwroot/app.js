(() => {
  const pendingRpc = new Map();
  let rpcCounter = 0;

  const ui = {
    activeView: 'wizard',
    stage2Tab: 'teensy',
    logFilter: 'all',
    logSearch: '',
    settingsDraft: null,
    aboutOpen: false,
    confirmResetOpen: false,
    lastHwKey: '',
    lastTbBusy: null,
    lastPageStructKey: '',
    lastModalKey: ''
  };

  let state = null;
  let standbySyncInFlight = false;

  function esc(str) {
    return String(str ?? '')
      .replaceAll('&', '&amp;')
      .replaceAll('<', '&lt;')
      .replaceAll('>', '&gt;')
      .replaceAll('"', '&quot;')
      .replaceAll("'", '&#39;');
  }

  function showToast(message, isError = false) {
    const host = document.getElementById('toasts');
    const el = document.createElement('div');
    el.className = `toast${isError ? ' error' : ''}`;
    el.textContent = message;
    host.appendChild(el);
    setTimeout(() => el.remove(), isError ? 9000 : 4500);
  }

  function invokeHost(action, payload = {}) {
    return new Promise((resolve, reject) => {
      if (!window.chrome?.webview) {
        reject(new Error('WebView2 bridge indisponível.'));
        return;
      }
      const id = `req_${++rpcCounter}`;
      pendingRpc.set(id, { resolve, reject });
      window.chrome.webview.postMessage({ id, action, payload });
    });
  }

  window.chrome?.webview?.addEventListener('message', event => {
    const msg = event.data;
    if (!msg) return;

    if (msg.type === 'state' && msg.payload) {
      state = msg.payload;
      if (ui.activeView !== 'settings' || !ui.settingsDraft) {
        ui.settingsDraft = structuredClone(state.settings);
      }
      render();
      return;
    }

    if (msg.id && pendingRpc.has(msg.id)) {
      const { resolve, reject } = pendingRpc.get(msg.id);
      pendingRpc.delete(msg.id);
      if (msg.ok) resolve(msg.data);
      else reject(new Error(msg.error || 'Erro desconhecido no backend.'));
    }
  });

  function formatBytes(bytes) {
    if (!bytes) return '0 B';
    if (bytes >= 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
    if (bytes >= 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${bytes} B`;
  }

  function formatTime(iso) {
    try {
      const d = new Date(iso);
      return d.toLocaleTimeString('pt-BR', { hour12: false });
    } catch {
      return '--:--:--';
    }
  }

  function fileNameOnly(fullPath) {
    if (!fullPath) return 'Não configurado';
    const parts = fullPath.split(/[\\/]/);
    return parts[parts.length - 1] || fullPath;
  }

  function computeSysconPhases(phaseIndex, phasePercent, isCompleted) {
    if (isCompleted) return { s1: 100, s2: 100 };
    if (phaseIndex === 1) return { s1: Math.max(0, Math.min(100, phasePercent || 0)), s2: 0 };
    if (phaseIndex === 2) return { s1: 100, s2: Math.max(0, Math.min(100, phasePercent || 0)) };
    return { s1: 0, s2: 0 };
  }

  function renderPhaseProgressBars(isSyscon, overallPct, phaseIndex, phasePercent, isCompleted) {
    if (isSyscon) {
      const { s1, s2 } = computeSysconPhases(phaseIndex, phasePercent, isCompleted);
      return `
        <div class="phase-bars">
          <div class="phase-row">
            <div class="phase-head">
              <span>Etapa 1/2 · Apagando blocos</span>
              <span class="mono" data-phase-pct="s1">${s1}%</span>
            </div>
            <div class="progress wee ${s1 >= 100 ? 'done' : ''}" data-phase-track="s1"><div data-phase-fill="s1" style="width:${s1}%"></div></div>
          </div>
          <div class="phase-row">
            <div class="phase-head">
              <span>Etapa 2/2 · Gravando blocos</span>
              <span class="mono" data-phase-pct="s2">${s2}%</span>
            </div>
            <div class="progress wee ${s2 >= 100 ? 'done' : ''}" data-phase-track="s2"><div data-phase-fill="s2" style="width:${s2}%"></div></div>
          </div>
        </div>
      `;
    }

    const pct = isCompleted ? 100 : Math.max(0, Math.min(100, overallPct || 0));
    return `
      <div class="phase-bars">
        <div class="phase-row">
          <div class="phase-head">
            <span>Gravação completa da NOR</span>
            <span class="mono" data-phase-pct="nor">${pct}%</span>
          </div>
          <div class="progress wee ${pct >= 100 ? 'done' : ''}" data-phase-track="nor"><div data-phase-fill="nor" style="width:${pct}%"></div></div>
        </div>
      </div>
    `;
  }

  function patchPhaseBar(container, key, pct) {
    const clamped = Math.max(0, Math.min(100, pct || 0));
    const pctEl = container.querySelector(`[data-phase-pct="${key}"]`);
    if (pctEl) pctEl.textContent = `${clamped}%`;
    const fillEl = container.querySelector(`[data-phase-fill="${key}"]`);
    if (fillEl) fillEl.style.width = `${clamped}%`;
    const trackEl = container.querySelector(`[data-phase-track="${key}"]`);
    if (trackEl) trackEl.classList.toggle('done', clamped >= 100);
  }

  function updateGlobalJobBanner(jobSlot) {
    const mode = !state.activeJobRunning
      ? 'none'
      : state.activeJobWaitingUserAction
        ? 'waiting'
        : state.activeJobPhaseCount === 2
          ? 'running-dual'
          : 'running-single';

    if (jobSlot.dataset.mode !== mode) {
      jobSlot.dataset.mode = mode;
      if (mode === 'none') {
        jobSlot.innerHTML = '';
        return;
      }

      if (mode === 'waiting') {
        jobSlot.innerHTML = `
          <div class="job-panel global waiting">
            <div class="radar"><span></span></div>
            <div style="flex:1; min-width:0;">
              <strong>Aperte o botão físico na placa Teensy acoplada ao PS4</strong>
              <div class="muted" data-gjp-wait-msg style="margin-top:2px; color:#ffe3b0;"></div>
            </div>
            <button class="btn end-session" data-act="cancel-job" type="button">Cancelar</button>
          </div>
        `;
      } else {
        const barsHtml = mode === 'running-dual'
          ? renderPhaseProgressBars(true, 0, 0, 0, false)
          : `<div class="progress" data-phase-track="single"><div data-phase-fill="single" style="width:0%"></div></div>`;

        jobSlot.innerHTML = `
          <div class="job-panel global">
            <div class="loader"><span></span></div>
            <div style="flex:1; min-width:0;">
              <div class="row between">
                <strong data-gjp-title></strong>
                <span class="muted mono" data-gjp-pct>0%</span>
              </div>
              <div class="sub hidden" data-gjp-msg style="margin-top:2px;"></div>
              ${barsHtml}
            </div>
            <button class="btn end-session" data-act="cancel-job" type="button">Cancelar</button>
          </div>
        `;
      }
    }

    if (mode === 'none') return;

    if (mode === 'waiting') {
      const waitMsgEl = jobSlot.querySelector('[data-gjp-wait-msg]');
      if (waitMsgEl) {
        waitMsgEl.textContent = state.activeJobMessage || 'Aguardando entrada em modo de programação (HalfKay)...';
      }
      return;
    }

    const overallPct = Math.max(0, Math.min(100, state.activeJobPercent || 0));
    const titleEl = jobSlot.querySelector('[data-gjp-title]');
    if (titleEl) titleEl.textContent = state.activeJobTitle || 'Executando operação...';

    const pctEl = jobSlot.querySelector('[data-gjp-pct]');
    if (pctEl) pctEl.textContent = `${overallPct}%`;

    const msgEl = jobSlot.querySelector('[data-gjp-msg]');
    if (msgEl) {
      msgEl.textContent = state.activeJobMessage || '';
      msgEl.classList.toggle('hidden', !state.activeJobMessage);
    }

    if (mode === 'running-dual') {
      const { s1, s2 } = computeSysconPhases(state.activeJobPhaseIndex || 0, state.activeJobPhasePercent || 0, false);
      patchPhaseBar(jobSlot, 's1', s1);
      patchPhaseBar(jobSlot, 's2', s2);
    } else {
      patchPhaseBar(jobSlot, 'single', overallPct);
    }
  }

  function subStepTag(status) {
    switch (status) {
      case 'Completed': return '<span class="tag ok">Concluído</span>';
      case 'Running': return '<span class="tag edited">Em execução</span>';
      case 'WaitingUserAction': return '<span class="tag warn">Aguardando ação</span>';
      case 'Error': return '<span class="tag bad">Erro</span>';
      case 'AwaitingSpec': return '<span class="tag warn">Aguardando especificação</span>';
      default: return '<span class="tag">Pendente</span>';
    }
  }

  function updateChrome() {
    if (!state) return;

    document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.view === ui.activeView);
    });

    document.getElementById('badge-wizard').textContent = `${state.currentStage}/4`;
    document.getElementById('badge-teensy').textContent = state.teensyModuleReady ? 'OK' : '!';
    document.getElementById('badge-weetools').textContent = state.weeToolsModuleReady ? 'OK' : '!';
    document.getElementById('badge-logs').textContent = String((state.logs || []).length);

    const hwBox = document.getElementById('hw-box');
    const hw = state.hardware || {};
    const val = state.validation || {};
    const hwKey = `${Boolean(hw.teensyDetected)}|${hw.mode || ''}|${val.validCount ?? 0}|${val.totalCount ?? 6}`;
    if (hwKey !== ui.lastHwKey) {
      ui.lastHwKey = hwKey;
      hwBox.innerHTML = `
        <div class="acc-name">
          <span class="hw-dot ${hw.teensyDetected ? 'on' : ''}"></span>
          <span>${hw.teensyDetected ? 'Teensy conectado' : 'Teensy desconectado'}</span>
        </div>
        <div class="acc-mode">${esc(hw.mode || 'Aguardando USB')}<br>${val.validCount ?? 0}/${val.totalCount ?? 6} arquivos validados</div>
        <a href="#" id="btn-refresh-hw">Atualizar status</a>
      `;
    }

    const viewTitles = {
      wizard: 'PS4 Revert',
      teensy: 'Módulo Teensy',
      weetools: 'Módulo WeeTools',
      logs: 'Logs da Sessão',
      settings: 'Configurações'
    };
    document.getElementById('tb-title').textContent = viewTitles[ui.activeView] || 'PS4 Revert';

    const tbStatus = document.getElementById('tb-status');
    tbStatus.className = `tb-status${hw.teensyDetected ? ' live' : ''}`;
    tbStatus.textContent = hw.teensyDetected ? hw.mode : 'Aguardando Teensy USB';

    const tbActions = document.getElementById('tb-actions');
    const isBusy = Boolean(state.activeJobRunning);
    if (isBusy !== ui.lastTbBusy) {
      ui.lastTbBusy = isBusy;
      if (isBusy) {
        tbActions.innerHTML = `<button class="btn end-session" data-act="cancel-job" type="button">Abortar</button>`;
      } else {
        tbActions.innerHTML = `<button class="btn sm" data-act="ask-reset" type="button">${icon('refresh')} Reiniciar Fluxo</button>`;
      }
    }

    updateGlobalJobBanner(document.getElementById('global-job-slot'));
  }

  const CODE_SCHEMATIC_MAP = {
    '1a': 'etapa1-energia',
    '1b': 'etapa1-usb-teensy',
    '1c': 'etapa1-pinos-baixo',
    '3a': 'etapa3-remover-usb',
    '3b': 'etapa3-pinos-cima',
    '3c': 'etapa3-reconectar-energia'
  };

  function renderChecklistCards(items, showUsbStatusOnCode) {
    return `
      <div class="guide-cards">
        ${items.map(item => {
          const schematicKey = item.illustrationKey || item.guideSlotId || CODE_SCHEMATIC_MAP[item.code];
          const schematic = SCHEMATICS[schematicKey] || icon('console', 'ico');
          const usbExtra = showUsbStatusOnCode && item.code === showUsbStatusOnCode
            ? `<span class="tag ${state.hardware.teensyDetected ? 'ok' : 'soon'}">${state.hardware.teensyDetected ? esc(state.hardware.mode) : 'Aguardando USB'}</span>`
            : '';

          return `
            <div class="guide-card ${item.isChecked ? 'checked' : ''}">
              <div class="guide-frame">
                <span class="code-badge">${esc(item.code)}</span>
                <div class="schematic">${schematic}</div>
              </div>
              <div class="guide-body">
                <label class="check-row">
                  <input type="checkbox" data-act="toggle-check" data-id="${esc(item.id)}" ${item.isChecked ? 'checked' : ''} />
                  <div>
                    <div class="c-title">${esc(item.title)}</div>
                    <div class="c-desc">${esc(item.description)}</div>
                  </div>
                </label>
                <div class="guide-meta">
                  ${usbExtra || `<span class="tag ${item.isChecked ? 'ok' : ''}">${item.isChecked ? 'Confirmado' : 'Pendente'}</span>`}
                </div>
              </div>
            </div>
          `;
        }).join('')}
      </div>
    `;
  }

  function renderTeensyGuideCard() {
    const sb = state?.teensyStandby || {};
    const subSteps = state?.subSteps || [];
    const teensyNor = subSteps.find(s => s.id === 'TeensyNor');
    const weeNor = subSteps.find(s => s.id === 'WeeToolsNor');
    const teensySyscon = subSteps.find(s => s.id === 'TeensySyscon');
    const weeSyscon = subSteps.find(s => s.id === 'WeeToolsSyscon');

    let cls = 'waiting';
    let badgeHtml = '<div class="radar sm"><span></span></div>';
    let title = 'Aguardando acionamento do botão físico';
    let desc = 'Aperte o botão amarelo indicado na imagem na placa Teensy acoplada ao PS4. Os botões de gravação só serão liberados após esse acionamento.';
    let actionHtml = '';

    if (sb.error) {
      cls = 'error';
      badgeHtml = icon('alert', 'ico');
      title = sb.statusText || 'Não foi possível preparar o Teensy';
      desc = sb.error;
      actionHtml = `<div class="row"><button class="btn sm" type="button" data-act="resume-teensy-standby">${icon('refresh')} Tentar novamente</button></div>`;
    } else if (sb.pausedAfterFlash) {
      cls = '';
      badgeHtml = `<span class="teensy-ok-dot">${icon('check')}</span>`;
      const pendingWeeNor = teensyNor?.status === 'Completed' && weeNor?.status !== 'Completed';
      const pendingWeeSyscon = teensySyscon?.status === 'Completed' && weeSyscon?.status !== 'Completed';

      if (pendingWeeNor) {
        title = 'Placa preparada para NOR';
        desc = 'Agora acesse o módulo WeeTools para gravar a memória NOR. Se precisar gravar outra memória, clique em Preparar nova gravação.';
      } else if (pendingWeeSyscon) {
        title = 'Placa preparada para Syscon';
        desc = 'Agora acesse o módulo WeeTools para gravar a memória Syscon em duas etapas.';
      } else {
        title = 'Etapa concluída';
        desc = sb.statusText || 'Quando for preparar a próxima memória, clique abaixo e aperte novamente o botão físico na placa Teensy.';
      }

      const nextWeeBtn = (pendingWeeNor || pendingWeeSyscon)
        ? `<button class="btn sm" type="button" data-act="go-weetools-tab">Avançar para 2B · WeeTools</button>`
        : '';

      actionHtml = `
        <div class="row">
          <button class="btn holo sm" type="button" data-act="resume-teensy-standby">Preparar nova gravação</button>
          ${nextWeeBtn}
        </div>
      `;
    } else if (sb.buttonPressed) {
      cls = 'ready';
      badgeHtml = `<span class="teensy-ok-dot">${icon('check')}</span>`;
      title = 'Botão físico acionado — Placa pronta!';
      desc = 'A placa Teensy respondeu e liberou a gravação. Clique no botão da memória desejada abaixo para continuar.';
    }

    return `
      <div class="teensy-guide-card ${cls}">
        <div class="teensy-img-box">
          <img src="img/teensy-cartoon-nbg.png" alt="Botão físico na placa Teensy" />
        </div>
        <div class="teensy-guide-info">
          <div class="teensy-status-row">
            ${badgeHtml}
            <strong>${esc(title)}</strong>
          </div>
          <p class="teensy-guide-desc">${esc(desc)}</p>
          ${actionHtml}
        </div>
      </div>
    `;
  }

  function renderWeeToolsGuideCard(inWizard) {
    const hw = state?.hardware || {};
    const subSteps = state?.subSteps || [];
    const teensyNor = subSteps.find(s => s.id === 'TeensyNor');
    const weeNor = subSteps.find(s => s.id === 'WeeToolsNor');
    const teensySyscon = subSteps.find(s => s.id === 'TeensySyscon');
    const weeSyscon = subSteps.find(s => s.id === 'WeeToolsSyscon');

    const portTag = hw.comPort
      ? `<span class="tag ok">Porta pronta: ${esc(hw.comPort)}</span>`
      : hw.teensyDetected
        ? `<span class="tag warn">${esc(hw.mode)}</span>`
        : `<span class="tag soon">Aguardando porta COM</span>`;

    const norDone = weeNor?.status === 'Completed';
    const sysconDone = weeSyscon?.status === 'Completed';

    let nextBanner = '';
    if (norDone && sysconDone) {
      nextBanner = `
        <div class="banner ok wee-next-card">
          ${icon('check')}
          <div style="flex:1; min-width:0;">
            <strong>Gravações concluídas:</strong> as memórias NOR e Syscon foram gravadas com sucesso. Prossiga para restaurar as conexões do console.
          </div>
          ${inWizard ? '<button class="btn holo sm" type="button" data-act="go-stage" data-stage="3">Avançar para Etapa 3</button>' : ''}
        </div>
      `;
    } else if (norDone && !sysconDone) {
      if (teensySyscon?.status !== 'Completed') {
        nextBanner = `
          <div class="banner action wee-next-card">
            ${icon('alert')}
            <div style="flex:1; min-width:0;">
              <strong>Próximo passo obrigatório:</strong> memória NOR gravada! Volte ao módulo Teensy e aperte novamente o botão físico da placa antes de gravar a Syscon.
            </div>
            <button class="btn holo sm" type="button" data-act="go-teensy-for-syscon">Voltar para Teensy e ativar botão físico</button>
          </div>
        `;
      } else {
        nextBanner = `
          <div class="banner action wee-next-card">
            ${icon('alert')}
            <div style="flex:1; min-width:0;">
              <strong>Falta gravar a Syscon:</strong> memória NOR concluída e placa Teensy preparada para a Syscon. Clique em <strong>Gravar Syscon</strong> abaixo.
            </div>
          </div>
        `;
      }
    } else if (sysconDone && !norDone) {
      if (teensyNor?.status !== 'Completed') {
        nextBanner = `
          <div class="banner action wee-next-card">
            ${icon('alert')}
            <div style="flex:1; min-width:0;">
              <strong>Próximo passo obrigatório:</strong> memória Syscon gravada, porém ainda falta gravar a memória NOR. Volte ao módulo Teensy e aperte o botão físico da placa antes de gravar a NOR.
            </div>
            <button class="btn holo sm" type="button" data-act="go-teensy-for-syscon">Voltar para Teensy e ativar botão físico</button>
          </div>
        `;
      } else {
        nextBanner = `
          <div class="banner action wee-next-card">
            ${icon('alert')}
            <div style="flex:1; min-width:0;">
              <strong>Falta gravar a memória NOR:</strong> memória Syscon concluída e placa Teensy preparada para a NOR. Clique em <strong>Gravar NOR</strong> abaixo.
            </div>
          </div>
        `;
      }
    }

    return `
      <div class="wee-guide-card">
        <div class="wee-guide-head">
          <div class="row">
            ${icon('database')}
            <strong>Gravação automática das memórias</strong>
          </div>
          ${portTag}
        </div>
        <p class="teensy-guide-desc">
          Selecione abaixo a memória correspondente após prepará-la no Teensy. A gravação completa percorre todos os blocos e pode levar alguns minutos — não desconecte o cabo USB até a conclusão.
        </p>
      </div>
      ${nextBanner}
    `;
  }

  function renderSubStepRow(step, accentColor, options = {}) {
    const busy = state.activeJobRunning;
    const isTeensy = step.moduleId === 'teensy';
    const isWeeTools = step.moduleId === 'weetools';
    const isSyscon = step.id === 'WeeToolsSyscon';
    const teensyReady = Boolean(state?.teensyStandby?.buttonPressed);
    const disabled = busy || (isTeensy && !teensyReady);

    let btnLabel = 'Executar';
    if (isTeensy) {
      if (!teensyReady)
        btnLabel = 'Aguardando botão...';
      else
        btnLabel = step.id === 'TeensyNor' ? 'Gravar NOR' : 'Gravar Syscon';
    } else if (isWeeTools) {
      if (step.status === 'Running')
        btnLabel = 'Gravando...';
      else
        btnLabel = step.id === 'WeeToolsNor' ? 'Gravar NOR' : 'Gravar Syscon';
    }

    const showWeeBars = isWeeTools && (step.status === 'Running' || step.status === 'Completed');
    const statusLine = step.status === 'Error'
      ? `<div class="sub err-text" data-step-msg style="margin-top:4px;">${esc(step.statusMessage)}</div>`
      : step.status === 'Running' && step.statusMessage
        ? `<div class="sub" data-step-msg style="margin-top:4px;">${esc(step.statusMessage)}</div>`
        : options.showStatusMessage !== false
          ? `<div class="sub" data-step-msg style="margin-top:3px;">${esc(step.statusMessage)}</div>`
          : '';

    return `
      <div class="item static user-card" data-step-card="${esc(step.id)}" style="--uc:${accentColor}">
        <div class="grow">
          <div class="title">
            <span>${esc(step.title)}</span>
            ${subStepTag(step.status)}
          </div>
          <div class="sub">${esc(step.subtitle)}</div>
          ${options.showTargetFile ? `<div class="sub mono" style="margin-top:4px; color:#b8b8be;">Alvo: ${esc(fileNameOnly(step.targetFile))}</div>` : ''}
          ${showWeeBars ? `<div class="substep-progress-wrap">${renderPhaseProgressBars(isSyscon, step.progressPercent || 0, step.phaseIndex || 0, step.phasePercent || 0, step.status === 'Completed')}</div>` : ''}
          ${statusLine}
        </div>
        <div class="end">
          <button class="btn holo sm" type="button" data-act="run-substep" data-step="${esc(step.id)}" ${disabled ? 'disabled' : ''}>
            ${esc(btnLabel)}
          </button>
        </div>
      </div>
    `;
  }

  function renderWizard() {
    const stage = state.currentStage;
    const s1 = state.stage1Checklist || [];
    const s3 = state.stage3Checklist || [];
    const s1Done = s1.length > 0 && s1.every(x => x.isChecked);
    const s3Done = s3.length > 0 && s3.every(x => x.isChecked);

    const stepsMeta = [
      { num: 1, title: 'Conexões no PS4', sub: 'Energia · USB · Pinos' },
      { num: 2, title: 'Programas no PC', sub: 'Teensy · WeeTools' },
      { num: 3, title: 'Restaurar PS4', sub: 'USB · Pinos · Energia' },
      { num: 4, title: 'Downgrade', sub: 'Pronto para atualizar' }
    ];

    const stepperHtml = `
      <div class="steps">
        ${stepsMeta.map(st => {
          const cls = st.num === stage ? 'active' : (st.num < stage ? 'done' : '');
          return `
            <button class="step ${cls}" type="button" data-act="go-stage" data-stage="${st.num}">
              <span class="num">${st.num < stage ? '✓' : st.num}</span>
              <span>
                <b>${esc(st.title)}</b>
                <small>${esc(st.sub)}</small>
              </span>
            </button>
          `;
        }).join('')}
      </div>
    `;

    let bodyHtml = '';

    if (stage === 1) {
      const doneCount = s1.filter(x => x.isChecked).length;
      bodyHtml = `
        <div class="banner action">
          ${icon('alert')}
          <div>
            <strong>Atenção física obrigatória:</strong> antes de iniciar qualquer gravação no computador, desligue o PS4 da tomada, conecte a placa Teensy ao PC e abaixe os pinos laterais.
          </div>
        </div>
        ${renderChecklistCards(s1, '1b')}
        <div class="panel">
          <div class="row between">
            <span class="muted">${doneCount} de ${s1.length} passos físicos confirmados</span>
            <button class="btn holo" type="button" data-act="go-stage" data-stage="2" ${s1Done ? '' : 'disabled'}>
              Avançar para Etapa 2
            </button>
          </div>
        </div>
      `;
    } else if (stage === 2) {
      const isTeensy = ui.stage2Tab === 'teensy';
      const activeColor = isTeensy ? '#7c3aed' : '#0ea5e9';
      const allSubSteps = state.subSteps || [];
      const steps = allSubSteps.filter(s => s.moduleId === ui.stage2Tab);
      const teensySteps = allSubSteps.filter(s => s.moduleId === 'teensy');
      const weeSteps = allSubSteps.filter(s => s.moduleId === 'weetools');
      const tDone = teensySteps.filter(s => s.status === 'Completed').length;
      const wDone = weeSteps.filter(s => s.status === 'Completed').length;
      const implemented = isTeensy ? state.teensyModuleImplemented : state.weeToolsModuleImplemented;
      const ready = isTeensy ? state.teensyModuleReady : state.weeToolsModuleReady;

      const seqOrder = [
        { id: 'TeensyNor', num: 1, title: 'Teensy · NOR', sub: 'Preparar placa' },
        { id: 'WeeToolsNor', num: 2, title: 'WeeTools · NOR', sub: 'Gravar NOR' },
        { id: 'TeensySyscon', num: 3, title: 'Teensy · Syscon', sub: 'Preparar placa' },
        { id: 'WeeToolsSyscon', num: 4, title: 'WeeTools · Syscon', sub: 'Gravar Syscon' }
      ];

      const seqHtml = `
        <div class="seq-strip">
          ${seqOrder.map(item => {
            const st = allSubSteps.find(s => s.id === item.id);
            const cls = st?.status === 'Completed'
              ? 'done'
              : st?.status === 'WaitingUserAction'
                ? 'waiting'
                : st?.status === 'Running'
                  ? 'running'
                  : '';
            return `
              <div class="seq-pill ${cls}">
                <span class="seq-n">${st?.status === 'Completed' ? '✓' : item.num}</span>
                <div>
                  <b>${esc(item.title)}</b>
                  <small>${esc(item.sub)}</small>
                </div>
              </div>
            `;
          }).join('')}
        </div>
      `;

      bodyHtml = `
        ${seqHtml}

        <div class="user-tabs">
          <button class="user-tab ${isTeensy ? 'active' : ''}" style="--uc:#7c3aed" type="button" data-act="set-s2-tab" data-tab="teensy">
            <span class="dot"></span>
            <span class="name">2A · Teensy</span>
            <span class="count">${tDone}/2</span>
          </button>
          <button class="user-tab ${!isTeensy ? 'active' : ''}" style="--uc:#0ea5e9" type="button" data-act="set-s2-tab" data-tab="weetools">
            <span class="dot"></span>
            <span class="name">2B · WeeTools</span>
            <span class="count">${wDone}/2</span>
          </button>
        </div>

        <div class="list tabbed" style="--uc:${activeColor}">
          ${isTeensy
            ? renderTeensyGuideCard()
            : renderWeeToolsGuideCard(true)}
          ${steps.map(s => renderSubStepRow(s, activeColor, { showTargetFile: false, showStatusMessage: false })).join('')}
        </div>

        <div class="panel" style="margin-top:14px;">
          <div class="row between">
            <button class="btn" type="button" data-act="go-stage" data-stage="1">${icon('back')} Voltar para Etapa 1</button>
            <button class="btn holo" type="button" data-act="go-stage" data-stage="3">Avançar para Etapa 3</button>
          </div>
        </div>
      `;
    } else if (stage === 3) {
      const doneCount = s3.filter(x => x.isChecked).length;
      bodyHtml = `
        <div class="banner action">
          ${icon('alert')}
          <div>
            <strong>Restauração física do console:</strong> após encerrar as gravações nos dois programas, desconecte o cabo USB do Teensy, levante os pinos laterais e reconecte o cabo de energia do PS4.
          </div>
        </div>
        ${renderChecklistCards(s3, null)}
        <div class="panel">
          <div class="row between">
            <div class="row">
              <button class="btn" type="button" data-act="go-stage" data-stage="2">${icon('back')} Voltar para Etapa 2</button>
              <span class="muted">${doneCount} de ${s3.length} passos de restauração confirmados</span>
            </div>
            <button class="btn holo" type="button" data-act="go-stage" data-stage="4" ${s3Done ? '' : 'disabled'}>
              Finalizar e ir para Etapa 4
            </button>
          </div>
        </div>
      `;
    } else {
      bodyHtml = `
        <div class="hero">
          <div class="medal">${PS4_HERO_SVG}</div>
          <h2>Console pronto para downgrade</h2>
          <p>
            Todas as etapas de desconexão, preparação física e restauração foram concluídas.
            Agora você já pode ligar o PS4 e prosseguir com o downgrade para o firmware do seu backup.
          </p>
          <div class="row" style="justify-content:center;">
            <button class="btn" type="button" data-act="nav" data-view="logs">${icon('file')} Ver Logs da Sessão</button>
            <button class="btn holo" type="button" data-act="ask-reset">${icon('refresh')} Novo Procedimento</button>
          </div>
        </div>
      `;
    }

    return `
      <div class="page-head">
        <h1>Assistente de Reversão PS4</h1>
      </div>
      ${stepperHtml}
      ${bodyHtml}
    `;
  }

  function renderModuleView(moduleId) {
    const isTeensy = moduleId === 'teensy';
    const accentColor = isTeensy ? '#7c3aed' : '#0ea5e9';
    const implemented = isTeensy ? state.teensyModuleImplemented : state.weeToolsModuleImplemented;
    const ready = isTeensy ? state.teensyModuleReady : state.weeToolsModuleReady;
    const keys = isTeensy
      ? ['teensyExe', 'teensyNorHex', 'teensySysconHex']
      : ['weeToolsExe', 'weeToolsNorBin', 'weeToolsSysconBin'];
    const items = (state.validation?.items || []).filter(i => keys.includes(i.key));
    const steps = (state.subSteps || []).filter(s => s.moduleId === moduleId);
    const modLogs = (state.logs || []).filter(l => l.source.toLowerCase() === moduleId);

    return `
      <div class="page-head">
        <h1>${isTeensy ? 'Módulo Teensy' : 'Módulo WeeTools'}</h1>
        <button class="btn sm" type="button" data-act="nav" data-view="settings">${icon('gear')} Ajustar caminhos</button>
      </div>

      ${isTeensy
        ? renderTeensyGuideCard()
        : renderWeeToolsGuideCard(false)}

      <div class="panel">
        <div class="section-title">
          <h2>Operações disponíveis</h2>
        </div>
        <div class="list">
          ${steps.map(s => renderSubStepRow(s, accentColor, { showTargetFile: false, showStatusMessage: true })).join('')}
        </div>
      </div>

      <div class="panel">
        <div class="section-title">
          <h2>Arquivos configurados</h2>
          <span class="tag ${ready ? 'ok' : 'bad'}">${ready ? 'Pronto' : 'Atenção'}</span>
        </div>
        <div class="list">
          ${items.map(it => `
            <div class="item static">
              <div class="grow">
                <div class="title">
                  <span>${esc(it.label)}</span>
                  <span class="tag ${it.exists && it.sizeValid ? 'ok' : 'bad'}">${it.exists && it.sizeValid ? 'Válido' : 'Inválido'}</span>
                </div>
                <div class="sub mono">${esc(it.path || 'Caminho não definido')}</div>
                <div class="sub">${esc(it.note)}</div>
              </div>
              <div class="end mono">${it.exists ? formatBytes(it.sizeBytes) : '—'}</div>
            </div>
          `).join('')}
        </div>
      </div>
    `;
  }

  function renderLogList(entries, compact = false) {
    if (!entries || entries.length === 0) {
      return '<div class="empty">Nenhum registro encontrado para o filtro atual.</div>';
    }
    return `
      <div class="log-console${compact ? ' compact' : ''}">
        ${entries.map(e => `
          <div class="log-line">
            <span class="log-ts">${esc(formatTime(e.timestamp))}</span>
            <span class="log-lvl ${esc(e.level)}">${esc(e.level)}</span>
            <span class="log-src">[${esc(e.source)}]</span>
            <span class="log-msg">${esc(e.message)}</span>
          </div>
        `).join('')}
      </div>
    `;
  }

  function renderLogsView() {
    const allLogs = state.logs || [];
    const term = ui.logSearch.trim().toLowerCase();
    const filtered = allLogs.filter(e => {
      if (ui.logFilter !== 'all' && e.source !== ui.logFilter) return false;
      if (!term) return true;
      return e.message.toLowerCase().includes(term) || e.source.toLowerCase().includes(term);
    });

    const filters = [
      { id: 'all', label: 'Todos', color: '#0a84ff' },
      { id: 'Core', label: 'Core', color: '#30d158' },
      { id: 'Teensy', label: 'Teensy', color: '#7c3aed' },
      { id: 'WeeTools', label: 'WeeTools', color: '#0ea5e9' },
      { id: 'USB', label: 'USB', color: '#f59e0b' }
    ];

    return `
      <div class="page-head">
        <h1>Logs da Sessão</h1>
        <div class="row">
          <div class="search">
            ${icon('search')}
            <input id="log-search-input" type="text" placeholder="Filtrar mensagens..." value="${esc(ui.logSearch)}" />
          </div>
          <button class="btn sm" type="button" data-act="open-logs-dir">${icon('folder')} Pasta de logs</button>
          <button class="btn sm danger" type="button" data-act="clear-logs">${icon('trash')} Limpar</button>
        </div>
      </div>

      <div class="user-tabs">
        ${filters.map(f => {
          const count = f.id === 'all' ? allLogs.length : allLogs.filter(x => x.source === f.id).length;
          return `
            <button class="user-tab ${ui.logFilter === f.id ? 'active' : ''}" style="--uc:${f.color}" type="button" data-act="set-log-filter" data-filter="${f.id}">
              <span class="dot"></span>
              <span class="name">${f.label}</span>
              <span class="count">${count}</span>
            </button>
          `;
        }).join('')}
      </div>

      <div class="panel">
        ${renderLogList(filtered, false)}
      </div>
    `;
  }

  function renderPathField(key, fieldName, title, validationKey, hint) {
    const draft = ui.settingsDraft || state.settings;
    const valItem = (state.validation?.items || []).find(i => i.key === validationKey);
    const isOk = valItem ? (valItem.exists && valItem.sizeValid) : false;

    return `
      <div class="field-row">
        <div class="field-label">
          <b>${esc(title)}</b>
          <small class="muted">${esc(hint)}</small>
        </div>
        <div class="field-input">
          <input type="text" data-setting-field="${esc(fieldName)}" value="${esc(draft[fieldName] || '')}" />
          ${valItem ? `<small style="color:${isOk ? '#7ee29a' : '#ff8a82'}">${esc(valItem.note)}</small>` : ''}
        </div>
        <button class="btn sm" type="button" data-act="pick-file" data-key="${esc(key)}" data-field="${esc(fieldName)}">${icon('folder')} Procurar...</button>
      </div>
    `;
  }

  function renderSettingsView() {
    const draft = ui.settingsDraft || state.settings;

    return `
      <div class="page-head">
        <h1>Configurações</h1>
        <div class="row">
          <button class="btn" type="button" data-act="autodetect-settings">${icon('refresh')} Detectar arquivos</button>
          <button class="btn holo" type="button" data-act="save-settings">${icon('check')} Salvar alterações</button>
        </div>
      </div>

      <div class="panel">
        <div class="section-title"><h2>Módulo Teensy (Gravação .hex)</h2></div>
        <div class="field-group">
          ${renderPathField('teensyExe', 'teensyExePath', 'Executável ps4-teensy-1.58.exe', 'teensyExe', 'Programa loader x86 do Teensy')}
          ${renderPathField('teensyNorHex', 'teensyNorHexPath', 'Firmware NOR (.hex)', 'teensyNorHex', 'Ex.: spiway_v0.60_teensy2.0.hex')}
          ${renderPathField('teensySysconHex', 'teensySysconHexPath', 'Firmware Syscon (.hex)', 'teensySysconHex', 'Ex.: PS4SysconFlasher_Teensy++_2.0_v2.02.hex')}
        </div>
      </div>

      <div class="panel">
        <div class="section-title"><h2>Módulo WeeTools (Gravação .bin)</h2></div>
        <div class="field-group">
          ${renderPathField('weeToolsExe', 'weeToolsExePath', 'Executável ps4-wee-tools-pro-1.0.5.exe', 'weeToolsExe', 'Ferramenta console para gravação NOR/Syscon')}
          ${renderPathField('weeToolsNorBin', 'weeToolsNorBinPath', 'Backup / Dump NOR (.bin)', 'weeToolsNorBin', 'Tamanho exato esperado: 32 MB')}
          ${renderPathField('weeToolsSysconBin', 'weeToolsSysconBinPath', 'Backup / Dump Syscon (.bin)', 'weeToolsSysconBin', 'Tamanho exato esperado: 512 KB')}
        </div>
      </div>

      <div class="panel">
        <div class="section-title"><h2>Preferências Gerais</h2></div>
        <div class="field-group">
          <div class="opt">
            <input id="opt-debug-win" type="checkbox" data-setting-bool="showHiddenToolsForDebug" ${draft.showHiddenToolsForDebug ? 'checked' : ''} />
            <label for="opt-debug-win">Modo diagnóstico: exibir janelas dos programas externos durante a execução (por padrão rodam ocultos)</label>
          </div>
        </div>
      </div>
    `;
  }

  function renderAboutModal() {
    const techList = [
      { key: 'gemini', label: 'Google Gemini' },
      { key: 'csharp', label: 'C# · .NET 8' },
      { key: 'webview2', label: 'WebView2' },
      { key: 'html5', label: 'HTML5' },
      { key: 'css3', label: 'CSS3' },
      { key: 'javascript', label: 'JavaScript' },
      { key: 'innosetup', label: 'Inno Setup' }
    ];

    return `
      <div class="modal-back">
        <div class="modal">
          <div class="about-head">
            <div class="about-title-wrap">
              ${BRAND_MARK_SVG}
              <div>
                <strong>PS4 Revert</strong>
                <span>Versão 1.0.0 · Assistente modular de reversão de firmware PS4</span>
              </div>
            </div>
            <button class="btn sm" type="button" data-act="close-modal">Fechar</button>
          </div>

          <div class="about-profile">
            <div class="about-avatar">
              <img src="img/ilicio-elfo.jpg" alt="Ilício Júnior" />
            </div>
            <div class="about-bio">
              <div class="about-name">
                <span>Ilício Júnior</span>
                <span class="tag edited">Cientista de Dados</span>
              </div>
              <p class="about-desc">
                Idealizador do PS4 Revert. Projeto criado para guiar e automatizar com segurança o fluxo de reversão de firmware em consoles PS4 equipados com placa Teensy, separando em módulos independentes o loader Teensy e o WeeTools.
              </p>
              <div class="about-links">
                <button class="btn sm about-link-btn" type="button" data-act="open-url" data-url="https://github.com/Ilicio/PS4-Revert">
                  ${ABOUT_LOGOS.github}
                  <span>GitHub do Projeto</span>
                  ${icon('external')}
                </button>
                <button class="btn sm about-link-btn" type="button" data-act="open-url" data-url="https://www.youtube.com/@iliciojr">
                  ${ABOUT_LOGOS.youtube}
                  <span>YouTube @iliciojr</span>
                  ${icon('external')}
                </button>
              </div>
            </div>
          </div>

          <div class="about-section">
            <div class="about-section-label">Créditos &amp; Detalhes do Projeto</div>
            <div class="about-project-box">
              Orquestração de hardware e software em 4 etapas (preparo físico, gravação isolada de memórias NOR e Syscon via <span class="mono">ps4-teensy-1.58.exe</span> e <span class="mono">ps4-wee-tools-pro-1.0.5.exe</span>, restauração e liberação para downgrade em qualquer versão de backup).
            </div>
          </div>

          <div class="about-section">
            <div class="about-section-label">Tecnologias Utilizadas</div>
            <div class="tech-grid">
              ${techList.map(t => `
                <div class="tech-chip">
                  ${ABOUT_LOGOS[t.key] || ''}
                  <span>${esc(t.label)}</span>
                </div>
              `).join('')}
            </div>
          </div>
        </div>
      </div>
    `;
  }

  function renderModals() {
    const modalKey = ui.aboutOpen ? 'about' : (ui.confirmResetOpen ? 'reset' : 'none');
    if (modalKey === ui.lastModalKey)
      return;
    ui.lastModalKey = modalKey;

    const root = document.getElementById('modal-root');

    if (ui.aboutOpen) {
      root.innerHTML = renderAboutModal();
      return;
    }

    if (ui.confirmResetOpen) {
      root.innerHTML = `
        <div class="modal-back">
          <div class="modal narrow">
            <h2 style="font-size:15px; margin-bottom:6px;">Reiniciar fluxo para Etapa 1?</h2>
            <p class="muted" style="margin:0 0 16px;">
              Todas as marcações físicas das Etapas 1 e 3 e os estados atuais da Etapa 2 serão limpos para iniciar um novo procedimento.
            </p>
            <div class="row" style="justify-content:flex-end;">
              <button class="btn" type="button" data-act="close-modal">Cancelar</button>
              <button class="btn holo danger-fill" type="button" data-act="confirm-reset">Reiniciar Fluxo</button>
            </div>
          </div>
        </div>
      `;
      return;
    }

    root.innerHTML = '';
  }

  async function syncTeensyStandby(forceStart = false) {
    if (!state || standbySyncInFlight || state.activeJobRunning)
      return;

    const wantsStandby =
      (ui.activeView === 'wizard' && state.currentStage === 2 && ui.stage2Tab === 'teensy')
      || ui.activeView === 'teensy';

    const sb = state.teensyStandby || {};

    if (wantsStandby && !sb.isMonitoring) {
      if (!forceStart && (sb.pausedAfterFlash || sb.error))
        return;

      standbySyncInFlight = true;
      try {
        await invokeHost('setTeensyStandby', { active: true });
      } catch {
        // Ignore transient sync error.
      } finally {
        standbySyncInFlight = false;
      }
    } else if (!wantsStandby && sb.isMonitoring) {
      standbySyncInFlight = true;
      try {
        await invokeHost('setTeensyStandby', { active: false });
      } catch {
        // Ignore transient sync error.
      } finally {
        standbySyncInFlight = false;
      }
    }
  }

  function buildPageStructureKey() {
    if (!state) return '';
    if (ui.activeView !== 'wizard' && ui.activeView !== 'teensy' && ui.activeView !== 'weetools') {
      return '';
    }

    const hw = state.hardware || {};
    const sb = state.teensyStandby || {};
    const s1 = (state.stage1Checklist || []).map(c => (c.isChecked ? '1' : '0')).join('');
    const s3 = (state.stage3Checklist || []).map(c => (c.isChecked ? '1' : '0')).join('');
    const subs = (state.subSteps || []).map(s => `${s.id}:${s.status}`).join('|');
    const valItems = (state.validation?.items || []).map(i => `${i.key}:${i.path}:${i.exists}:${i.sizeValid}`).join('|');

    return [
      ui.activeView,
      state.currentStage,
      ui.stage2Tab,
      state.activeJobRunning ? '1' : '0',
      `${Boolean(hw.teensyDetected)}|${hw.mode || ''}|${hw.comPort || ''}`,
      `${Boolean(sb.isMonitoring)}|${Boolean(sb.buttonPressed)}|${Boolean(sb.pausedAfterFlash)}|${sb.statusText || ''}|${sb.error || ''}`,
      s1,
      s3,
      subs,
      ui.activeView === 'wizard' ? '' : valItems
    ].join('::');
  }

  function patchSubStepCardsInPlace(pageRoot) {
    for (const step of state.subSteps || []) {
      const card = pageRoot.querySelector(`[data-step-card="${step.id}"]`);
      if (!card) continue;

      if (step.moduleId === 'weetools' && (step.status === 'Running' || step.status === 'Completed')) {
        if (step.id === 'WeeToolsSyscon') {
          const { s1, s2 } = computeSysconPhases(step.phaseIndex || 0, step.phasePercent || 0, step.status === 'Completed');
          patchPhaseBar(card, 's1', s1);
          patchPhaseBar(card, 's2', s2);
        } else {
          const pct = step.status === 'Completed' ? 100 : (step.progressPercent || 0);
          patchPhaseBar(card, 'nor', pct);
        }
      }

      const msgEl = card.querySelector('[data-step-msg]');
      if (msgEl && step.status === 'Running') {
        msgEl.textContent = step.statusMessage || '';
        msgEl.classList.toggle('hidden', !step.statusMessage);
      }
    }
  }

  function render() {
    if (!state) return;

    updateChrome();

    const active = document.activeElement;
    if (ui.activeView === 'settings' && active && active.closest('#page-root') && active.matches('input, select, textarea')) {
      renderModals();
      return;
    }

    const pageRoot = document.getElementById('page-root');
    const structKey = buildPageStructureKey();
    if (structKey && structKey === ui.lastPageStructKey) {
      patchSubStepCardsInPlace(pageRoot);
      renderModals();
      void syncTeensyStandby(false);
      return;
    }

    ui.lastPageStructKey = structKey;
    if (ui.activeView === 'wizard') pageRoot.innerHTML = renderWizard();
    else if (ui.activeView === 'teensy') pageRoot.innerHTML = renderModuleView('teensy');
    else if (ui.activeView === 'weetools') pageRoot.innerHTML = renderModuleView('weetools');
    else if (ui.activeView === 'logs') pageRoot.innerHTML = renderLogsView();
    else if (ui.activeView === 'settings') pageRoot.innerHTML = renderSettingsView();

    applyIcons(pageRoot);
    renderModals();
    void syncTeensyStandby(false);
  }

  document.addEventListener('keydown', ev => {
    if (ev.key === 'Escape' && (ui.aboutOpen || ui.confirmResetOpen)) {
      ui.aboutOpen = false;
      ui.confirmResetOpen = false;
      renderModals();
    }
  });

  document.addEventListener('click', async ev => {
    const refreshLink = ev.target.closest('#btn-refresh-hw');
    if (refreshLink) {
      ev.preventDefault();
      try {
        await invokeHost('refreshHardware');
        showToast('Status USB atualizado.');
      } catch (err) {
        showToast(err.message, true);
      }
      return;
    }

    const navBtn = ev.target.closest('.nav-item[data-view]');
    if (navBtn) {
      ui.activeView = navBtn.dataset.view;
      if (ui.activeView === 'settings' && state) {
        ui.settingsDraft = structuredClone(state.settings);
      }
      render();
      return;
    }

    if (ev.target instanceof Element && ev.target.classList.contains('modal-back')) {
      ui.aboutOpen = false;
      ui.confirmResetOpen = false;
      renderModals();
      return;
    }

    const el = ev.target.closest('[data-act]');
    if (!el) return;
    const act = el.dataset.act;

    try {
      switch (act) {
        case 'nav':
          ui.activeView = el.dataset.view;
          if (ui.activeView === 'settings' && state) ui.settingsDraft = structuredClone(state.settings);
          render();
          break;

        case 'open-about':
          ui.aboutOpen = true;
          renderModals();
          break;

        case 'open-url':
          await invokeHost('openUrl', { url: el.dataset.url });
          break;

        case 'go-stage': {
          const stageNum = Number(el.dataset.stage);
          const res = await invokeHost('setStage', { stage: stageNum, enforceChecklists: true });
          if (res && !res.allowed && res.message) showToast(res.message, true);
          break;
        }

        case 'set-s2-tab':
          ui.stage2Tab = el.dataset.tab;
          render();
          break;

        case 'resume-teensy-standby':
          await syncTeensyStandby(true);
          break;

        case 'go-teensy-for-syscon':
          if (ui.activeView === 'wizard') ui.stage2Tab = 'teensy';
          else ui.activeView = 'teensy';
          render();
          await syncTeensyStandby(true);
          break;

        case 'go-weetools-tab':
          if (ui.activeView === 'wizard') ui.stage2Tab = 'weetools';
          else ui.activeView = 'weetools';
          render();
          break;

        case 'run-substep': {
          const stepId = el.dataset.step;
          const res = await invokeHost('runSubStep', { stepId });
          if (res?.requiresSpecification) {
            showToast(`${res.summary} (${res.errorDetail || ''})`);
          } else if (res && !res.success) {
            showToast(`${res.summary} ${res.errorDetail || ''}`, true);
          } else if (res?.success) {
            showToast(res.summary);
          }
          break;
        }

        case 'cancel-job':
          await invokeHost('cancelJob');
          break;

        case 'ask-reset':
          ui.confirmResetOpen = true;
          renderModals();
          break;

        case 'confirm-reset': {
          ui.confirmResetOpen = false;
          renderModals();
          const newSnap = await invokeHost('resetWorkflow');
          if (newSnap) state = newSnap;
          ui.activeView = 'wizard';
          ui.stage2Tab = 'teensy';
          render();
          showToast('Fluxo reiniciado para a Etapa 1.');
          break;
        }

        case 'close-modal':
          ui.aboutOpen = false;
          ui.confirmResetOpen = false;
          renderModals();
          break;

        case 'set-log-filter':
          ui.logFilter = el.dataset.filter;
          render();
          break;

        case 'open-logs-dir':
          await invokeHost('openLogsFolder');
          break;

        case 'clear-logs':
          await invokeHost('clearLogs');
          break;

        case 'pick-file': {
          const field = el.dataset.field;
          const currentPath = ui.settingsDraft?.[field] || '';
          const res = await invokeHost('pickFile', { key: el.dataset.key, currentPath });
          if (res && !res.cancelled && res.path) {
            ui.settingsDraft[field] = res.path;
            await invokeHost('saveSettings', ui.settingsDraft);
            showToast('Caminho atualizado e validado.');
          }
          break;
        }

        case 'autodetect-settings': {
          const newSnap = await invokeHost('autoDetectSettings');
          if (newSnap) state = newSnap;
          if (state) ui.settingsDraft = structuredClone(state.settings);
          render();
          showToast('Autodetecção de arquivos executada.');
          break;
        }

        case 'save-settings':
          await invokeHost('saveSettings', ui.settingsDraft);
          showToast('Configurações salvas.');
          break;
      }
    } catch (err) {
      showToast(err.message || 'Erro inesperado.', true);
    }
  });

  document.addEventListener('change', async ev => {
    const check = ev.target.closest('input[data-act="toggle-check"]');
    if (check) {
      try {
        await invokeHost('toggleChecklist', { itemId: check.dataset.id, checked: check.checked });
      } catch (err) {
        showToast(err.message, true);
      }
      return;
    }

    const boolOpt = ev.target.closest('input[data-setting-bool]');
    if (boolOpt && ui.settingsDraft) {
      ui.settingsDraft[boolOpt.dataset.settingBool] = boolOpt.checked;
    }
  });

  document.addEventListener('input', ev => {
    const search = ev.target.closest('#log-search-input');
    if (search) {
      ui.logSearch = search.value;
      const pos = search.selectionStart;
      render();
      const restored = document.getElementById('log-search-input');
      if (restored) {
        restored.focus();
        if (typeof pos === 'number') restored.setSelectionRange(pos, pos);
      }
      return;
    }

    const field = ev.target.closest('input[data-setting-field]');
    if (field && ui.settingsDraft) {
      ui.settingsDraft[field.dataset.settingField] = field.value;
    }
  });

  document.addEventListener('DOMContentLoaded', async () => {
    document.getElementById('brand-mark').innerHTML = BRAND_MARK_SVG;
    applyIcons(document);
    try {
      state = await invokeHost('init');
      ui.settingsDraft = structuredClone(state.settings);
      render();
    } catch (err) {
      showToast(err.message || 'Falha ao carregar estado inicial.', true);
    }
  });
})();
