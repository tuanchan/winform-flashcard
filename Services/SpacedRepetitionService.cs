using System;
using System.Globalization;
using System.IO;
using System.Linq;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public static class SpacedRepetitionService
    {
        private static readonly int[] LevelDays = { 1, 2, 4, 7, 15, 30, 60, 120 };

        public static bool ApplyReview(CardSet? set, string? cardKey, bool correct, DateTime? now = null)
            => ApplyReview(set, cardKey, correct ? FlashcardReviewResult.Good : FlashcardReviewResult.Again, now);

        public static bool ApplyReview(CardSet? set, string? cardKey, FlashcardReviewResult result, DateTime? now = null)
        {
            if (set == null || string.IsNullOrWhiteSpace(cardKey))
                return false;

            set.Items = CardSetStorage.LoadVocabularyItems(set);
            var item = set.Items.FirstOrDefault(x => CardSetStorage.BuildCardKey(x) == cardKey);
            if (item == null)
                return false;

            var changed = ApplyReview(item, result, now);
            if (!changed)
                return false;

            SaveVocabularyAndStudyCopies(set, item, cardKey);
            SupabaseSyncService.Instance.NotifyLocalReview(
                set,
                item,
                result,
                ParseDate(item.SrsLastReviewedAt) ?? now ?? DateTime.Now);
            return true;
        }

        public static bool ApplyReview(CardItem? item, bool correct, DateTime? now = null)
            => ApplyReview(item, correct ? FlashcardReviewResult.Good : FlashcardReviewResult.Again, now);

        public static bool ApplyReview(CardItem? item, FlashcardReviewResult result, DateTime? now = null)
        {
            if (item == null)
                return false;

            var reviewedAt = now ?? DateTime.Now;
            if (!IsDue(item, reviewedAt))
                return false;

            item.SrsLastReviewedAt = reviewedAt.ToString("O", CultureInfo.InvariantCulture);
            item.SrsReviewCount = Math.Max(0, item.SrsReviewCount) + 1;
            item.SrsEaseFactor = Math.Max(1.3, item.SrsEaseFactor <= 0 ? 2.5 : item.SrsEaseFactor);

            var currentLevel = Math.Max(0, Math.Min(item.SrsLevel, LevelDays.Length));
            int nextLevel;

            if (result == FlashcardReviewResult.Again)
            {
                nextLevel = 0;
                item.SrsLapseCount = Math.Max(0, item.SrsLapseCount) + 1;
                item.SrsIntervalDays = 0;
                item.SrsEaseFactor = Math.Max(1.3, item.SrsEaseFactor - 0.20);
            }
            else
            {
                item.SrsCorrectCount = Math.Max(0, item.SrsCorrectCount) + 1;
                if (result == FlashcardReviewResult.Hard)
                {
                    nextLevel = Math.Max(1, currentLevel);
                    item.SrsIntervalDays = Math.Max(
                        1,
                        (int)Math.Round(Math.Max(1, item.SrsIntervalDays) * 1.2));
                    item.SrsEaseFactor = Math.Max(1.3, item.SrsEaseFactor - 0.15);
                }
                else
                {
                    nextLevel = Math.Min(LevelDays.Length, currentLevel +
                        (result == FlashcardReviewResult.Easy ? 2 : 1));
                    item.SrsIntervalDays = LevelDays[nextLevel - 1];
                    if (result == FlashcardReviewResult.Easy)
                        item.SrsEaseFactor += 0.15;
                }
            }

            item.SrsLevel = nextLevel;

            item.SrsDueDate = (result == FlashcardReviewResult.Again
                    ? reviewedAt.AddMinutes(10)
                    : reviewedAt.AddDays(item.SrsIntervalDays))
                .ToString("O", CultureInfo.InvariantCulture);

            return true;
        }

        /// <summary>
        /// Adds a card completed in Learn mode to SRS exactly once.  Learn mode can
        /// require several correct answers in the browser, so applying a normal
        /// review for every answer either advances the schedule too quickly or is
        /// ignored once the first answer makes the card not due.
        /// </summary>
        public static bool MarkLearned(CardSet? set, string? cardKey, DateTime? now = null)
        {
            if (set == null || string.IsNullOrWhiteSpace(cardKey))
                return false;

            set.Items = CardSetStorage.LoadVocabularyItems(set);
            var item = set.Items.FirstOrDefault(x => CardSetStorage.BuildCardKey(x) == cardKey);
            // A Due Today card is already reviewed by definition.  Learn mode
            // sends this only when the card is mastered, so ApplyReview records
            // exactly one new review and advances its existing SRS schedule.
            if (item == null)
                return false;

            if (!ApplyReview(item, FlashcardReviewResult.Good, now))
                return false;

            SaveVocabularyAndStudyCopies(set, item, cardKey);
            SupabaseSyncService.Instance.NotifyLocalReview(
                set,
                item,
                FlashcardReviewResult.Good,
                ParseDate(item.SrsLastReviewedAt) ?? now ?? DateTime.Now);
            return true;
        }

        public static object BuildStatus(CardItem? item, DateTime? now = null)
        {
            var current = now ?? DateTime.Now;
            var due = ParseDate(item?.SrsDueDate) ?? current;
            
            bool isDue;
            if (item == null)
            {
                isDue = true;
            }
            else
            {
                isDue = item.SrsLevel == 0
                    ? due <= current
                    : due.Date <= current.Date;
            }

            var level = Math.Max(0, item?.SrsLevel ?? 0);
            var text = isDue
                ? $"SRS Lv {level} - due"
                : due.Date == current.Date
                    ? $"SRS Lv {level} - {due:HH:mm}"
                    : $"SRS Lv {level} - {due:dd/MM}";

            return new
            {
                level,
                dueDate = due.ToString("O", CultureInfo.InvariantCulture),
                isDue,
                text,
                reviewCount = Math.Max(0, item?.SrsReviewCount ?? 0),
                lapseCount = Math.Max(0, item?.SrsLapseCount ?? 0)
            };
        }

        public static int CountDue(CardSet? set, DateTime? now = null)
        {
            if (set == null)
                return 0;

            var items = set.Items != null && set.Items.Count > 0
                ? set.Items
                : CardSetStorage.LoadVocabularyItems(set);
            var current = now ?? DateTime.Now;

            return items.Count(item => IsDueReviewed(item, current));
        }

        public static bool IsReviewed(CardItem? item)
            => item != null
               && (item.SrsReviewCount > 0
                   || item.SrsLevel > 0
                   || !string.IsNullOrWhiteSpace(item.SrsLastReviewedAt)
                   // A level-0 card is a valid SRS state after an "Again"
                   // response or a manual schedule.  It may legitimately have
                   // no review count yet, so keep its explicitly saved due date.
                   || !string.IsNullOrWhiteSpace(item.SrsDueDate));

        public static bool IsDueReviewed(CardItem? item, DateTime? now = null)
        {
            if (!IsReviewed(item))
                return false;

            var due = ParseDate(item!.SrsDueDate);
            if (due == null)
                return false;

            var current = now ?? DateTime.Now;
            if (item.SrsLevel == 0)
            {
                return due.Value <= current;
            }
            return due.Value.Date <= current.Date;
        }

        public static DateTime? GetDueDate(CardItem? item)
        {
            if (!IsReviewed(item))
                return null;

            return ParseDate(item!.SrsDueDate);
        }

        public static void SetSrs(CardItem? item, int level, DateTime? dueDate, int reviewCount, int lapseCount)
        {
            if (item == null)
                return;

            item.SrsLevel = Math.Max(0, Math.Min(level, LevelDays.Length - 1));
            item.SrsDueDate = dueDate?.ToString("O", CultureInfo.InvariantCulture);
            item.SrsLastReviewedAt = reviewCount > 0
                ? DateTime.Now.ToString("O", CultureInfo.InvariantCulture)
                : null;
            item.SrsReviewCount = Math.Max(0, reviewCount);
            item.SrsLapseCount = Math.Max(0, lapseCount);
            item.SrsIntervalDays = level <= 0 ? 0 : LevelDays[Math.Min(level, LevelDays.Length) - 1];
        }

        public static void ClearSrs(CardItem? item)
        {
            if (item == null)
                return;

            item.SrsLevel = 0;
            item.SrsDueDate = null;
            item.SrsLastReviewedAt = null;
            item.SrsReviewCount = 0;
            item.SrsLapseCount = 0;
            item.SrsEaseFactor = 2.5;
            item.SrsIntervalDays = 0;
            item.SrsCorrectCount = 0;
        }

        public static void CopySrs(CardItem source, CardItem target)
        {
            target.SrsLevel = source.SrsLevel;
            target.SrsDueDate = source.SrsDueDate;
            target.SrsLastReviewedAt = source.SrsLastReviewedAt;
            target.SrsReviewCount = source.SrsReviewCount;
            target.SrsLapseCount = source.SrsLapseCount;
            target.SrsEaseFactor = source.SrsEaseFactor;
            target.SrsIntervalDays = source.SrsIntervalDays;
            target.SrsCorrectCount = source.SrsCorrectCount;
            target.SrsRevision = source.SrsRevision;
            target.SrsLastDeviceId = source.SrsLastDeviceId;
            target.SrsLastMutationId = source.SrsLastMutationId;
        }

        private static bool IsDue(CardItem item, DateTime now)
        {
            var due = ParseDate(item.SrsDueDate);
            if (due == null)
                return true;

            if (item.SrsLevel == 0)
            {
                return due.Value <= now;
            }
            return due.Value.Date <= now.Date;
        }

        private static DateTime? ParseDate(string? value)
        {
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
                return parsed;

            return null;
        }

        private static void SaveVocabularyAndStudyCopies(CardSet set, CardItem reviewed, string originalKey)
        {
            if (!string.IsNullOrWhiteSpace(set.VocabsFilePath))
                CardSetStorage.WriteCardsToFile(set.VocabsFilePath, set.Items);

            CardSetStorage.SaveSetJson(set);

            if (string.IsNullOrWhiteSpace(set.NotYetFilePath) || !File.Exists(set.NotYetFilePath))
                return;

            var studyItems = CardSetStorage.LoadCardsFromFile(set.NotYetFilePath);
            var studyMatch = studyItems.FirstOrDefault(x => CardSetStorage.BuildCardKey(x) == originalKey);
            if (studyMatch == null)
                return;

            CopySrs(reviewed, studyMatch);
            CardSetStorage.WriteCardsToFile(set.NotYetFilePath, studyItems);
        }
    }
}
