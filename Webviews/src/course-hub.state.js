let isDarkMode = false;
let selectedSet = null;
let allCourses = [];
let allTopics = [];
let currentView = "topics";
let selectedTopic = null;
let pendingDelete = null;
let sidebarVisible = false;
const COURSE_SORT_STORAGE_KEY = "flashcards.courseHub.sortMode";
const DEFAULT_COURSE_SORT_MODE = "title_asc";
let sortMode = loadCourseSortMode();
let languageFilter = "all";
const COURSE_PAGE_SIZE = 10;
let topicPage = 1;
let coursePage = 1;

const __courseCollator = new Intl.Collator("vi", {
    numeric: true,
    sensitivity: "base"
});

function loadCourseSortMode() {
    try {
        const saved = localStorage.getItem(COURSE_SORT_STORAGE_KEY);
        return isValidCourseSortMode(saved) ? saved : DEFAULT_COURSE_SORT_MODE;
    } catch (_) {
        return DEFAULT_COURSE_SORT_MODE;
    }
}

function saveCourseSortMode(value) {
    sortMode = isValidCourseSortMode(value) ? value : DEFAULT_COURSE_SORT_MODE;
    try {
        localStorage.setItem(COURSE_SORT_STORAGE_KEY, sortMode);
    } catch (_) {}
}

function isValidCourseSortMode(value) {
    return value === "default" ||
        value === "title_asc" ||
        value === "title_desc" ||
        value === "count_asc" ||
        value === "count_desc";
}
