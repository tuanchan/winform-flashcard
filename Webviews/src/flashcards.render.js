function render() {
  const body = document.body;
  body.classList.toggle('dark', state.dark);

  const card = document.getElementById('card');
  card.classList.toggle('flipped', isFlipped);

  if (!state.progressTracking) {
    card.classList.remove('neon-known', 'neon-learning', 'neon-pulse', 'stamp-active');

    const stamp = document.getElementById('progressStamp');
    if (stamp) {
      stamp.classList.remove('known', 'learning', 'show', 'hide');

      const span = stamp.querySelector('span');
      if (span) span.textContent = '';
    }
  }

  document.getElementById('frontText').textContent = state.front || 'Chưa có thẻ';
  document.getElementById('backText').textContent = state.back || 'Hãy tạo học phần trước.';

  const subWrap = document.getElementById('subWrap');
  const subText = document.getElementById('subText');
  if (state.sub && state.sub.trim()) {
    subWrap.classList.remove('hidden');
    subText.textContent = state.sub;
  } else {
    subWrap.classList.add('hidden');
    subText.textContent = '';
  }

  const starFront = document.getElementById('starFront');
  const starBack = document.getElementById('starBack');
  starFront.classList.toggle('on', !!state.starred);
  starBack.classList.toggle('on', !!state.starred);

  const toggleProgressEl = document.getElementById('toggleProgress');
  toggleProgressEl.classList.toggle('on', !!state.progressTracking);

  const navIndex = document.getElementById('navIndex');
  navIndex.textContent = state.index + ' / ' + state.total;
  applyCardSize(state.settings);

  const btnPrev = document.getElementById('btnPrev');
  const btnNext = document.getElementById('btnNext');
  const btnReturn = document.getElementById('btnReturn');

  btnPrev.disabled = !state.canPrev;
  btnNext.disabled = !state.canNext;
  if (btnReturn) btnReturn.disabled = !state.canReturn;

  if (state.progressTracking) {
    btnPrev.classList.add('mark-learning');
    btnNext.classList.add('mark-known');

    btnPrev.innerHTML = `
      <svg class='svg-ico' viewBox='0 0 24 24' aria-hidden='true'>
        <path d='M18 6L6 18'/><path d='M6 6l12 12'/>
      </svg>`;

    btnNext.innerHTML = `
      <svg class='svg-ico' viewBox='0 0 24 24' aria-hidden='true'>
        <path d='M20 6 9 17l-5-5'/>
      </svg>`;

  } else {
    btnPrev.classList.remove('mark-learning');
    btnNext.classList.remove('mark-known');

    btnPrev.innerHTML = `
      <svg class='svg-ico' viewBox='0 0 24 24' aria-hidden='true'>
        <path d='M15 18l-6-6 6-6'/>
      </svg>`;

    btnNext.innerHTML = `
      <svg class='svg-ico' viewBox='0 0 24 24' aria-hidden='true'>
        <path d='M9 6l6 6-6 6'/>
      </svg>`;
  }

  const btnShuffle = document.getElementById('btnShuffle');
  btnShuffle.classList.toggle('active', !!state.shuffleEnabled);

  const completionOverlay = document.getElementById('completionOverlay');
  const shouldShowCompletion = !!state.showCompletion;
  if (shouldShowCompletion) {
    completionOverlay.classList.remove('hidden');
    completionOverlay.classList.add('show');
  } else {
    completionOverlay.classList.remove('show');
    completionOverlay.classList.add('hidden');
  }

  if (shouldShowCompletion && state.completion) {
    const c = state.completion;
    const reviewKind = c.reviewKind || '';
    document.getElementById('completionSubtitle').textContent =
      (c.title || '') + (reviewKind === 'dueToday'
        ? ' (Ôn thẻ đến hạn hôm nay)'
        : (c.isReview ? ' (Ôn từ đang học)' : ''));
    document.getElementById('statTotal').textContent = 'Tổng số thẻ: ' + (c.total || 0);
    document.getElementById('statKnown').textContent = 'Đã biết: ' + (c.known || 0);
    document.getElementById('statLearning').textContent = 'Đang học: ' + (c.learning || 0);
    document.getElementById('statRemaining').textContent = 'Còn lại: ' + (c.remaining || 0);

    const btnReview = document.getElementById('btnReviewLearning');
    btnReview.disabled = !c.canReviewLearning;
    btnReview.style.opacity = c.canReviewLearning ? '1' : '0.4';

    const btnReviewDueToday = document.getElementById('btnReviewDueToday');
    if (btnReviewDueToday) {
      btnReviewDueToday.disabled = !c.canReviewDueToday;
      btnReviewDueToday.style.opacity = c.canReviewDueToday ? '1' : '0.4';
    }
  }

  renderVocabTable();
  if (flashcardMatchVisible) renderMatchGame();
}

let flashcardTableVisible = false;
let flashcardMatchVisible = false;
let selectedVocabCellKey = '';
let selectedVocabRowIndex = -1;
let selectedVocabColumn = 'term';
let vocabTableZoom = 1;
let definitionVisible = true;

function showFlashcardTable() {
  flashcardTableVisible = true;
  flashcardMatchVisible = false;
  ensureVocabSelection();
  syncFlashcardModeView();
}

function showFlashcardCards() {
  flashcardTableVisible = false;
  flashcardMatchVisible = false;
  syncFlashcardModeView();
}

function showFlashcardMatch() {
  flashcardTableVisible = false;
  flashcardMatchVisible = true;
  syncFlashcardModeView();
  renderMatchGame();
}

function syncFlashcardModeView() {
  document.getElementById('cardStudyView')?.classList.toggle('hidden', flashcardTableVisible || flashcardMatchVisible);
  document.getElementById('cardTableView')?.classList.toggle('hidden', !flashcardTableVisible);
  document.getElementById('cardMatchView')?.classList.toggle('hidden', !flashcardMatchVisible);
  document.getElementById('flashcardModeBtn')?.classList.toggle('active', !flashcardTableVisible && !flashcardMatchVisible);
  document.getElementById('flashcardTableBtn')?.classList.toggle('active', flashcardTableVisible);
  document.getElementById('flashcardMatchBtn')?.classList.toggle('active', flashcardMatchVisible);
  if (flashcardTableVisible) renderVocabTable();
  if (flashcardMatchVisible) renderMatchGame();
}

function renderVocabTable() {
  const tbody = document.getElementById('vocabTableBody');
  if (!tbody) return;
  document.body.classList.toggle('vocab-definition-hidden', !definitionVisible);

  const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
  if (!rows.length) {
    selectedVocabCellKey = '';
    selectedVocabRowIndex = -1;
    tbody.innerHTML = `<tr><td class="vocab-empty" colspan="5">Chưa có từ vựng để hiển thị.</td></tr>`;
    return;
  }

  ensureVocabSelection();

  tbody.innerHTML = rows.map((row, i) => {
    const sourceIndex = Number.isFinite(row.sourceIndex) ? row.sourceIndex : i;
    const rowSelected = selectedVocabCellKey === `${sourceIndex}:row`;

    return `
      <tr>
        <td class="vocab-index-cell ${rowSelected ? 'selected' : ''}"
            data-row-index="${i}" data-source-index="${sourceIndex}" onclick="selectVocabRow(this)">${i + 1}</td>
        <td class="vocab-cell vocab-action-cell ${rowSelected ? 'selected' : ''}"
            data-row-index="${i}" data-source-index="${sourceIndex}" data-column="row" data-cell-key="${sourceIndex}:row">
          <button class="vocab-edit-btn" type="button" title="Sửa"
                  onclick="editVocabRow(event, ${sourceIndex}, ${i})">
            <svg class="svg-ico" viewBox="0 0 24 24" aria-hidden="true">
              <path d="M12 20h9"/>
              <path d="M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4 12.5-12.5z"/>
            </svg>
          </button>
        </td>
        <td class="vocab-cell ${isVocabCellSelected(sourceIndex, 'term') ? 'selected' : ''}"
            data-row-index="${i}" data-source-index="${sourceIndex}" data-column="term" data-cell-key="${sourceIndex}:term"
            onclick="selectVocabCell(this)">
          <div class="vocab-term-cell">
            <span class="vocab-term-text">${vocabEscape(row.term)}</span>
            <button class="vocab-audio-btn" type="button" title="Nghe"
                    onclick="playVocabAudio(event, ${sourceIndex})">
              <svg class="svg-ico" viewBox="0 0 24 24" aria-hidden="true">
                <path d="M11 5 6 9H3v6h3l5 4V5z"/>
                <path d="M15.5 8.5a4 4 0 0 1 0 7"/>
                <path d="M18 6a7 7 0 0 1 0 12"/>
              </svg>
            </button>
          </div>
        </td>
        <td class="vocab-cell ${isVocabCellSelected(sourceIndex, 'definition') ? 'selected' : ''}"
            data-row-index="${i}" data-source-index="${sourceIndex}" data-column="definition" data-cell-key="${sourceIndex}:definition"
            onclick="selectVocabCell(this)">${definitionVisible ? vocabEscape(row.definition) : '<span class="vocab-definition-mask">••••••</span>'}</td>
        <td class="vocab-cell ${isVocabCellSelected(sourceIndex, 'pinyin') ? 'selected' : ''}"
            data-row-index="${i}" data-source-index="${sourceIndex}" data-column="pinyin" data-cell-key="${sourceIndex}:pinyin"
            onclick="selectVocabCell(this)">${vocabEscape(row.pinyin)}</td>
      </tr>`;
  }).join('');
}

function toggleDefinitionVisibility(event) {
  if (event) {
    event.preventDefault();
    event.stopPropagation();
  }
  definitionVisible = !definitionVisible;
  renderVocabTable();
}

function selectVocabCell(cell) {
  selectedVocabCellKey = cell?.dataset?.cellKey || '';
  selectedVocabRowIndex = parseInt(cell?.dataset?.rowIndex, 10);
  selectedVocabColumn = cell?.dataset?.column || 'term';
  refreshVocabSelection();
}

function selectVocabRow(cell) {
  const sourceIndex = parseInt(cell?.dataset?.sourceIndex, 10);
  selectedVocabRowIndex = parseInt(cell?.dataset?.rowIndex, 10);
  selectedVocabCellKey = Number.isFinite(sourceIndex) ? `${sourceIndex}:row` : '';
  selectedVocabColumn = 'row';
  refreshVocabSelection();
}

function refreshVocabSelection() {
  document.querySelectorAll('.vocab-cell.selected,.vocab-index-cell.selected').forEach(x => x.classList.remove('selected'));
  if (!selectedVocabCellKey) return;

  if (selectedVocabCellKey.endsWith(':row')) {
    const sourceIndex = selectedVocabCellKey.split(':')[0];
    document.querySelector(`.vocab-index-cell[data-source-index="${sourceIndex}"]`)?.classList.add('selected');
    document.querySelectorAll(`.vocab-cell[data-source-index="${sourceIndex}"]`).forEach(x => x.classList.add('selected'));
    return;
  }

  document.querySelector(`.vocab-cell[data-cell-key="${cssEscapeValue(selectedVocabCellKey)}"]`)?.classList.add('selected');
}

function isVocabCellSelected(sourceIndex, column) {
  return selectedVocabCellKey === `${sourceIndex}:row` || selectedVocabCellKey === `${sourceIndex}:${column}`;
}

function ensureVocabSelection() {
  const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
  if (!rows.length) return;

  const hasSelection = rows.some((row, i) => {
    const sourceIndex = Number.isFinite(row.sourceIndex) ? row.sourceIndex : i;
    return selectedVocabCellKey === `${sourceIndex}:row` ||
      selectedVocabCellKey === `${sourceIndex}:term` ||
      selectedVocabCellKey === `${sourceIndex}:definition` ||
      selectedVocabCellKey === `${sourceIndex}:pinyin`;
  });

  if (hasSelection) return;

  const firstSourceIndex = Number.isFinite(rows[0].sourceIndex) ? rows[0].sourceIndex : 0;
  selectedVocabRowIndex = 0;
  selectedVocabColumn = 'row';
  selectedVocabCellKey = `${firstSourceIndex}:row`;
}

function moveVocabSelection(delta) {
  if (!flashcardTableVisible) return false;

  const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
  if (!rows.length) return false;

  ensureVocabSelection();
  const current = Number.isFinite(selectedVocabRowIndex) && selectedVocabRowIndex >= 0
    ? selectedVocabRowIndex
    : rows.findIndex((row, i) => {
      const sourceIndex = Number.isFinite(row.sourceIndex) ? row.sourceIndex : i;
      return selectedVocabCellKey.startsWith(`${sourceIndex}:`);
    });

  const next = Math.min(rows.length - 1, Math.max(0, (current < 0 ? 0 : current) + delta));
  const sourceIndex = Number.isFinite(rows[next].sourceIndex) ? rows[next].sourceIndex : next;
  const column = selectedVocabColumn === 'row' ? 'row' : (selectedVocabColumn || 'term');

  selectedVocabRowIndex = next;
  selectedVocabCellKey = `${sourceIndex}:${column}`;
  refreshVocabSelection();
  scrollSelectedVocabIntoView();
  return true;
}

function moveVocabColumnSelection(delta) {
  if (!flashcardTableVisible) return false;

  const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
  if (!rows.length) return false;

  ensureVocabSelection();
  const columns = ['row', 'term', 'definition', 'pinyin'];
  let currentIdx = columns.indexOf(selectedVocabColumn);
  if (currentIdx < 0) currentIdx = 0;

  const nextIdx = Math.min(columns.length - 1, Math.max(0, currentIdx + delta));
  if (nextIdx === currentIdx) return false;

  selectedVocabColumn = columns[nextIdx];
  const sourceIndex = Number.isFinite(rows[selectedVocabRowIndex].sourceIndex)
    ? rows[selectedVocabRowIndex].sourceIndex
    : selectedVocabRowIndex;

  selectedVocabCellKey = `${sourceIndex}:${selectedVocabColumn}`;
  refreshVocabSelection();
  scrollSelectedVocabIntoView();
  return true;
}

function scrollSelectedVocabIntoView() {
  const selector = selectedVocabCellKey.endsWith(':row')
    ? '.vocab-index-cell.selected'
    : '.vocab-cell.selected';
  const cell = document.querySelector(selector);
  if (!cell) return;

  const container = document.querySelector('.vocab-table-wrap');
  if (!container) return;

  const row = cell.closest('tr');
  if (!row) return;

  const containerRect = container.getBoundingClientRect();
  const rowRect = row.getBoundingClientRect();

  // Header height is roughly 38px * zoom
  const headerHeight = 38 * (vocabTableZoom || 1);

  const relativeTop = rowRect.top - containerRect.top;
  const relativeBottom = rowRect.bottom - containerRect.top;

  if (relativeTop < headerHeight) {
    container.scrollTop += (relativeTop - headerHeight);
  } else if (relativeBottom > containerRect.height) {
    container.scrollTop += (relativeBottom - containerRect.height);
  }

  const relativeLeft = rowRect.left - containerRect.left;
  const relativeRight = rowRect.right - containerRect.left;
  if (relativeLeft < 0) {
    container.scrollLeft += relativeLeft;
  } else if (relativeRight > containerRect.width) {
    container.scrollLeft += (relativeRight - containerRect.width);
  }
}

function adjustVocabTableZoom(delta) {
  setVocabTableZoom(vocabTableZoom + delta);
}

function setVocabTableZoom(value) {
  vocabTableZoom = Math.min(1.8, Math.max(0.7, Number(value) || 1));
  document.documentElement.style.setProperty('--vocab-table-zoom', vocabTableZoom.toFixed(2));
}

function playVocabAudio(event, sourceIndex) {
  if (event) {
    event.preventDefault();
    event.stopPropagation();
  }
  sendAction('playVocabAudio', { index: sourceIndex });
}

function editVocabRow(event, sourceIndex, rowIndex) {
  if (event) {
    event.preventDefault();
    event.stopPropagation();
  }
  selectedVocabRowIndex = rowIndex;
  selectedVocabColumn = 'row';
  selectedVocabCellKey = `${sourceIndex}:row`;
  refreshVocabSelection();
  sendAction('edit', { index: sourceIndex });
}

function vocabEscape(str) {
  return String(str || '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function cssEscapeValue(value) {
  if (window.CSS && typeof window.CSS.escape === 'function') return window.CSS.escape(value);
  return String(value || '').replace(/\\/g, '\\\\').replace(/"/g, '\\"');
}

const MATCH_PAIR_COUNT = 6;
let matchGame = {
  signature: '',
  tiles: [],
  selected: [],
  solvedPairs: new Set(),
  startedAt: 0,
  finishedAt: 0,
  timerId: null
};

function restartMatchGame() {
  resetMatchGame(true);
  renderMatchGame();
}

function resetMatchGame(forceNewOrder) {
  const rows = getMatchRows();
  const signature = rows.map(row => `${row.sourceIndex}:${row.term}:${row.definition}`).join('|');
  if (!forceNewOrder && matchGame.signature === signature && matchGame.tiles.length) return;

  const pairs = sampleMatchPairs(rows, MATCH_PAIR_COUNT);
  const tiles = [];
  pairs.forEach((row, pairIndex) => {
    tiles.push({
      id: `${pairIndex}:term`,
      pairId: String(pairIndex),
      kind: 'term',
      text: row.term,
      sourceIndex: row.sourceIndex
    });
    tiles.push({
      id: `${pairIndex}:definition`,
      pairId: String(pairIndex),
      kind: 'definition',
      text: row.definition,
      sourceIndex: row.sourceIndex
    });
  });

  matchGame = {
    signature,
    tiles: shuffleMatchTiles(tiles),
    selected: [],
    solvedPairs: new Set(),
    startedAt: Date.now(),
    finishedAt: 0,
    timerId: matchGame.timerId
  };

  document.getElementById('matchComplete')?.classList.add('hidden');
  startMatchTimer();
}

function getMatchRows() {
  const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
  return rows
    .map((row, i) => ({
      sourceIndex: Number.isFinite(row.sourceIndex) ? row.sourceIndex : i,
      term: String(row.term || '').trim(),
      definition: String(row.definition || '').trim(),
      pinyin: String(row.pinyin || '').trim()
    }))
    .filter(row => row.term && row.definition);
}

function sampleMatchPairs(rows, maxPairs) {
  const copy = rows.slice();
  shuffleMatchTiles(copy);
  return copy.slice(0, Math.min(maxPairs, copy.length));
}

function shuffleMatchTiles(items) {
  for (let i = items.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [items[i], items[j]] = [items[j], items[i]];
  }
  return items;
}

function renderMatchGame() {
  const board = document.getElementById('matchBoard');
  if (!board) return;

  resetMatchGame(false);

  if (!matchGame.tiles.length) {
    board.innerHTML = '<div class="match-empty">Cần ít nhất 1 thẻ có đủ từ và nghĩa để chơi ghép thẻ.</div>';
    setMatchText('matchRemaining', '0');
    setMatchText('matchTimer', '0.0s');
    document.getElementById('matchComplete')?.classList.add('hidden');
    stopMatchTimer();
    return;
  }

  board.innerHTML = matchGame.tiles.map(tile => {
    const solved = matchGame.solvedPairs.has(tile.pairId);
    const selected = matchGame.selected.some(x => x.id === tile.id);
    return `
      <button class="match-tile ${tile.kind === 'term' ? 'match-tile-term' : ''} ${selected ? 'selected' : ''} ${solved ? 'correct' : ''}"
              type="button"
              data-tile-id="${vocabEscape(tile.id)}"
              onclick="selectMatchTile('${vocabEscape(tile.id)}')">
        ${vocabEscape(tile.text)}
      </button>`;
  }).join('');

  updateMatchStats();
}

function selectMatchTile(tileId) {
  if (!flashcardMatchVisible || matchGame.finishedAt) return;

  const tile = matchGame.tiles.find(x => x.id === tileId);
  if (!tile || matchGame.solvedPairs.has(tile.pairId)) return;
  if (matchGame.selected.some(x => x.id === tile.id)) return;

  matchGame.selected.push(tile);
  refreshMatchTiles();

  if (matchGame.selected.length < 2) return;

  const [a, b] = matchGame.selected;
  if (a.pairId === b.pairId && a.kind !== b.kind) {
    matchGame.solvedPairs.add(a.pairId);
    matchGame.selected = [];
    setTimeout(() => {
      refreshMatchTiles();
      updateMatchStats();
      checkMatchComplete();
    }, 140);
    return;
  }

  const wrongIds = matchGame.selected.map(x => x.id);
  markMatchWrong(wrongIds);
  setTimeout(() => {
    matchGame.selected = [];
    refreshMatchTiles();
  }, 320);
}

function refreshMatchTiles() {
  document.querySelectorAll('.match-tile').forEach(btn => {
    const tileId = btn.getAttribute('data-tile-id') || '';
    const tile = matchGame.tiles.find(x => x.id === tileId);
    const solved = tile && matchGame.solvedPairs.has(tile.pairId);
    const selected = matchGame.selected.some(x => x.id === tileId);
    btn.classList.toggle('selected', selected);
    btn.classList.toggle('correct', !!solved);
  });
}

function markMatchWrong(tileIds) {
  tileIds.forEach(id => {
    const btn = document.querySelector(`.match-tile[data-tile-id="${cssEscapeValue(id)}"]`);
    if (!btn) return;
    btn.classList.remove('wrong');
    void btn.offsetWidth;
    btn.classList.add('wrong');
  });
}

function checkMatchComplete() {
  const totalPairs = Math.max(1, matchGame.tiles.length / 2);
  if (matchGame.solvedPairs.size < totalPairs) return;

  matchGame.finishedAt = Date.now();
  stopMatchTimer();
  updateMatchStats();

  const elapsed = getMatchElapsedSeconds();
  setMatchText('matchCompleteTime', formatMatchTime(elapsed));
  setMatchText('matchCompleteDetail', `Bạn đã ghép xong ${totalPairs} cặp thẻ.`);
  document.getElementById('matchComplete')?.classList.remove('hidden');
}

function updateMatchStats() {
  const totalPairs = matchGame.tiles.length / 2;
  const remaining = Math.max(0, totalPairs - matchGame.solvedPairs.size);
  setMatchText('matchRemaining', String(remaining));
  setMatchText('matchTimer', formatMatchTime(getMatchElapsedSeconds()));
}

function startMatchTimer() {
  stopMatchTimer();
  matchGame.timerId = setInterval(updateMatchStats, 100);
  updateMatchStats();
}

function stopMatchTimer() {
  if (matchGame.timerId) {
    clearInterval(matchGame.timerId);
    matchGame.timerId = null;
  }
}

function getMatchElapsedSeconds() {
  const end = matchGame.finishedAt || Date.now();
  if (!matchGame.startedAt) return 0;
  return Math.max(0, (end - matchGame.startedAt) / 1000);
}

function formatMatchTime(seconds) {
  return `${seconds.toFixed(1)}s`;
}

function setMatchText(id, text) {
  const el = document.getElementById(id);
  if (el) el.textContent = text;
}

document.addEventListener('keydown', e => {
  if (!flashcardTableVisible) return;

  const settingsOpen = document.getElementById('settingsOverlay')?.classList.contains('show');
  const editOpen = document.getElementById('editOverlay')?.classList.contains('show');
  if (settingsOpen || editOpen) return;

  if (e.ctrlKey && (e.key === '+' || e.key === '=')) {
    e.preventDefault();
    adjustVocabTableZoom(0.1);
    return;
  }

  if (e.ctrlKey && (e.key === '-' || e.key === '_')) {
    e.preventDefault();
    adjustVocabTableZoom(-0.1);
    return;
  }

  if (e.ctrlKey && e.key === '0') {
    e.preventDefault();
    setVocabTableZoom(1);
    return;
  }

  if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
    e.preventDefault();
    moveVocabSelection(e.key === 'ArrowUp' ? -1 : 1);
    return;
  }

  if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
    e.preventDefault();
    moveVocabColumnSelection(e.key === 'ArrowLeft' ? -1 : 1);
    return;
  }

  if (e.key === 'Enter') {
    if (selectedVocabColumn === 'term' && Number.isFinite(selectedVocabRowIndex) && selectedVocabRowIndex >= 0) {
      const rows = Array.isArray(state.vocabRows) ? state.vocabRows : [];
      if (rows[selectedVocabRowIndex]) {
        const sourceIndex = Number.isFinite(rows[selectedVocabRowIndex].sourceIndex)
          ? rows[selectedVocabRowIndex].sourceIndex
          : selectedVocabRowIndex;
        e.preventDefault();
        playVocabAudio(null, sourceIndex);
      }
    }
    return;
  }
});

document.addEventListener('wheel', e => {
  if (!flashcardTableVisible || !e.ctrlKey) return;
  if (!document.getElementById('cardTableView')?.contains(e.target)) return;

  e.preventDefault();
  adjustVocabTableZoom(e.deltaY < 0 ? 0.08 : -0.08);
}, { passive: false });

function applyCardZoom(value) {
  const zoom = Math.min(140, Math.max(80, parseInt(value, 10) || 100));
  document.documentElement.style.setProperty('--flashcard-zoom', String(zoom / 100));
}

function applyCardSize(settings) {
  const s = settings || {};
  const custom = !!s.cardCustomSize;
  const width = custom ? Math.min(120, Math.max(70, parseInt(s.cardWidth, 10) || 100)) : 100;
  const height = custom ? Math.min(120, Math.max(70, parseInt(s.cardHeight, 10) || 100)) : 100;
  const maxWidth = Math.round(1200 * width / 100);

  applyCardZoom(custom ? 100 : s.cardZoom);

  document.documentElement.style.setProperty('--flashcard-width', width + '%');
  document.documentElement.style.setProperty('--flashcard-height', height + '%');
  document.documentElement.style.setProperty('--flashcard-max-width', maxWidth + 'px');
}
