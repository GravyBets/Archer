'use strict';

/*
 * Archer Presence — browser-only optional voice and visual state.
 * No cloud wake word, outbound calls, recordings archive, or silent microphone access.
 * Speech recognition may be handled by the browser/vendor; don't dictate secrets.
 */
(() => {
  const el = id => document.getElementById(id);
  const stage = el('archerPresence');
  const mic = el('voiceInputButton');
  const orb = el('orbButton');
  const readToggle = el('voiceReadToggle');
  const stopButton = el('voiceStopButton');
  const replayButton = el('voiceReplayButton');
  const testVoiceButton = el('voiceTestButton');
  const voiceDiagnosticStatus = el('voiceDiagnosticStatus');
  const copyDiagnosticsButton = el('voiceCopyDiagnostics');
  const note = el('voiceSupportNote');
  const voicePicker = el('voiceChoiceSelect');
  const rateSlider = el('voiceRateSlider');
  const rateValue = el('voiceRateValue');
  const accentStatus = el('voiceAccentStatus');
  const input = el('chatText');
  const handsFreeToggle = el('voiceHandsFreeToggle');
  const wakeToggle = el('voiceWakeToggle');
  const autoStandbyToggle = el('voiceAutoStandbyToggle');
  let autoStandbyAttempted = false;
  const wakeIndicator = el('voiceWakeIndicator');
  let desktopVoice = null; // status only; native speech is owned by the Windows tray process
  const pauseSlider = el('voicePauseSlider');
  const pauseValue = el('voicePauseValue');
  const endConversationButton = el('voiceEndConversation');

  const SpeechRecognitionCtor = window.SpeechRecognition || window.webkitSpeechRecognition;
  const hasSpeechOut = 'speechSynthesis' in window && 'SpeechSynthesisUtterance' in window;

  let recognition = null;
  let listening = false;
  let speaking = false;
  let hasFailures = false;
  let stoppedByUser = false;
  let initialTranscript = '';
  let carriedTranscript = '';
  let currentTranscript = '';
  let voiceSessionActive = false; // explicit activation or saved, permission-checked standby
  let sendingVoiceTurn = false;
  let sendAfterRecognitionEnd = false;
  let waitingForVoiceReply = false;
  let wakeConversationActive = false; // 'Hey Archer' activates normal conversation until idle
  let wakePrefixPending = false; // strip the activation phrase from the first turn only
  let wakeInactivityTimer = null;
  const WAKE_IDLE_MS = 2 * 60 * 1000;
  const WAKE_PHRASE = /\bhey[\s,.!?:;-]+archer\b[\s,.!?:;-]*/i;
  let silenceTimer = null;
  let restartTimer = null;
  let recognitionRestarts = 0;
  let recentVoiceError = false;
  let transientError = false;
  let lastReply = '';
  let playbackGeneration = 0;
  // Only an explicitly activated hands-free session may wait for this phrase.
  // This is an ordinary browser speech transcript, not a secure offline wake engine.
  let availableVoices = [];
  let selectedVoiceUri = '';

  const getPreference = key => { try { return window.localStorage.getItem(key); } catch { return null; } };
  const setPreference = (key, value) => { try { window.localStorage.setItem(key, value); } catch { /* privacy mode */ } };
  readToggle.checked = getPreference('archer.voice.readAloud') === 'yes';
  handsFreeToggle.checked = getPreference('archer.voice.handsFree') === 'yes';
  wakeToggle.checked = getPreference('archer.voice.wake') === 'yes';
  wakeToggle.disabled = !handsFreeToggle.checked;
  autoStandbyToggle.checked = getPreference('archer.voice.autoStandby') === 'yes' && wakeEnabled();
  autoStandbyToggle.disabled = !SpeechRecognitionCtor;
  const validPause = value => Number.isFinite(value) &&
    value >= 0.5 && value <= 30 && value * 2 === Math.round(value * 2);
  const savedPause = Number(getPreference('archer.voice.pauseSeconds'));
  let pauseEdited = false;
  let pauseSaveTimer = null;
  const setPauseDisplay = value => {
    pauseSlider.value = String(value);
    pauseValue.textContent = value + ' sec';
  };
  setPauseDisplay(validPause(savedPause) ? savedPause : 1.5);
  // Windows tray voice and browser speech share one persisted local setting.
  // The API never starts listening; native changes are picked up by its loop.
  if (typeof window.fetch === 'function') {
    window.fetch('/api/desktop-voice/preferences', {cache:'no-store'})
      .then(response => response.ok ? response.json() : null)
      .then(settings => {
        if (!pauseEdited && settings && validPause(settings.pauseSeconds)) {
          setPauseDisplay(settings.pauseSeconds);
          setPreference('archer.voice.pauseSeconds', String(settings.pauseSeconds));
        }
      }).catch(() => { /* browser voice remains usable offline */ });
  }
  pauseSlider.addEventListener('input', () => {
    pauseEdited = true;
    const raw = Number(pauseSlider.value);
    const value = Number.isFinite(raw)
      ? Math.round(Math.min(30, Math.max(0.5, raw)) * 2) / 2
      : 1.5;
    setPauseDisplay(value);
    setPreference('archer.voice.pauseSeconds', String(value));
    if (voiceSessionActive && recognizedVoiceText()) armSilenceTimer();
    if (typeof window.fetch === 'function') {
      if (pauseSaveTimer !== null) window.clearTimeout(pauseSaveTimer);
      pauseSaveTimer = window.setTimeout(async () => {
        pauseSaveTimer = null;
        try {
          const response = await window.fetch('/api/desktop-voice/preferences', {
            method:'POST', headers:{'Content-Type':'application/json'},
            body:JSON.stringify({pauseSeconds:value})
          });
          if (!response.ok) throw Error('Voice preference was not saved');
          pauseValue.title = 'Saved for browser and Windows voice';
        } catch {
          pauseValue.title = 'Browser setting saved. Windows voice preference could not be updated.';
        }
      }, 180);
    }
  });
  handsFreeToggle.addEventListener('change', () => {
    setPreference('archer.voice.handsFree', handsFreeToggle.checked ? 'yes' : 'no');
    wakeToggle.disabled = !handsFreeToggle.checked;
    if (!handsFreeToggle.checked) { disableAutoStandby(); endVoiceConversation(false); }
  });
  wakeToggle.addEventListener('change', () => {
    setPreference('archer.voice.wake', wakeToggle.checked ? 'yes' : 'no');
    if (!wakeToggle.checked) disableAutoStandby();
    // Do not reinterpret an already captured transcript after mode changes.
    if (voiceSessionActive) {
      endVoiceConversation(false);
      note.textContent = 'Wake phrase setting updated. Select Speak again to restart.';
    }
  });

  function disableAutoStandby() {
    autoStandbyToggle.checked = false;
    autoStandbyAttempted = true;
    setPreference('archer.voice.autoStandby', 'no');
  }

  autoStandbyToggle.addEventListener('change', () => {
    if (!autoStandbyToggle.checked) {
      disableAutoStandby();
      endVoiceConversation();
      return;
    }
    if (!window.confirm('Enable microphone standby when Archer opens? Your browser speech provider may process audio while waiting for “Hey Archer”. Stop or leave the tab to end listening.')) {
      disableAutoStandby();
      return;
    }
    endVoiceConversation();
    handsFreeToggle.checked = true;
    wakeToggle.checked = true;
    wakeToggle.disabled = false;
    setPreference('archer.voice.handsFree', 'yes');
    setPreference('archer.voice.wake', 'yes');
    setPreference('archer.voice.autoStandby', 'yes');
    autoStandbyAttempted = false;
    if (!el('archerView').classList.contains('hidden') && !input.value.trim() && !desktopVoice?.running) {
      autoStandbyAttempted = true;
      startListening();
    } else {
      note.textContent = 'Standby is enabled. Return to Conversation to listen.';
    }
  });

  async function maybeStartAutoStandby() {
    if (autoStandbyAttempted || !autoStandbyToggle.checked || !wakeEnabled() ||
        desktopVoice?.running !== false || !recognition || document.hidden ||
        !el('archerView')?.classList || el('archerView').classList.contains('hidden') ||
        appState.busy || voiceSessionActive || listening || speaking || input.value.trim()) return;
    autoStandbyAttempted = true;
    try {
      const permission = await navigator.permissions.query({name:'microphone'});
      if (permission.state === 'granted' && autoStandbyToggle.checked && wakeEnabled() &&
          !desktopVoice?.running && !document.hidden && !el('archerView').classList.contains('hidden') &&
          !appState.busy && !voiceSessionActive && !listening && !speaking && !input.value.trim()) {
        startListening();
      } else {
        note.textContent = 'Standby is enabled. If your browser requires permission, select Speak once.';
      }
    } catch {
      note.textContent = 'This browser needs a manual Speak tap to enable its microphone.';
    }
  }

  // Default to a conversational pace; keep the preference locally per browser.
  // Invalid/old preferences cannot push Web Speech rate beyond the offered range.
  const savedRate = Number(getPreference('archer.voice.rate'));
  const speakingRate = Number.isFinite(savedRate) && savedRate >= 0.80 && savedRate <= 1.65
    ? Math.round(savedRate * 20) / 20 : 1.25;
  rateSlider.value = String(speakingRate);
  rateValue.textContent = speakingRate.toFixed(2) + '×';
  rateSlider.addEventListener('input', () => {
    const value = Math.min(1.65, Math.max(0.80, Number(rateSlider.value) || 1.25));
    rateValue.textContent = value.toFixed(2) + '×';
    setPreference('archer.voice.rate', value.toFixed(2));
  });

  function statusText(value, hint = '') {
    el('presenceStatus').textContent = value;
    if (hint) el('presenceHint').textContent = hint;
  }

  function setState(value, hint = '') {
    stage.dataset.state = value;
    const descriptions = {
      idle: 'Standing by',
      listening: 'Listening',
      thinking: 'Thinking',
      responding: 'Responding',
      speaking: 'Speaking',
      alert: 'Attention needed',
      error: 'Something went wrong'
    };
    statusText(descriptions[value] || 'Standing by', hint);
    el('conversationMode').textContent = ({
      idle: 'TEXT READY', listening: 'MIC ACTIVE', thinking: 'PROCESSING',
      responding: 'REPLY READY', speaking: 'VOICE OUTPUT', alert: 'TASK ALERT', error: 'CHECK STATUS'
    })[value] || 'TEXT READY';
    mic.setAttribute('aria-pressed', listening || voiceSessionActive ? 'true' : 'false');
    mic.textContent = (listening || voiceSessionActive) ? '■ Stop listening' : '🎙 Speak';
    endConversationButton.disabled = !(voiceSessionActive || waitingForVoiceReply || listening);
    // This visible state distinguishes 'mic is on but waiting for wake'
    // from 'conversation active'; browser speech events are not infallible.
    const wakeState = !voiceSessionActive ? 'off' :
      !listening && !speaking && !appState.busy && !waitingForVoiceReply
        ? 'reconnecting' :
      !wakeEnabled() ? 'open' : wakeConversationActive ? 'awake' : 'standby';
    wakeIndicator.dataset.state = wakeState;
    wakeIndicator.textContent = ({
      off: 'Voice off',
      reconnecting: 'Microphone starting / reconnecting',
      open: 'Listening · no wake phrase',
      awake: 'Awake · talk normally',
      standby: 'Standby · say “Hey Archer”'
    })[wakeState];
    if (desktopVoice?.running) renderDesktopVoice();
    updateVoiceDiagnostics();
  }

  function renderDesktopVoice() {
    if (!desktopVoice?.running) return;
    const captions = {
      starting: 'Desktop voice starting',
      standby: 'Desktop · Say “Hey Archer”',
      awake: 'Desktop · Awake, talk normally',
      thinking: 'Desktop · Thinking',
      speaking: 'Desktop · Speaking',
      paused: 'Desktop · Microphone paused'
    };
    const state = desktopVoice.status || 'starting';
    wakeIndicator.dataset.state = state === 'awake' ? 'awake' :
      state === 'standby' ? 'standby' : state === 'paused' ? 'off' : 'reconnecting';
    wakeIndicator.textContent = captions[state] || 'Desktop voice active';
    wakeIndicator.title = desktopVoice.detail || '';
  }

  function setDesktopVoiceStatus(status) {
    desktopVoice = status || null;
    const nativeActive = !!status?.running;
    // Native voice handles the microphone and text-to-speech directly.
    // Do not expose duplicate browser microphone controls that need clicking
    // or pretend the browser pause/rate sliders configure native SAPI.
    mic.hidden = nativeActive;
    endConversationButton.hidden = nativeActive;
    // Keep the pause slider visible: unlike the browser-only microphone
    // controls it now updates the native Windows listener as well.
    for (const control of [handsFreeToggle, wakeToggle, autoStandbyToggle]) {
      const label = control.closest('label');
      if (label) label.hidden = nativeActive;
    }
    if (nativeActive && voiceSessionActive) endVoiceConversation(false);
    if (nativeActive) {
      note.textContent = 'Windows voice starts with Archer. Just say “Hey Archer”. ' +
        'Adjust the pause above, or right-click the tray icon to pause the microphone. ' +
        'Native Windows recognition and voice playback may differ from browser voices.';
      renderDesktopVoice();
    } else if (status?.status === 'error') {
      wakeIndicator.dataset.state = 'error';
      wakeIndicator.textContent = 'Desktop microphone unavailable';
      wakeIndicator.title = status.detail || '';
      note.textContent = status.detail || 'Windows desktop voice needs attention.';
    } else if (!voiceSessionActive && !listening && !speaking && !appState.busy) {
      settle();
    }
    if (!nativeActive) void maybeStartAutoStandby();
    updateVoiceDiagnostics();
  }

  // Only non-sensitive, non-transcript fields: safe to copy for bug reports.
  function buildVoiceDiagnostics() {
    const selected = availableVoices.find(v => v.voiceURI === selectedVoiceUri);
    const audio = selected
      ? selected.name + ' (' + selected.lang + ')'
      : 'No explicitly selected English voice';
    const micState = desktopVoice?.running ? 'Native experimental listener active' :
      voiceSessionActive && listening ? 'Browser listening' :
      voiceSessionActive ? 'Browser waiting or reconnecting' : 'Microphone off';
    return [
      'Voice mode: ' + (desktopVoice?.running ? 'experimental Windows SAPI' : 'browser Web Speech'),
      'Browser recognition supported: ' + (SpeechRecognitionCtor ? 'yes' : 'no'),
      'Browser playback supported: ' + (hasSpeechOut ? 'yes' : 'no'),
      'Selected voice: ' + audio,
      'Speaking pace: ' + rateSlider.value + 'x',
      'Pause before reply: ' + pauseSlider.value + ' seconds',
      'Microphone: ' + micState,
      'Wake state: ' + (wakeConversationActive ? 'awake' : 'standby/off'),
      'Legacy Windows voice is not enabled by default'
    ].join('\n');
  }

  function updateVoiceDiagnostics() {
    voiceDiagnosticStatus.textContent = buildVoiceDiagnostics();
  }

  function settle() {
    if (listening || speaking || appState.busy || transientError) return;
    setState(hasFailures ? 'alert' : 'idle',
      hasFailures ? 'A mission task failed. Open Attention for details.' :
        'Select the orb or type below to talk with Archer.');
  }

  function softError(message) {
    transientError = true;
    setState('error', message);
    window.setTimeout(() => {
      transientError = false;
      settle();
    }, 3800);
  }

  function voiceScore(voice) {
    const label = voice.name || '';
    const locale = (voice.lang || '').toLowerCase();
    if (locale !== 'en-gb') return -9999;
    let score = 100;
    if (/natural|neural|premium|online/i.test(label)) score += 45;
    if (/ryan|george|oliver|daniel|\\bmale\\b/i.test(label)) score += 70;
    if (/hazel|sonia|libby|susan|female/i.test(label)) score -= 60;
    return score;
  }

  function chooseVoices() {
    if (!hasSpeechOut) return;
    const voices = window.speechSynthesis.getVoices();
    if (!voices.length) {
      // Providers may temporarily remove all voices. Never keep a stale
      // voice object around: some browsers silently use a system fallback.
      availableVoices = [];
      selectedVoiceUri = '';
      testVoiceButton.disabled = true;
      voicePicker.replaceChildren();
      accentStatus.textContent = 'Searching for installed British voices…';
      updateVoiceDiagnostics();
      return;
    }
    availableVoices = voices;
    const best = voices.filter(v => (v.lang || '').toLowerCase() === 'en-gb')
      .sort((a, b) => voiceScore(b) - voiceScore(a));
    const saved = getPreference('archer.voice.uri');
    // An explicitly selected fallback is respected. Otherwise, never
    // silently switch to a robotic default if an en-GB voice disappears.
    const chosen = (saved && voices.find(v => v.voiceURI === saved)) || best[0] || null;
    selectedVoiceUri = chosen?.voiceURI || '';
    testVoiceButton.disabled = !chosen;

    voicePicker.replaceChildren();
    for (const voice of [
      ...best, ...voices.filter(v => !best.includes(v) && (v.lang || '').toLowerCase().startsWith('en'))
    ]) {
      const option = document.createElement('option');
      option.value = voice.voiceURI;
      option.textContent = voice.name + ' (' + voice.lang + ')';
      voicePicker.appendChild(option);
    }
    if (!voicePicker.options.length) {
      const option = document.createElement('option');
      option.value = selectedVoiceUri;
      option.textContent = 'Choose a voice explicitly';
      voicePicker.appendChild(option);
    }
    voicePicker.value = selectedVoiceUri;
    const british = (chosen?.lang || '').toLowerCase() === 'en-gb';
    const maleLikely = /ryan|george|oliver|daniel|\\bmale\\b/i.test(chosen?.name || '');
    accentStatus.textContent = !chosen
      ? 'No British voice is available. I will not silently play a robotic fallback; choose a voice manually.'
      : british
      ? (maleLikely
        ? 'Selected a British voice that may sound masculine. Preview with Read last reply.'
        : 'British voice selected. Its gender and naturalness depend on your browser.')
      : 'The voice you explicitly selected is not British English.';
    updateVoiceDiagnostics();
  }

  voicePicker.addEventListener('change', () => {
    selectedVoiceUri = voicePicker.value;
    setPreference('archer.voice.uri', selectedVoiceUri);
    testVoiceButton.disabled = !availableVoices.some(v => v.voiceURI === selectedVoiceUri);
    const selected = availableVoices.find(v => v.voiceURI === selectedVoiceUri);
    accentStatus.textContent = selected
      ? ((selected.lang || '').toLowerCase() === 'en-gb'
        ? 'Using British English: ' + selected.name
        : 'Not a British English voice: ' + selected.name)
      : 'Selected voice unavailable; no silent fallback will be used.';
    updateVoiceDiagnostics();
  });

  function continueConversationAfterReply() {
    if (!(waitingForVoiceReply && voiceSessionActive && handsFreeToggle.checked)) return;
    waitingForVoiceReply = false;
    // Idle time begins after Archer finishes answering, never mid-response.
    resetWakeInactivityTimer();
    window.setTimeout(() => {
      if (voiceSessionActive && !appState.busy && !document.hidden)
        beginVoiceTurn();
    }, 300);
  }

  function stopSpeech() {
    // Invalidate callbacks before cancel(), which may synchronously or later
    // emit an end/error from an earlier utterance.
    playbackGeneration++;
    if (hasSpeechOut) window.speechSynthesis.cancel();
    speaking = false;
    stopButton.disabled = true;
    settle();
  }

  function say(text, forcePlayback = false) {
    if (text) lastReply = text;
    replayButton.disabled = !lastReply || !hasSpeechOut;
    if ((!readToggle.checked && !forcePlayback) || !hasSpeechOut || !text) {
      setState('responding', 'Archer replied. Read the conversation below.');
      window.setTimeout(() => {
        settle();
        continueConversationAfterReply();
      }, 300);
      return;
    }
    stopSpeech();
    const clean = spokenText(text);
    if (!clean) { settle(); continueConversationAfterReply(); return; }
    // Browser TTS engines can truncate very long utterances.
    const clipped = clean.length > 1800;
    const utterance = new SpeechSynthesisUtterance(clipped ? clean.slice(0, 1800) : clean);
    const chosen = availableVoices.find(v => v.voiceURI === selectedVoiceUri);
    if (!chosen) {
      note.textContent = 'The selected voice is unavailable. Choose an English voice in Voice settings; no robotic system fallback will play.';
      setState('responding', 'The reply is available as text.');
      window.setTimeout(() => {
        settle();
        continueConversationAfterReply();
      }, 300);
      return;
    }
    utterance.voice = chosen;
    utterance.lang = chosen.lang;
    utterance.rate = Math.min(1.65, Math.max(0.80, Number(rateSlider.value) || 1.25));
    utterance.pitch = 0.96;
    utterance.volume = 1;
    const generation = playbackGeneration;
    utterance.onstart = () => {
      if (generation !== playbackGeneration) return;
      speaking = true;
      clearWakeInactivityTimer();
      stopButton.disabled = false;
      setState('speaking', 'Archer is speaking.');
    };
    utterance.onend = () => {
      if (generation !== playbackGeneration) return;
      speaking = false;
      stopButton.disabled = true;
      if (clipped) note.textContent = 'Only the first portion of a long reply was read; full text is shown above.';
      settle();
      if (voiceSessionActive && wakeConversationActive && !waitingForVoiceReply)
        resetWakeInactivityTimer();
      continueConversationAfterReply();
    };
    utterance.onerror = event => {
      if (generation !== playbackGeneration) return;
      speaking = false;
      stopButton.disabled = true;
      if (event.error === 'canceled' || event.error === 'interrupted') {
        settle();
        continueConversationAfterReply();
        return;
      }
      if (voiceSessionActive) endVoiceConversation(false);
      softError('Browser voice playback failed. You can still read the reply.');
    };
    window.speechSynthesis.speak(utterance);
  }

  // The model is instructed to speak plain prose. This is a conservative
  // text-to-speech fallback when it accidentally returns written formatting;
  // the original answer remains visible and saved unchanged.
  function spokenText(text) {
    return String(text)
      .replace(/\[([^\]]+)\]\(https?:\/\/[^)]+\)/g, '$1')
      .replace(/https?:\/\/\S+/g, 'a link')
      .replace(/^\s{0,3}#{1,6}\s+/gm, '')
      .replace(/^\s*(?:[-*•]|\d+[.)])\s+/gm, '')
      .replace(/[\x60*_]+/g, '')
      .replace(/\r?\n+/g, '; ')
      .replace(/:\s*;/g, ': ')
      .replace(/\s+/g, ' ')
      .trim();
  }

  function clearWakeInactivityTimer() {
    if (wakeInactivityTimer !== null) window.clearTimeout(wakeInactivityTimer);
    wakeInactivityTimer = null;
  }

  function resetWakeInactivityTimer() {
    clearWakeInactivityTimer();
    if (!voiceSessionActive || !wakeEnabled() || !wakeConversationActive) return;
    wakeInactivityTimer = window.setTimeout(() => {
      wakeInactivityTimer = null;
      if (!voiceSessionActive || !wakeEnabled() || !wakeConversationActive) return;
      if (appState.busy || sendingVoiceTurn || waitingForVoiceReply || speaking) return;
      wakeConversationActive = false;
      wakePrefixPending = false;
      clearSilenceTimer();
      // Do not submit partial, abandoned text after Archer returns to standby.
      initialTranscript = '';
      carriedTranscript = '';
      currentTranscript = '';
      input.value = '';
      // Abort/restart Web Speech to flush any retained recognition results,
      // including an old "Hey Archer" that must not reactivate the session.
      if (listening && recognition) {
        try { recognition.abort(); } catch { /* recognition already ending */ }
      }
      setState('listening', 'Two minutes idle. Say “Hey Archer” to talk again.');
    }, WAKE_IDLE_MS);
  }

  function clearSilenceTimer() {
    if (silenceTimer !== null) window.clearTimeout(silenceTimer);
    silenceTimer = null;
  }

  function clearRestartTimer() {
    if (restartTimer !== null) window.clearTimeout(restartTimer);
    restartTimer = null;
  }

  function wakeEnabled() { return handsFreeToggle.checked && wakeToggle.checked; }

  function rawVoiceText() {
    return [initialTranscript, carriedTranscript, currentTranscript]
      .filter(Boolean).join(' ').trim().slice(-3000);
  }

  function recognizedVoiceText() {
    const raw = rawVoiceText();
    if (!wakeEnabled()) return raw;
    if (!wakeConversationActive) return '';
    // During activation, remove ambient words before the wake phrase and
    // strip that phrase itself. Later turns need no wake phrase at all.
    if (wakePrefixPending) {
      const wake = WAKE_PHRASE.exec(raw);
      // Some browser engines replace their recognition result buffer between
      // "Hey Archer" and the rest of the sentence, rather than appending it.
      return wake ? raw.slice(wake.index + wake[0].length).trim() : raw;
    }
    return raw.replace(/^\s*hey[\s,.!?:;-]+archer\b[\s,.!?:;-]*/i, '').trim();
  }

  function displayVoiceText() {
    input.value = recognizedVoiceText();
  }

  function commitCurrentTranscript() {
    if (currentTranscript.trim()) {
      carriedTranscript = [carriedTranscript, currentTranscript.trim()]
        .filter(Boolean).join(' ').trim().slice(0, 3000);
      currentTranscript = '';
    }
    displayVoiceText();
  }

  function armSilenceTimer() {
    clearSilenceTimer();
    if (!voiceSessionActive || !handsFreeToggle.checked || !recognizedVoiceText()) return;
    silenceTimer = window.setTimeout(() => {
      silenceTimer = null;
      if (!voiceSessionActive || appState.busy || !handsFreeToggle.checked ||
          !recognizedVoiceText()) return;
      // Wait for browser's last finalized recognition event, then auto-send
      // exactly one owner-spoken turn. No mission is executed by the mic.
      sendAfterRecognitionEnd = true;
      clearRestartTimer();
      if (listening) {
        try { recognition.stop(); }
        catch { finishRecognizedTurn(); }
      } else {
        finishRecognizedTurn();
      }
    }, (validPause(Number(pauseSlider.value)) ? Number(pauseSlider.value) : 1.5) * 1000);
  }

  function stopRecognition() {
    stoppedByUser = true;
    clearRestartTimer();
    if (recognition && listening) {
      try { recognition.abort(); }
      catch { /* already ended */ }
    }
    listening = false;
  }

  function endVoiceConversation(stopAudio = true) {
    autoStandbyAttempted = true; // explicit stop/navigation must not be undone by polling
    voiceSessionActive = false;
    waitingForVoiceReply = false;
    sendingVoiceTurn = false;
    sendAfterRecognitionEnd = false;
    clearSilenceTimer();
    clearWakeInactivityTimer();
    wakeConversationActive = false;
    wakePrefixPending = false;
    stopRecognition();
    if (stopAudio) stopSpeech();
    settle();
    endConversationButton.disabled = true;
    mic.setAttribute('aria-pressed', 'false');
    mic.textContent = '🎙 Speak';
  }

  function finishRecognizedTurn() {
    if (!sendAfterRecognitionEnd) return;
    sendAfterRecognitionEnd = false;
    clearSilenceTimer();
    clearRestartTimer();
    commitCurrentTranscript();
    if (!voiceSessionActive || !handsFreeToggle.checked ||
        appState.busy || !input.value.trim()) return;
    clearWakeInactivityTimer();
    wakePrefixPending = false;
    sendingVoiceTurn = true;
    // This calls the same local /api/chat handler as pressing Send.
    // All existing model spending limits still apply.
    el('chatForm').requestSubmit();
  }

  function resumeRecognition() {
    if (!voiceSessionActive || listening || appState.busy || document.hidden ||
        sendAfterRecognitionEnd) return;
    if (recognitionRestarts >= 200) {
      endVoiceConversation(false);
      softError('Browser speech recognition kept stopping. Start again manually.');
      return;
    }
    recognitionRestarts += 1;
    currentTranscript = '';
    try { recognition.start(); }
    catch {
      endVoiceConversation(false);
      softError('Browser would not restart the microphone. Tap Speak to retry.');
    }
  }

  function beginVoiceTurn() {
    if (!recognition || appState.busy || document.hidden) return;
    // A wake-phrase session must never reuse unsent manual/dictation input.
    initialTranscript = wakeEnabled() ? '' : input.value.trim();
    if (wakeEnabled()) input.value = '';
    carriedTranscript = '';
    currentTranscript = '';
    sendAfterRecognitionEnd = false;
    sendingVoiceTurn = false;
    recentVoiceError = false;
    recognitionRestarts = 0;
    stoppedByUser = false;
    clearSilenceTimer();
    clearRestartTimer();
    recognition.continuous = voiceSessionActive;
    recognition.interimResults = true;
    try { recognition.start(); }
    catch {
      endVoiceConversation(false);
      softError('The microphone could not start. Check browser microphone permissions.');
    }
  }

  function startListening() {
    if (desktopVoice?.running) return; // No Speak button needed for Windows companion.
    if (!recognition) {
      input.focus();
      softError('Speech recognition is not available in this browser. Type your message instead.');
      return;
    }
    if (appState.busy) return;
    if (listening || voiceSessionActive) {
      endVoiceConversation();
      return;
    }
    stopSpeech();
    // Hands-free starts with a deliberate activation or saved standby preference.
    voiceSessionActive = handsFreeToggle.checked;
    waitingForVoiceReply = false;
    wakeConversationActive = false;
    wakePrefixPending = false;
    clearWakeInactivityTimer();
    if (voiceSessionActive && hasSpeechOut && !readToggle.checked) {
      readToggle.checked = true;
      setPreference('archer.voice.readAloud', 'yes');
    }
    beginVoiceTurn();
  }

  function prepareSend() {
    const wasVoiceTurn = voiceSessionActive && sendingVoiceTurn;
    clearSilenceTimer();
    clearRestartTimer();
    stopRecognition();
    sendAfterRecognitionEnd = false;
    sendingVoiceTurn = false;
    if (wasVoiceTurn) {
      waitingForVoiceReply = true;
    } else if (voiceSessionActive) {
      // Typing and manually sending does not silently resume the mic.
      endVoiceConversation(false);
    }
    return wasVoiceTurn;
  }

  if (SpeechRecognitionCtor) {
    recognition = new SpeechRecognitionCtor();
    recognition.lang = navigator.language || 'en-US';
    recognition.continuous = false;
    recognition.interimResults = true;
    recognition.maxAlternatives = 3;

    recognition.onstart = () => {
      listening = true;
      setState('listening', voiceSessionActive
        ? (wakeEnabled()
            ? (wakeConversationActive
                ? 'Conversation active. Just talk normally; “Hey Archer” returns after two minutes idle.'
                : 'Standby: say “Hey Archer” once to begin. Microphone active in this browser tab.')
            : 'Hands-free: speak naturally; Archer waits for your selected pause.')
        : 'Your microphone is active. Review the transcript before sending.');
    };
    recognition.onresult = event => {
      // Web Speech may mishear "Archer" in its *first* transcript choice.
      // Before activation, look at up to three provider-supplied alternatives.
      // Never turn a generic non-wake transcript into a command, and never
      // treat an AI-generated reply as a voice activation.
      const words = [];
      for (let i = 0; i < event.results.length; i++)
        words.push(event.results[i][0]?.transcript || '');
      let next = words.join(' ').trim();
      if (wakeEnabled() && !wakeConversationActive &&
          !WAKE_PHRASE.test([initialTranscript, carriedTranscript, next].filter(Boolean).join(' '))) {
        searchAlternatives:
        for (let i = 0; i < event.results.length; i++) {
          for (let j = 1; j < Math.min(3, event.results[i].length || 0); j++) {
            const alternate = words.slice();
            alternate[i] = event.results[i][j]?.transcript || '';
            const candidate = alternate.join(' ').trim();
            if (WAKE_PHRASE.test([initialTranscript, carriedTranscript, candidate].filter(Boolean).join(' '))) {
              next = candidate;
              break searchAlternatives;
            }
          }
        }
      }
      if (next !== currentTranscript) {
        currentTranscript = next;
        if (wakeEnabled()) {
          if (!wakeConversationActive && WAKE_PHRASE.test(rawVoiceText())) {
            wakeConversationActive = true;
            wakePrefixPending = true;
            setState('listening', 'Awake. Talk normally until two minutes after your last exchange.');
          }
          // The idle clock resets only for actual speech while awake, not
          // browser recognition restarts or ambient words while in standby.
          if (wakeConversationActive) resetWakeInactivityTimer();
        }
        displayVoiceText();
        if (voiceSessionActive && !sendAfterRecognitionEnd) {
          recognitionRestarts = 0;
          armSilenceTimer();
          if (wakeEnabled() && !recognizedVoiceText()) {
            setState('listening', wakeConversationActive
              ? 'Awake. Just talk normally; I’m listening.'
              : 'Speech detected, but not “Hey Archer”. Try the wake phrase again.');
          }
        }
      }
      input.focus({ preventScroll: true });
    };
    recognition.onerror = event => {
      if (stoppedByUser) return;
      const code = event.error || 'unknown';
      if (code === 'no-speech') return; // Browser sometimes ends after a pause.
      recentVoiceError = true;
      if (['not-allowed', 'service-not-allowed', 'audio-capture',
           'network', 'language-not-supported'].includes(code)) {
        endVoiceConversation(false);
        softError(code === 'not-allowed' || code === 'service-not-allowed'
          ? 'Microphone access was denied. Allow it in browser settings.'
          : 'Microphone service failed (' + code + '). Tap Speak when it is ready.');
      }
    };
    recognition.onend = () => {
      listening = false;
      commitCurrentTranscript();
      if (sendAfterRecognitionEnd) {
        finishRecognizedTurn();
        return;
      }
      if (stoppedByUser || !voiceSessionActive) {
        settle();
        return;
      }
      if (recentVoiceError) {
        endVoiceConversation(false);
        softError('Speech recognition ended unexpectedly. Start it again manually.');
        return;
      }
      // Web Speech engines can end on brief silence. We must distinguish an
      // active microphone from a recognizer that is currently reconnecting.
      // No activation is possible while recognition has ended.
      clearRestartTimer();
      restartTimer = window.setTimeout(() => {
        restartTimer = null;
        resumeRecognition();
      }, 300);
      setState('listening', 'Microphone reconnecting. Speech cannot be heard until it restarts.');
    };
  } else {
    mic.disabled = true;
    handsFreeToggle.disabled = true;
    wakeToggle.disabled = true;
    pauseSlider.disabled = true;
    orb.title = 'Focus the Archer chat input';
    note.textContent = 'Speech recognition is unavailable in this browser. You can type to Archer.';
  }

  if (!hasSpeechOut) {
    readToggle.disabled = true;
    voicePicker.disabled = true;
    rateSlider.disabled = true;
    accentStatus.textContent = 'Spoken playback is unavailable in this browser.';
    readToggle.checked = false;
    if (recognition) note.textContent = 'Speech-to-text available. Speech playback is unavailable in this browser.';
  }

  if (hasSpeechOut) {
    chooseVoices();
    window.speechSynthesis.addEventListener?.('voiceschanged', chooseVoices);
  }
  endConversationButton.addEventListener('click', () => endVoiceConversation());
  mic.addEventListener('click', startListening);
  orb.addEventListener('click', () => {
    if (recognition) startListening();
    else input.focus();
  });
  stopButton.addEventListener('click', () => {
    if (voiceSessionActive) endVoiceConversation();
    else stopSpeech();
  });
  replayButton.addEventListener('click', () => { if (lastReply) say(lastReply, true); });
  testVoiceButton.addEventListener('click', () => {
    // This is an intentionally user-initiated offline voice preview, no model
    // request, microphone use, or chat-history mutation.
    if (!availableVoices.some(v => v.voiceURI === selectedVoiceUri)) return;
    const priorReply = lastReply;
    say('Archer here. How can I help you today?', true);
    lastReply = priorReply;
    replayButton.disabled = !priorReply || !hasSpeechOut;
  });
  copyDiagnosticsButton.addEventListener('click', async () => {
    try {
      await navigator.clipboard.writeText(buildVoiceDiagnostics());
      note.textContent = 'Voice diagnostics copied. No transcript, audio or API key included.';
    } catch {
      note.textContent = 'Clipboard unavailable; diagnostic details remain visible above.';
    }
  });
  readToggle.addEventListener('change', () => {
    setPreference('archer.voice.readAloud', readToggle.checked ? 'yes' : 'no');
    if (!readToggle.checked) {
      stopSpeech();
      continueConversationAfterReply();
    }
  });

  input.addEventListener('keydown', event => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      el('chatForm').requestSubmit();
    }
  });

  function update(data) {
    const missions = data.missions || [];
    const active = missions.filter(m => m.status === 'Running' || m.status === 'Ready').length;
    const today = new Date().toDateString();
    const completedToday = missions.flatMap(m => m.tasks || []).filter(t =>
      t.status === 'Completed' && t.completedAtUtc &&
      new Date(t.completedAtUtc).toDateString() === today).length;
    const failed = missions.flatMap(m => (m.tasks || []).filter(t => t.status === 'Failed')
      .map(t => ({ missionId: m.id, mission: m.title, title: t.title, error: t.lastError || '' })));
    hasFailures = failed.length > 0;

    el('presenceActiveMissions').textContent = active;
    el('presenceTasksToday').textContent = completedToday;
    el('presenceAttentionCount').textContent = failed.length;
    el('attentionIssueCount').textContent = failed.length;
    el('attentionNavCount').textContent = failed.length;
    el('attentionNavCount').classList.toggle('hidden', failed.length === 0);

    const escape = s => String(s ?? '').replace(/[&<>"']/g,
      c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

    el('attentionFailures').innerHTML = failed.length
      ? failed.map(x => '<button type="button" class="attention-item" data-open-mission="' +
        escape(x.missionId) + '"><strong>' + escape(x.mission) + ': ' + escape(x.title) +
        '</strong><small>' + escape(x.error || 'Task failed. Open Mission Control to review or retry.') +
        '</small></button>').join('')
      : '<div class="attention-empty"><strong>No failed mission tasks recorded.</strong>' +
        'This only reflects Archer’s local mission history, not external service health or business incidents.</div>';
    settle();
  }

  window.ArcherPresence = {
    setState,
    setDesktopVoiceStatus,
    update,
    reply: say,
    settle,
    stopSpeech,
    stopListening: endVoiceConversation,
    returnToConversation: () => {
      if (!autoStandbyToggle.checked) return;
      autoStandbyAttempted = false;
      void maybeStartAutoStandby();
    },
    prepareSend,
    failure: message => {
      endVoiceConversation(false);
      softError(message);
    }
  };
  update(appState.data);
  settle();

  // Do not leave an opted-in microphone running in a background tab.
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) endVoiceConversation();
  });
  window.addEventListener('beforeunload', () => {
    endVoiceConversation(false);
    if (hasSpeechOut) window.speechSynthesis.cancel();
  });
})();