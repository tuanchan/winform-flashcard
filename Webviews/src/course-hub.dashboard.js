// Dashboard statistics and chart rendering
let srsManagerData = null;
const srsExpandedCourseIds = new Set();
let activeSrsReviewMenu = null;

window.showStatistics = function () {
    const screen = document.getElementById("dashboardScreen");
    document.body.classList.add("dashboard-mode");
    if (screen) {
        screen.classList.add("show");
        screen.setAttribute("aria-hidden", "false");
    }
    sendToBackend("getDashboardStats");
};

window.closeDashboard = function () {
    const screen = document.getElementById("dashboardScreen");
    document.body.classList.remove("dashboard-mode");
    if (screen) {
        screen.classList.remove("show");
        screen.setAttribute("aria-hidden", "true");
    }
};

window.applyDashboardStats = function (stats) {
    if (!stats) return;

    // Update numbers
    document.getElementById("valTotalCards").textContent = stats.totalCards;
    document.getElementById("valTotalLanguages").textContent = stats.totalLanguages;
    document.getElementById("valTotalDue").textContent = stats.totalDue;
    document.getElementById("valTotalHard").textContent = stats.totalHard;
    const memorizedEl = document.getElementById("valTotalMemorized");
    if (memorizedEl) memorizedEl.textContent = stats.memorizedCount || 0;
    const unlearnedEl = document.getElementById("valTotalUnlearned");
    if (unlearnedEl) unlearnedEl.textContent = stats.unlearnedCount || 0;

    // Render widgets
    renderSrsDistribution(stats.srsDistribution);
    renderDueTimeline(stats.dueTimeline);
    renderLanguageRings(stats.languageDistribution);
    renderStatusGauges(stats.rates);
    renderHardCoursesChart(stats.topHardCourses);
};

window.reviewDueTodayFlashcards = function (courseId) {
    sendToBackend("reviewDueTodayFlashcards", courseId ? { courseId } : {});
};

window.reviewDueTodayQuiz = function (courseId) {
    sendToBackend("reviewDueTodayQuiz", courseId ? { courseId } : {});
};

window.toggleSrsReviewMenu = function (event, courseId) {
    event?.stopPropagation();
    const trigger = event?.currentTarget;
    const targetMenu = trigger?.closest(".srs-review-menu")
        || document.querySelector(`.srs-review-menu[data-course-id="${cssEscapeValue(courseId)}"]`);
    if (!targetMenu || !trigger) return;

    const wasOpen = activeSrsReviewMenu?.owner === targetMenu;
    closeSrsReviewMenu();
    if (wasOpen) return;

    const options = targetMenu.querySelector(".srs-review-options");
    if (!options) return;

    const rect = trigger.getBoundingClientRect();
    const menuWidth = 196;
    const menuHeight = 174;
    const left = Math.max(8, Math.min(window.innerWidth - menuWidth - 8, rect.right - menuWidth));
    const spaceBelow = window.innerHeight - rect.bottom;
    const top = spaceBelow >= menuHeight + 8
        ? rect.bottom + 6
        : Math.max(8, rect.top - menuHeight - 6);

    targetMenu.classList.add("open");
    trigger.setAttribute("aria-expanded", "true");
    options.style.left = `${left}px`;
    options.style.top = `${top}px`;
    options.classList.add("open");
    document.body.appendChild(options);
    activeSrsReviewMenu = { owner: targetMenu, options, trigger };
};

function closeSrsReviewMenu() {
    if (!activeSrsReviewMenu) return;

    const { owner, options, trigger } = activeSrsReviewMenu;
    owner.classList.remove("open");
    trigger.setAttribute("aria-expanded", "false");
    options.classList.remove("open");
    options.style.removeProperty("left");
    options.style.removeProperty("top");

    if (owner.isConnected) owner.appendChild(options);
    else options.remove();

    activeSrsReviewMenu = null;
}

window.applyDueReviewReminder = function (payload) {
    // Reminder popup intentionally disabled; dashboard actions remain available.
};

window.dismissDueReminder = function () {
};

window.applySrsManagerData = function (data) {
    srsManagerData = data || { courses: [], dueGroups: [], totalDue: 0 };
    renderSrsManager();
};

window.renderSrsManager = function () {
    closeSrsReviewMenu();
    const container = document.getElementById("srsDueGroups");
    if (!container) return;

    const data = srsManagerData || { courses: [] };
    const query = (document.getElementById("srsManagerSearch")?.value || "").trim().toLowerCase();
    const dueOnly = !!document.getElementById("srsManagerDueOnly")?.checked;

    const courses = (data.courses || []).map(course => {
        let cards = Array.isArray(course.cards) ? course.cards : [];
        if (dueOnly) {
            cards = cards.filter(card => !!card.due);
        } else {
            cards = cards.filter(card => !!card.reviewed);
        }
        if (query) {
            cards = cards.filter(card =>
                String(course.title || "").toLowerCase().includes(query) ||
                String(card.term || "").toLowerCase().includes(query) ||
                String(card.definition || "").toLowerCase().includes(query) ||
                String(card.pinyin || "").toLowerCase().includes(query)
            );
        }
        return { ...course, cards };
    }).filter(course => course.cards.length > 0);

    if (!courses.length) {
        container.innerHTML = `<div class="srs-manager-empty">Không có thẻ phù hợp.</div>`;
        return;
    }

    container.innerHTML = courses.map(course => {
        const expanded = srsExpandedCourseIds.has(course.id);
        return `
        <section class="srs-course-block ${expanded ? "open" : ""}" data-course-id="${escapeHtml(course.id)}">
            <div class="srs-course-head">
                <button class="srs-course-toggle" type="button" onclick="toggleSrsCourse('${escapeJsAttr(course.id)}')">
                    <span class="srs-course-caret">${expanded ? "▾" : "▸"}</span>
                    <span>
                    <div class="srs-course-title">${escapeHtml(course.title)}</div>
                    <div class="srs-course-meta">${course.total || 0} thẻ · ${course.reviewed || 0} đã ôn · ${course.due || 0} đến hạn</div>
                    </span>
                </button>
                <div class="srs-course-tools">
                    <input id="${srsCourseInputId(course.id)}_level" type="number" min="0" max="7" value="1" title="Level áp dụng">
                    <input id="${srsCourseInputId(course.id)}_due" type="date" value="${todayInputValue()}" title="Ngày đến hạn">
                    <div class="srs-review-menu srs-course-action-menu" data-course-id="${escapeHtml(course.id)}">
                        <button class="btn srs-action-btn srs-course-action-trigger" type="button"
                            aria-haspopup="menu" aria-expanded="false"
                            onclick="toggleSrsReviewMenu(event, '${escapeJsAttr(course.id)}')">Thao tác <span aria-hidden="true">▾</span></button>
                        <div class="srs-review-options srs-course-action-options" role="menu">
                            <button type="button" role="menuitem" onclick="reviewDueTodayFlashcards('${escapeJsAttr(course.id)}')" ${!(course.due || 0) ? "disabled title='Không có thẻ đến hạn'" : ""}>Ôn thẻ đến hạn</button>
                            <button type="button" role="menuitem" onclick="reviewDueTodayQuiz('${escapeJsAttr(course.id)}')" ${!(course.due || 0) ? "disabled title='Không có thẻ đến hạn'" : ""}>Kiểm tra thẻ đến hạn</button>
                            <button type="button" role="menuitem" onclick="saveSrsCourse('${escapeJsAttr(course.id)}','${srsCourseInputId(course.id)}')">Lưu SRS cả học phần</button>
                            <button class="danger" type="button" role="menuitem" onclick="clearSrsCourse('${escapeJsAttr(course.id)}')">Xóa SRS học phần</button>
                        </div>
                    </div>
                </div>
            </div>
            <div class="srs-card-list">
                ${course.cards.map(card => renderSrsCard(course, card)).join("")}
            </div>
        </section>
    `;
    }).join("");
};

function enhanceSrsReviewMenus() {
    document.querySelectorAll(".srs-course-block").forEach(block => {
        const courseId = block.dataset.courseId || "";
        const tools = block.querySelector(".srs-course-tools");
        if (!tools || tools.querySelector(".srs-review-menu")) return;

        const oldButton = Array.from(tools.querySelectorAll("button"))
            .find(button => (button.getAttribute("onclick") || "").includes("reviewDueTodayFlashcards"));
        if (!oldButton) return;

        const menu = document.createElement("div");
        menu.className = "srs-review-menu";
        menu.dataset.courseId = courseId;

        const trigger = oldButton.cloneNode(true);
        trigger.removeAttribute("onclick");
        trigger.addEventListener("click", event => toggleSrsReviewMenu(event, courseId));

        const options = document.createElement("div");
        options.className = "srs-review-options";

        const flashcardButton = document.createElement("button");
        flashcardButton.type = "button";
        flashcardButton.textContent = "Học thẻ";
        flashcardButton.addEventListener("click", () => reviewDueTodayFlashcards(courseId));

        const quizButton = document.createElement("button");
        quizButton.type = "button";
        quizButton.textContent = "Kiểm tra";
        quizButton.addEventListener("click", () => reviewDueTodayQuiz(courseId));

        options.append(flashcardButton, quizButton);
        menu.append(trigger, options);
        oldButton.replaceWith(menu);
    });
}

document.addEventListener("click", () => {
    closeSrsReviewMenu();
});

window.toggleSrsCourse = function (courseId) {
    const willOpen = !srsExpandedCourseIds.has(courseId);
    if (srsExpandedCourseIds.has(courseId)) {
        srsExpandedCourseIds.delete(courseId);
    } else {
        srsExpandedCourseIds.add(courseId);
    }
    renderSrsManager();
    if (willOpen) {
        requestAnimationFrame(() => {
            document.querySelector(`.srs-course-block[data-course-id="${cssEscapeValue(courseId)}"]`)
                ?.scrollIntoView({ block: "nearest" });
        });
    }
};

function renderSrsCard(course, card) {
    const id = srsInputId(course.id, card.key);
    return `
        <article class="srs-card-row ${card.due ? "due" : ""}">
            <div class="srs-card-main">
                <div class="srs-card-term">${escapeHtml(card.term)}</div>
                <div class="srs-card-def">${escapeHtml(card.definition)}</div>
                ${card.pinyin ? `<div class="srs-card-pinyin">${escapeHtml(card.pinyin)}</div>` : ""}
            </div>
            <div class="srs-card-controls">
                <label>Lv
                    <input id="${id}_level" type="number" min="0" max="7" value="${Number(card.level || 0)}">
                </label>
                <label>Đến hạn
                    <input id="${id}_due" type="date" value="${escapeHtml(card.dueDate || "")}">
                </label>
                <label>Lượt ôn
                    <input id="${id}_reviews" type="number" min="0" value="${Number(card.reviewCount || 0)}">
                </label>
                <label>Sai
                    <input id="${id}_lapses" type="number" min="0" value="${Number(card.lapseCount || 0)}">
                </label>
            </div>
            <div class="srs-card-actions">
                <button class="btn srs-action-btn" type="button" onclick="saveSrsCard('${escapeJsAttr(course.id)}','${escapeJsAttr(card.key)}','${id}')">Lưu SRS</button>
                <button class="btn srs-action-btn" type="button" onclick="clearSrsCard('${escapeJsAttr(course.id)}','${escapeJsAttr(card.key)}')">Xóa SRS</button>
                <button class="btn srs-danger-btn" type="button" onclick="deleteSrsCard('${escapeJsAttr(course.id)}','${escapeJsAttr(card.key)}')">Xóa từ</button>
            </div>
        </article>
    `;
}

function saveSrsCard(courseId, cardKey, id) {
    sendToBackend("updateSrsCard", {
        courseId,
        cardKey,
        level: Number(document.getElementById(`${id}_level`)?.value || 0),
        dueDate: document.getElementById(`${id}_due`)?.value || "",
        reviewCount: Number(document.getElementById(`${id}_reviews`)?.value || 0),
        lapseCount: Number(document.getElementById(`${id}_lapses`)?.value || 0)
    });
}

function saveSrsCourse(courseId, id) {
    if (!confirm("Áp dụng SRS này cho toàn bộ từ vựng trong học phần?")) return;
    sendToBackend("updateSrsCourse", {
        courseId,
        level: Number(document.getElementById(`${id}_level`)?.value || 1),
        dueDate: document.getElementById(`${id}_due`)?.value || todayInputValue(),
        reviewCount: 1,
        lapseCount: 0
    });
}

function clearSrsCard(courseId, cardKey) {
    if (!confirm("Xóa SRS của từ vựng này? Từ vẫn còn trong học phần.")) return;
    sendToBackend("clearSrsCard", { courseId, cardKey });
}

function clearSrsCourse(courseId) {
    if (!confirm("Xóa toàn bộ SRS của học phần này? Từ vựng vẫn được giữ lại.")) return;
    sendToBackend("clearSrsCourse", { courseId });
}

function deleteSrsCard(courseId, cardKey) {
    if (!confirm("Xóa hẳn từ vựng này khỏi học phần?")) return;
    sendToBackend("deleteSrsCard", { courseId, cardKey });
}

function srsInputId(courseId, cardKey) {
    return "srs_" + btoa(unescape(encodeURIComponent(`${courseId}:${cardKey}`)))
        .replace(/[^a-zA-Z0-9]/g, "");
}

function srsCourseInputId(courseId) {
    return "srsc_" + btoa(unescape(encodeURIComponent(courseId || "")))
        .replace(/[^a-zA-Z0-9]/g, "");
}

function todayInputValue() {
    const now = new Date();
    const yyyy = now.getFullYear();
    const mm = String(now.getMonth() + 1).padStart(2, "0");
    const dd = String(now.getDate()).padStart(2, "0");
    return `${yyyy}-${mm}-${dd}`;
}

function escapeJsAttr(str) {
    return String(str || "")
        .replace(/\\/g, "\\\\")
        .replace(/'/g, "\\'")
        .replace(/\n/g, "\\n")
        .replace(/\r/g, "");
}

function cssEscapeValue(value) {
    if (window.CSS && typeof window.CSS.escape === "function") return window.CSS.escape(value);
    return String(value || "").replace(/\\/g, "\\\\").replace(/"/g, '\\"');
}

function renderSrsDistribution(srsDistribution) {
    const srsBarList = document.getElementById("srsBarList");
    if (!srsBarList) return;

    // Group levels: Mastered (7-8), Studying (4-6), Learning (1-3), New/Lapsed (0)
    const mastered = (srsDistribution[7] || 0) + (srsDistribution[8] || 0);
    const studying = (srsDistribution[4] || 0) + (srsDistribution[5] || 0) + (srsDistribution[6] || 0);
    const learning = (srsDistribution[1] || 0) + (srsDistribution[2] || 0) + (srsDistribution[3] || 0);
    const brandNew = srsDistribution[0] || 0;

    const total = mastered + studying + learning + brandNew || 1;

    const groups = [
        { label: "Cấp 7-8 (Thành thạo)", count: mastered, color: "#10b981" },
        { label: "Cấp 4-6 (Đang ôn tốt)", count: studying, color: "#3e5cff" },
        { label: "Cấp 1-3 (Mới học)", count: learning, color: "#8b5cf6" },
        { label: "Cấp 0 (Chưa thuộc / Mới)", count: brandNew, color: "#ef4444" }
    ];

    srsBarList.innerHTML = groups.map(g => {
        const pct = ((g.count / total) * 100).toFixed(1);
        return `
            <div class="srs-bar-item">
                <div class="srs-bar-meta">
                    <span class="srs-bar-label">${g.label}</span>
                    <span class="srs-bar-count"><b>${g.count}</b> (${pct}%)</span>
                </div>
                <div class="srs-bar-bg">
                    <div class="srs-bar-fill" style="width: ${pct}%; background-color: ${g.color};"></div>
                </div>
            </div>
        `;
    }).join("");
}

function renderDueTimeline(dueTimeline) {
    const container = document.getElementById("dueTimelineChart");
    if (!container) return;

    const width = 500;
    const height = 160;
    const padding = { top: 20, right: 20, bottom: 25, left: 35 };

    const maxVal = Math.max(...dueTimeline, 5); // Ensure scale has at least 5 max height
    const labels = ["Hôm nay", "Mai", "+2 ngày", "+3 ngày", "+4 ngày", "+5 ngày", "+6 ngày"];

    // Compute coordinate points
    const points = dueTimeline.map((val, idx) => {
        const x = padding.left + (idx / 6) * (width - padding.left - padding.right);
        const y = height - padding.bottom - (val / maxVal) * (height - padding.top - padding.bottom);
        return { x, y, val };
    });

    // Generate SVG path for a smooth bezier curve
    let pathD = "";
    if (points.length > 0) {
        pathD = `M ${points[0].x} ${points[0].y}`;
        for (let i = 0; i < points.length - 1; i++) {
            const p0 = points[i];
            const p1 = points[i + 1];
            const cpX1 = p0.x + (p1.x - p0.x) / 2;
            const cpY1 = p0.y;
            const cpX2 = p0.x + (p1.x - p0.x) / 2;
            const cpY2 = p1.y;
            pathD += ` C ${cpX1} ${cpY1}, ${cpX2} ${cpY2}, ${p1.x} ${p1.y}`;
        }
    }

    const baseline = height - padding.bottom;
    const areaD = `${pathD} L ${points[points.length - 1].x} ${baseline} L ${points[0].x} ${baseline} Z`;

    // Y Grid lines
    let yGrid = "";
    const yTicks = 4;
    for (let i = 0; i <= yTicks; i++) {
        const y = padding.top + (i / yTicks) * (height - padding.top - padding.bottom);
        const val = Math.round(maxVal - (i / yTicks) * maxVal);
        yGrid += `
            <line x1="${padding.left}" y1="${y}" x2="${width - padding.right}" y2="${y}" stroke="rgba(255,255,255,0.06)" stroke-dasharray="3,3" />
            <text x="${padding.left - 8}" y="${y + 4}" fill="#8e92a2" font-size="9" text-anchor="end" font-weight="700">${val}</text>
        `;
    }

    // X Labels & data nodes
    let xLabels = "";
    points.forEach((p, idx) => {
        xLabels += `
            <text x="${p.x}" y="${height - 8}" fill="#8e92a2" font-size="9" text-anchor="middle" font-weight="700">${labels[idx]}</text>
            <circle cx="${p.x}" cy="${p.y}" r="3.5" fill="#3e5cff" stroke="#ffffff" stroke-width="1.5" />
            <text x="${p.x}" y="${p.y - 8}" fill="#ffffff" font-size="9" font-weight="900" text-anchor="middle">${p.val}</text>
        `;
    });

    container.innerHTML = `
        <svg viewBox="0 0 ${width} ${height}" class="timeline-svg" style="width: 100%; height: 100%;">
            <defs>
                <linearGradient id="areaGrad" x1="0" y1="0" x2="0" y2="1">
                    <stop offset="0%" stop-color="#3e5cff" stop-opacity="0.3" />
                    <stop offset="100%" stop-color="#3e5cff" stop-opacity="0.0" />
                </linearGradient>
            </defs>
            <g>${yGrid}</g>
            <path d="${areaD}" fill="url(#areaGrad)" />
            <path d="${pathD}" fill="none" stroke="#3e5cff" stroke-width="2.5" stroke-linecap="round" />
            <g>${xLabels}</g>
        </svg>
    `;
}

function renderLanguageRings(languages) {
    const chart = document.getElementById("langRingsChart");
    const legend = document.getElementById("langRingsLegend");
    if (!chart || !legend) return;

    const topLangs = (languages || []).slice(0, 3);
    const totalCards = topLangs.reduce((sum, item) => sum + item.count, 0) || 1;

    const colors = ["#3e5cff", "#8b5cf6", "#10b981"];
    const radiusList = [40, 28, 16];
    const strokeWidth = 8;
    const center = 50;

    let svgRings = "";
    let legendHtml = "";

    topLangs.forEach((lang, idx) => {
        const radius = radiusList[idx] || 16;
        const color = colors[idx] || "#8e92a2";
        const circumference = 2 * Math.PI * radius;
        const pct = lang.count / totalCards;
        const offset = circumference * (1 - pct);

        svgRings += `
            <circle cx="${center}" cy="${center}" r="${radius}" fill="none" stroke="rgba(255,255,255,0.03)" stroke-width="${strokeWidth}" />
            <circle cx="${center}" cy="${center}" r="${radius}" fill="none" stroke="${color}" stroke-width="${strokeWidth}"
                    stroke-dasharray="${circumference}" stroke-dashoffset="${offset}" stroke-linecap="round"
                    transform="rotate(-90 ${center} ${center})" />
        `;

        legendHtml += `
            <div class="legend-item">
                <span class="legend-color" style="background-color: ${color};"></span>
                <span class="legend-label">${escapeHtml(lang.lang)}</span>
                <span class="legend-value">${lang.count} thẻ (${(pct * 100).toFixed(0)}%)</span>
            </div>
        `;
    });

    if (topLangs.length === 0) {
        svgRings = `<text x="50" y="55" fill="#8e92a2" font-size="8" font-weight="700" text-anchor="middle">Không có dữ liệu</text>`;
        legendHtml = `<div class="legend-empty">Chưa có học phần nào</div>`;
    }

    chart.innerHTML = `
        <svg viewBox="0 0 100 100" class="rings-svg" style="width: 108px; height: 108px; flex: none;">
            ${svgRings}
        </svg>
    `;
    legend.innerHTML = legendHtml;
}

function renderStatusGauges(rates) {
    const container = document.getElementById("statusGauges");
    if (!container) return;

    const gauges = [
        { label: "Đã thuộc", value: rates.memorized, color: "#10b981" },
        { label: "Đang ôn", value: rates.studying, color: "#3e5cff" },
        { label: "Thẻ khó", value: rates.hard, color: "#ef4444" }
    ];

    const center = 40;
    const radius = 30;
    const circumference = 2 * Math.PI * radius;

    container.innerHTML = gauges.map(g => {
        const offset = circumference * (1 - g.value / 100);
        return `
            <div class="gauge-item">
                <div class="gauge-chart">
                    <svg viewBox="0 0 80 80" class="gauge-svg">
                        <circle cx="${center}" cy="${center}" r="${radius}" fill="none" stroke="rgba(255,255,255,0.03)" stroke-width="6" />
                        <circle cx="${center}" cy="${center}" r="${radius}" fill="none" stroke="${g.color}" stroke-width="6"
                                stroke-dasharray="${circumference}" stroke-dashoffset="${offset}" stroke-linecap="round"
                                transform="rotate(-90 ${center} ${center})" />
                        <text x="${center}" y="${center + 4}" fill="#ffffff" font-size="11" font-weight="900" text-anchor="middle">
                            ${g.value.toFixed(0)}%
                        </text>
                    </svg>
                </div>
                <div class="gauge-label">${g.label}</div>
            </div>
        `;
    }).join("");
}

function renderHardCoursesChart(topHardCourses) {
    const container = document.getElementById("hardCoursesChart");
    if (!container) return;

    if (topHardCourses.length === 0) {
        container.innerHTML = `<div class="chart-empty">Không có thẻ khó nào</div>`;
        return;
    }

    const maxHard = Math.max(...topHardCourses.map(c => c.hardCount), 1);

    container.innerHTML = topHardCourses.map(c => {
        const heightPct = (c.hardCount / maxHard) * 100;
        return `
            <div class="bar-column">
                <div class="bar-top-value">${c.hardCount}</div>
                <div class="bar-track">
                    <div class="bar-fill" style="height: ${heightPct}%; background: linear-gradient(180deg, #ef4444, #b91c1c);"></div>
                </div>
                <div class="bar-label" title="${escapeHtml(c.title)}">${escapeHtml(c.title)}</div>
            </div>
        `;
    }).join("");
}

function escapeHtml(str) {
    if (!str) return "";
    return str
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#039;");
}
