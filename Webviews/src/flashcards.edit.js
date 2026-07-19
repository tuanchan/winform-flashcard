function openEdit(data) {
  document.getElementById('editTerm').value = (data && data.term) ? data.term : '';
  document.getElementById('editDefinition').value = (data && data.definition) ? data.definition : '';
  document.getElementById('editPinyin').value = (data && data.pinyin) ? data.pinyin : '';
  resetEditGeminiUi();

  const overlay = document.getElementById('editOverlay');
  overlay.classList.add('show');

  setTimeout(() => { document.getElementById('editTerm').focus(); }, 0);
}

function resetEditGeminiUi() {
  const suggestions = document.getElementById('editMeaningSuggestions');
  const pronunciationStatus = document.getElementById('editPronunciationStatus');
  if (suggestions) { suggestions.innerHTML = ''; suggestions.classList.add('hidden'); }
  if (pronunciationStatus) { pronunciationStatus.textContent = ''; pronunciationStatus.className = 'edit-gemini-status hidden'; }
  setEditGeminiBusy('meaning', false);
  setEditGeminiBusy('pronunciation', false);
}

function setEditGeminiBusy(target, busy) {
  const id = target === 'meaning' ? 'editGeminiMeaningBtn' : 'editGeminiPronunciationBtn';
  const button = document.getElementById(id);
  if (button) button.disabled = !!busy;
}

function getEditTermForGemini(target) {
  const term = (document.getElementById('editTerm').value || '').trim();
  if (!term) {
    showEditGeminiError({ target, message: 'Hãy nhập từ vựng trước.' });
    return '';
  }
  return term;
}

function generateEditMeanings() {
  const term = getEditTermForGemini('meaning');
  if (!term) return;
  const box = document.getElementById('editMeaningSuggestions');
  box.innerHTML = '<div class="edit-gemini-status">Gemini đang tra nghĩa từ từ vựng...</div>';
  box.classList.remove('hidden');
  setEditGeminiBusy('meaning', true);
  sendAction('generateEditMeanings', { term });
}

function generateEditPronunciation() {
  const term = getEditTermForGemini('pronunciation');
  if (!term) return;
  const status = document.getElementById('editPronunciationStatus');
  status.textContent = 'Gemini đang tạo phiên âm...';
  status.className = 'edit-gemini-status';
  setEditGeminiBusy('pronunciation', true);
  sendAction('generateEditPronunciation', { term });
}

function showEditGeminiMeanings(data) {
  setEditGeminiBusy('meaning', false);
  const currentTerm = (document.getElementById('editTerm').value || '').trim();
  if (data && data.term && String(data.term).trim() !== currentTerm) return;
  const box = document.getElementById('editMeaningSuggestions');
  const meanings = Array.isArray(data && data.meanings) ? data.meanings.filter(Boolean) : [];
  box.innerHTML = '';

  const list = document.createElement('div');
  list.className = 'edit-gemini-list';
  meanings.forEach((meaning, index) => {
    const label = document.createElement('label');
    label.className = 'edit-gemini-option';
    const checkbox = document.createElement('input');
    checkbox.type = 'checkbox';
    checkbox.value = String(meaning);
    checkbox.dataset.meaningIndex = String(index);
    const text = document.createElement('span');
    text.textContent = String(meaning);
    label.append(checkbox, text);
    list.appendChild(label);
  });

  const actions = document.createElement('div');
  actions.className = 'edit-gemini-actions';
  const allButton = document.createElement('button');
  allButton.type = 'button';
  allButton.textContent = 'Chọn tất cả';
  allButton.onclick = () => list.querySelectorAll('input[type="checkbox"]').forEach(x => { x.checked = true; });
  const applyButton = document.createElement('button');
  applyButton.type = 'button';
  applyButton.textContent = 'Áp dụng';
  applyButton.onclick = applySelectedEditMeanings;
  actions.append(allButton, applyButton);
  box.append(list, actions);
  box.classList.remove('hidden');
}

function applySelectedEditMeanings() {
  const selected = Array.from(document.querySelectorAll('#editMeaningSuggestions input[type="checkbox"]:checked'))
    .map(x => x.value.trim()).filter(Boolean);
  if (!selected.length) return;
  document.getElementById('editDefinition').value = selected.join(', ');
}

function showEditGeminiPronunciation(data) {
  setEditGeminiBusy('pronunciation', false);
  const currentTerm = (document.getElementById('editTerm').value || '').trim();
  if (data && data.term && String(data.term).trim() !== currentTerm) return;
  const pronunciation = (data && data.pronunciation) ? String(data.pronunciation).trim() : '';
  if (pronunciation) document.getElementById('editPinyin').value = pronunciation;
  const status = document.getElementById('editPronunciationStatus');
  status.textContent = pronunciation ? 'Đã tạo phiên âm từ từ vựng.' : '';
  status.className = pronunciation ? 'edit-gemini-status' : 'edit-gemini-status hidden';
}

function showEditGeminiError(data) {
  const target = data && data.target === 'pronunciation' ? 'pronunciation' : 'meaning';
  setEditGeminiBusy(target, false);
  const element = target === 'meaning'
    ? document.getElementById('editMeaningSuggestions')
    : document.getElementById('editPronunciationStatus');
  element.textContent = (data && data.message) ? data.message : 'Không tạo được dữ liệu từ Gemini.';
  element.className = target === 'meaning'
    ? 'edit-gemini-suggestions edit-gemini-status error'
    : 'edit-gemini-status error';
}

function hideEdit() {
  document.getElementById('editOverlay').classList.remove('show');
}

function saveEdit() {
  const term = document.getElementById('editTerm').value || '';
  const definition = document.getElementById('editDefinition').value || '';
  const pinyin = document.getElementById('editPinyin').value || '';

  sendAction('saveEdit', { term, definition, pinyin });
  hideEdit();
}

document.addEventListener('keydown', e => {
  const settingsOpen = document.getElementById('settingsOverlay').classList.contains('show');
  const editOpen = document.getElementById('editOverlay').classList.contains('show');
  const completionOpen = state.showCompletion && !document.getElementById('completionOverlay').classList.contains('hidden');

  if (editOpen) {
    if (e.key === 'Escape') { hideEdit(); e.preventDefault(); return; }
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      saveEdit(); e.preventDefault(); return;
    }
    const tag = (e.target && e.target.tagName) ? e.target.tagName.toLowerCase() : '';
    if (e.key === 'Enter' && tag === 'input') {
      saveEdit(); e.preventDefault(); return;
    }
    return;
  }

  if (settingsOpen) {
    if (e.key === 'Escape') { hideSettings(); e.preventDefault(); }
    return;
  }

  if (completionOpen) {
    if (e.key === 'Escape') { sendAction('dismissCompletion'); e.preventDefault(); }
    return;
  }

  if ((typeof flashcardTableVisible !== 'undefined' && flashcardTableVisible) ||
      (typeof flashcardMatchVisible !== 'undefined' && flashcardMatchVisible)) {
    return;
  }

  switch (e.key) {
    case 'ArrowLeft':
      sendAction('prev');
      e.preventDefault();
      break;
    case 'ArrowRight':
      sendAction('next');
      e.preventDefault();
      break;
    case ' ':
      toggleFlip();
      e.preventDefault();
      break;
    case 'n':
    case 'N':
      sendAction('sound');
      e.preventDefault();
      break;
    case 'j':
    case 'J':
      sendAction('prev');
      e.preventDefault();
      break;
    case 'l':
    case 'L':
      sendAction('next');
      e.preventDefault();
      break;
    case 'e':
    case 'E':
      sendAction('edit');
      e.preventDefault();
      break;
    case 's':
    case 'S':
      sendAction('star');
      e.preventDefault();
      break;
    case 'Escape':
      if (isFlipped) {
        toggleFlip();
        e.preventDefault();
      }
      break;
  }
});

document.getElementById('cardWrapper').addEventListener('click', e => {
  if (e.target.closest('button')) return;
  toggleFlip();
});

document.getElementById('editOverlay').addEventListener('mousedown', e => {
  if (e.target && e.target.id === 'editOverlay') hideEdit();
});
