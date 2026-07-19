const MATCH_PAIR_COUNT = 6;

let matchGame = {
    signature: "",
    tiles: [],
    selected: [],
    solvedPairs: new Set(),
    startedAt: 0,
    finishedAt: 0,
    timerId: null
};

function showMatchGame() {
    pageContent.classList.add("hidden");
    footerContent.classList.add("hidden");
    document.getElementById("quizMatchView")?.classList.remove("hidden");
    restartMatchGame();
}

function hideMatchGame() {
    stopMatchTimer();
    document.getElementById("quizMatchView")?.classList.add("hidden");
    pageContent.classList.remove("hidden");
    footerContent.classList.remove("hidden");
}

function restartMatchGame() {
    resetMatchGame(true);
    renderMatchGame();
}

function resetMatchGame(forceNewOrder) {
    const rows = getMatchRows();
    const signature = rows.map(row => `${row.sourceIndex}:${row.term}:${row.definition}`).join("|");
    if (!forceNewOrder && matchGame.signature === signature && matchGame.tiles.length) return;

    const pairs = sampleMatchPairs(rows, MATCH_PAIR_COUNT);
    const tiles = [];
    pairs.forEach((row, pairIndex) => {
        tiles.push({
            id: `${pairIndex}:term`,
            pairId: String(pairIndex),
            kind: "term",
            text: row.term
        });
        tiles.push({
            id: `${pairIndex}:definition`,
            pairId: String(pairIndex),
            kind: "definition",
            text: row.definition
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

    document.getElementById("matchComplete")?.classList.add("hidden");
    startMatchTimer();
}

function getMatchRows() {
    const rows = Array.isArray(quizMatchRows) ? quizMatchRows : [];
    return rows
        .map((row, i) => ({
            sourceIndex: Number.isFinite(row.sourceIndex) ? row.sourceIndex : i,
            term: String(row.term || "").trim(),
            definition: String(row.definition || "").trim()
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
    const board = document.getElementById("matchBoard");
    if (!board) return;

    resetMatchGame(false);

    if (!matchGame.tiles.length) {
        board.innerHTML = '<div class="match-empty">Cần ít nhất 1 thẻ có đủ từ và nghĩa để chơi ghép thẻ.</div>';
        setMatchText("matchRemaining", "0");
        setMatchText("matchTimer", "0.0s");
        document.getElementById("matchComplete")?.classList.add("hidden");
        stopMatchTimer();
        return;
    }

    board.innerHTML = matchGame.tiles.map(tile => {
        const solved = matchGame.solvedPairs.has(tile.pairId);
        const selected = matchGame.selected.some(x => x.id === tile.id);
        return `
            <button class="match-tile ${tile.kind === "term" ? "match-tile-term" : ""} ${selected ? "selected" : ""} ${solved ? "correct" : ""}"
                    type="button"
                    data-tile-id="${matchEscape(tile.id)}"
                    onclick="selectMatchTile('${matchEscape(tile.id)}')">
                ${matchEscape(tile.text)}
            </button>`;
    }).join("");

    updateMatchStats();
}

function selectMatchTile(tileId) {
    if (document.getElementById("quizMatchView")?.classList.contains("hidden") || matchGame.finishedAt) return;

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
    document.querySelectorAll(".match-tile").forEach(btn => {
        const tileId = btn.getAttribute("data-tile-id") || "";
        const tile = matchGame.tiles.find(x => x.id === tileId);
        const solved = tile && matchGame.solvedPairs.has(tile.pairId);
        const selected = matchGame.selected.some(x => x.id === tileId);
        btn.classList.toggle("selected", selected);
        btn.classList.toggle("correct", !!solved);
    });
}

function markMatchWrong(tileIds) {
    tileIds.forEach(id => {
        const btn = document.querySelector(`.match-tile[data-tile-id="${cssEscapeValue(id)}"]`);
        if (!btn) return;
        btn.classList.remove("wrong");
        void btn.offsetWidth;
        btn.classList.add("wrong");
    });
}

function checkMatchComplete() {
    const totalPairs = Math.max(1, matchGame.tiles.length / 2);
    if (matchGame.solvedPairs.size < totalPairs) return;

    matchGame.finishedAt = Date.now();
    stopMatchTimer();
    updateMatchStats();

    const elapsed = getMatchElapsedSeconds();
    setMatchText("matchCompleteTime", formatMatchTime(elapsed));
    setMatchText("matchCompleteDetail", `Bạn đã ghép xong ${totalPairs} cặp thẻ.`);
    document.getElementById("matchComplete")?.classList.remove("hidden");
}

function updateMatchStats() {
    const totalPairs = matchGame.tiles.length / 2;
    const remaining = Math.max(0, totalPairs - matchGame.solvedPairs.size);
    setMatchText("matchRemaining", String(remaining));
    setMatchText("matchTimer", formatMatchTime(getMatchElapsedSeconds()));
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

function matchEscape(str) {
    return String(str || "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

function cssEscapeValue(value) {
    if (window.CSS && typeof window.CSS.escape === "function") return window.CSS.escape(value);
    return String(value || "").replace(/\\/g, "\\\\").replace(/"/g, '\\"');
}
