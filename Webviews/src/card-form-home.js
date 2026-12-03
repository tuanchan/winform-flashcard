(() => {
    const ss = document.getElementById("sortSelect");
    if (ss) {
        ss.innerHTML =
            '<option value="default">Mặc định</option>' +
            '<option value="title_asc">Tên A → Z</option>' +
            '<option value="title_desc">Tên Z → A</option>' +
            '<option value="count_asc">Số thẻ tăng dần</option>' +
            '<option value="count_desc">Số thẻ giảm dần</option>';
    }
})();

(() => {
    let curX = 0,
        curY = 0,
        tgX = 0,
        tgY = 0;

    const interBubble = document.querySelector(".interactive");
    let __lastBg = 0;

    function move(now) {
        if (now - __lastBg < 33) {
            requestAnimationFrame(move);
            return;
        }

        __lastBg = now;
        curX += (tgX - curX) / 20;
        curY += (tgY - curY) / 20;

        if (interBubble) {
            interBubble.style.transform =
                "translate(" +
                Math.round(curX) +
                "px," +
                Math.round(curY) +
                "px)";
        }

        requestAnimationFrame(move);
    }

    window.addEventListener("mousemove", e => {
        tgX = e.clientX;
        tgY = e.clientY;
    });

    requestAnimationFrame(move);
})();

document.addEventListener("DOMContentLoaded", () => {
    setupEventListeners();
    setupWritingPractice();
    restoreHomeBackground();
    notifyReady();
    setDark(true);
});

function restoreHomeBackground() {
    localStorage.setItem("tocfl.homeBackground", "image");
    applyHomeBackground(true);
}

function applyHomeBackground(useImage) {
    document.body.classList.toggle("image-background", !!useImage);

    const btn = document.getElementById("btnBackground");
    if (btn) btn.textContent = useImage ? "Nền Ảnh" : "Nền Động";
}

window.toggleHomeBackground = function () {
    const next = !document.body.classList.contains("image-background");
    localStorage.setItem("tocfl.homeBackground", next ? "image" : "animated");
    applyHomeBackground(next);
};

window.showDialogueStub = function () {
    closeWritingPractice();
    sendToBackend("showDialogue");
};

window.openAppSettings = function () {
    const overlay = document.getElementById("appSettingsOverlay");
    if (overlay) overlay.classList.add("show");
    sendToBackend("getGeminiSettings");
    sendToBackend("getAuthStatus");
    sendToBackend("getServerLogs");
};

window.closeAppSettings = function () {
    invalidateGeminiModels();
    const overlay = document.getElementById("appSettingsOverlay");
    if (overlay) overlay.classList.remove("show");
};

function getLogColor(message) {
    if (/lỗi/i.test(message) || /fail/i.test(message) || /error/i.test(message)) {
        return "#ff8585";
    }
    if (/thành công/i.test(message) || /success/i.test(message) || /hoàn tất/i.test(message)) {
        return "#85ff85";
    }
    const content = message.replace(/^\[\d{2}:\d{2}:\d{2}\]\s*/, "");
    if (content.startsWith("Sync:")) {
        return "#85d7ff";
    }
    if (content.startsWith("Realtime:")) {
        return "#ffd385";
    }
    if (content.startsWith("Auth:")) {
        return "#e185ff";
    }
    return "#a1b0cb";
}

function formatLogItem(logLine) {
    if (!logLine) return "";
    const color = getLogColor(logLine);
    const timeMatch = logLine.match(/^(\[\d{2}:\d{2}:\d{2}\])\s*(.*)$/);
    if (timeMatch) {
        return `<div style="margin-bottom: 4px; color: ${color};"><span style="color: #6272a4; margin-right: 8px;">${timeMatch[1]}</span>${timeMatch[2]}</div>`;
    }
    return `<div style="margin-bottom: 4px; color: ${color};">${logLine}</div>`;
}

window.loadServerLogs = function (logs) {
    const container = document.getElementById("serverLogsContainer");
    if (!container) return;
    if (!logs || logs.length === 0) {
        container.innerHTML = `<div style="color: var(--color-text-desc); font-style: italic;">Chưa có bản ghi log nào...</div>`;
        return;
    }
    container.innerHTML = logs.map(formatLogItem).join("");
    container.scrollTop = container.scrollHeight;
};

window.handleIncomingServerLog = function (logLine) {
    if (logLine === "CLEAR") {
        window.clearServerLogsDisplay();
        return;
    }
    const container = document.getElementById("serverLogsContainer");
    if (!container) return;
    
    // Remove placeholder if present
    const placeholder = container.querySelector("div");
    if (placeholder && placeholder.style.fontStyle === "italic") {
        container.innerHTML = "";
    }
    
    const wrapper = document.createElement("div");
    wrapper.innerHTML = formatLogItem(logLine);
    container.appendChild(wrapper.firstChild);
    
    // Limit to 1000 items in DOM
    while (container.children.length > 1000) {
        container.removeChild(container.firstChild);
    }
    
    container.scrollTop = container.scrollHeight;
};

window.openLogFile = function () {
    sendToBackend("openLogFile");
};

window.clearServerLogs = function () {
    if (window.confirm("Bạn có chắc chắn muốn xóa toàn bộ log không?")) {
        sendToBackend("clearServerLogs");
    }
};

window.clearServerLogsDisplay = function () {
    const container = document.getElementById("serverLogsContainer");
    if (container) {
        container.innerHTML = `<div style="color: var(--color-text-desc); font-style: italic;">Chưa có bản ghi log nào...</div>`;
    }
};

let isSignUpMode = false;
let pendingSignupOtpEmail = "";

window.showAuthModal = function (isSignUp) {
    isSignUpMode = !!isSignUp;
    pendingSignupOtpEmail = "";
    const overlay = document.getElementById("appAuthOverlay");
    if (overlay) overlay.classList.add("show");

    document.getElementById("authModalTitle").textContent = isSignUpMode ? "Đăng ký" : "Đăng nhập";
    document.getElementById("authSubmitBtn").textContent = isSignUpMode ? "Đăng ký" : "Đăng nhập";
    document.getElementById("authToggleModeBtn").textContent = isSignUpMode ? "Đăng nhập với tài khoản có sẵn" : "Chưa có tài khoản? Đăng ký";
    
    // Clear inputs and error
    document.getElementById("authEmail").value = "";
    document.getElementById("authPassword").value = "";
    document.getElementById("authOtp").value = "";
    document.getElementById("authCredentialsFields").style.display = "block";
    document.getElementById("authOtpFields").style.display = "none";
    document.getElementById("authButtonsColumn").style.display = "flex";
    document.getElementById("authToggleModeBtn").style.display = "inline-flex";
    const errorEl = document.getElementById("authError");
    if (errorEl) {
        errorEl.style.display = "none";
        errorEl.textContent = "";
    }
};

window.closeAuthModal = function () {
    const overlay = document.getElementById("appAuthOverlay");
    if (overlay) overlay.classList.remove("show");
};

window.toggleAuthMode = function () {
    window.showAuthModal(!isSignUpMode);
};

window.submitAuthForm = function () {
    const email = document.getElementById("authEmail").value.trim();
    const password = document.getElementById("authPassword").value;
    const errorEl = document.getElementById("authError");

    if (!email) {
        errorEl.textContent = "Vui lòng nhập email.";
        errorEl.style.display = "block";
        return;
    }
    if (password.length < 6) {
        errorEl.textContent = "Mật khẩu phải từ 6 ký tự trở lên.";
        errorEl.style.display = "block";
        return;
    }

    errorEl.style.display = "none";
    sendToBackend("submitAuthForm", { email, password, isSignUp: isSignUpMode });
};

window.showSignupOtp = function (email) {
    pendingSignupOtpEmail = String(email || "").trim();
    document.getElementById("authModalTitle").textContent = "Xác nhận email";
    document.getElementById("authCredentialsFields").style.display = "none";
    document.getElementById("authOtpFields").style.display = "block";
    document.getElementById("authButtonsColumn").style.display = "none";
    document.getElementById("authToggleModeBtn").style.display = "none";
    document.getElementById("authOtpEmail").textContent = pendingSignupOtpEmail;
    const errorEl = document.getElementById("authError");
    if (errorEl) {
        errorEl.style.display = "none";
        errorEl.textContent = "";
    }
    document.getElementById("authOtp").focus();
};

window.verifySignupOtp = function () {
    const token = document.getElementById("authOtp").value.trim();
    const errorEl = document.getElementById("authError");
    if (!pendingSignupOtpEmail) {
        window.showAuthModal(true);
        return;
    }
    if (!/^\d{8}$/.test(token)) {
        errorEl.textContent = "Vui lòng nhập đúng 8 chữ số.";
        errorEl.style.display = "block";
        return;
    }
    errorEl.style.display = "none";
    sendToBackend("verifySignupOtp", { email: pendingSignupOtpEmail, token });
};

window.resendSignupOtp = function () {
    const errorEl = document.getElementById("authError");
    if (!pendingSignupOtpEmail) {
        window.showAuthModal(true);
        return;
    }
    errorEl.style.display = "none";
    sendToBackend("resendSignupOtp", { email: pendingSignupOtpEmail });
};

window.submitGoogleLogin = function () {
    sendToBackend("submitGoogleLogin");
};

window.triggerAccountSync = function () {
    const accepted = window.confirm(
        "ĐỒNG BỘ TỪ DB SẼ XÓA VÀ THAY THẾ TOÀN BỘ DỮ LIỆU LOCAL.\n\n" +
        "Chỉ dữ liệu đang có trên tài khoản server được tải xuống. Dữ liệu local cũ chưa merge sẽ mất.\n\n" +
        "Bạn có chắc muốn tiếp tục?"
    );
    if (!accepted) return;
    sendToBackend("triggerAccountSync");
};

window.triggerAccountMerge = function () {
    const accepted = window.confirm(
        "Merge sẽ giữ dữ liệu local và tải thêm dữ liệu từ DB. " +
        "Học phần local trùng tên sẽ được đánh dấu cảnh báo màu vàng. Tiếp tục?"
    );
    if (!accepted) return;
    sendToBackend("triggerAccountMerge");
};

window.triggerSignOut = function () {
    sendToBackend("triggerSignOut");
};

window.setAuthError = function (message) {
    const errorEl = document.getElementById("authError");
    if (errorEl) {
        errorEl.textContent = message;
        errorEl.style.display = "block";
    }
};

window.updateAuthDisplay = function (info) {
    const loggedOutEl = document.getElementById("accountLoggedOutContent");
    const loggedInEl = document.getElementById("accountLoggedInContent");
    const emailEl = document.getElementById("userEmail");
    const nameEl = document.getElementById("userDisplayName");
    const avatarEl = document.getElementById("userAvatar");
    const syncStatusEl = document.getElementById("accountSyncStatus");
    const syncMsgEl = document.getElementById("syncStatusMessage");
    const syncDescEl = document.getElementById("syncStatusDesc");
    const syncProgressEl = document.getElementById("syncProgressBarContainer");
    const syncBtnTextEl = document.getElementById("syncBtnText");
    const syncIconEl = document.getElementById("syncStatusIcon");
    const mergeBtnEl = document.getElementById("btnMergeData");
    const syncLogDetailsEl = document.getElementById("syncLogDetails");
    const syncLogContentEl = document.getElementById("syncLogContent");

    if (!loggedOutEl || !loggedInEl) return;

    if (info.isLoggedIn) {
        loggedOutEl.style.display = "none";
        loggedInEl.style.display = "block";
        if (emailEl) emailEl.textContent = info.email || "";
        if (nameEl) nameEl.textContent = info.displayName || info.email.split("@")[0] || "Người dùng";
        
        if (avatarEl) {
            if (info.avatarUrl) {
                avatarEl.innerHTML = `<img src="${info.avatarUrl}" alt="Avatar" onerror="this.outerHTML='<img src=\'icon/circle-user-regular-full.svg\' class=\'user-avatar-fallback-img\' alt=\'User\' style=\'width:100%;height:100%;object-fit:cover;\'/>'"/>`;
            } else {
                avatarEl.innerHTML = '<img src="icon/circle-user-regular-full.svg" class="user-avatar-fallback-img" alt="User" style="width:100%;height:100%;object-fit:cover;" />';
            }
        }

        const authOverlay = document.getElementById("appAuthOverlay");
        if (authOverlay && authOverlay.classList.contains("show")) {
            authOverlay.classList.remove("show");
        }
    } else {
        loggedOutEl.style.display = "block";
        loggedInEl.style.display = "none";
    }

    if (info.isSyncing) {
        if (syncStatusEl) {
            syncStatusEl.className = "account-sync-status syncing";
            syncStatusEl.style.display = "block";
        }
        if (syncMsgEl) syncMsgEl.textContent = info.message || "Đang đồng bộ dữ liệu...";
        if (syncDescEl) {
            syncDescEl.style.display = "block";
            syncDescEl.textContent = "Đang tải đầy đủ dữ liệu từ DB. Vui lòng không đóng ứng dụng.";
        }
        if (syncProgressEl) syncProgressEl.style.display = "block";
        if (syncIconEl) syncIconEl.classList.add("spin");
        if (syncBtnTextEl) syncBtnTextEl.textContent = "Đang đồng bộ...";
        if (syncLogDetailsEl) {
            syncLogDetailsEl.style.display = "none";
            syncLogDetailsEl.open = false;
        }
        if (syncLogContentEl) syncLogContentEl.textContent = "";
        document.getElementById("btnSyncData").disabled = true;
        if (mergeBtnEl) mergeBtnEl.disabled = true;
    } else {
        if (syncIconEl) syncIconEl.classList.remove("spin");
        if (syncBtnTextEl) syncBtnTextEl.textContent = "Đồng bộ dữ liệu";
        document.getElementById("btnSyncData").disabled = false;
        if (mergeBtnEl) mergeBtnEl.disabled = false;
        if (syncProgressEl) syncProgressEl.style.display = "none";

        if (info.syncMessage) {
            if (syncStatusEl) {
                syncStatusEl.className = info.syncSucceeded ? "account-sync-status success" : "account-sync-status failure";
                syncStatusEl.style.display = "block";
            }
            if (syncMsgEl) syncMsgEl.textContent = info.syncSucceeded ? "Đồng bộ hoàn tất!" : "Đồng bộ thất bại";
            if (syncDescEl) {
                syncDescEl.style.display = "block";
                syncDescEl.textContent = info.syncMessage;
            }
            if (syncLogDetailsEl && syncLogContentEl && info.syncDetails) {
                syncLogContentEl.textContent = info.syncDetails;
                syncLogDetailsEl.style.display = "block";
            } else if (syncLogDetailsEl) {
                syncLogDetailsEl.style.display = "none";
            }
        } else {
            if (syncStatusEl) syncStatusEl.style.display = "none";
            if (syncLogDetailsEl) syncLogDetailsEl.style.display = "none";
        }
    }

    const homeAvatarEl = document.getElementById("homeUserAvatar");
    if (homeAvatarEl) {
        if (info.isLoggedIn && info.avatarUrl) {
            homeAvatarEl.innerHTML = `<img src="${info.avatarUrl}" alt="Avatar" onerror="this.outerHTML='<img src=\'icon/circle-user-regular-full.svg\' alt=\'User\'/>'"/>`;
        } else {
            homeAvatarEl.innerHTML = '<img src="icon/circle-user-regular-full.svg" alt="User" />';
        }
    }
};

let geminiModelRequestId = '';

function resetGeminiModelOptions(value) {
    const select = document.getElementById('geminiModel');
    if (!select) return;
    const current = String(value || 'gemini-2.0-flash-lite').replace(/^models\//, '');
    select.replaceChildren(new Option(current, current));
    select.value = current;
    select.disabled = false;
}

function invalidateGeminiModels() {
    cancelGeminiModelTest();
    geminiModelRequestId = '';
    const button = document.getElementById('loadGeminiModels');
    if (button) { button.disabled = false; button.textContent = 'TẢI MODEL'; }
    document.getElementById('geminiModel')?.removeAttribute('aria-busy');
}

window.loadGeminiModels = function () {
    window.testGeminiModels();
};

window.applyGeminiModels = function (result) {
    if (!result || !geminiModelRequestId || result.requestId !== geminiModelRequestId) return;
    invalidateGeminiModels();
    const status = document.getElementById('geminiModelsStatus');
    if (result.error) { status.textContent = result.error; return; }
    const select = document.getElementById('geminiModel');
    const selected = select.value;
    const models = [...new Set(result.models || [])];
    if (!models.length) { status.textContent = 'Key này không trả về model hỗ trợ tạo nội dung.'; return; }
    select.replaceChildren(...models.map(model => new Option(model, model)));
    if (!models.includes(selected)) select.prepend(new Option(`${selected} (đang lưu · ngoài danh sách)`, selected));
    select.value = selected;
    status.textContent = `Đã tải ${models.length} model hỗ trợ tạo nội dung.${models.includes(selected) ? '' : ' Chọn một model trong danh sách mới.'}`;
};

let geminiTestRequestId = '';
let geminiTestResults = new Map();
let geminiTestProgress = '';
let geminiTestPreferredModel = '';

function cancelGeminiModelTest() {
    if (geminiTestRequestId) sendToBackend('cancelGeminiModelTest', {});
    geminiTestRequestId = '';
    const button = document.getElementById('testGeminiModels');
    if (button) button.textContent = 'TEST MODEL';
}

window.testGeminiModels = function () {
    const status = document.getElementById('geminiModelTestStatus');
    if (geminiTestRequestId) { cancelGeminiModelTest(); status.textContent = 'Đã dừng kiểm tra.'; return; }
    const key = document.getElementById('geminiApiKey')?.value.trim() || '';
    if (!key) { status.textContent = 'Nhập API key trước khi test.'; return; }
    invalidateGeminiModels();
    geminiTestResults = new Map();
    geminiTestProgress = '';
    geminiTestPreferredModel = document.getElementById('geminiModel').value;
    document.getElementById('geminiModelsStatus').textContent = 'Tự tải và lọc model hỗ trợ JSON; model lỗi sẽ không xuất hiện trong danh sách.';
    const select = document.getElementById('geminiModel');
    select.replaceChildren(new Option('Đang tìm model dùng được…', ''));
    select.disabled = true;
    geminiTestRequestId = crypto.randomUUID();
    document.getElementById('testGeminiModels').textContent = 'DỪNG TEST';
    status.textContent = 'Đang tải danh sách để kiểm tra…';
    sendToBackend('testGeminiModels', {requestId:geminiTestRequestId, apiKey:key, selected:geminiTestPreferredModel});
};

window.applyGeminiModelTest = function (result) {
    if (!geminiTestRequestId || result.requestId !== geminiTestRequestId) return;
    const select = document.getElementById('geminiModel');
    if (result.model) {
        geminiTestResults.set(result.model, result.status);
        if (result.status === 'OK') {
            if (!Array.from(select.options).some(item => item.value === result.model)) {
                Array.from(select.options).filter(item => !item.value).forEach(item => item.remove());
                select.append(new Option(result.model, result.model));
            }
            select.disabled = false;
            if (result.model === geminiTestPreferredModel) select.value = result.model;
        }
        geminiTestProgress = `${result.completed}/${result.total}`;
    }
    const passed = [...geminiTestResults.values()].filter(value => value === 'OK').length;
    document.getElementById('geminiModelTestStatus').textContent = result.error || `${result.done ? 'Đã kiểm tra' : 'Đang kiểm tra'} ${geminiTestProgress} · ${passed} model dùng được${!result.done && result.status === 'Đang thử…' ? ` · ${result.model}` : ''}. Chỉ hiện model đã trả lời JSON thành công.`;
    if (result.done) {
        geminiTestRequestId = '';
        document.getElementById('testGeminiModels').textContent = 'TEST MODEL';
        if (!passed) {
            select.replaceChildren(new Option('Chưa tìm thấy model dùng được', ''));
            select.disabled = true;
        }
        const selected = select.value;
        const options = Array.from(select.options).sort((a,b) => Number(geminiTestResults.get(b.value) === 'OK') - Number(geminiTestResults.get(a.value) === 'OK'));
        select.replaceChildren(...options); select.value = selected;
    }
};

window.applyGeminiSettings = function (settings) {
    const apiKey = document.getElementById("geminiApiKey");
    const model = document.getElementById("geminiModel");
    const pixabayApiKey = document.getElementById("pixabayApiKey");

    if (apiKey) apiKey.value = settings && settings.apiKey ? settings.apiKey : "";
    invalidateGeminiModels();
    if (model) resetGeminiModelOptions(settings && settings.model);
    const status = document.getElementById('geminiModelsStatus');
    if (status) status.textContent = '';
    if (apiKey) apiKey.oninput = () => {
        invalidateGeminiModels();
        geminiTestResults.clear();
        document.getElementById('geminiModelTestStatus').textContent = '';
        resetGeminiModelOptions(model?.value);
        if (status) status.textContent = 'API key đã thay đổi. Bấm TẢI MODEL để cập nhật danh sách.';
    };
    if (pixabayApiKey) pixabayApiKey.value = settings && settings.pixabayApiKey ? settings.pixabayApiKey : "";
};

window.saveAppSettings = function () {
    const apiKey = document.getElementById("geminiApiKey");
    const model = document.getElementById("geminiModel");
    const pixabayApiKey = document.getElementById("pixabayApiKey");

    if (model && !model.value) {
        showToast('Chưa có model dùng được. Hãy chờ kiểm tra hoặc tải lại.');
        return;
    }

    sendToBackend("saveGeminiSettings", {
        apiKey: apiKey ? apiKey.value : "",
        model: model ? model.value : "gemini-2.0-flash-lite",
        pixabayApiKey: pixabayApiKey ? pixabayApiKey.value : ""
    });

    closeAppSettings();
    showToast("Đã lưu cài đặt Gemini.");
};

window.openExternalKeyPage = function (url) {
    sendToBackend("openExternalUrl", { url });
};

let lastDatasetBackupFile = "";

window.exportDatasetBackup = function () {
    setDatasetBackupStatus("Đang xuất dataset...", "info");
    sendToBackend("exportDatasetBackup", {});
};

window.importDatasetBackup = function () {
    setDatasetBackupStatus("Đang chọn file Dataset.zip...", "info");
    sendToBackend("importDatasetBackup", {});
};

window.importDatasetFolder = function () {
    setDatasetBackupStatus("Đang chọn thư mục Dataset...", "info");
    sendToBackend("importDatasetFolder", {});
};

window.openDatasetFolder = function () {
    sendToBackend("openDatasetFolder", {});
};

window.shareDatasetBackup = function (platform) {
    sendToBackend("shareDatasetBackup", {
        platform: "folder",
        filePath: lastDatasetBackupFile
    });
};

window.applyDatasetBackupResult = function (result) {
    const data = result || {};
    const operation = data.operation || "";
    const ok = !!data.success;
    const message = data.message || (ok ? "Hoàn tất." : "Không xử lý được dataset.");

    if (ok && operation === "export") {
        lastDatasetBackupFile = data.filePath || "";
        showDatasetSharePanel(true);
    }

    if (ok && operation === "import") {
        showDatasetSharePanel(false);
        showToast("Đã import dataset.", "ok");
    }

    setDatasetBackupStatus(message + (data.filePath ? ` ${data.filePath}` : ""), ok ? "ok" : "warn");
};

function setDatasetBackupStatus(text, type = "info") {
    const el = document.getElementById("datasetBackupStatus");
    if (!el) return;
    el.textContent = text || "";
    el.classList.toggle("ok", type === "ok");
    el.classList.toggle("warn", type === "warn");
    el.classList.toggle("show", !!text);
}

function showDatasetSharePanel(show) {
    const panel = document.getElementById("datasetSharePanel");
    if (panel) panel.classList.toggle("show", !!show);
}

let writingVoices = [];
let writingCourses = [];
let writingMode = "course";
let writingCourseFilter = "";
let writingSelectedLanguage = "";
let writingScript = null;
let writingBusy = false;
let writingLastIssues = [];
let writingPracticeMode = "translate";
let writingDictationAudio = null;
let writingDictationAudioKey = "";
let writingDictationLoading = false;
let writingClozeItems = [];
let writingLibraryItems = [];
let writingLibrarySelectedId = "";
const writingLibraryExpandedGroups = new Set();

const writingDifficultyOptions = {
    basic: {
        value: "basic",
        label: "Cơ bản",
        sentenceCount: 3,
        instruction: "câu ngắn, cấu trúc quen thuộc, ít mệnh đề phụ, phù hợp để luyện nền tảng"
    },
    hard: {
        value: "hard",
        label: "Khó",
        sentenceCount: 5,
        instruction: "câu tự nhiên hơn, có nối ý, dùng thêm cụm từ và cấu trúc trung cấp"
    },
    advanced: {
        value: "advanced",
        label: "Nâng cao",
        sentenceCount: 7,
        instruction: "đoạn dài hơn, liên kết ý rõ, dùng cấu trúc phong phú nhưng vẫn đời thường"
    }
};

function setupWritingPractice() {
    const btnGenerate = document.getElementById("btnWritingGenerate");
    const btnImport = document.getElementById("btnWritingImport");
    const btnCopyPrompt = document.getElementById("btnWritingCopyPrompt");
    const btnPasteImport = document.getElementById("btnWritingPasteImport");
    const btnApplyImport = document.getElementById("btnWritingApplyImport");
    const btnCancelImport = document.getElementById("btnWritingCancelImport");
    const btnSettingsHide = document.getElementById("btnWritingSettingsHide");
    const btnSettingsShow = document.getElementById("btnWritingSettingsShow");
    const btnBack = document.getElementById("btnWritingBack");
    const btnHint = document.getElementById("btnWritingHint");
    const btnGrade = document.getElementById("btnWritingGrade");
    const btnClear = document.getElementById("btnWritingClear");
    const btnDictationPlay = document.getElementById("btnWritingDictationPlay");
    const btnLibrary = document.getElementById("btnWritingLibrary");
    const btnLibraryClose = document.getElementById("btnWritingLibraryClose");
    const btnSaveLocal = document.getElementById("btnWritingSaveLocal");
    const practiceTranslate = document.getElementById("writingPracticeTranslate");
    const practiceDictation = document.getElementById("writingPracticeDictation");
    const practiceCloze = document.getElementById("writingPracticeCloze");
    const modeCourse = document.getElementById("writingModeCourse");
    const modeTopic = document.getElementById("writingModeTopic");
    const modeTense = document.getElementById("writingModeTense");
    const courseSearch = document.getElementById("writingCourseSearch");
    const courseSelect = document.getElementById("writingCourseSelect");
    const voiceSource = document.getElementById("writingVoiceSource");
    const language = document.getElementById("writingLanguage");
    const leftVoice = document.getElementById("writingLeftVoice");
    const rightVoice = document.getElementById("writingRightVoice");
    const userText = document.getElementById("writingUserText");

    if (btnGenerate) btnGenerate.addEventListener("click", generateWritingPractice);
    if (btnImport) btnImport.addEventListener("click", openWritingImportPanel);
    if (btnCopyPrompt) btnCopyPrompt.addEventListener("click", copyWritingImportPrompt);
    if (btnPasteImport) btnPasteImport.addEventListener("click", pasteWritingImportJson);
    if (btnApplyImport) btnApplyImport.addEventListener("click", applyWritingImport);
    if (btnCancelImport) btnCancelImport.addEventListener("click", closeWritingImportPanel);
    if (btnSettingsHide) btnSettingsHide.addEventListener("click", toggleWritingSettings);
    if (btnSettingsShow) btnSettingsShow.addEventListener("click", toggleWritingSettings);
    if (btnBack) btnBack.addEventListener("click", closeWritingPractice);
    if (btnHint) btnHint.addEventListener("click", requestWritingHint);
    if (btnGrade) btnGrade.addEventListener("click", gradeWritingPractice);
    if (btnClear) btnClear.addEventListener("click", clearWritingAnswer);
    if (btnDictationPlay) btnDictationPlay.addEventListener("click", playWritingDictation);
    if (btnLibrary) btnLibrary.addEventListener("click", toggleWritingLibrary);
    if (btnLibraryClose) btnLibraryClose.addEventListener("click", () => setWritingLibraryOpen(false));
    if (btnSaveLocal) btnSaveLocal.addEventListener("click", saveWritingLocally);
    if (practiceTranslate) practiceTranslate.addEventListener("click", () => setWritingPracticeMode("translate"));
    if (practiceDictation) practiceDictation.addEventListener("click", () => setWritingPracticeMode("dictation"));
    if (practiceCloze) practiceCloze.addEventListener("click", () => setWritingPracticeMode("cloze"));
    if (modeCourse) modeCourse.addEventListener("click", () => setWritingMode("course"));
    if (modeTopic) modeTopic.addEventListener("click", () => setWritingMode("topic"));
    if (modeTense) modeTense.addEventListener("click", () => setWritingMode("tense"));
    if (courseSearch) {
        courseSearch.addEventListener("input", e => {
            writingCourseFilter = e.target.value || "";
            renderWritingCourses(document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "");
        });
    }
    if (courseSelect) {
        courseSelect.addEventListener("change", () => {
            writingSelectedLanguage = selectedSetLanguageKey();
            renderWritingLanguageOptions(writingSelectedLanguage);
            renderWritingVoiceOptions();
            updateWritingAnswerLabel();
        });
    }
    if (voiceSource) voiceSource.addEventListener("change", updateWritingVoiceMode);
    if (language) language.addEventListener("change", () => {
        writingSelectedLanguage = language.value || writingSelectedLanguage;
        renderWritingVoiceOptions();
        updateWritingAnswerLabel();
    });
    if (leftVoice) leftVoice.addEventListener("change", updateWritingAnswerLabel);
    if (rightVoice) rightVoice.addEventListener("change", updateWritingAnswerLabel);
    if (userText) {
        userText.addEventListener("input", () => {
            clearWritingUserHighlight();
            if (writingLastIssues.length && document.getElementById("writingResult")?.classList.contains("show")) {
                renderWritingMarkedUserText(userText.value, writingLastIssues);
            }
        });
    }

    document.addEventListener("keydown", e => {
        if (e.key === "Escape" && document.body.classList.contains("writing-mode")) closeWritingPractice();
    });

    setWritingMode("course");
    setWritingPracticeMode("translate");
    updateWritingVoiceMode();
    updateWritingSettingsToggle();
    setupWorkspaceResizer();
}

function setupWorkspaceResizer() {
    const resizer = document.getElementById("workspaceResizer");
    const sourceField = document.querySelector(".writing-source-field");
    const workspace = document.querySelector(".writing-workspace");

    if (!resizer || !sourceField || !workspace) return;

    let startY = 0;
    let startHeight = 0;
    let isDragging = false;

    function onMouseMove(e) {
        if (!isDragging) return;
        
        const clientY = e.touches ? e.touches[0].clientY : e.clientY;
        const deltaY = clientY - startY;
        let newHeight = startHeight + deltaY;

        const minHeight = 100;
        const maxHeight = Math.max(100, workspace.clientHeight - 200); 
        newHeight = Math.max(minHeight, Math.min(newHeight, maxHeight));

        sourceField.style.height = `${newHeight}px`;
        localStorage.setItem("tocfl.writingSourceHeight", newHeight);
    }

    function onMouseUp() {
        if (!isDragging) return;
        isDragging = false;
        resizer.classList.remove("dragging");
        document.body.style.cursor = "";
        
        document.removeEventListener("mousemove", onMouseMove);
        document.removeEventListener("mouseup", onMouseUp);
        document.removeEventListener("touchmove", onMouseMove);
        document.removeEventListener("touchend", onMouseUp);
    }

    function onMouseDown(e) {
        e.preventDefault();
        
        startY = e.touches ? e.touches[0].clientY : e.clientY;
        startHeight = sourceField.offsetHeight;
        isDragging = true;
        resizer.classList.add("dragging");
        document.body.style.cursor = "ns-resize";

        document.addEventListener("mousemove", onMouseMove);
        document.addEventListener("mouseup", onMouseUp);
        document.addEventListener("touchmove", onMouseMove, { passive: false });
        document.addEventListener("touchend", onMouseUp);
    }

    resizer.addEventListener("mousedown", onMouseDown);
    resizer.addEventListener("touchstart", onMouseDown, { passive: false });

    const savedHeight = localStorage.getItem("tocfl.writingSourceHeight");
    if (savedHeight) {
        const heightVal = parseInt(savedHeight, 10);
        if (!isNaN(heightVal) && heightVal >= 100) {
            sourceField.style.height = `${heightVal}px`;
        }
    }
}

window.openWritingPractice = function () {
    const screen = document.getElementById("writingScreen");
    document.body.classList.add("writing-mode");
    if (screen) {
        screen.classList.add("show");
        screen.setAttribute("aria-hidden", "false");
    }

    sendToBackend("getWritingOptions");
    sendToBackend("getLocalWritingLibrary");
    renderWritingCourses(selectedSet?.id || "");
    updateWritingAnswerLabel();

    setTimeout(() => {
        const target = writingMode === "topic"
            ? document.getElementById("writingTopicInput")
            : document.getElementById("writingCourseSearch");
        if (target) target.focus();
    }, 40);
};

function toggleWritingLibrary() {
    const open = !document.querySelector(".writing-modal")?.classList.contains("library-open");
    setWritingLibraryOpen(open);
    if (open) sendToBackend("getLocalWritingLibrary");
}

function setWritingLibraryOpen(open) {
    const modal = document.querySelector(".writing-modal");
    const library = document.getElementById("writingLibrary");
    const button = document.getElementById("btnWritingLibrary");
    modal?.classList.toggle("library-open", !!open);
    library?.setAttribute("aria-hidden", open ? "false" : "true");
    button?.setAttribute("aria-pressed", open ? "true" : "false");
}

function saveWritingLocally() {
    if (!writingScript?.vietnameseText || !writingScript?.targetText) {
        showToast("Hãy tạo hoặc import một đoạn viết trước khi lưu.");
        return;
    }

    const suggested = String(writingScript.title || writingScript.topic || "Bài luyện viết").trim();
    const name = window.prompt("Đặt tên cho file JSON:", suggested);
    if (name === null) return;
    if (!name.trim()) {
        showToast("Tên file JSON không được để trống.");
        return;
    }

    const course = getWritingSelectedCourse();
    const isTopic = writingMode === "topic";
    const topicName = String(document.getElementById("writingTopicInput")?.value || writingScript.topic || "").trim();
    sendToBackend("saveLocalWriting", {
        name: name.trim(),
        groupType: isTopic ? "topic" : "course",
        groupId: isTopic ? topicName.toLowerCase() : String(course?.id || ""),
        groupName: isTopic ? (topicName || "Chủ đề") : String(course?.title || "Học phần"),
        writing: writingScript
    });
}

function renderWritingLibrary(items) {
    writingLibraryItems = Array.isArray(items) ? items : [];
    const root = document.getElementById("writingLibraryList");
    if (!root) return;

    const groups = new Map();
    writingLibraryItems.forEach(item => {
        const key = `${item.groupType || "course"}:${item.groupId || item.groupName || "unknown"}`;
        if (!groups.has(key)) groups.set(key, { key, name: item.groupName || "Chưa phân loại", items: [] });
        groups.get(key).items.push(item);
    });

    if (!groups.size) {
        root.innerHTML = '<div class="writing-library-empty">Chưa có file JSON đã lưu.</div>';
        return;
    }

    root.innerHTML = Array.from(groups.values())
        .sort((a, b) => a.name.localeCompare(b.name, "vi"))
        .map(group => {
            const expanded = writingLibraryExpandedGroups.has(group.key);
            const files = group.items
                .sort((a, b) => String(b.createdAt || "").localeCompare(String(a.createdAt || "")))
                .map(item => `
                    <button class="writing-library-file${writingLibrarySelectedId === item.id ? " selected" : ""}"
                        type="button" data-writing-id="${escapeWritingHtml(item.id)}" title="Bấm đúp để áp dụng">
                        <span>${escapeWritingHtml(item.name || "JSON")}.json</span>
                        <img src="icon/arrow-right-to-bracket-solid-full.svg" alt="Áp dụng" aria-hidden="true">
                    </button>`).join("");
            return `
                <div class="writing-library-group${expanded ? " expanded" : ""}" data-group-key="${escapeWritingHtml(group.key)}">
                    <button class="writing-library-group-button" type="button">
                        <img src="icon/chevron-right-solid-full.svg" alt="" aria-hidden="true">
                        <span>${escapeWritingHtml(group.name)}</span>
                        <small>${group.items.length}</small>
                    </button>
                    <div class="writing-library-files">${files}</div>
                </div>`;
        }).join("");

    root.querySelectorAll(".writing-library-group-button").forEach(button => {
        button.addEventListener("click", () => {
            const group = button.closest(".writing-library-group");
            const key = group?.dataset.groupKey || "";
            if (writingLibraryExpandedGroups.has(key)) writingLibraryExpandedGroups.delete(key);
            else writingLibraryExpandedGroups.add(key);
            group?.classList.toggle("expanded", writingLibraryExpandedGroups.has(key));
        });
    });

    root.querySelectorAll(".writing-library-file").forEach(button => {
        button.addEventListener("click", () => {
            writingLibrarySelectedId = button.dataset.writingId || "";
            root.querySelectorAll(".writing-library-file").forEach(row => row.classList.toggle("selected", row === button));
        });
        button.addEventListener("dblclick", () => {
            const id = button.dataset.writingId || "";
            if (id) sendToBackend("loadLocalWriting", { id });
        });
    });
}

function applyStoredWriting(value) {
    const item = normalizeWritingImport(value);
    if (!item.vietnameseText || !item.targetText) {
        showToast("File JSON không có đủ nội dung luyện viết.");
        return;
    }

    writingScript = item;
    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
        writingDictationAudio = null;
    }
    writingDictationLoading = false;
    updateWritingDictationSubText();
    updateDictationPlayButtonState();
    renderWritingCloze();
    const vi = document.getElementById("writingVietnameseText");
    const user = document.getElementById("writingUserText");
    if (vi) vi.value = item.vietnameseText;
    if (user) user.value = "";
    clearWritingResult();
    clearWritingUserHighlight();
    updateWritingAnswerLabel();
    showToast("Đã áp dụng file JSON vào Luyện viết, Nghe viết và Đục lỗ.");
}

window.closeWritingPractice = function () {
    if (writingBusy) return;
    setWritingLibraryOpen(false);
    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
        writingDictationAudio = null;
    }
    writingDictationLoading = false;
    updateDictationPlayButtonState();
    const screen = document.getElementById("writingScreen");
    document.body.classList.remove("writing-mode");
    if (screen) {
        screen.classList.remove("show");
        screen.setAttribute("aria-hidden", "true");
    }
    sendToBackend("refreshSelectedCourseCover", {});
};

function toggleWritingSettings() {
    const modal = document.querySelector(".writing-modal");
    if (!modal) return;
    modal.classList.toggle("settings-collapsed");
    updateWritingSettingsToggle();
}

function updateWritingSettingsToggle() {
    const collapsed = !!document.querySelector(".writing-modal")?.classList.contains("settings-collapsed");
    const hideBtn = document.getElementById("btnWritingSettingsHide");
    const showBtn = document.getElementById("btnWritingSettingsShow");

    if (hideBtn) {
        hideBtn.setAttribute("aria-pressed", collapsed ? "true" : "false");
        hideBtn.title = "Ẩn cài đặt";
    }

    if (showBtn) {
        showBtn.setAttribute("aria-pressed", collapsed ? "true" : "false");
        showBtn.title = "Hiện cài đặt";
    }
}

function setWritingMode(next) {
    if (next === "topic") {
        writingMode = "topic";
    } else if (next === "tense") {
        writingMode = "tense";
    } else {
        writingMode = "course";
    }
    document.getElementById("writingModeCourse")?.classList.toggle("active", writingMode === "course");
    document.getElementById("writingModeTopic")?.classList.toggle("active", writingMode === "topic");
    document.getElementById("writingModeTense")?.classList.toggle("active", writingMode === "tense");
    
    const modal = document.querySelector(".writing-modal");
    if (modal) {
        modal.classList.toggle("topic-mode", writingMode === "topic");
        modal.classList.toggle("tense-mode", writingMode === "tense");
    }
}

function updateWritingVoiceMode() {
    const custom = document.getElementById("writingVoiceSource")?.value === "custom";
    document.querySelector(".writing-modal")?.classList.toggle("custom-voice", custom);
    if (custom) {
        renderWritingLanguageOptions(writingSelectedLanguage);
        renderWritingVoiceOptions();
    }
    updateWritingAnswerLabel();
}

function renderWritingCourses(selectedCourseId = "") {
    const select = document.getElementById("writingCourseSelect");
    if (!select) return;

    const source = writingCourses.length ? writingCourses : allCourses;
    const q = writingCourseFilter.trim().toLowerCase();
    const filtered = q
        ? source.filter(c => String(c.title || "").toLowerCase().includes(q))
        : source;

    const list = filtered.length
        ? filtered
        : [{ id: "", title: "Chưa có học phần", count: 0 }];

    select.innerHTML = list.map(c =>
        `<option value="${escapeWritingHtml(c.id)}">${escapeWritingHtml(c.title)} (${Number(c.count || 0)})</option>`
    ).join("");

    const preferred = selectedCourseId || selectedSet?.id || "";
    if (preferred && list.some(c => c.id === preferred)) {
        select.value = preferred;
    }
}

function renderWritingLanguageOptions(preferredKey = "") {
    const language = document.getElementById("writingLanguage");
    if (!language) return;

    const map = new Map();
    writingVoices.forEach(v => {
        const key = v.languageKey || String(v.languageCode || "").split("-")[0] || v.voice;
        if (!map.has(key)) map.set(key, v.languageName || key);
    });

    const current = preferredKey || writingSelectedLanguage || language.value || selectedSetLanguageKey() || "en";
    language.innerHTML = Array.from(map.entries()).map(([key, label]) =>
        `<option value="${escapeWritingHtml(key)}">${escapeWritingHtml(label)}</option>`
    ).join("");

    language.value = map.has(current) ? current : (map.keys().next().value || "en");
    writingSelectedLanguage = language.value || writingSelectedLanguage;
}

function renderWritingVoiceOptions() {
    const lang = document.getElementById("writingLanguage")?.value || writingSelectedLanguage || selectedSetLanguageKey();
    const source = writingVoices.filter(v =>
        (v.languageKey || String(v.languageCode || "").split("-")[0]) === lang
    );
    const list = source.length ? source : writingVoices;
    const html = list.map(v =>
        `<option value="${escapeWritingHtml(v.voice)}">${escapeWritingHtml(v.label || v.voice)}</option>`
    ).join("");

    const left = document.getElementById("writingLeftVoice");
    const right = document.getElementById("writingRightVoice");
    if (!left || !right) return;

    const previousLeft = left.value;
    const previousRight = right.value;
    left.innerHTML = html;
    right.innerHTML = html;

    left.value = list.some(v => v.voice === previousLeft)
        ? previousLeft
        : (list.find(v => String(v.gender || "").toLowerCase() === "female")?.voice || list[0]?.voice || "");
    right.value = list.some(v => v.voice === previousRight)
        ? previousRight
        : (list.find(v => String(v.gender || "").toLowerCase() === "male")?.voice || list[1]?.voice || list[0]?.voice || "");
}

function selectedSetLanguageKey() {
    const courseId = document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "";
    const source = writingCourses.length ? writingCourses : allCourses;
    const course = source.find(c => c.id === courseId) || source.find(c => c.id === selectedSet?.id);
    const code = String(course?.languageCode || "").trim();
    if (code) return code.split("-")[0].toLowerCase();
    return writingSelectedLanguage || "en";
}

function writingLanguageInfo(key) {
    return writingVoices.find(v => (v.languageKey || String(v.languageCode || "").split("-")[0]) === key) || null;
}

function getWritingTargetInfo() {
    const useCustom = document.getElementById("writingVoiceSource")?.value === "custom";
    const courseId = document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "";
    const source = writingCourses.length ? writingCourses : allCourses;
    const course = source.find(c => c.id === courseId) || source.find(c => c.id === selectedSet?.id);

    if (useCustom) {
        const langKey = document.getElementById("writingLanguage")?.value || writingSelectedLanguage || "en";
        const info = writingLanguageInfo(langKey);
        return {
            languageKey: langKey,
            languageName: info?.languageName || langKey,
            languageCode: info?.languageCode || langKey
        };
    }

    const code = String(course?.languageCode || "").trim();
    const key = code ? code.split("-")[0].toLowerCase() : selectedSetLanguageKey();
    const info = writingLanguageInfo(key);
    return {
        languageKey: key,
        languageName: course?.language || info?.languageName || key || "English",
        languageCode: code || info?.languageCode || key || "en"
    };
}

function getWritingDifficultyInfo() {
    const raw = document.getElementById("writingDifficulty")?.value || "basic";
    return writingDifficultyOptions[raw] || writingDifficultyOptions.basic;
}

function getWritingSelectedCourse() {
    const courseId = document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "";
    const source = writingCourses.length ? writingCourses : allCourses;
    return source.find(c => c.id === courseId) || source.find(c => c.id === selectedSet?.id) || null;
}

function getWritingSelectedVocabulary() {
    const course = getWritingSelectedCourse();
    const vocab = Array.isArray(course?.vocabulary) ? course.vocabulary : [];
    return vocab
        .map(item => ({
            term: String(item?.term || item?.Term || "").trim(),
            meaning: String(item?.meaning || item?.definition || item?.Definition || "").trim(),
            pinyin: String(item?.pinyin || item?.Pinyin || "").trim()
        }))
        .filter(item => item.term);
}

function sampleWritingVocabulary(vocabulary, maxItems = 90) {
    const items = Array.isArray(vocabulary) ? vocabulary.slice() : [];
    for (let i = items.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [items[i], items[j]] = [items[j], items[i]];
    }
    return items.slice(0, Math.max(0, maxItems));
}

function generateWritingPractice() {
    if (writingBusy) return;

    const target = getWritingTargetInfo();
    const courseId = document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "";
    const topic = document.getElementById("writingTopicInput")?.value || "";
    const difficulty = getWritingDifficultyInfo();
    const sentenceCount = difficulty.sentenceCount;

    if (writingMode === "course" && !courseId) {
        showToast("Bạn chưa chọn học phần.");
        return;
    }

    if (writingMode === "topic" && !topic.trim()) {
        showToast("Nhập chủ đề trước khi tạo đoạn viết.");
        return;
    }

    if (writingMode === "tense" && !courseId) {
        showToast("Chọn học phần trước khi tạo đoạn viết.");
        return;
    }

    const tense = writingMode === "tense"
        ? (document.getElementById("writingTenseSelect")?.value || "")
        : "";

    writingScript = null;
    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
        writingDictationAudio = null;
    }
    writingDictationLoading = false;
    updateWritingDictationSubText();
    updateDictationPlayButtonState();
    resetWritingCloze();
    clearWritingResult();
    const vi = document.getElementById("writingVietnameseText");
    const user = document.getElementById("writingUserText");
    if (vi) vi.value = "";
    if (user) user.value = "";
    clearWritingUserHighlight();

    sendToBackend("generateWritingPractice", {
        mode: writingMode,
        courseId,
        topic,
        tense,
        sentenceCount,
        difficulty: difficulty.value,
        difficultyLabel: difficulty.label,
        targetLanguageKey: target.languageKey,
        targetLanguageName: target.languageName,
        targetLanguageCode: target.languageCode
    });
}

function openWritingImportPanel() {
    const panel = document.getElementById("writingImportPanel");
    if (panel) panel.classList.add("show");

    const input = document.getElementById("writingImportJson");
    if (input) {
        setTimeout(() => {
            input.focus();
            if (input.value.trim()) input.select();
        }, 40);
    }
}

function closeWritingImportPanel() {
    const panel = document.getElementById("writingImportPanel");
    if (panel) panel.classList.remove("show");
}

async function pasteWritingImportJson() {
    const input = document.getElementById("writingImportJson");
    if (!input) return;

    try {
        if (!navigator.clipboard?.readText) throw new Error("clipboard unavailable");
        const text = await navigator.clipboard.readText();
        if (!text.trim()) {
            showToast("Clipboard đang trống.");
            focusWritingImportJson();
            return;
        }
        input.value = text;
        input.focus();
        input.select();
        showToast("Đã dán JSON từ clipboard.");
    } catch {
        showToast("Không đọc được clipboard. Bấm vào ô JSON rồi Ctrl+V để dán.");
        focusWritingImportJson();
    }
}

function focusWritingImportJson() {
    const input = document.getElementById("writingImportJson");
    if (!input) return;
    input.focus();
    if (input.value.trim()) input.select();
}

function applyWritingImport() {
    const input = document.getElementById("writingImportJson");
    const raw = input ? input.value.trim() : "";
    if (!raw) {
        showToast("Dán JSON trước khi import.");
        return;
    }

    let parsed;
    try {
        parsed = JSON.parse(raw);
    } catch {
        showToast("JSON chưa hợp lệ.");
        return;
    }

    const item = normalizeWritingImport(parsed);
    if (!item.vietnameseText || !item.targetText) {
        showToast("JSON cần có vietnameseText và targetText.");
        return;
    }

    writingScript = item;
    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
        writingDictationAudio = null;
    }
    writingDictationLoading = false;
    updateWritingDictationSubText();
    updateDictationPlayButtonState();
    renderWritingCloze();
    const vi = document.getElementById("writingVietnameseText");
    const user = document.getElementById("writingUserText");
    if (vi) vi.value = item.vietnameseText;
    if (user) {
        user.value = "";
        user.focus();
    }

    clearWritingResult();
    clearWritingUserHighlight();
    closeWritingImportPanel();
    updateWritingAnswerLabel();
    showToast("Đã import đoạn viết JSON.");
}

function normalizeWritingImport(value) {
    const source = Array.isArray(value) ? value[0] : value;
    const target = getWritingTargetInfo();
    const vietnameseText = firstWritingString(
        source?.vietnameseText,
        source?.vietnamese,
        source?.vi,
        source?.meaningVietnamese,
        source?.nghiaTiengViet,
        source?.sourceVietnamese
    );
    const targetText = firstWritingString(
        source?.targetText,
        source?.correctText,
        source?.expectedText,
        source?.answer,
        source?.target,
        source?.foreignText,
        source?.translatedText
    );

    return {
        ...(source && typeof source === "object" ? source : {}),
        title: firstWritingString(source?.title, source?.name) || "Imported writing",
        topic: firstWritingString(source?.topic, source?.context) || "Imported writing",
        difficulty: firstWritingString(source?.difficulty),
        vietnameseText,
        targetText,
        targetLanguageName: firstWritingString(source?.targetLanguageName, source?.languageName, source?.language) || target.languageName,
        targetLanguageCode: firstWritingString(source?.targetLanguageCode, source?.languageCode, source?.code) || target.languageCode,
        usedVocabulary: Array.isArray(source?.usedVocabulary) ? source.usedVocabulary : [],
        contextNote: firstWritingString(source?.contextNote, source?.note)
    };
}

function firstWritingString(...values) {
    for (const value of values) {
        if (typeof value === "string" && value.trim()) return value.trim();
    }
    return "";
}

function buildWritingImportExample() {
    const target = getWritingTargetInfo();
    return JSON.stringify({
        title: "Work delay notice",
        topic: document.getElementById("writingTopicInput")?.value || selectedSet?.title || "daily communication",
        vietnameseText: "Sáng nay tôi đến muộn vì trời mưa lớn. Tôi đã nhắn cho đồng nghiệp trước khi vào họp. Sau đó tôi gửi lại phần ghi chú để mọi người nắm nội dung chính.",
        targetText: "This morning I was late because it was raining heavily. I messaged my coworker before joining the meeting. After that, I sent the notes again so everyone could understand the main points.",
        targetLanguageName: target.languageName || "English",
        targetLanguageCode: target.languageCode || "en-US",
        usedVocabulary: [],
        contextNote: "Đoạn ngắn, thực tế, dùng để luyện viết theo tình huống giao tiếp."
    }, null, 2);
}

function buildWritingImportPrompt() {
    const target = getWritingTargetInfo();
    const courseId = document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "";
    const source = writingCourses.length ? writingCourses : allCourses;
    const course = source.find(c => c.id === courseId) || source.find(c => c.id === selectedSet?.id);
    const topic = document.getElementById("writingTopicInput")?.value || course?.title || selectedSet?.title || "giao tiếp đời thường";
    const sentenceCount = getWritingDifficultyInfo().sentenceCount;

    return [
        "Hãy tạo một JSON thuần để import vào app luyện viết.",
        "Không dùng markdown, không bọc ```json.",
        "",
        `Ngôn ngữ đích: ${target.languageName || "English"} (${target.languageCode || "en-US"})`,
        `Chủ đề/ngữ cảnh: ${topic}`,
        `Số câu tiếng Việt: khoảng ${sentenceCount} câu.`,
        "",
        "Yêu cầu nội dung:",
        "- Tạo một đoạn tiếng Việt ngắn, thực tế, tự nhiên, không văn phong AI.",
        "- Tạo targetText là bản viết đúng bằng ngôn ngữ đích, cùng ý với đoạn tiếng Việt.",
        "- Dùng từ vựng đời thường, hợp giao tiếp/công việc/học tập/thời sự nhẹ.",
        "- Không dùng từ quá cao siêu, không viết quá dài.",
        "",
        "Chỉ trả về đúng schema JSON này:",
        "{",
        '  "title": "tiêu đề ngắn",',
        '  "topic": "chủ đề",',
        '  "vietnameseText": "đoạn tiếng Việt để người học nhìn và viết lại",',
        '  "targetText": "bản đúng bằng ngôn ngữ đích để app dùng chấm",',
        `  "targetLanguageName": "${target.languageName || "English"}",`,
        `  "targetLanguageCode": "${target.languageCode || "en-US"}",`,
        '  "usedVocabulary": ["từ/cụm đã dùng nếu có"],',
        '  "contextNote": "ghi chú ngắn bằng tiếng Việt"',
        "}"
    ].join("\n");
}

function buildWritingImportPromptWithVocabulary() {
    const target = getWritingTargetInfo();
    const course = getWritingSelectedCourse();
    const difficulty = getWritingDifficultyInfo();
    const topic = document.getElementById("writingTopicInput")?.value || "dựa vào từ vựng hãy tạo đoạn như Part 1 trong bài kiểm tra TOEIC";
    const vocabulary = getWritingSelectedVocabulary();
    const sampledVocabulary = sampleWritingVocabulary(vocabulary, vocabulary.length);
    const vocabularyJson = JSON.stringify(sampledVocabulary, null, 2);
    const totalVocabulary = sampledVocabulary.length;
    const paragraphCount = Math.max(1, Math.ceil(totalVocabulary / 5));

    return [
        "Hãy tạo JSON để import vào app luyện viết.",
        "",
        `Ngôn ngữ đích: ${target.languageName || "English"} (${target.languageCode || "en-US"})`,
        `Chủ đề/ngữ cảnh: ${topic}`,
        `Mức độ: ${difficulty.label}`,
        `Số câu tiếng Việt mỗi đoạn: khoảng ${difficulty.sentenceCount} câu.`,
        `Yêu cầu: ${difficulty.instruction}.`,
        "",
        `Học phần hiện tại: ${course?.title || selectedSet?.title || "không có"}`,
        "",
        `Danh sách từ vựng học phần hiện tại JSON (đã trộn ngẫu nhiên, tổng ${totalVocabulary} từ/cụm):`,
        vocabularyJson || "[]",
        "",
        "Yêu cầu tạo đoạn:",
        "- Tự đếm tổng số từ vựng trong JSON.",
        "- Tự tính số đoạn phù hợp để phủ hết từ vựng.",
        "- Mỗi đoạn dùng linh hoạt khoảng 4-6 từ/cụm từ khác nhau.",
        `- Công thức gợi ý: số đoạn = làm tròn lên của tổng số từ vựng / 5. Với danh sách này, số đoạn gợi ý là ${paragraphCount}.`,
        "- Nếu còn dư từ, phân bổ vào các đoạn cuối.",
        "- Ưu tiên dùng gần hết từ vựng, nhưng không ép nếu câu bị mất tự nhiên.",
        "- Mỗi đoạn phải có tổ hợp từ vựng khác nhau, tránh lặp lại nếu chưa cần.",
        "- Nội dung giống TOEIC Part 1: mô tả người, đồ vật, văn phòng, thiết bị, cảnh làm việc.",
        "- Đoạn tiếng Việt phải tự nhiên, ngắn, thực tế, không văn phong AI.",
        "- targetText là bản viết đúng bằng ngôn ngữ đích, cùng ý với vietnameseText.",
        "- Dùng từ vựng tự nhiên trong targetText; vietnameseText phải giữ cùng ý để người học dịch/viết lại.",
        "- Độ khó phải bám đúng mức độ đã chọn.",
        "- Không dùng từ quá khó, không viết dài.",
        "",
        "Cách trả lời:",
        "- Mỗi đoạn đặt trong một text box/code block JSON riêng để dễ sao chép.",
        "- Ghi rõ: Đoạn 1, Đoạn 2, Đoạn 3...",
        "- Không gộp nhiều đoạn vào một JSON lớn.",
        "- Mỗi text box chỉ chứa đúng 1 object JSON theo schema sau:",
        "",
        "{",
        '  "title": "tiêu đề ngắn",',
        '  "topic": "chủ đề",',
        `  "difficulty": "${difficulty.label}",`,
        '  "vietnameseText": "đoạn tiếng Việt để người học nhìn và viết lại",',
        '  "targetText": "bản đúng bằng ngôn ngữ đích để app dùng chấm",',
        `  "targetLanguageName": "${target.languageName || "English"}",`,
        `  "targetLanguageCode": "${target.languageCode || "en-US"}",`,
        '  "usedVocabulary": ["từ/cụm đã dùng nếu có"],',
        '  "contextNote": "ghi chú ngắn bằng tiếng Việt"',
        "}"
    ].join("\n");
}

async function copyWritingImportPrompt() {
    const prompt = buildWritingImportPromptWithVocabulary();
    const ok = await copyTextToClipboard(prompt);
    showToast(ok ? "Đã chép prompt import JSON." : "Không chép được prompt.");
}

async function copyTextToClipboard(text) {
    try {
        if (navigator.clipboard && window.isSecureContext) {
            await navigator.clipboard.writeText(text);
            return true;
        }
    } catch { }

    try {
        const ta = document.createElement("textarea");
        ta.value = text;
        ta.setAttribute("readonly", "");
        ta.style.position = "fixed";
        ta.style.left = "-9999px";
        document.body.appendChild(ta);
        ta.select();
        const ok = document.execCommand("copy");
        document.body.removeChild(ta);
        return ok;
    } catch {
        return false;
    }
}

function requestWritingHint() {
    if (writingBusy) return;
    if (!writingScript) {
        showToast("Hãy tạo đoạn viết trước khi xem gợi ý.");
        return;
    }

    if (writingPracticeMode === "cloze") {
        renderWritingClozeVocabularyHint();
        return;
    }

    sendToBackend("hintWritingPractice", {
        courseId: document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "",
        topic: writingScript.topic || "",
        vietnameseText: writingScript.vietnameseText || "",
        targetLanguageName: writingScript.targetLanguageName || "",
        targetLanguageCode: writingScript.targetLanguageCode || "",
        difficulty: writingScript.difficulty || getWritingDifficultyInfo().label,
        usedVocabulary: Array.isArray(writingScript.usedVocabulary) ? writingScript.usedVocabulary : [],
        contextNote: writingScript.contextNote || ""
    });
}

function gradeWritingPractice() {
    if (writingBusy) return;
    if (!writingScript) {
        showToast("Hãy tạo đoạn viết trước khi chấm.");
        return;
    }

    const userText = getWritingSubmissionText();
    if (!userText.trim()) {
        showToast(writingPracticeMode === "cloze" ? "Điền các ô bị khuyết trước khi gửi chấm." : "Nhập bài viết của bạn trước khi gửi chấm.");
        return;
    }

    sendToBackend("gradeWritingPractice", {
        courseId: document.getElementById("writingCourseSelect")?.value || selectedSet?.id || "",
        topic: writingScript.topic || "",
        vietnameseText: writingScript.vietnameseText || "",
        expectedText: writingScript.targetText || "",
        userText,
        targetLanguageName: writingScript.targetLanguageName || "",
        targetLanguageCode: writingScript.targetLanguageCode || ""
    });
}

function clearWritingAnswer() {
    const user = document.getElementById("writingUserText");
    if (user) user.value = "";
    clearWritingClozeAnswers();
    clearWritingResult();
    clearWritingUserHighlight();
}

function clearWritingResult() {
    ["writingScore", "writingHighlight", "writingNotes", "writingSuggestion", "writingHint"].forEach(id => {
        const el = document.getElementById(id);
        if (el) el.innerHTML = "";
    });
    document.getElementById("writingHint")?.classList.remove("show");
    writingLastIssues = [];
    clearWritingUserHighlight();
    document.getElementById("writingResult")?.classList.remove("show");
}

function setWritingBusy(busy, phase) {
    writingBusy = !!busy;
    document.querySelector(".writing-modal")?.classList.toggle("generating", writingBusy);

    const gen = document.getElementById("btnWritingGenerate");
    const hint = document.getElementById("btnWritingHint");
    const grade = document.getElementById("btnWritingGrade");
    if (gen) {
        gen.disabled = writingBusy;
        gen.classList.toggle("loading", writingBusy && phase === "generate");
        const label = gen.querySelector("span");
        if (label) label.textContent = writingBusy && phase === "generate" ? "Đang tạo..." : "Tạo đoạn viết";
    }
    if (grade) {
        grade.disabled = writingBusy;
        grade.textContent = writingBusy && phase === "grade" ? "Đang chấm..." : "Gửi chấm";
    }
    if (hint) {
        hint.disabled = writingBusy;
        hint.textContent = writingBusy && phase === "hint" ? "Đang gợi ý..." : "Gợi ý";
    }
}

function updateWritingAnswerLabel() {
    const info = getWritingTargetInfo();
    const label = document.getElementById("writingAnswerLabel");
    const name = info.languageName || "ngôn ngữ đã chọn";
    const code = info.languageCode && info.languageCode !== name ? ` - ${info.languageCode}` : "";
    if (label) label.textContent = writingPracticeMode === "cloze" ? `Đáp án ghép lại (${name}${code})` : `Bài viết của bạn (${name}${code})`;
}

function setWritingPracticeMode(mode) {
    const wasCloze = writingPracticeMode === "cloze";
    writingPracticeMode = mode === "dictation" || mode === "cloze" ? mode : "translate";
    const modal = document.querySelector(".writing-modal");
    if (modal) {
        modal.classList.toggle("dictation-mode", writingPracticeMode === "dictation");
        modal.classList.toggle("cloze-mode", writingPracticeMode === "cloze");
    }
    const tabTranslate = document.getElementById("writingPracticeTranslate");
    const tabDictation = document.getElementById("writingPracticeDictation");
    const tabCloze = document.getElementById("writingPracticeCloze");
    if (tabTranslate) tabTranslate.classList.toggle("active", writingPracticeMode === "translate");
    if (tabDictation) tabDictation.classList.toggle("active", writingPracticeMode === "dictation");
    if (tabCloze) tabCloze.classList.toggle("active", writingPracticeMode === "cloze");

    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
        writingDictationAudio = null;
    }
    writingDictationLoading = false;
    updateWritingDictationSubText();
    updateDictationPlayButtonState();
    if (wasCloze && writingPracticeMode !== "cloze") {
        const user = document.getElementById("writingUserText");
        if (user) user.value = "";
        clearWritingResult();
        clearWritingUserHighlight();
    }
    if (writingPracticeMode === "cloze") renderWritingCloze();
    updateWritingAnswerLabel();
}

function getWritingVoice() {
    const useCustom = document.getElementById("writingVoiceSource")?.value === "custom";
    if (useCustom) {
        return document.getElementById("writingLeftVoice")?.value || "";
    }
    return "";
}

function playWritingDictation() {
    if (writingBusy || writingDictationLoading) return;
    if (!writingScript || !writingScript.targetText) {
        showToast("Hãy tạo đoạn viết trước khi nghe chính tả.");
        return;
    }

    const text = writingScript.targetText;
    const voice = getWritingVoice();
    const languageCode = writingScript.targetLanguageCode || getWritingTargetInfo().languageCode;
    const audioKey = `${text}_${voice}`;

    if (writingDictationAudio) {
        if (writingDictationAudioKey === audioKey) {
            if (writingDictationAudio.paused) {
                writingDictationAudio.play().catch(() => {
                    showToast("Không phát được audio.");
                });
                updateDictationPlayButtonState();
            } else {
                writingDictationAudio.pause();
                updateDictationPlayButtonState();
            }
            return;
        } else {
            try { writingDictationAudio.pause(); } catch (_) {}
            writingDictationAudio = null;
        }
    }

    if (!window.writingAudioCache) {
        window.writingAudioCache = new Map();
    }

    const cachedUrl = window.writingAudioCache.get(audioKey);
    if (cachedUrl) {
        playWritingAudioUrl(audioKey, cachedUrl);
        return;
    }

    writingDictationLoading = true;
    updateDictationPlayButtonState();
    
    sendToBackend("synthesizeWritingDictation", {
        text,
        voice,
        languageCode,
        audioKey
    });
}

function updateDictationPlayButtonState() {
    const btn = document.getElementById("btnWritingDictationPlay");
    if (!btn) return;

    const icon = btn.querySelector("i");
    const label = btn.querySelector("span");

    if (writingDictationLoading) {
        btn.disabled = true;
        if (icon) icon.className = "fa-solid fa-spinner fa-spin";
        if (label) label.textContent = "Đang tải...";
    } else {
        btn.disabled = false;
        if (writingDictationAudio && !writingDictationAudio.paused) {
            if (icon) icon.className = "fa-solid fa-pause";
            if (label) label.textContent = "Tạm dừng";
        } else {
            if (icon) icon.className = "fa-solid fa-volume-high";
            if (label) label.textContent = "Nghe";
        }
    }
}

function updateWritingDictationSubText() {
    const sub = document.getElementById("writingDictationSub");
    if (!sub) return;
    if (writingScript && writingScript.targetText) {
        const lang = writingScript.targetLanguageName || "đích";
        const wordCount = writingScript.targetText.split(/\s+/).filter(Boolean).length;
        sub.textContent = `Đoạn văn ${lang} (${wordCount} từ). Bấm nghe để bắt đầu.`;
    } else {
        sub.textContent = "Tạo đoạn viết trước, sau đó bấm nghe.";
    }
}

function resetWritingCloze() {
    writingClozeItems = [];
    const text = document.getElementById("writingClozeText");
    if (text) text.innerHTML = "";
}

function renderWritingCloze() {
    const text = document.getElementById("writingClozeText");
    if (!text) return;

    const source = String(writingScript?.targetText || "").trim();
    if (!source) {
        resetWritingCloze();
        return;
    }

    writingClozeItems = buildWritingClozeItems(source);

    text.innerHTML = buildWritingClozeHtml(source, writingClozeItems);
    text.querySelectorAll(".writing-cloze-input").forEach(input => {
        input.addEventListener("keydown", handleWritingClozeKeydown);
    });
}

function renderWritingClozeVocabularyHint() {
    const panel = document.getElementById("writingHint");
    if (!panel) return;

    const vocabulary = (Array.isArray(writingScript?.usedVocabulary) ? writingScript.usedVocabulary : [])
        .map(writingVocabularyHintLabel)
        .filter(Boolean);

    if (!vocabulary.length) {
        panel.innerHTML = `<div class="writing-result-title">Gợi ý</div><div class="writing-note ok">JSON này chưa có usedVocabulary.</div>`;
    } else {
        panel.innerHTML = `
            <div class="writing-hint-section">
                <div class="writing-result-title">usedVocabulary trong JSON</div>
                <ul>${vocabulary.map(item => `<li>${escapeWritingHtml(item)}</li>`).join("")}</ul>
            </div>
        `;
    }

    panel.classList.add("show");
}

function writingVocabularyHintLabel(item) {
    if (typeof item === "string") return item.trim();
    if (!item || typeof item !== "object") return "";
    const term = firstWritingString(item.term, item.Term, item.word, item.text, item.value);
    const meaning = firstWritingString(item.meaning, item.definition, item.Definition, item.vi, item.vietnamese);
    return meaning ? `${term} - ${meaning}` : term;
}

function buildWritingClozeItems(text) {
    const tokens = tokenizeWritingCloze(text);
    const wordTokens = tokens.filter(t => t.type === "word");
    if (!wordTokens.length) return [];

    const usedVocabulary = new Set(
        (Array.isArray(writingScript?.usedVocabulary) ? writingScript.usedVocabulary : [])
            .map(v => String(v || "").toLocaleLowerCase().trim())
            .filter(Boolean)
    );
    const stopWords = new Set([
        "a", "an", "the", "and", "or", "but", "so", "to", "of", "in", "on", "at", "for", "from", "with", "by",
        "is", "are", "am", "was", "were", "be", "been", "being", "do", "does", "did", "have", "has", "had",
        "i", "you", "he", "she", "it", "we", "they", "my", "your", "his", "her", "our", "their", "this", "that",
        "these", "those", "there", "here", "as", "if", "then", "than", "because", "before", "after", "again"
    ]);

    const candidates = wordTokens
        .map(token => {
            const normalized = normalizeWritingClozeWord(token.text);
            let score = normalized.length;
            if (usedVocabulary.has(normalized)) score += 12;
            if (/[A-Z]/.test(token.text.slice(1))) score += 4;
            if (normalized.endsWith("ing") || normalized.endsWith("ed") || normalized.endsWith("tion")) score += 2;
            return { tokenIndex: token.index, wordIndex: token.wordIndex, text: token.text, normalized, score };
        })
        .filter(item => item.normalized.length >= 4 && !stopWords.has(item.normalized));

    const fallback = wordTokens
        .map(token => ({
            tokenIndex: token.index,
            wordIndex: token.wordIndex,
            text: token.text,
            normalized: normalizeWritingClozeWord(token.text),
            score: token.text.length
        }))
        .filter(item => item.normalized.length >= 3 && !stopWords.has(item.normalized));

    const pool = candidates.length ? candidates : fallback;
    const targetCount = Math.min(Math.max(3, Math.ceil(wordTokens.length * 0.22)), 10, pool.length);
    const picked = [];

    pool.sort((a, b) => b.score - a.score || a.wordIndex - b.wordIndex);
    for (const item of pool) {
        if (picked.length >= targetCount) break;
        if (picked.some(existing => Math.abs(existing.wordIndex - item.wordIndex) <= 1)) continue;
        picked.push(item);
    }

    if (picked.length < Math.min(2, pool.length)) {
        for (const item of pool) {
            if (picked.length >= Math.min(2, pool.length)) break;
            if (!picked.some(existing => existing.tokenIndex === item.tokenIndex)) picked.push(item);
        }
    }

    return picked.sort((a, b) => a.tokenIndex - b.tokenIndex);
}

function tokenizeWritingCloze(text) {
    const tokens = [];
    const wordPattern = /[\p{L}\p{N}]+(?:['’-][\p{L}\p{N}]+)*/gu;
    let cursor = 0;
    let wordIndex = 0;
    let match;

    while ((match = wordPattern.exec(text)) !== null) {
        if (match.index > cursor) {
            tokens.push({ type: "text", text: text.slice(cursor, match.index), index: tokens.length });
        }
        tokens.push({ type: "word", text: match[0], index: tokens.length, wordIndex });
        wordIndex += 1;
        cursor = match.index + match[0].length;
    }

    if (cursor < text.length) tokens.push({ type: "text", text: text.slice(cursor), index: tokens.length });
    return tokens;
}

function normalizeWritingClozeWord(word) {
    return String(word || "")
        .toLocaleLowerCase()
        .replace(/^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$/gu, "");
}

function buildWritingClozeHtml(text, items) {
    const tokens = tokenizeWritingCloze(text);
    const blankMap = new Map(items.map((item, index) => [item.tokenIndex, { ...item, clozeIndex: index }]));

    return tokens.map(token => {
        if (token.type !== "word") return escapeWritingHtml(token.text);

        const item = blankMap.get(token.index);
        if (!item) return escapeWritingHtml(token.text);

        const width = Math.max(54, Math.min(180, token.text.length * 13));
        return `<input class="writing-cloze-input" data-cloze-index="${item.clozeIndex}" aria-label="Từ khuyết ${item.clozeIndex + 1}" style="width:${width}px">`;
    }).join("");
}

function clearWritingClozeAnswers() {
    document.querySelectorAll(".writing-cloze-input").forEach(input => {
        input.value = "";
    });
}

function handleWritingClozeKeydown(e) {
    if (e.key !== "Enter") return;
    e.preventDefault();

    const inputs = Array.from(document.querySelectorAll(".writing-cloze-input"));
    const current = inputs.indexOf(e.currentTarget);
    const next = inputs[current + (e.shiftKey ? -1 : 1)];
    if (next) {
        next.focus();
        next.select();
    }
}

function getWritingSubmissionText() {
    if (writingPracticeMode !== "cloze") return document.getElementById("writingUserText")?.value || "";
    return buildWritingClozeSubmission(true);
}

function buildWritingClozeSubmission(requireFilled) {
    const source = String(writingScript?.targetText || "");
    if (!source) return "";
    if (!writingClozeItems.length) return source;

    const inputs = Array.from(document.querySelectorAll(".writing-cloze-input"));
    const values = new Map();
    for (const input of inputs) {
        const index = Number(input.getAttribute("data-cloze-index"));
        const value = String(input.value || "").trim();
        if (requireFilled && !value) return "";
        values.set(index, value);
    }

    const tokens = tokenizeWritingCloze(source);
    const blankMap = new Map(writingClozeItems.map((item, index) => [item.tokenIndex, index]));
    const result = tokens.map(token => {
        if (token.type !== "word") return token.text;
        const index = blankMap.get(token.index);
        return index === undefined ? token.text : (values.get(index) || "");
    }).join("");

    const user = document.getElementById("writingUserText");
    if (user) user.value = result;
    return result;
}

function playWritingAudioUrl(audioKey, url) {
    if (writingDictationAudio) {
        try { writingDictationAudio.pause(); } catch (_) {}
    }

    writingDictationAudio = new Audio(url);
    writingDictationAudioKey = audioKey;
    
    writingDictationAudio.onended = () => {
        writingDictationAudio = null;
        updateDictationPlayButtonState();
    };

    writingDictationAudio.onerror = () => {
        writingDictationAudio = null;
        writingDictationLoading = false;
        showToast("Lỗi phát audio.");
        updateDictationPlayButtonState();
    };

    writingDictationAudio.play()
        .then(() => {
            updateDictationPlayButtonState();
        })
        .catch(() => {
            writingDictationAudio = null;
            showToast("Không thể phát audio.");
            updateDictationPlayButtonState();
        });
}

function audioUrlFromBase64(base64) {
    const binary = atob(base64 || "");
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return URL.createObjectURL(new Blob([bytes], { type: "audio/mpeg" }));
}

function renderWritingGrade(result) {
    const userText = document.getElementById("writingUserText")?.value || "";
    const issues = Array.isArray(result?.issues) ? result.issues : [];
    const score = document.getElementById("writingScore");
    const highlight = document.getElementById("writingHighlight");
    const notes = document.getElementById("writingNotes");
    const suggestion = document.getElementById("writingSuggestion");
    const wrap = document.getElementById("writingResult");

    if (score) {
        score.innerHTML =
            `<span>${Number(result?.score || 0)}/100</span>` +
            `<p>${escapeWritingHtml(result?.overallFeedback || "Gemini đã chấm xong.")}</p>`;
    }

    writingLastIssues = issues;
    clearWritingUserHighlight();
    renderWritingMarkedUserText(userText, issues);

    if (notes) {
        if (!issues.length) {
            notes.innerHTML = `<div class="writing-note ok">Chưa thấy lỗi lớn. Bạn có thể so lại gợi ý bên dưới để viết tự nhiên hơn.</div>`;
        } else {
            notes.innerHTML = issues.map(item => `
                <div class="writing-note">
                    <div class="writing-note-main">
                        <span>${escapeWritingHtml(item.wrongText || "Thiếu ý")}</span>
                        <b>${escapeWritingHtml(item.correction || "")}</b>
                    </div>
                    <p>${escapeWritingHtml(item.explanation || "")}</p>
                </div>
            `).join("");
        }
    }

    if (suggestion) {
        const rewrite = result?.suggestedRewrite || writingScript?.targetText || "";
        suggestion.innerHTML =
            `<div class="writing-result-title">Gợi ý nên viết</div>` +
            `<div class="writing-suggested-text">${escapeWritingHtml(rewrite)}</div>`;
    }

    if (wrap) wrap.classList.add("show");
}

function renderWritingUserHighlight(text, issues) {
    clearWritingUserHighlight();
    renderWritingMarkedUserText(text, issues);
}

function renderWritingMarkedUserText(text, issues) {
    const highlight = document.getElementById("writingHighlight");
    if (!highlight) return;

    const source = String(text || "").trim();
    if (!source) {
        highlight.innerHTML = "";
        return;
    }

    highlight.innerHTML =
        `<div class="writing-result-title">Bài bạn đã viết</div>` +
        `<div class="writing-marked-text">${buildWritingHighlight(source, issues)}</div>`;
}

function renderWritingHint(data) {
    const panel = document.getElementById("writingHint");
    if (!panel) return;

    const sections = [
        { title: "Ý chính nên bám", items: data?.keyIdeas },
        { title: "Cách dùng từ", items: data?.wordHints },
        { title: "Cấu trúc gợi ý", items: data?.structureHints }
    ].filter(section => Array.isArray(section.items) && section.items.length);

    if (!sections.length) {
        panel.innerHTML = `<div class="writing-result-title">Gợi ý</div><div class="writing-note ok">Chưa có gợi ý phù hợp cho đoạn này.</div>`;
    } else {
        panel.innerHTML = sections.map(section => `
            <div class="writing-hint-section">
                <div class="writing-result-title">${escapeWritingHtml(section.title)}</div>
                <ul>${section.items.map(item => `<li>${escapeWritingHtml(item)}</li>`).join("")}</ul>
            </div>
        `).join("");
    }

    panel.classList.add("show");
}

function renderWritingUserHighlightLayer(text, issues) {
    const shell = document.getElementById("writingEditorShell");
    const layer = document.getElementById("writingUserHighlight");
    if (!shell || !layer) return;

    const source = String(text || "");
    if (!source || !issues.length) {
        clearWritingUserHighlight();
        return;
    }

    shell.classList.add("graded");
    layer.innerHTML = buildWritingHighlight(source, issues);
    syncWritingHighlightScroll();
}

function clearWritingUserHighlight() {
    const shell = document.getElementById("writingEditorShell");
    const layer = document.getElementById("writingUserHighlight");
    if (shell) shell.classList.remove("graded");
    if (layer) layer.innerHTML = "";
}

function syncWritingHighlightScroll() {
    const textarea = document.getElementById("writingUserText");
    const layer = document.getElementById("writingUserHighlight");
    if (!textarea || !layer) return;

    layer.scrollTop = textarea.scrollTop;
    layer.scrollLeft = textarea.scrollLeft;
}

function buildWritingHighlight(text, issues) {
    const source = String(text || "");
    if (!source) return "";

    const ranges = [];
    const lower = source.toLocaleLowerCase();

    (issues || []).forEach(issue => {
        const needle = String(issue?.wrongText || "").trim();
        if (!needle) return;

        const lowerNeedle = needle.toLocaleLowerCase();
        let pos = lower.indexOf(lowerNeedle);
        while (pos >= 0) {
            const end = pos + needle.length;
            const overlaps = ranges.some(r => pos < r.end && end > r.start);
            if (!overlaps) {
                ranges.push({ start: pos, end });
                break;
            }
            pos = lower.indexOf(lowerNeedle, pos + 1);
        }
    });

    if (!ranges.length) return escapeWritingHtml(source);

    ranges.sort((a, b) => a.start - b.start);
    let html = "";
    let cursor = 0;
    ranges.forEach(r => {
        if (r.start < cursor) return;
        html += escapeWritingHtml(source.slice(cursor, r.start));
        html += `<mark class="writing-error">${escapeWritingHtml(source.slice(r.start, r.end))}</mark>`;
        cursor = r.end;
    });
    html += escapeWritingHtml(source.slice(cursor));
    return html;
}

function escapeWritingHtml(value) {
    return String(value || "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

window.handleWritingHostMessage = function (message) {
    const msg = message || {};
    const data = msg.data || {};

    if (msg.action === "localWritingLibrary") {
        renderWritingLibrary(data);
        return;
    }

    if (msg.action === "localWritingSaved") {
        renderWritingLibrary(data);
        setWritingLibraryOpen(true);
        showToast("Đã lưu file JSON trên máy.", "ok");
        return;
    }

    if (msg.action === "localWritingLoaded") {
        writingLibrarySelectedId = data.id || writingLibrarySelectedId;
        applyStoredWriting(data.writing);
        renderWritingLibrary(writingLibraryItems);
        return;
    }

    if (msg.action === "writingOptions") {
        writingCourses = Array.isArray(data.courses) ? data.courses : [];
        writingVoices = Array.isArray(data.voices) ? data.voices : [];
        writingSelectedLanguage = data.selectedLanguage || writingSelectedLanguage || selectedSetLanguageKey();
        renderWritingCourses(data.selectedCourseId || selectedSet?.id || "");
        renderWritingLanguageOptions(writingSelectedLanguage);
        renderWritingVoiceOptions();
        updateWritingAnswerLabel();
        return;
    }

    if (msg.action === "writingBusy") {
        setWritingBusy(!!data.busy, data.phase || "");
        return;
    }

    if (msg.action === "writingPractice") {
        writingScript = data;
        if (writingDictationAudio) {
            try { writingDictationAudio.pause(); } catch (_) {}
            writingDictationAudio = null;
        }
        writingDictationLoading = false;
        updateWritingDictationSubText();
        updateDictationPlayButtonState();
        renderWritingCloze();
        const vi = document.getElementById("writingVietnameseText");
        const user = document.getElementById("writingUserText");
        if (vi) vi.value = data.vietnameseText || "";
        if (user) {
            user.value = "";
            user.focus();
        }
        clearWritingResult();
        clearWritingUserHighlight();
        updateWritingAnswerLabel();
        showToast("Đã tạo đoạn viết.");
        return;
    }

    if (msg.action === "writingDictationAudio") {
        writingDictationLoading = false;
        const audioKey = data.audioKey || "";
        const base64 = data.base64 || "";

        if (base64) {
            const url = audioUrlFromBase64(base64);
            if (!window.writingAudioCache) {
                window.writingAudioCache = new Map();
            }
            window.writingAudioCache.set(audioKey, url);
            
            const currentKey = `${writingScript?.targetText || ""}_${getWritingVoice()}`;
            if (audioKey === currentKey) {
                playWritingAudioUrl(audioKey, url);
            } else {
                updateDictationPlayButtonState();
            }
        } else {
            showToast("Tạo audio chính tả thất bại.");
            updateDictationPlayButtonState();
        }
        return;
    }

    if (msg.action === "writingGrade") {
        renderWritingGrade(data);
        return;
    }

    if (msg.action === "writingHint") {
        renderWritingHint(data);
        return;
    }

    if (msg.action === "writingToast") {
        showToast(data.text || "Không xử lý được yêu cầu.", data.type || "");
    }
};
