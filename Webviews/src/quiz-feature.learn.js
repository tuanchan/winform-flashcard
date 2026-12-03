const LEARN_REQUIRED_CORRECT = 2;
const LEARN_REQUEUE_MIN_GAP = 2;
const LEARN_STORAGE_VERSION = 2;
const LEARN_CORRECT_SOUND_SRC = "audio/traloidung.mp3";
const LEARN_CORRECT_SOUND_ENABLED_KEY = "quizLearn.correctSoundEnabled";
const LEARN_CORRECT_MESSAGES = [
    "Xuất sắc!",
    "Bạn sẽ làm được!",
    "Chính xác!",
    "Tuyệt vời!",
    "Làm tốt lắm!",
    "Quá ổn!",
    "Tiếp tục phát huy nhé!"
];

let learnState = createEmptyLearnState();
let learnKeyHandler = null;
let learnFeedbackKeyHandler = null;
let learnCorrectAudio = null;
let learnFeedbackUnlockTimer = null;
let learnCorrectAudioEndedHandler = null;
let learnCorrectSoundEnabled = loadLearnCorrectSoundEnabled();
const LEARN_CHINESE_FONT_SIZE_KEY = "quizLearn.chineseFontSize";
let learnChineseFontSize = loadLearnChineseFontSize();

function loadLearnChineseFontSize() {
    try {
        const size = Number(localStorage.getItem(LEARN_CHINESE_FONT_SIZE_KEY));
        return size >= 24 && size <= 96 ? Math.round(size) : 48;
    } catch (_) { return 48; }
}

function applyLearnChineseFontSize() {
    quizLearnView.style.setProperty("--learn-chinese-font-size", `${learnChineseFontSize}px`);
}

function loadLearnCorrectSoundEnabled() {
    try {
        return localStorage.getItem(LEARN_CORRECT_SOUND_ENABLED_KEY) !== "false";
    } catch (_) {
        return true;
    }
}

function createEmptyLearnState() {
    return {
        storageKey: "",
        settingsOpen: false,
        rows: [],
        cards: new Map(),
        queue: [],
        mastered: new Set(),
        wrongMap: new Map(),
        starred: new Set(),
        current: null,
        feedback: null,
        correct: 0,
        total: 0,
        settings: {
            mc: true,
            write: true,
            flash: false,
            promptMode: 2
        },
        completed: false
    };
}

function startLearnMode(options = {}) {
    const rows = getLearnRows();
    if (!rows.length) {
        toast("Cần có từ và nghĩa để bắt đầu học.", "warn");
        return;
    }

    const selectedRows = rows.slice();
    const storageKey = buildLearnStorageKey(selectedRows);
    const saved = options.reset ? null : loadLearnState(storageKey, selectedRows);

    learnState = saved || createLearnState(selectedRows, storageKey);
    // The per-course preference from C# is authoritative. Progress restored
    // from localStorage must not turn an old default flashcard setting back on.
    learnState.settings = sanitizeLearnSettings(defaultLearnSettings);
    learnState.storageKey = storageKey;
    learnState.total = learnState.rows.length * LEARN_REQUIRED_CORRECT;
    normalizeLearnQueue();
    // A previous app version stored completed Learn sessions only in WebView
    // localStorage. Send their final state once so those cards also get an SRS
    // record and the normal native sync/upload path.
    syncRestoredLearnMastered();

    hideMatchGame();
    pageContent.classList.add("hidden");
    footerContent.classList.add("hidden");
    quizLearnView.classList.remove("hidden");
    setFooterMode("hidden");
    attachLearnKeyHandler();
    renderNextLearnQuestion();
}

function hideLearnMode() {
    if (!quizLearnView) return;
    detachLearnKeyHandler();
    saveLearnState();
    quizLearnView.classList.add("hidden");
    quizLearnView.innerHTML = "";
    pageContent.classList.remove("hidden");
    footerContent.classList.remove("hidden");
}

function getLearnRows() {
    const rows = Array.isArray(quizMatchRows) ? quizMatchRows : [];
    return rows
        .map((row, i) => ({
            sourceIndex: Number.isFinite(row.sourceIndex) ? row.sourceIndex : i,
            term: String(row.term || "").trim(),
            definition: String(row.definition || "").trim(),
            pinyin: String(row.pinyin || "").trim(),
            starred: !!row.starred
        }))
        .filter(row => row.term && row.definition);
}

function createLearnState(rows, storageKey) {
    const state = createEmptyLearnState();
    state.storageKey = storageKey;
    state.rows = rows;
    state.queue = rows.map(row => row.sourceIndex);
    state.total = rows.length * LEARN_REQUIRED_CORRECT;
    state.settings = sanitizeLearnSettings(defaultLearnSettings);
    rows.forEach(row => {
        state.cards.set(row.sourceIndex, {
            sourceIndex: row.sourceIndex,
            requiredCorrect: LEARN_REQUIRED_CORRECT
        });
        if (row.starred) state.starred.add(row.sourceIndex);
    });
    shuffleLearn(state.queue);
    return state;
}

function buildLearnStorageKey(rows) {
    const title = (setTitle?.textContent || "untitled").trim();
    const signature = rows
        .map(row => `${row.sourceIndex}:${row.term}:${row.definition}:${row.pinyin}`)
        .join("|");
    return `quizLearn:v${LEARN_STORAGE_VERSION}:${title}:${hashLearnString(signature)}`;
}

function hashLearnString(value) {
    let hash = 0;
    for (let i = 0; i < value.length; i++) {
        hash = ((hash << 5) - hash + value.charCodeAt(i)) | 0;
    }
    return Math.abs(hash).toString(36);
}

function loadLearnState(storageKey, rows) {
    try {
        const raw = localStorage.getItem(storageKey);
        if (!raw) return null;
        const saved = JSON.parse(raw);
        const rowIds = new Set(rows.map(row => row.sourceIndex));
        const cards = new Map();
        rows.forEach(row => {
            const savedCard = saved.cards && saved.cards[String(row.sourceIndex)];
            const required = Math.max(0, Math.min(
                LEARN_REQUIRED_CORRECT,
                Number(savedCard?.requiredCorrect ?? LEARN_REQUIRED_CORRECT)
            ));
            cards.set(row.sourceIndex, {
                sourceIndex: row.sourceIndex,
                requiredCorrect: required
            });
        });

        const state = createEmptyLearnState();
        state.storageKey = storageKey;
        state.rows = rows;
        state.cards = cards;
        state.queue = Array.isArray(saved.queue)
            ? saved.queue.filter(id => rowIds.has(id) && (cards.get(id)?.requiredCorrect || 0) > 0)
            : [];
        state.mastered = new Set(Array.isArray(saved.mastered)
            ? saved.mastered.filter(id => rowIds.has(id))
            : []);
        state.wrongMap = new Map(Object.entries(saved.wrongMap || {})
            .map(([id, count]) => [parseInt(id, 10), Math.max(1, Number(count) || 1)])
            .filter(([id]) => rowIds.has(id)));
        state.starred = new Set(Array.isArray(saved.starred)
            ? saved.starred.filter(id => rowIds.has(id))
            : rows.filter(row => row.starred).map(row => row.sourceIndex));
        state.settings = sanitizeLearnSettings(saved.settings);
        state.total = rows.length * LEARN_REQUIRED_CORRECT;
        state.correct = calculateLearnCorrect(state);
        state.completed = state.correct >= state.total;
        return state;
    } catch (_) {
        return null;
    }
}

function saveLearnState() {
    if (!learnState.storageKey || !learnState.rows.length) return;
    try {
        const cards = {};
        learnState.cards.forEach((card, id) => {
            cards[String(id)] = { requiredCorrect: card.requiredCorrect };
        });
        const wrongMap = {};
        learnState.wrongMap.forEach((count, id) => {
            wrongMap[String(id)] = count;
        });
        localStorage.setItem(learnState.storageKey, JSON.stringify({
            cards,
            queue: learnState.queue,
            mastered: Array.from(learnState.mastered),
            wrongMap,
            starred: Array.from(learnState.starred),
            settings: learnState.settings
        }));
    } catch (_) {}
}

function sanitizeLearnSettings(settings) {
    const promptMode = Number(settings?.promptMode);
    const next = {
        mc: settings?.mc !== false,
        write: settings?.write !== false,
        flash: settings?.flash === true,
        promptMode: [0, 1, 2].includes(promptMode) ? promptMode : 2
    };
    if (!next.mc && !next.write && !next.flash) next.mc = true;
    return next;
}

function calculateLearnCorrect(state = learnState) {
    let correct = 0;
    state.cards.forEach(card => {
        correct += LEARN_REQUIRED_CORRECT - Math.max(0, card.requiredCorrect);
    });
    return Math.min(state.total, Math.max(0, correct));
}

function normalizeLearnQueue() {
    const activeIds = new Set();
    learnState.rows.forEach(row => {
        const card = learnState.cards.get(row.sourceIndex);
        if (card && card.requiredCorrect > 0) activeIds.add(row.sourceIndex);
    });

    learnState.queue = learnState.queue.filter(id => activeIds.has(id));
    activeIds.forEach(id => {
        if (!learnState.queue.includes(id)) learnState.queue.push(id);
    });
    learnState.mastered = new Set(Array.from(learnState.mastered).filter(id => !activeIds.has(id)));
    learnState.cards.forEach((card, id) => {
        if (!activeIds.has(id) && card.requiredCorrect <= 0) learnState.mastered.add(id);
    });
    learnState.correct = calculateLearnCorrect();
}

function renderNextLearnQuestion() {
    normalizeLearnQueue();
    saveLearnState();

    if (learnState.correct >= learnState.total) {
        renderLearnComplete();
        return;
    }

    if (!learnState.queue.length) {
        renderLearnComplete();
        return;
    }

    const nextId = dequeueNextLearnCardId();
    const row = getLearnRowById(nextId);
    if (!row) {
        renderNextLearnQuestion();
        return;
    }

    learnState.current = buildLearnQuestion(row);
    renderLearnQuestion();
}

function dequeueNextLearnCardId() {
    if (learnState.queue.length > 1 && learnState.current) {
        const first = learnState.queue[0];
        if (first === learnState.current.sourceIndex) {
            learnState.queue.push(learnState.queue.shift());
        }
    }
    return learnState.queue.shift();
}

function getLearnRowById(id) {
    return learnState.rows.find(row => row.sourceIndex === id);
}

function buildLearnQuestion(row) {
    const enabled = getEnabledLearnTypes();
    const type = enabled[Math.floor(Math.random() * enabled.length)] || "mc";
    const promptSide = getLearnPromptSide();
    const answerSide = promptSide === "definition" ? "term" : "definition";
    return {
        id: `${row.sourceIndex}:${Date.now()}:${Math.random().toString(16).slice(2)}`,
        sourceIndex: row.sourceIndex,
        row,
        type,
        promptSide,
        answerSide,
        prompt: row[promptSide],
        answer: row[answerSide],
        flipped: false,
        locked: false,
        choices: type === "mc" ? buildLearnChoices(row, answerSide) : []
    };
}

function getLearnPromptSide() {
    if (learnState.settings.promptMode === 0) return "term";
    if (learnState.settings.promptMode === 1) return "definition";
    return Math.random() < 0.5 ? "definition" : "term";
}

function getEnabledLearnTypes() {
    return [
        learnState.settings.mc ? "mc" : null,
        learnState.settings.write ? "write" : null,
        learnState.settings.flash ? "flash" : null
    ].filter(Boolean);
}

function renderLearnQuestion(feedback = null) {
    const q = learnState.current;
    if (!q) return;
    learnState.feedback = feedback;

    quizLearnView.innerHTML = `
        <div class="learn-layout">
            <main class="learn-main">
                ${buildLearnProgressHtml()}
                <section class="learn-card ${q.type === "flash" ? "learn-flashcard-mode" : ""}">
                    <div class="learn-prompt-label">${learnEscape(getLearnSideLabel(q.promptSide))}</div>
                    <button class="learn-prompt ${q.type === "flash" ? "learn-flip-surface" : ""}" type="button" id="learnFlipSurface">
                        ${learnFormatText(q.flipped ? q.answer : q.prompt)}
                    </button>
                    ${buildLearnQuestionBodyHtml(q)}
                </section>
                ${feedback && !feedback.correct ? buildLearnContinueBarHtml() : ""}
            </main>
            ${buildLearnSidebarHtml()}
        </div>
    `;

    bindLearnQuestionEvents(feedback);
}

function buildLearnProgressHtml() {
    const total = Math.max(1, learnState.total);
    const pct = Math.max(0, Math.min(1, learnState.correct / total));
    const doneWidth = (pct * 100).toFixed(2);
    return `
        <div class="learn-progress-wrap">
            <div class="learn-count-badge">${learnState.correct}</div>
            <div class="learn-progress-track" aria-label="Tiến độ ${learnState.correct} / ${learnState.total}">
                <div class="learn-progress-fill" style="width:${doneWidth}%"></div>
            </div>
            <div class="learn-total-badge">${learnState.total}</div>
        </div>
    `;
}

function buildLearnQuestionBodyHtml(q) {
    if (learnState.feedback && q.type !== "mc") return buildLearnFeedbackHtml(learnState.feedback);
    if (q.type === "mc") return buildLearnChoiceHtml(q);
    if (q.type === "write") return buildLearnWriteHtml(q);
    return buildLearnFlashcardHtml(q);
}

function buildLearnChoiceHtml(q) {
    const feedback = learnState.feedback;
    const titleClass = feedback ? (feedback.correct ? "correct" : "wrong") : "";
    return `
        <div class="learn-question-title ${titleClass}">
            <span>${feedback ? learnEscape(feedback.message) : "Chọn đáp án đúng"}</span>
        </div>
        <div class="learn-choice-grid">
            ${q.choices.map((choice, index) => `
                <button class="learn-choice ${getLearnChoiceFeedbackClass(choice.value, feedback)}" type="button" data-value="${learnEscape(choice.value)}">
                    ${getLearnChoiceFeedbackIcon(choice.value, feedback)}
                    <span>${index + 1}</span>
                    <strong>${learnFormatText(choice.value)}</strong>
                </button>
            `).join("")}
        </div>
        <div class="learn-card-actions">
            <button class="learn-link-btn" id="learnDontKnow" type="button" ${feedback ? "disabled" : ""}>Bạn không biết?</button>
        </div>
    `;
}

function getLearnChoiceFeedbackClass(value, feedback) {
    if (!feedback || learnState.current?.type !== "mc") return "";
    const q = learnState.current;
    const key = normalizeLearnAnswer(value, q.answer);
    const correctKey = normalizeLearnAnswer(q.answer, q.answer);
    const pickedKey = normalizeLearnAnswer(feedback.pickedValue, q.answer);
    if (key === correctKey) return "correct reveal";
    if (feedback.mode === "wrong" && key === pickedKey) return "wrong reveal";
    return "dimmed";
}

function getLearnChoiceFeedbackIcon(value, feedback) {
    if (!feedback || learnState.current?.type !== "mc") return "";
    const q = learnState.current;
    const key = normalizeLearnAnswer(value, q.answer);
    const correctKey = normalizeLearnAnswer(q.answer, q.answer);
    const pickedKey = normalizeLearnAnswer(feedback.pickedValue, q.answer);
    if (key === correctKey) return '<span class="learn-choice-mark correct-mark" aria-hidden="true">✓</span>';
    if (feedback.mode === "wrong" && key === pickedKey) return '<span class="learn-choice-mark wrong-mark" aria-hidden="true">×</span>';
    return "";
}

function buildLearnWriteHtml(q) {
    return `
        <div class="learn-question-title">
            <span>Đáp án của bạn</span>
        </div>
        <input id="learnAnswerInput" class="learn-input" autocomplete="off" placeholder="Nhập đáp án" />
        <div class="learn-card-actions">
            <button class="learn-link-btn" id="learnDontKnow" type="button">Bạn không biết?</button>
            <button class="learn-submit-btn" id="learnSubmitBtn" type="button">Kiểm tra</button>
        </div>
    `;
}

function buildLearnFlashcardHtml(q) {
    return `
        <div class="learn-question-title">
            <span>${q.flipped ? "Bạn có biết đáp án này không?" : "Bấm thẻ hoặc Space để lật"}</span>
        </div>
        <div class="learn-card-actions learn-flash-actions">
            ${q.flipped ? `
                <button class="learn-link-btn" id="learnDontKnow" type="button">Không biết</button>
                <button class="learn-submit-btn" id="learnKnowBtn" type="button">Biết</button>
            ` : `
                <button class="learn-submit-btn" id="learnFlipBtn" type="button">Lật thẻ</button>
                <button class="learn-link-btn" id="learnDontKnow" type="button">Bạn không biết?</button>
            `}
        </div>
    `;
}

function buildLearnFeedbackHtml(feedback) {
    return `
        <div class="learn-feedback ${feedback.correct ? "correct" : "wrong"}">
            <div class="learn-feedback-title">${learnEscape(feedback.correct ? feedback.message : "Đáp án đúng")}</div>
            <div class="learn-feedback-answer">${learnFormatText(feedback.answer)}</div>
        </div>
    `;
}

function buildLearnContinueBarHtml() {
    const isCorrectFeedback = !!learnState.feedback?.correct;
    return `
        <div class="learn-continue-bar">
            <span>${isCorrectFeedback ? "Tự chuyển sang câu tiếp theo sau khi phát âm thanh" : "Nhấp vào câu trả lời đúng hoặc nhấn phím bất kỳ để tiếp tục"}</span>
            <button class="learn-submit-btn" id="learnContinueFeedbackBtn" type="button">Tiếp tục</button>
        </div>
    `;
}

function buildLearnSidebarHtml() {
    applyLearnChineseFontSize();
    const q = learnState.current;
    const starred = q && learnState.starred.has(q.sourceIndex);
    return `
        <aside class="learn-sidebar ${learnState.settingsOpen ? "open" : ""}">
            <button class="learn-gear-btn" id="learnGearBtn" type="button" title="Tùy chọn học" aria-label="Tùy chọn học" aria-expanded="${learnState.settingsOpen ? "true" : "false"}">
                <span aria-hidden="true"></span>
            </button>
            <div class="learn-sidebar-popover">
                <div class="learn-sidebar-actions">
                    <button class="learn-side-action" id="learnShuffleBtn" type="button" title="Xáo trộn">
                        <span aria-hidden="true">⇄</span>
                    </button>
                    <button class="learn-side-action ${starred ? "active" : ""}" id="learnStarBtn" type="button" title="Gắn sao">
                        <span aria-hidden="true">☆</span>
                    </button>
                    <button class="learn-side-action ${learnCorrectSoundEnabled ? "active" : ""}" id="learnSoundBtn" type="button" title="${learnCorrectSoundEnabled ? "Tắt âm báo trả lời đúng" : "Bật âm báo trả lời đúng"}" aria-pressed="${learnCorrectSoundEnabled}">
                        <span aria-hidden="true">🔊</span>
                    </button>
                </div>
                <div class="learn-sidebar-panel">
                    <div class="learn-font-size-field">
                        <label for="learnChineseFontSize">Cỡ chữ tiếng Trung <output id="learnChineseFontSizeValue" for="learnChineseFontSize">${learnChineseFontSize} px</output></label>
                        <input id="learnChineseFontSize" type="range" min="24" max="96" step="1" value="${learnChineseFontSize}" />
                    </div>
                    <h2>Loại câu hỏi</h2>
                    ${buildLearnToggleHtml("mc", "☷", "Trắc nghiệm")}
                    ${buildLearnToggleHtml("write", "✎", "Tự luận")}
                    ${buildLearnToggleHtml("flash", "▣", "Thẻ ghi nhớ")}
                    <div class="learn-prompt-mode-field">
                        <label for="learnPromptMode">Loại ngôn ngữ</label>
                        <select id="learnPromptMode" class="learn-prompt-mode-select">
                            <option value="0" ${learnState.settings.promptMode === 0 ? "selected" : ""}>Từ vựng</option>
                            <option value="1" ${learnState.settings.promptMode === 1 ? "selected" : ""}>Nghĩa</option>
                            <option value="2" ${learnState.settings.promptMode === 2 ? "selected" : ""}>Cả hai</option>
                        </select>
                    </div>
                </div>
                <button class="learn-reset-btn" id="learnResetBtn" type="button">Reset học lại</button>
            </div>
        </aside>
    `;
}

function buildLearnToggleHtml(key, icon, label) {
    const on = !!learnState.settings[key];
    return `
        <button class="learn-toggle-row" type="button" data-learn-toggle="${key}" aria-pressed="${on ? "true" : "false"}">
            <span class="learn-toggle-icon" aria-hidden="true">${icon}</span>
            <span>${label}</span>
            <span class="learn-toggle-switch ${on ? "on" : ""}"><span></span></span>
        </button>
    `;
}

function bindLearnQuestionEvents(feedback) {
    bindLearnSidebarEvents();
    const q = learnState.current;
    if (!q) return;
    if (feedback) {
        bindLearnFeedbackContinue();
        return;
    }

    if (q.type === "mc") {
        quizLearnView.querySelectorAll(".learn-choice").forEach(btn => {
            btn.addEventListener("click", () => submitLearnChoice(btn.dataset.value || ""));
        });
    }

    if (q.type === "write") {
        const input = document.getElementById("learnAnswerInput");
        const submit = document.getElementById("learnSubmitBtn");
        if (input) {
            input.focus();
            input.addEventListener("keydown", e => {
                if (e.key === "Enter" && !e.shiftKey) {
                    e.preventDefault();
                    submitLearnWritten();
                }
            });
        }
        if (submit) submit.addEventListener("click", submitLearnWritten);
    }

    if (q.type === "flash") {
        document.getElementById("learnFlipSurface")?.addEventListener("click", flipLearnCard);
        document.getElementById("learnFlipBtn")?.addEventListener("click", flipLearnCard);
        document.getElementById("learnKnowBtn")?.addEventListener("click", () => passLearnCurrent());
    }

    document.getElementById("learnDontKnow")?.addEventListener("click", () => missLearnCurrent(true));
}

function bindLearnFeedbackContinue() {
    detachLearnFeedbackKeyHandler();
    const feedback = learnState.feedback;
    let canContinue = !feedback?.correct;
    const continueButton = document.getElementById("learnContinueFeedbackBtn");
    const correctChoice = quizLearnView.querySelector(".learn-choice.correct");
    const continueFeedback = () => {
        if (!canContinue) return;
        detachLearnFeedbackKeyHandler();
        learnState.feedback = null;
        renderNextLearnQuestion();
    };

    if (!canContinue && continueButton) continueButton.disabled = true;

    continueButton?.addEventListener("click", continueFeedback);
    correctChoice?.addEventListener("click", continueFeedback);

    if (!canContinue) {
        waitForLearnCorrectSound(() => {
            canContinue = true;
            if (continueButton) continueButton.disabled = false;
            continueFeedback();
        });
    }

    learnFeedbackKeyHandler = event => {
        const tag = (event.target?.tagName || "").toLowerCase();
        if (tag === "input" || tag === "textarea") return;
        event.preventDefault();
        continueFeedback();
    };
    setTimeout(() => document.addEventListener("keydown", learnFeedbackKeyHandler), 20);
}

function detachLearnFeedbackKeyHandler() {
    if (learnFeedbackKeyHandler) {
        document.removeEventListener("keydown", learnFeedbackKeyHandler);
        learnFeedbackKeyHandler = null;
    }
    clearLearnFeedbackUnlock();
}

function waitForLearnCorrectSound(callback) {
    clearLearnFeedbackUnlock();
    let unlocked = false;
    const unlock = () => {
        if (unlocked) return;
        unlocked = true;
        clearLearnFeedbackUnlock();
        callback();
    };

    const fallbackMs = getLearnCorrectSoundDurationMs();
    learnFeedbackUnlockTimer = setTimeout(unlock, fallbackMs);

    if (learnCorrectAudio && !learnCorrectAudio.paused && !learnCorrectAudio.ended) {
        learnCorrectAudioEndedHandler = unlock;
        learnCorrectAudio.addEventListener("ended", learnCorrectAudioEndedHandler, { once: true });
    }
}

function getLearnCorrectSoundDurationMs() {
    const duration = Number(learnCorrectAudio?.duration);
    if (Number.isFinite(duration) && duration > 0) {
        return Math.max(900, Math.ceil(duration * 1000) + 120);
    }
    if (learnCorrectAudio && !learnCorrectAudio.paused && !learnCorrectAudio.ended) {
        return 8000;
    }
    return 1600;
}

function clearLearnFeedbackUnlock() {
    if (learnFeedbackUnlockTimer) {
        clearTimeout(learnFeedbackUnlockTimer);
        learnFeedbackUnlockTimer = null;
    }
    if (learnCorrectAudio && learnCorrectAudioEndedHandler) {
        learnCorrectAudio.removeEventListener("ended", learnCorrectAudioEndedHandler);
        learnCorrectAudioEndedHandler = null;
    }
}

function bindLearnSidebarEvents() {
    document.getElementById("learnChineseFontSize")?.addEventListener("input", event => {
        learnChineseFontSize = Math.max(24, Math.min(96, Number(event.target.value) || 48));
        applyLearnChineseFontSize();
        document.getElementById("learnChineseFontSizeValue").textContent = `${learnChineseFontSize} px`;
        try { localStorage.setItem(LEARN_CHINESE_FONT_SIZE_KEY, String(learnChineseFontSize)); } catch (_) {}
    });
    document.getElementById("learnGearBtn")?.addEventListener("click", () => {
        learnState.settingsOpen = !learnState.settingsOpen;
        rerenderLearnSurface();
    });

    document.getElementById("learnShuffleBtn")?.addEventListener("click", () => {
        shuffleLearn(learnState.queue);
        saveLearnState();
        toast("Đã xáo trộn hàng đợi.", "info");
    });

    document.getElementById("learnStarBtn")?.addEventListener("click", () => {
        const q = learnState.current;
        if (!q) return;
        if (learnState.starred.has(q.sourceIndex)) learnState.starred.delete(q.sourceIndex);
        else learnState.starred.add(q.sourceIndex);
        saveLearnState();
        rerenderLearnSurface();
    });

    document.getElementById("learnSoundBtn")?.addEventListener("click", toggleLearnCorrectSound);
    document.getElementById("learnResetBtn")?.addEventListener("click", resetLearnMode);
    document.getElementById("learnPromptMode")?.addEventListener("change", event => {
        setLearnPromptMode(Number(event.target.value));
    });

    quizLearnView.querySelectorAll("[data-learn-toggle]").forEach(btn => {
        btn.addEventListener("click", () => toggleLearnQuestionType(btn.dataset.learnToggle));
    });
}

function setLearnPromptMode(promptMode) {
    if (![0, 1, 2].includes(promptMode)) return;
    learnState.settings.promptMode = promptMode;
    defaultLearnSettings = sanitizeLearnSettings(learnState.settings);
    applyLearnPromptModeToCurrentQuestion();
    saveLearnState();
    post("saveLearnSettings", learnState.settings);
    rerenderLearnSurface();
}

function applyLearnPromptModeToCurrentQuestion() {
    const q = learnState.current;
    if (!q || learnState.feedback) return;

    q.promptSide = getLearnPromptSide();
    q.answerSide = q.promptSide === "definition" ? "term" : "definition";
    q.prompt = q.row[q.promptSide];
    q.answer = q.row[q.answerSide];
    q.flipped = false;
    q.choices = q.type === "mc" ? buildLearnChoices(q.row, q.answerSide) : [];
}

function toggleLearnQuestionType(key) {
    if (!["mc", "write", "flash"].includes(key)) return;
    const enabledCount = getEnabledLearnTypes().length;
    if (learnState.settings[key] && enabledCount <= 1) {
        toast("Không thể tắt tất cả loại câu hỏi.", "warn");
        return;
    }

    learnState.settings[key] = !learnState.settings[key];
    defaultLearnSettings = sanitizeLearnSettings(learnState.settings);
    saveLearnState();
    post("saveLearnSettings", learnState.settings);
    rerenderLearnSurface();
}

function rerenderLearnSurface() {
    if (learnState.completed || learnState.correct >= learnState.total) {
        renderLearnComplete();
        return;
    }
    renderLearnQuestion(learnState.feedback);
}

function flipLearnCard() {
    if (!learnState.current || learnState.current.type !== "flash") return;
    learnState.current.flipped = true;
    renderLearnQuestion();
}

function submitLearnChoice(value) {
    const q = learnState.current;
    if (!q || q.locked) return;
    q.locked = true;
    const correct = normalizeLearnAnswer(value, q.answer) === normalizeLearnAnswer(q.answer, q.answer);

    if (correct) passLearnCurrent(value);
    else missLearnCurrent(false, value);
}

function submitLearnWritten() {
    const q = learnState.current;
    if (!q || q.locked) return;
    const input = document.getElementById("learnAnswerInput");
    const value = input ? input.value : "";
    if (isLearnAnswerCorrect(value, q.answer)) {
        q.locked = true;
        passLearnCurrent();
    } else {
        q.locked = true;
        missLearnCurrent(false);
    }
}

function getLearnCorrectMessage() {
    return LEARN_CORRECT_MESSAGES[Math.floor(Math.random() * LEARN_CORRECT_MESSAGES.length)];
}

function playLearnCorrectSound() {
    if (!learnCorrectSoundEnabled) return;
    try {
        if (!learnCorrectAudio) {
            learnCorrectAudio = new Audio(LEARN_CORRECT_SOUND_SRC);
            learnCorrectAudio.preload = "auto";
        }
        learnCorrectAudio.pause();
        learnCorrectAudio.currentTime = 0;
        const playPromise = learnCorrectAudio.play();
        if (playPromise && typeof playPromise.catch === "function") playPromise.catch(() => {});
    } catch (_) {
        // Ignore audio errors in WebView contexts that block playback.
    }
}

function toggleLearnCorrectSound() {
    learnCorrectSoundEnabled = !learnCorrectSoundEnabled;
    try {
        localStorage.setItem(LEARN_CORRECT_SOUND_ENABLED_KEY, String(learnCorrectSoundEnabled));
    } catch (_) {}
    rerenderLearnSurface();
    toast(learnCorrectSoundEnabled ? "Đã bật âm báo trả lời đúng." : "Đã tắt âm báo trả lời đúng.", "info");
}

function passLearnCurrent(pickedValue = "") {
    const q = learnState.current;
    if (!q) return;
    q.locked = true;
    const card = learnState.cards.get(q.sourceIndex);
    if (!card || card.requiredCorrect <= 0) {
        renderNextLearnQuestion();
        return;
    }

    card.requiredCorrect -= 1;
    learnState.correct = calculateLearnCorrect();
    playLearnCorrectSound();
    if (card.requiredCorrect <= 0) {
        learnState.mastered.add(q.sourceIndex);
        learnState.queue = learnState.queue.filter(id => id !== q.sourceIndex);
        postLearnMastered(q.sourceIndex);
    } else {
        enqueueLearnCard(q.sourceIndex, LEARN_REQUEUE_MIN_GAP + Math.floor(Math.random() * 2));
    }

    saveLearnState();
    if (learnState.correct >= learnState.total) {
        renderLearnComplete();
        return;
    }

    renderLearnQuestion({
        correct: true,
        answer: q.answer,
        pickedValue: pickedValue || q.answer,
        mode: "correct",
        message: getLearnCorrectMessage()
    });
}

function postLearnMastered(sourceIndex) {
    if (!Number.isFinite(sourceIndex)) return;
    post("learnMastered", { sourceIndex });
}

function syncRestoredLearnMastered() {
    learnState.mastered.forEach(sourceIndex => postLearnMastered(sourceIndex));
}

function missLearnCurrent(showAnswer, pickedValue = "") {
    const q = learnState.current;
    if (!q) return;
    q.locked = true;
    const count = learnState.wrongMap.get(q.sourceIndex) || 0;
    learnState.wrongMap.set(q.sourceIndex, count + 1);
    enqueueLearnCard(q.sourceIndex, LEARN_REQUEUE_MIN_GAP + Math.floor(Math.random() * 2));
    saveLearnState();

    if (q.type === "mc") {
        renderLearnQuestion({
            correct: false,
            answer: q.answer,
            pickedValue,
            mode: showAnswer ? "skip" : "wrong",
            message: showAnswer ? "Thử lại câu hỏi này sau!" : "Chưa đúng, hãy cố gắng nhé!"
        });
    } else if (showAnswer || q.type !== "mc") {
        renderLearnQuestion({
            correct: false,
            answer: q.answer,
            pickedValue,
            mode: showAnswer ? "skip" : "wrong",
            message: "Đáp án đúng"
        });
    } else {
        renderNextLearnQuestion();
    }
}

function enqueueLearnCard(sourceIndex, gap) {
    const card = learnState.cards.get(sourceIndex);
    if (!card || card.requiredCorrect <= 0) return;
    learnState.queue = learnState.queue.filter(id => id !== sourceIndex);
    const insertAt = Math.min(learnState.queue.length, Math.max(0, gap));
    learnState.queue.splice(insertAt, 0, sourceIndex);
}

function buildLearnChoices(correctRow, answerSide) {
    const correctValue = correctRow[answerSide];
    const seen = new Set([normalizeLearnChoiceKey(correctValue)]);
    const distractors = shuffleLearn(learnState.rows.slice())
        .filter(row => row.sourceIndex !== correctRow.sourceIndex)
        .map(row => row[answerSide])
        .filter(value => {
            const key = normalizeLearnChoiceKey(value);
            if (!key || seen.has(key)) return false;
            seen.add(key);
            return true;
        })
        .slice(0, 3);

    return shuffleLearn([correctValue].concat(distractors).map(value => ({ value })));
}

function normalizeLearnChoiceKey(value) {
    return String(value || "").trim().toLocaleLowerCase();
}

function isLearnAnswerCorrect(value, answer) {
    const raw = String(value || "").trim();
    if (!raw) return false;
    return getAcceptedLearnAnswers(answer).some(item =>
        normalizeLearnAnswer(raw, item) === normalizeLearnAnswer(item, item)
    );
}

function getAcceptedLearnAnswers(answer) {
    const text = String(answer || "").trim();
    if (!text) return [];
    const parts = text.split(/[\/,;]/).map(x => x.trim()).filter(Boolean);
    return parts.length ? parts : [text];
}

function normalizeLearnAnswer(value, expected = "") {
    const text = String(value || "").trim();
    if (containsCjk(expected) || containsCjk(text)) return text;
    return text.toLocaleLowerCase().replace(/\s+/g, " ");
}

function containsCjk(value) {
    return /[\u3400-\u9fff\uf900-\ufaff]/.test(String(value || ""));
}

function getLearnSideLabel(side) {
    return side === "definition" ? "Định nghĩa" : "Thuật ngữ";
}

function playLearnSound() {
    const q = learnState.current;
    if (!q || !window.speechSynthesis) return;
    const text = q.answerSide === "term" ? q.row.term : q.answer;
    if (!text) return;
    window.speechSynthesis.cancel();
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = guessLearnSpeechLang(text);
    window.speechSynthesis.speak(utterance);
}

function guessLearnSpeechLang(text) {
    if (containsCjk(text)) return "zh-TW";
    return "en-US";
}

function resetLearnMode() {
    if (learnState.storageKey) {
        try { localStorage.removeItem(learnState.storageKey); } catch (_) {}
    }
    startLearnMode({ reset: true });
}

function renderLearnComplete() {
    learnState.completed = true;
    saveLearnState();
    const wrongRows = Array.from(learnState.wrongMap.keys())
        .map(id => getLearnRowById(id))
        .filter(Boolean);

    quizLearnView.innerHTML = `
        <div class="learn-layout learn-layout-complete">
            <div class="pyro" aria-hidden="true"><div class="before"></div><div class="after"></div></div>
            <main class="learn-main">
                ${buildLearnProgressHtml()}
                <section class="learn-card learn-complete">
                    <h1>Hoàn thành chế độ Học</h1>
                    <p class="learn-complete-summary">Bạn đã học xong ${learnState.mastered.size} thuật ngữ.</p>
                    <p class="learn-complete-summary">Số câu sai: ${Array.from(learnState.wrongMap.values()).reduce((a, b) => a + b, 0)}</p>
                    <div class="learn-wrong-list">
                        ${wrongRows.length ? wrongRows.map(row => `
                            <div class="learn-wrong-row">
                                <strong>${learnFormatText(row.term)}</strong>
                                <span>${learnFormatText(row.definition)}</span>
                            </div>
                        `).join("") : '<div class="learn-round-empty">Không có từ sai.</div>'}
                    </div>
                    <div class="learn-card-actions">
                        <button class="learn-link-btn" id="learnRetryWrongBtn" type="button" ${wrongRows.length ? "" : "disabled"}>Học lại từ sai</button>
                        <button class="learn-link-btn" id="learnHomeBtn" type="button">Trang chủ</button>
                        <button class="learn-submit-btn" id="learnRestartBtn" type="button">Làm lại từ đầu</button>
                    </div>
                </section>
            </main>
            ${buildLearnSidebarHtml()}
        </div>
    `;

    bindLearnSidebarEvents();
    document.getElementById("learnRestartBtn")?.addEventListener("click", resetLearnMode);
    document.getElementById("learnRetryWrongBtn")?.addEventListener("click", restartLearnWrongOnly);
    document.getElementById("learnHomeBtn")?.addEventListener("click", () => post("goHome", {}));
}

function restartLearnWrongOnly() {
    const wrongIds = new Set(learnState.wrongMap.keys());
    const rows = learnState.rows.filter(row => wrongIds.has(row.sourceIndex));
    if (!rows.length) return;
    if (learnState.storageKey) {
        try { localStorage.removeItem(learnState.storageKey); } catch (_) {}
    }
    learnState = createLearnState(rows, buildLearnStorageKey(rows));
    saveLearnState();
    renderNextLearnQuestion();
}

function attachLearnKeyHandler() {
    detachLearnKeyHandler();
    learnKeyHandler = e => {
        if (quizLearnView.classList.contains("hidden")) return;
        if (e.key === " " && learnState.current?.type === "flash") {
            const tag = (e.target?.tagName || "").toLowerCase();
            if (tag === "input" || tag === "textarea") return;
            e.preventDefault();
            if (!learnState.current.flipped) flipLearnCard();
        }
    };
    document.addEventListener("keydown", learnKeyHandler);
}

function detachLearnKeyHandler() {
    detachLearnFeedbackKeyHandler();
    if (learnKeyHandler) {
        document.removeEventListener("keydown", learnKeyHandler);
        learnKeyHandler = null;
    }
}

function shuffleLearn(items) {
    for (let i = items.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [items[i], items[j]] = [items[j], items[i]];
    }
    return items;
}

function learnEscape(str) {
    return String(str || "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

function learnFormatText(str) {
    return learnEscape(str).replace(
        /([\u3400-\u9fff\uf900-\ufaff]+)/g,
        '<span class="learn-cjk">$1</span>'
    );
}
