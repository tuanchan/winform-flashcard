#nullable enable

using Microsoft.Web.WebView2.WinForms;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TocflQuiz.Controls.Features.Quiz;
using TocflQuiz.Models;
using TocflQuiz.Services;

namespace TocflQuiz.Controls.Features
{
    public sealed partial class QuizFeatureControlWeb : UserControl
    {
        private const string QuizFeatureViewPath = "Webviews/quiz-feature.html";

        // ====== Public events ======
        public event Action? ExitToCourseListRequested;
        public event Action<CardSet, QuizConfig>? EssayModeRequested;

        // ====== state ======
        private readonly WebView2 _web = new();
        private CardSet? _set;
        private bool _isDarkMode;
        private QuizConfig _cfg = new();
        private Dictionary<string, (CardSet Set, string CardKey)> _reviewSourceByCardKey = new(StringComparer.Ordinal);
        private Dictionary<int, (CardSet Set, string CardKey)> _reviewSourceByItemIndex = new();
        private List<QuizQuestion> _questions = new();
        private Dictionary<int, int?> _pickedIndexByQ = new();
        private HashSet<int> _dontKnow = new();
        private List<GeminiSentenceQuestion> _sentenceQuestions = new();
        private Dictionary<int, string> _sentenceAnswers = new();
        private Dictionary<int, GeminiEssayGradeItem> _sentenceGeminiGrades = new();
        private bool _sentenceUseGeminiGrades;
        private bool _submitted;
        private bool _srsApplied;
        private DateTime _startedAt;
        private TimeSpan _elapsed;
        private CancellationTokenSource? _audioGenCts;

        private readonly JsonSerializerOptions _json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public QuizFeatureControlWeb()
        {
            Dock = DockStyle.Fill;

            Controls.Add(_web);
            TocflQuiz.Controls.FeatureLoadingPreview.Attach(_web, TocflQuiz.Controls.FeaturePreviewLayout.Quiz);
            _web.Dock = DockStyle.Fill;

            Load += async (_, __) => await InitAsync();
            Disposed += (_, __) =>
            {
                try
                {
                    _web.PreviewKeyDown -= Web_PreviewKeyDown;
                    _web.KeyDown -= Web_KeyDown;
                    _web.KeyUp -= Web_KeyUp;
                }
                catch { }

                try
                {
                    if (_web.CoreWebView2 != null)
                        _web.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                }
                catch { }

                try { _web.Dispose(); } catch { }
            };
        }

        public void BindSelectedSet(CardSet? set)
        {
            _set = set;
            _reviewSourceByCardKey.Clear();
            _reviewSourceByItemIndex.Clear();

            Post("bindSet", new
            {
                title = _set?.Title ?? "(chưa chọn)",
                max = _set?.Items?.Count ?? 0,
                sourceLanguage = GetSourceLanguageLabel(),
                vocabRows = BuildVocabRows()
            });

            ResetQuizState();
            Post("resetToEmpty", new { });
            PostSetupDefaults();

            // Cancel previous audio generation if running
            _audioGenCts?.Cancel();
            _audioGenCts = new CancellationTokenSource();
            var genToken = _audioGenCts.Token;

            // Batch-generate missing audio in background
            _ = Task.Run(async () =>
            {
                try
                {
                    if (CourseAudioService.HasMissingAudio(_set))
                        await CourseAudioService.GenerateMissingAudioAsync(_set, genToken);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Quiz background audio gen failed: {ex.Message}");
                }
            }, genToken);
        }

        public void BindReviewSet(
            CardSet set,
            Dictionary<string, (CardSet Set, string CardKey)> reviewSourceByCardKey,
            Dictionary<int, (CardSet Set, string CardKey)>? reviewSourceByItemIndex = null)
        {
            _set = set;
            _reviewSourceByCardKey = reviewSourceByCardKey ?? new Dictionary<string, (CardSet Set, string CardKey)>(StringComparer.Ordinal);
            _reviewSourceByItemIndex = reviewSourceByItemIndex ?? new Dictionary<int, (CardSet Set, string CardKey)>();

            Post("bindSet", new
            {
                title = _set?.Title ?? "(chưa chọn)",
                max = _set?.Items?.Count ?? 0,
                sourceLanguage = GetSourceLanguageLabel(),
                vocabRows = BuildVocabRows()
            });

            ResetQuizState();
            Post("resetToEmpty", new { });
            PostSetupDefaults();
        }

        public void SetDarkMode(bool isDark)
        {
            TocflQuiz.Controls.FeatureLoadingPreview.SetTheme(this, isDark);
            _isDarkMode = isDark;
            Post("theme", new { dark = isDark });
        }
    }
}
