#nullable enable

using Microsoft.Web.WebView2.WinForms;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TocflQuiz.Models;

namespace TocflQuiz.Controls.Features
{
    /// <summary>
    /// Web-based Flashcards với Settings HTML overlay + keyboard shortcuts + Edit modal HTML
    /// </summary>
    public sealed partial class FlashcardsFeatureControlWeb : UserControl
    {
        private const string FlashcardsViewPath = "Webviews/flashcards-feature.html";

        // Core state
        private CardSet? _set;
        private CardSet? _sourceSet;
        private readonly HashSet<string> _sessionPendingKnownKeys = new(StringComparer.Ordinal);
        private bool _sessionNotYetFlushed;

        private int _index;
        private int _lastCardIndex = -1;
        private int? _editingItemIndex;

        private List<int> _order = new();
        private List<int> _filteredOrder = new();
        private List<int> _shuffleOrder = new();

        private bool _shuffleEnabled;
        private bool _progressTracking;
        private bool _starredOnly;
        private bool _ttsEnabled;
        private bool _autoPronounce;
        private bool _isDarkMode;
        private bool _completionShown;
        private bool _seenLastCardInNonProgress;
        private int _cardZoomPercent = 100;
        private int _cardWidthPercent = 100;
        private int _cardHeightPercent = 100;
        private bool _cardCustomSize;

        private FrontSideOption _frontSide = FrontSideOption.Term;

        private readonly HashSet<int> _visitedNonProgress = new();
        private int _lastVisitedItemIndex = -1;

        private readonly Dictionary<int, CardProgressState> _progressMap = new();
        private readonly Stack<ProgressAction> _undoStack = new();

        // Learning review state
        private bool _inLearningReview;
        private bool _inDueTodayReview;
        private List<int> _orderBeforeReview = new();
        private int _indexBeforeReview;
        private readonly HashSet<int> _learningReviewTouched = new();
        private bool _progressTrackingBeforeDueTodayReview;
        private readonly Dictionary<int, CardSet> _dueTodaySourceSetByItemIndex = new();
        private readonly Dictionary<int, string> _dueTodaySourceCardKeyByItemIndex = new();
        private readonly HashSet<CardSet> _coursesWithDeferredSrsSync = new();

        // TTS
        private readonly Dictionary<string, byte[]> _ttsCache = new(StringComparer.Ordinal);
        private CancellationTokenSource? _ttsCts;
        private CancellationTokenSource? _audioGenCts;
        private IWavePlayer? _waveOut;
        private WaveStream? _waveReader;
        private MemoryStream? _currentSoundStream;

        // WebView2
        private readonly WebView2 _webView = new();
        private bool _ready;

        private enum CardProgressState
        {
            None,
            Learning,
            Known
        }

        private enum FrontSideOption
        {
            Term,
            Definition,
            Pinyin
        }

        private sealed class ProgressAction
        {
            public int CardIndex { get; set; }
            public CardProgressState PreviousState { get; set; }
            public CardItem? PreviousSrs { get; set; }
        }

        public FlashcardsFeatureControlWeb()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;
            LoadPersistedFlashcardSettings();

            _webView.Dock = DockStyle.Fill;
            Controls.Add(_webView);
            TocflQuiz.Controls.FeatureLoadingPreview.Attach(_webView, TocflQuiz.Controls.FeaturePreviewLayout.Flashcards);

            _webView.NavigationCompleted += async (_, __) =>
            {
                if (_ready)
                    await PushStateAsync();
            };

            HandleCreated += async (_, __) => await InitializeAsync();
        }

        // ===== Public API =====
        public void LoadSet(CardSet set)
        {
            CancelSrsSyncBatch();
            _sourceSet = set;
            _sourceSet.Items = Services.CardSetStorage.LoadVocabularyItems(set);

            _set = new CardSet
            {
                Id = set.Id,
                Title = set.Title,
                Description = set.Description,
                CreatedAt = set.CreatedAt,
                Language = set.Language,
                LanguageCode = set.LanguageCode,
                FolderName = set.FolderName,
                BaseFolder = set.BaseFolder,
                VocabsFilePath = set.VocabsFilePath,
                NotYetFilePath = set.NotYetFilePath,
                ConfigFilePath = set.ConfigFilePath,
                VocabCount = set.VocabCount,
                Items = Services.CardSetStorage.LoadStudyItems(set)
            };

            _index = 0;
            _lastCardIndex = -1;
            _progressMap.Clear();
            _undoStack.Clear();
            _shuffleOrder.Clear();
            _completionShown = false;
            _seenLastCardInNonProgress = false;
            _visitedNonProgress.Clear();
            _lastVisitedItemIndex = -1;
            _inLearningReview = false;
            _orderBeforeReview.Clear();
            _indexBeforeReview = 0;
            _learningReviewTouched.Clear();
            _sessionPendingKnownKeys.Clear();
            _sessionNotYetFlushed = false;

            ApplyLegacyStarred();
            RebuildOrder(false);

            _ttsCache.Clear();
            LoadPersistedFlashcardSettings();
            _ = PushStateAsync();

            // Cancel previous audio generation if running
            _audioGenCts?.Cancel();
            _audioGenCts = new CancellationTokenSource();
            var genToken = _audioGenCts.Token;

            // Batch-generate missing audio in background
            _ = Task.Run(async () =>
            {
                try
                {
                    if (Services.CourseAudioService.HasMissingAudio(_sourceSet))
                        await Services.CourseAudioService.GenerateMissingAudioAsync(_sourceSet, genToken);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Background audio gen failed: {ex.Message}");
                }
            }, genToken);
        }

        public void LoadDueTodayReview(IReadOnlyList<CardSet> sourceSets)
        {
            CancelSrsSyncBatch();
            _sourceSet = null;
            _set = new CardSet
            {
                Id = "due_today",
                Title = "Thẻ đến hạn hôm nay",
                Language = "",
                LanguageCode = "",
                Items = new List<CardItem>()
            };

            _dueTodaySourceSetByItemIndex.Clear();
            _dueTodaySourceCardKeyByItemIndex.Clear();

            foreach (var source in sourceSets ?? Array.Empty<CardSet>())
            {
                source.Items = Services.CardSetStorage.LoadVocabularyItems(source);
                foreach (var item in source.Items.Where(x => Services.SpacedRepetitionService.IsDueReviewed(x, DateTime.Now)))
                {
                    var idx = _set.Items.Count;
                    _set.Items.Add(CloneCard(item));
                    _dueTodaySourceSetByItemIndex[idx] = source;
                    _dueTodaySourceCardKeyByItemIndex[idx] = Services.CardSetStorage.BuildCardKey(item);
                }
            }

            _index = 0;
            _lastCardIndex = -1;
            _progressMap.Clear();
            _undoStack.Clear();
            _shuffleOrder.Clear();
            _completionShown = false;
            _seenLastCardInNonProgress = false;
            _visitedNonProgress.Clear();
            _lastVisitedItemIndex = -1;
            _inLearningReview = false;
            _inDueTodayReview = true;
            _progressTracking = true;
            _progressTrackingBeforeDueTodayReview = false;
            _orderBeforeReview.Clear();
            _indexBeforeReview = 0;
            _learningReviewTouched.Clear();
            _sessionPendingKnownKeys.Clear();
            _sessionNotYetFlushed = false;

            RebuildOrder(false);
            _ttsCache.Clear();
            LoadPersistedFlashcardSettings();
            _ = PushStateAsync();
        }

        public void SetDarkMode(bool isDark)
        {
            TocflQuiz.Controls.FeatureLoadingPreview.SetTheme(this, isDark);
            _isDarkMode = isDark;
            _ = PushStateAsync();
        }

        public void RefreshActiveSetIfNeeded()
        {
            if (_sourceSet == null) return;
            var updatedSet = Services.CardSetStorage.LoadAllSetsSafe()
                .FirstOrDefault(s => string.Equals(s.Id, _sourceSet.Id, StringComparison.OrdinalIgnoreCase));
            if (updatedSet != null)
            {
                updatedSet.Items = Services.CardSetStorage.LoadVocabularyItems(updatedSet);
                _sourceSet = updatedSet;
                
                var newStudyItems = Services.CardSetStorage.LoadStudyItems(updatedSet);
                
                string? currentCardId = null;
                if (_index >= 0 && _index < _order.Count && _set?.Items != null)
                {
                    var currentOrderIdx = _order[_index];
                    if (currentOrderIdx >= 0 && currentOrderIdx < _set.Items.Count)
                    {
                        currentCardId = _set.Items[currentOrderIdx].Id;
                    }
                }
                
                _set = new CardSet
                {
                    Id = updatedSet.Id,
                    Title = updatedSet.Title,
                    Description = updatedSet.Description,
                    CreatedAt = updatedSet.CreatedAt,
                    Language = updatedSet.Language,
                    LanguageCode = updatedSet.LanguageCode,
                    FolderName = updatedSet.FolderName,
                    BaseFolder = updatedSet.BaseFolder,
                    VocabsFilePath = updatedSet.VocabsFilePath,
                    NotYetFilePath = updatedSet.NotYetFilePath,
                    ConfigFilePath = updatedSet.ConfigFilePath,
                    VocabCount = updatedSet.VocabCount,
                    Items = newStudyItems
                };
                
                RebuildOrder(false);
                
                if (!string.IsNullOrEmpty(currentCardId))
                {
                    for (int i = 0; i < _order.Count; i++)
                    {
                        var orderIdx = _order[i];
                        if (orderIdx >= 0 && orderIdx < _set.Items.Count)
                        {
                            if (string.Equals(_set.Items[orderIdx].Id, currentCardId, StringComparison.OrdinalIgnoreCase))
                            {
                                _index = i;
                                break;
                            }
                        }
                    }
                }
                
                if (_index >= _order.Count)
                {
                    _index = Math.Max(0, _order.Count - 1);
                }

                _ = PushStateAsync();
            }
        }
    }
}
