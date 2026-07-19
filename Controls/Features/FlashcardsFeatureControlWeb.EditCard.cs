#nullable enable

using System;
using System.Linq;
using System.Text.Json;
using TocflQuiz.Models;

namespace TocflQuiz.Controls.Features
{
    public sealed partial class FlashcardsFeatureControlWeb
    {
        private void ToggleStar()
        {
            if (_set?.Items == null || _set.Items.Count == 0 || _order.Count == 0) return;

            var itemIndex = _order[_index];
            var item = _set.Items[itemIndex];
            var oldKey = Services.CardSetStorage.BuildCardKey(item);

            item.IsStarred = !item.IsStarred;

            UpdateSourceItem(oldKey, match => match.IsStarred = item.IsStarred);

            SaveCurrentStudyAndSourceFiles();
            RebuildOrder(true);
        }

        private void OpenEditModalForCurrentCard(int? itemIndexOverride = null)
        {
            if (_set?.Items == null || _order.Count == 0) return;

            var itemIndex = itemIndexOverride.HasValue && itemIndexOverride.Value >= 0 && itemIndexOverride.Value < _set.Items.Count
                ? itemIndexOverride.Value
                : _order[_index];
            _editingItemIndex = itemIndex;
            var item = _set.Items[itemIndex];
            var definition = item.Definition ?? "";
            var pinyin = item.Pinyin ?? "";

            if (string.IsNullOrWhiteSpace(pinyin))
            {
                var split = Services.CardImportParser.SplitTailPronunciation(definition);
                definition = split.Definition;
                pinyin = split.Pronunciation ?? "";
            }

            var payload = new
            {
                term = item.Term ?? "",
                definition,
                pinyin
            };

            var json = JsonSerializer.Serialize(payload);
            ExecuteScript($"openEdit({json});");
        }

        private void SaveEditFromWeb(JsonElement root)
        {
            try
            {
                if (_set?.Items == null || _order.Count == 0) return;

                var term = root.TryGetProperty("term", out var t) ? (t.GetString() ?? "") : "";
                var definition = root.TryGetProperty("definition", out var d) ? (d.GetString() ?? "") : "";
                var pinyin = root.TryGetProperty("pinyin", out var p) ? (p.GetString() ?? "") : "";

                if (string.IsNullOrWhiteSpace(pinyin))
                {
                    var split = Services.CardImportParser.SplitTailPronunciation(definition);
                    definition = split.Definition;
                    pinyin = split.Pronunciation ?? "";
                }

                var itemIndex = _editingItemIndex.HasValue && _editingItemIndex.Value >= 0 && _editingItemIndex.Value < _set.Items.Count
                    ? _editingItemIndex.Value
                    : _order[_index];
                _editingItemIndex = null;
                var item = _set.Items[itemIndex];
                var oldKey = Services.CardSetStorage.BuildCardKey(item);

                item.Term = term.Trim();
                item.Definition = definition.Trim();
                item.Pinyin = string.IsNullOrWhiteSpace(pinyin) ? null : pinyin.Trim();

                UpdateSourceItem(oldKey, match =>
                {
                    match.Id = item.Id;
                    match.Term = item.Term;
                    match.Definition = item.Definition;
                    match.Pinyin = item.Pinyin;
                    match.IsStarred = item.IsStarred;
                    match.SrsLevel = item.SrsLevel;
                    match.SrsDueDate = item.SrsDueDate;
                    match.SrsLastReviewedAt = item.SrsLastReviewedAt;
                    match.SrsReviewCount = item.SrsReviewCount;
                    match.SrsLapseCount = item.SrsLapseCount;
                });

                if (_sessionPendingKnownKeys.Remove(oldKey))
                    _sessionPendingKnownKeys.Add(Services.CardSetStorage.BuildCardKey(item));

                SaveCurrentStudyAndSourceFiles();
                ShowCard();
            }
            catch { }
        }

        private void SaveCurrentStudyAndSourceFiles()
        {
            if (_sourceSet != null)
            {
                _sourceSet.VocabCount = _sourceSet.Items?.Count ?? 0;

                if (!string.IsNullOrWhiteSpace(_sourceSet.VocabsFilePath))
                    Services.CardSetStorage.WriteCardsToFile(_sourceSet.VocabsFilePath, _sourceSet.Items);

                if (!string.IsNullOrWhiteSpace(_sourceSet.ConfigFilePath))
                    Services.CardSetStorage.SaveSetJson(_sourceSet);
                else
                    // Legacy courses may not have Config.json. Their card edit
                    // still needs to be pushed to the cloud database.
                    Services.SupabaseSyncService.Instance.NotifyLocalSetSaved(_sourceSet);
            }

            if (_set != null && !string.IsNullOrWhiteSpace(_set.NotYetFilePath))
                Services.CardSetStorage.WriteCardsToFile(_set.NotYetFilePath, _set.Items);
        }

        private void UpdateSourceItem(string key, Action<CardItem> update)
        {
            if (_sourceSet == null || update == null) return;

            _sourceSet.Items ??= Services.CardSetStorage.LoadVocabularyItems(_sourceSet);

            var match = _sourceSet.Items.FirstOrDefault(x => Services.CardSetStorage.BuildCardKey(x) == key);
            if (match != null)
                update(match);
        }
    }
}
