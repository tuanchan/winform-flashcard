function onHost(msg) {
    const { action, data } = msg;

    if (action === "init") {
        currentThemeDark = !!data.dark;
        document.body.classList.toggle("dark", currentThemeDark);
        setTitle.textContent = data.title || "(chưa chọn)";
        setupSetTitle.textContent = data.title || "(chưa chọn)";
        lblMax.textContent = "Câu hỏi (tối đa " + (data.max ?? 0) + ")";
        quizMatchRows = Array.isArray(data.vocabRows) ? data.vocabRows : [];
        drawDonut(0);
    }

    if (action === "theme") {
        currentThemeDark = !!data.dark;
        document.body.classList.toggle("dark", currentThemeDark);
        drawDonut(parseInt(donut.dataset.p || "0", 10));
    }

    if (action === "bindSet") {
        setTitle.textContent = data.title || "(chưa chọn)";
        setupSetTitle.textContent = data.title || "(chưa chọn)";
        lblMax.textContent = "Câu hỏi (tối đa " + (data.max ?? 0) + ")";
        quizMatchRows = Array.isArray(data.vocabRows) ? data.vocabRows : quizMatchRows;
        if (data.sourceLanguage) {
            rebuildAnswerDropdown(
                [
                    { value: 0, text: data.sourceLanguage },
                    { value: 1, text: "Tiếng Việt" },
                    { value: 2, text: "Cả hai" }
                ],
                selAnswer.value || "0"
            );
        }
    }

    if (action === "setupDefaults") {
        const max = data.max ?? 0;
        lblMax.textContent = "Câu hỏi (tối đa " + max + ")";
        inpCount.max = max;
        inpCount.min = max > 0 ? 1 : 0;
        inpCount.value = data.count ?? 0;
        defaultLearnSettings = sanitizeLearnSettings(data.learnSettings);

        rebuildAnswerDropdown(
            data.answerModeOptions || [
                { value: 0, text: data.sourceLanguage || "Ngôn ngữ gốc" },
                { value: 1, text: "Tiếng Việt" },
                { value: 2, text: "Cả hai" }
            ],
            "" + (data.answerMode ?? 0)
        );

        setSwitch(swMulti, !!data.multi);
        setSwitch(swEssay, !!data.essay);
        setSwitch(swMatch, !!data.match);
        learnModeSelected = false;
        syncLearnModeButton();
        showSetup();
    }

    if (action === "renderQuiz") {
        hideMatchGame();
        hideLearnMode();
        renderQuiz(data);
    }

    if (action === "renderSentenceQuiz") {
        hideMatchGame();
        hideLearnMode();
        renderSentenceQuiz(data);
    }

    if (action === "renderSentenceLoading") {
        hideMatchGame();
        hideLearnMode();
        renderSentenceLoading(data);
    }

    if (action === "resetToEmpty") {
        hideMatchGame();
        hideLearnMode();
        resetToEmpty();
    }

    if (action === "progress") {
        progressText.textContent = data.text || "0 / 0";
    }

    if (action === "focusNext") {
        focusNext(data.next);
    }

    if (action === "setFooterMode") {
        setFooterMode(data.mode || "hidden");
    }

    if (action === "showSentenceGradeChoice") {
        showSentenceGradeChoice(data || {});
    }

    if (action === "hideSentenceGradeChoice") {
        hideSentenceGradeChoice();
    }

    if (action === "showResult") {
        resSetTitle.textContent = data.setTitle || "(chưa chọn)";
        resOk.textContent = "Đúng: " + (data.correct ?? 0);
        resBad.textContent = "Sai: " + (data.wrong ?? 0);
        resTime.textContent = data.elapsed
            ? "Thời gian: " + data.elapsed
            : "Thời gian: —";
        const p = parseFloat(data.percent) || 0;
        donut.dataset.p = "" + p;
        drawDonut(p);
        showResult();
        playResultPyro(p);
    }

    if (action === "applyReview") {
        applyReview(data.items || []);
    }

    if (action === "applySentenceReview") {
        applySentenceReview(data.items || []);
    }

    if (action === "toast") {
        toast(data.text || "", data.type || "info");
    }
}

if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", e =>
        onHost(e.data)
    );
}
