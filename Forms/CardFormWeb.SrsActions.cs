#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using TocflQuiz.Models;
using TocflQuiz.Services;

namespace TocflQuiz.Forms
{
    public sealed partial class CardFormWeb
    {
        private void SendSrsManagerDataToWeb()
        {
            LoadAllSets();

            var today = DateTime.Now;
            var courses = _allSets.Select(set =>
            {
                var items = CardSetStorage.LoadVocabularyItems(set);
                return new
                {
                    id = set.Id ?? "",
                    title = set.Title ?? "Untitled",
                    total = items.Count,
                    reviewed = items.Count(SpacedRepetitionService.IsReviewed),
                    due = items.Count(item => SpacedRepetitionService.IsDueReviewed(item, today)),
                    cards = items.Select(item =>
                    {
                        var dueDate = SpacedRepetitionService.GetDueDate(item);
                        return new
                        {
                            key = CardSetStorage.BuildCardKey(item),
                            term = item.Term ?? "",
                            definition = item.Definition ?? "",
                            pinyin = item.Pinyin ?? "",
                            level = Math.Max(0, item.SrsLevel),
                            dueDate = dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                            reviewCount = Math.Max(0, item.SrsReviewCount),
                            lapseCount = Math.Max(0, item.SrsLapseCount),
                            reviewed = SpacedRepetitionService.IsReviewed(item),
                            due = SpacedRepetitionService.IsDueReviewed(item, today)
                        };
                    }).ToList()
                };
            }).ToList();

            var dueGroups = courses
                .Select(c => new
                {
                    c.id,
                    c.title,
                    c.due,
                    cards = c.cards.Where(card => card.due).ToList()
                })
                .Where(c => c.due > 0)
                .ToList();

            var payload = JsonSerializer.Serialize(new
            {
                totalDue = dueGroups.Sum(g => g.due),
                dueGroups,
                courses
            });

            ExecuteScript($"if(window.applySrsManagerData) window.applySrsManagerData({payload});");
        }

        private void SendDueReviewReminderToWeb()
        {
            LoadAllSets();
            var totalDue = _allSets.Sum(set =>
            {
                var items = CardSetStorage.LoadVocabularyItems(set);
                return items.Count(item => SpacedRepetitionService.IsDueReviewed(item, DateTime.Now));
            });

            var payload = JsonSerializer.Serialize(new { totalDue });
            ExecuteScript($"if(window.applyDueReviewReminder) window.applyDueReviewReminder({payload});");
        }

        private void ShowDueTodayFlashcards(string? dataJson = null)
        {
            string? courseId = null;
            if (!string.IsNullOrWhiteSpace(dataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(dataJson);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("courseId", out var prop))
                    {
                        courseId = prop.GetString();
                    }
                    else if (root.ValueKind == JsonValueKind.String)
                    {
                        courseId = root.GetString();
                    }
                }
                catch { }
            }

            LoadAllSets();
            var dueSets = _allSets
                .Where(set => CardSetStorage.LoadVocabularyItems(set).Any(item => SpacedRepetitionService.IsDueReviewed(item, DateTime.Now)));

            if (!string.IsNullOrEmpty(courseId))
            {
                dueSets = dueSets.Where(set => string.Equals(set.Id, courseId, StringComparison.OrdinalIgnoreCase) || string.Equals(set.FolderName, courseId, StringComparison.OrdinalIgnoreCase));
            }

            var dueSetsList = dueSets.ToList();

            if (dueSetsList.Count == 0)
            {
                SendAlert("Hôm nay chưa có thẻ đã học nào đến hạn.");
                return;
            }

            if (_flashcardsView == null)
                _flashcardsView = new Controls.Features.FlashcardsFeatureControlWeb();

            _flashcardsView.DueReviewCompleted -= RefreshDashboardAfterDueReview;
            _flashcardsView.DueReviewCompleted += RefreshDashboardAfterDueReview;

            _flashcardsView.LoadDueTodayReview(dueSetsList);
            TryCallSetDarkMode(_flashcardsView, _isDarkMode);
            ShowWinHost(_flashcardsView);
        }

        private void RefreshDashboardAfterDueReview()
        {
            try
            {
                ReloadAndSendCourses();
                SendDashboardStatsToWeb();
                SendSrsManagerDataToWeb();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Refresh dashboard after due review failed: {ex.Message}");
            }
        }

        private void ShowDueTodayQuiz(string? dataJson = null)
        {
            var courseId = ReadCourseId(dataJson);

            LoadAllSets();
            var map = new Dictionary<string, (CardSet Set, string CardKey)>(StringComparer.Ordinal);
            var indexMap = new Dictionary<int, (CardSet Set, string CardKey)>();
            var items = new List<CardItem>();

            var sourceSets = string.IsNullOrWhiteSpace(courseId)
                ? _allSets
                : _allSets.Where(set =>
                    string.Equals(set.Id, courseId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(set.FolderName, courseId, StringComparison.OrdinalIgnoreCase));

            foreach (var set in sourceSets)
            {
                set.Items = CardSetStorage.LoadVocabularyItems(set);
                foreach (var item in set.Items.Where(x => SpacedRepetitionService.IsDueReviewed(x, DateTime.Now)))
                {
                    var originalKey = CardSetStorage.BuildCardKey(item);
                    var clone = CloneCardForSrsDto(item);

                    items.Add(clone);
                    indexMap[items.Count - 1] = (set, originalKey);
                    map[CardSetStorage.BuildCardKey(clone)] = (set, originalKey);
                }
            }

            if (items.Count == 0)
            {
                SendAlert("Hôm nay chưa có thẻ đã học nào đến hạn.");
                return;
            }

            if (_quizView == null)
            {
                _quizView = new Controls.Features.QuizFeatureControlWeb();
                _quizView.ExitToCourseListRequested += () => BackToWebHome();
                _quizView.EssayModeRequested += (set, cfg) => ShowEssayQuizWinForms(set, cfg);
            }

            var reviewSet = new CardSet
            {
                Id = "due_today_quiz",
                Title = "Kiểm tra thẻ đến hạn hôm nay",
                Items = items,
                VocabCount = items.Count
            };

            _quizView.BindReviewSet(reviewSet, map, indexMap);
            _quizView.SetDarkMode(_isDarkMode);
            ShowWinHost(_quizView);
        }

        private static string? ReadCourseId(string? dataJson)
        {
            if (string.IsNullOrWhiteSpace(dataJson))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(dataJson);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("courseId", out var prop))
                    return prop.GetString();
                if (root.ValueKind == JsonValueKind.String)
                    return root.GetString();
            }
            catch { }

            return null;
        }

        private void HandleUpdateSrsCard(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                var courseId = GetJsonString(root, "courseId");
                var cardKey = GetJsonString(root, "cardKey");
                var level = root.TryGetProperty("level", out var levelProp) ? levelProp.GetInt32() : 0;
                var dueText = GetJsonString(root, "dueDate");
                var reviewCount = root.TryGetProperty("reviewCount", out var reviewProp) ? reviewProp.GetInt32() : 1;
                var lapseCount = root.TryGetProperty("lapseCount", out var lapseProp) ? lapseProp.GetInt32() : 0;

                var dueDate = string.IsNullOrWhiteSpace(dueText)
                    ? (DateTime?)null
                    : DateTime.Parse(dueText, CultureInfo.InvariantCulture);

                if (UpdateSrsCard(courseId, cardKey, item => SpacedRepetitionService.SetSrs(item, level, dueDate, reviewCount, lapseCount)))
                    RefreshSrsDashboardAfterMutation("Đã cập nhật SRS của từ vựng.");
            }
            catch
            {
                SendAlert("Không cập nhật được SRS của từ vựng.");
            }
        }

        private void HandleClearSrsCard(string data)
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (UpdateSrsCard(GetJsonString(root, "courseId"), GetJsonString(root, "cardKey"), SpacedRepetitionService.ClearSrs))
                RefreshSrsDashboardAfterMutation("Đã xóa từ vựng khỏi SRS.");
        }

        private void HandleClearSrsCourse(string data)
        {
            using var doc = JsonDocument.Parse(data);
            var courseId = GetJsonString(doc.RootElement, "courseId");
            var set = FindCourseById(courseId);
            if (set == null)
                return;

            var items = CardSetStorage.LoadVocabularyItems(set);
            foreach (var item in items)
                SpacedRepetitionService.ClearSrs(item);

            SaveCourseItems(set, items);
            RefreshSrsDashboardAfterMutation("Đã xóa học phần khỏi SRS.");
        }

        private void HandleUpdateSrsCourse(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                var courseId = GetJsonString(root, "courseId");
                var level = root.TryGetProperty("level", out var levelProp) ? levelProp.GetInt32() : 1;
                var dueText = GetJsonString(root, "dueDate");
                var reviewCount = root.TryGetProperty("reviewCount", out var reviewProp) ? reviewProp.GetInt32() : 1;
                var lapseCount = root.TryGetProperty("lapseCount", out var lapseProp) ? lapseProp.GetInt32() : 0;
                var dueDate = string.IsNullOrWhiteSpace(dueText)
                    ? DateTime.Today
                    : DateTime.Parse(dueText, CultureInfo.InvariantCulture);

                var set = FindCourseById(courseId);
                if (set == null)
                    return;

                var items = CardSetStorage.LoadVocabularyItems(set);
                foreach (var item in items)
                    SpacedRepetitionService.SetSrs(item, level, dueDate, reviewCount, lapseCount);

                SaveCourseItems(set, items);
                RefreshSrsDashboardAfterMutation("Đã cập nhật SRS cho toàn bộ học phần.");
            }
            catch
            {
                SendAlert("Không cập nhật được SRS của học phần.");
            }
        }

        private void HandleDeleteSrsCard(string data)
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            var courseId = GetJsonString(root, "courseId");
            var cardKey = GetJsonString(root, "cardKey");
            var set = FindCourseById(courseId);
            if (set == null)
                return;

            var items = CardSetStorage.LoadVocabularyItems(set);
            var deletedCard = items.FirstOrDefault(item =>
                string.Equals(CardSetStorage.BuildCardKey(item), cardKey, StringComparison.Ordinal));
            if (deletedCard == null)
                return;
            SupabaseSyncService.Instance.NotifyLocalCardDeleted(set, deletedCard);
            items = items.Where(item => !string.Equals(CardSetStorage.BuildCardKey(item), cardKey, StringComparison.Ordinal)).ToList();
            SaveCourseItems(set, items);

            if (!string.IsNullOrWhiteSpace(set.NotYetFilePath))
            {
                var studyItems = CardSetStorage.LoadCardsFromFile(set.NotYetFilePath)
                    .Where(item => !string.Equals(CardSetStorage.BuildCardKey(item), cardKey, StringComparison.Ordinal))
                    .ToList();
                CardSetStorage.WriteCardsToFile(set.NotYetFilePath, studyItems);
            }

            RefreshSrsDashboardAfterMutation("Đã xóa từ vựng khỏi học phần.");
        }

        private bool UpdateSrsCard(string courseId, string cardKey, Action<CardItem> mutate)
        {
            var set = FindCourseById(courseId);
            if (set == null || string.IsNullOrWhiteSpace(cardKey))
                return false;

            var items = CardSetStorage.LoadVocabularyItems(set);
            var item = items.FirstOrDefault(x => string.Equals(CardSetStorage.BuildCardKey(x), cardKey, StringComparison.Ordinal));
            if (item == null)
                return false;

            mutate(item);
            SaveCourseItems(set, items);

            if (!string.IsNullOrWhiteSpace(set.NotYetFilePath))
            {
                var studyItems = CardSetStorage.LoadCardsFromFile(set.NotYetFilePath);
                var studyItem = studyItems.FirstOrDefault(x => string.Equals(CardSetStorage.BuildCardKey(x), cardKey, StringComparison.Ordinal));
                if (studyItem != null)
                {
                    SpacedRepetitionService.CopySrs(item, studyItem);
                    CardSetStorage.WriteCardsToFile(set.NotYetFilePath, studyItems);
                }
            }

            return true;
        }

        private CardSet? FindCourseById(string courseId)
        {
            if (string.IsNullOrWhiteSpace(courseId))
                return null;

            LoadAllSets();
            return _allSets.FirstOrDefault(set =>
                string.Equals(set.Id, courseId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(set.FolderName, courseId, StringComparison.OrdinalIgnoreCase));
        }

        private static void SaveCourseItems(CardSet set, List<CardItem> items)
        {
            set.Items = items;
            set.VocabCount = items.Count;
            if (!string.IsNullOrWhiteSpace(set.VocabsFilePath))
                CardSetStorage.WriteCardsToFile(set.VocabsFilePath, items);
            CardSetStorage.SaveSetJson(set);
        }

        private void RefreshSrsDashboardAfterMutation(string message)
        {
            LoadAllSets();
            SendCoursesToWeb();
            SendDashboardStatsToWeb();
            SendSrsManagerDataToWeb();
            SendAlert(message);
        }

        private static CardItem CloneCardForSrsDto(CardItem item)
            => new()
            {
                Term = item.Term ?? "",
                Definition = item.Definition ?? "",
                Pinyin = item.Pinyin,
                IsStarred = item.IsStarred,
                SrsLevel = item.SrsLevel,
                SrsDueDate = item.SrsDueDate,
                SrsLastReviewedAt = item.SrsLastReviewedAt,
                SrsReviewCount = item.SrsReviewCount,
                SrsLapseCount = item.SrsLapseCount
            };
    }
}
