(() => {
  'use strict';
  if (window.LocalSpeechPractice) return;
  const css = document.createElement('link');
  css.rel = 'stylesheet'; css.href = 'https://app/Webviews/src/local-speech.css'; document.head.append(css);
  const host = document.createElement('section');
  host.className = 'speech-practice-panel'; host.hidden = true;
  host.setAttribute('role', 'dialog'); host.setAttribute('aria-label', 'Luyện nói');
  host.innerHTML = `<header><strong>Luyện nói</strong><button data-action="close" aria-label="Đóng">×</button></header>
    <div class="speech-reference-row"><div class="speech-reference"></div><button data-action="speak" title="Nghe mẫu cả câu" aria-label="Nghe mẫu cả câu"><svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M11 5 6 9H3v6h3l5 4V5Z"/><path d="M15 8a6 6 0 0 1 0 8m3-11a10 10 0 0 1 0 14"/></svg></button></div>
    <div class="speech-practice-content">
    <p class="speech-model">Pronunciada · offline trên máy</p><p class="speech-status" role="status"></p><div class="speech-score"></div></div>
    <footer><div class="speech-inputs"><label>Microphone<select aria-label="Microphone"></select></label><button data-action="refresh" title="Làm mới danh sách mic">↻</button></div>
    <button data-action="record" class="speech-record">● Bắt đầu ghi</button></footer>`;
  document.body.append(host);
  const $ = s => host.querySelector(s);
  const escape = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  let id = '', text = '', language = 'en', recording = false, busy = false, seconds = 0, timer, callback, starting = false;
  const send = (command, extra = {}) => window.chrome.webview.postMessage({action:'localSpeech', data:JSON.stringify({command, id, ...extra})});
  function controls() {
    $('[data-action="record"]').disabled = busy || starting;
    $('[data-action="record"]').textContent = busy ? 'Đang chấm…' : starting ? 'Đang mở microphone…' : recording ? `■ Dừng và chấm · ${seconds}s` : '● Bắt đầu ghi';
    $('select').disabled = recording || busy || starting;
    $('[data-action="refresh"]').disabled = recording || busy || starting;
  }
  function stopTimer() { clearInterval(timer); timer = null; }
  function close() {
    send('cancel'); stopTimer(); window.speechSynthesis?.cancel(); host.hidden = true; id = ''; recording = busy = starting = false; callback = null;
  }
  function assess() {
    if (!recording || busy) return;
    stopTimer(); recording = false; busy = true; controls();
    send('assess', {text, language});
  }
  function speak(value) {
    if (recording || busy || starting) return;
    window.speechSynthesis?.cancel();
    const utterance = new SpeechSynthesisUtterance(value);
    utterance.lang = ({en:'en-US', de:'de-DE', ja:'ja-JP', ko:'ko-KR', zh:'zh-CN'})[language] || language;
    utterance.rate = .9; window.speechSynthesis?.speak(utterance);
  }
  const percent = value => Math.round(Math.max(0, Math.min(100, Number(value) || 0)));
  function renderScore(result) {
    const best = result.NBest?.[0], score = best?.PronunciationAssessment;
    if (result.RecognitionStatus !== 'Success' || typeof score?.PronScore !== 'number') throw new Error('Không nhận diện được giọng nói rõ ràng. Hãy ghi lại gần mic hơn.');
    const words = best.Words || [];
    const details = [];
    if (typeof score.ProsodyScore === 'number') details.push(`Ngữ điệu: ${percent(score.ProsodyScore)}/100`);
    details.push(...(result.Details?.tips || []));
    for (const word of result.Details?.words || []) {
      details.push(`${word.word}${typeof word.stress === 'number' ? ` | Trọng âm ${percent(word.stress * 100)}%` : ''}: ${(word.phones || []).map(p => `/${p.ipa}/ ${percent(p.prob * 100)}%${p.heard ? ` → /${p.heard}/` : ''}`).join(' · ')}`);
      if (typeof word.tone_prob === 'number') details.push(`${word.word} · Thanh điệu ${percent(word.tone_prob * 100)}%`);
      if (typeof word.length_prob === 'number') details.push(`${word.word} · Trường độ ${percent(word.length_prob * 100)}%`);
      for (const s of word.syllables || []) if (s.tone_expected != null || s.tone_heard != null) details.push(`${s.text}: thanh ${s.tone_expected ?? '—'} → ${s.tone_heard ?? '—'}`);
    }
    details.push(...(result.Details?.warnings || []));
    $('.speech-score').innerHTML = `<strong class="speech-total">${percent(score.PronScore)}/100</strong><small>Điểm phát âm Pronunciada · thang 0–100</small>
      <div class="speech-metrics"><span>Chính xác: ${percent(score.AccuracyScore)}%</span><span>${typeof score.FluencyScore === 'number' ? `Trôi chảy: ${percent(score.FluencyScore)}%` : 'Trôi chảy: chưa có điểm từ model'}</span><span>Đầy đủ: ${percent(score.CompletenessScore)}%</span></div>
      <div class="speech-words">${words.map((w, i) => { const s = percent(w.PronunciationAssessment?.AccuracyScore); return `<button data-word="${i}" class="${s >= 80 ? 'good' : 'bad'}" title="${escape(w.PronunciationAssessment?.ErrorType || 'None')} · ${s}%">${escape(w.Word)}${s >= 80 ? '' : ' !'} ${s}%</button>`; }).join('')}</div>
      ${details.length ? `<details><summary>Phân tích chi tiết</summary>${details.map(d => `<p>${escape(d)}</p>`).join('')}</details>` : ''}`;
    $('.speech-score').querySelectorAll('[data-word]').forEach(b => b.onclick = () => speak(words[Number(b.dataset.word)].Word));
    callback?.(result);
  }
  window.chrome.webview.addEventListener('message', event => {
    const msg = event.data;
    if (msg?.action !== 'localSpeech' || !id || msg.id !== id) return;
    if (msg.kind === 'inputs') {
      let saved = ''; try { saved = localStorage.getItem('speech.microphone') || ''; } catch {}
      $('select').innerHTML = '<option value="-1">Mic mặc định</option>' + msg.data.inputs.map(d => `<option value="${d.id}">${escape(d.label)}</option>`).join('');
      const match = Array.from($('select').options).find(o => o.textContent === saved);
      if (match) $('select').value = match.value;
    } else if (msg.kind === 'recording') {
      starting = false; recording = true; seconds = 0;
      $('.speech-status').textContent = 'Đang ghi… tối đa 30 giây';
      timer = setInterval(() => { seconds++; controls(); if (seconds >= 30) assess(); }, 1000);
    } else if (msg.kind === 'limit') assess();
    else if (msg.kind === 'busy') { busy = true; $('.speech-status').textContent = 'Đang chấm Pronunciada…'; }
    else if (msg.kind === 'score') {
      stopTimer(); busy = recording = starting = false;
      try { renderScore(msg.data); $('.speech-status').textContent = ''; } catch (error) { $('.speech-status').textContent = error.message; }
    } else if (msg.kind === 'error') {
      stopTimer(); busy = recording = starting = false; $('.speech-status').textContent = msg.data.message;
    }
    controls();
  });
  host.addEventListener('click', event => {
    const action = event.target.closest('[data-action]')?.dataset.action;
    if (action === 'close') close();
    if (action === 'speak') speak(text);
    if (action === 'refresh') send('inputs');
    if (action === 'record') {
      if (recording) { assess(); return; }
      if (busy || starting) return;
      starting = true; controls(); window.speechSynthesis?.cancel();
      $('.speech-score').replaceChildren();
      send('start', {language, device:Number($('select').value || -1)});
    }
  });
  $('select').onchange = () => { try { localStorage.setItem('speech.microphone', $('select').selectedOptions[0].textContent); } catch {} };
  document.addEventListener('keydown', event => { if (event.key === 'Escape' && !host.hidden) { event.stopPropagation(); close(); } }, true);
  let drag;
  $('header').onpointerdown = e => { if (e.target.closest('button')) return; drag = {x:e.clientX, y:e.clientY, left:host.offsetLeft, top:host.offsetTop}; $('header').setPointerCapture(e.pointerId); };
  $('header').onpointermove = e => { if (!drag) return; host.style.left = `${Math.max(0, Math.min(innerWidth-host.offsetWidth, drag.left+e.clientX-drag.x))}px`; host.style.top = `${Math.max(0, Math.min(innerHeight-60, drag.top+e.clientY-drag.y))}px`; host.style.transform = 'none'; };
  $('header').onpointerup = () => { drag = null; };
  window.LocalSpeechPractice = {open(reference, code = 'en', onScore) {
    close(); text = String(reference || '').trim(); if (!text) return;
    language = String(code || 'en').toLowerCase().replaceAll('_','-').split('-')[0];
    id = crypto.randomUUID(); callback = onScore; host.hidden = false;
    $('.speech-reference').textContent = text;
    $('.speech-model').textContent = `Pronunciada · ${language} · offline trên máy`;
    $('.speech-status').textContent = 'Nhấn nút để bắt đầu'; $('.speech-score').replaceChildren();
    controls(); send('inputs');
  }, close};
  // Selection entry point mirrors the Flutter selection popup.
  const entry = document.createElement('button'); entry.className = 'speech-selection-entry'; entry.hidden = true; entry.textContent = 'Luyện nói'; document.body.append(entry);
  let selected = '';
  document.addEventListener('mouseup', event => {
    if (host.contains(event.target) || event.target === entry) return;
    selected = window.getSelection()?.toString().trim() || '';
    entry.hidden = !selected || selected.length > 1500;
    if (!entry.hidden) { entry.style.left = `${Math.min(event.clientX, innerWidth-110)}px`; entry.style.top = `${Math.min(event.clientY+12, innerHeight-50)}px`; }
  });
  entry.onmousedown = e => e.preventDefault();
  entry.onclick = () => {
    entry.hidden = true;
    const contextLanguage = window.getMicLang?.() || (typeof selectedSet !== 'undefined' ? selectedSet?.languageCode : '') || document.documentElement.dataset.language;
    const detected = /[ぁ-ヿ]/u.test(selected) ? 'ja' : /[가-힣]/u.test(selected) ? 'ko' : /\p{Script=Han}/u.test(selected) ? 'zh' : 'en';
    window.LocalSpeechPractice.open(selected, contextLanguage || detected);
  };
  window.addEventListener('pagehide', close);
})();
