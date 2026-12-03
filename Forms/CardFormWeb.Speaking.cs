#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Models;
using TocflQuiz.Services;

namespace TocflQuiz.Forms
{
    public sealed partial class CardFormWeb
    {
        private CancellationTokenSource? _speakingAudioCts;
        private CancellationTokenSource? _speakingTurnCts;
        private System.Speech.Recognition.SpeechRecognitionEngine? _speakingRecognizer;

        private async Task RecognizeSpeakingAnswerAsync(string data)
        {
            _speakingRecognizer?.RecognizeAsyncCancel();
            var root = ParsePayload(data);
            var sessionId = GetString(root, "sessionId");
            var requestId = GetString(root, "requestId");
            var index = GetInt(root, "index", -1);
            System.Speech.Recognition.SpeechRecognitionEngine? engine = null;
            try
            {
                var language = GetString(root, "languageCode").Replace('_', '-');
                var recognizers = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
                var installed = recognizers.FirstOrDefault(info => info.Culture.Name.Equals(language, StringComparison.OrdinalIgnoreCase))
                    ?? recognizers.FirstOrDefault(info => info.Culture.TwoLetterISOLanguageName.Equals(language.Split('-')[0], StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Windows chưa có bộ nhận giọng nói cho {language}. Cài gói Speech tương ứng trong Settings → Time & language → Speech.");
                engine = new System.Speech.Recognition.SpeechRecognitionEngine(installed);
                _speakingRecognizer = engine;
                engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
                engine.SetInputToDefaultAudioDevice();
                engine.InitialSilenceTimeout = TimeSpan.FromSeconds(8);
                engine.EndSilenceTimeout = TimeSpan.FromSeconds(1.5);
                var completed = new TaskCompletionSource<System.Speech.Recognition.RecognizeCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.RecognizeCompleted += (_, e) => completed.TrySetResult(e);
                engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Single);
                var result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(35));
                if (result.Cancelled || !ReferenceEquals(_speakingRecognizer, engine)) return;
                if (result.Error != null) throw result.Error;
                PostSpeaking("speakingAnswerRecognized", new { sessionId, requestId, index, transcript = result.Result?.Text ?? "" });
            }
            catch (Exception error)
            {
                PostSpeaking("speakingAnswerFailed", new { sessionId, requestId, index, text = error.Message });
            }
            finally
            {
                if (ReferenceEquals(_speakingRecognizer, engine)) _speakingRecognizer = null;
                engine?.Dispose();
            }
        }

        private void CancelSpeakingTurn()
        {
            _speakingTurnCts?.Cancel();
            _speakingRecognizer?.RecognizeAsyncCancel();
        }

        private async Task GenerateSpeakingTurnAsync(string data)
        {
            CancelSpeakingTurn();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            _speakingTurnCts = cts;
            var root = ParsePayload(data);
            var requestId = GetString(root, "requestId");
            var sessionId = GetString(root, "sessionId");
            try
            {
                var courseId = GetString(root, "courseId");
                var course = _allSets.FirstOrDefault(set => set.Id == courseId);
                var vocabulary = course == null ? "" : string.Join(", ", LoadWritingVocabularyItems(course).Take(40).Select(card => card.Term));
                var context = JsonSerializer.Serialize(new { topic = GetString(root, "topic"), course = course?.Title, vocabulary, tense = GetString(root, "tense") });
                var turn = await GeminiService.GenerateSpeakingTurnAsync(context, GetString(root, "languageCode"),
                    GetString(root, "difficulty"), GetString(root, "history"), cts.Token);
                var bytes = await EdgeTtsRunner.SynthesizeMp3Async(turn.Text, GetString(root, "voice"), cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                // Publish the transcript and audio together; no half-ready bubble.
                PostSpeaking("speakingTurnReady", new { sessionId, requestId, text = turn.Text, vietnamese = turn.Vietnamese, base64 = Convert.ToBase64String(bytes) });
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_speakingTurnCts, cts))
                    PostSpeaking("speakingTurnFailed", new { sessionId, requestId, text = "Đã dừng hoặc quá thời gian tạo câu. Bạn có thể thử lại." });
            }
            catch (Exception error)
            {
                PostSpeaking("speakingTurnFailed", new { sessionId, requestId, text = error.Message });
            }
            finally { if (ReferenceEquals(_speakingTurnCts, cts)) _speakingTurnCts = null; }
        }

        private void SendSpeakingOptionsToWeb()
        {
            var defaultVoice = EdgeTtsRunner.ResolveVoiceByLanguageCode(_selectedSet?.LanguageCode);
            PostSpeaking("speakingOptions", new
            {
                courses = _allSets.Select(ToWritingCourseDto).ToList(),
                selectedCourseId = _selectedSet?.Id ?? "",
                selectedLanguage = VoiceToLanguageKey(defaultVoice),
                defaultVoice,
                voices = EdgeTtsRunner.GetSupportedVoices().Select(v => new
                {
                    voice = v.Voice,
                    label = v.Label,
                    languageKey = v.LanguageKey,
                    languageName = v.LanguageName,
                    languageCode = v.LanguageCode,
                    country = v.Country,
                    gender = v.Gender
                }).ToList()
            });
        }

        private async Task GenerateSpeakingPracticeAsync(string data)
        {
            try
            {
                var root = ParsePayload(data);
                var mode = GetString(root, "mode");
                var courseId = GetString(root, "courseId");
                var topic = GetString(root, "topic");
                var tense = GetString(root, "tense");
                var count = Math.Max(4, Math.Min(16, GetInt(root, "count", 6)));
                var languageKey = GetString(root, "targetLanguageKey");
                var languageName = GetString(root, "targetLanguageName");
                var languageCode = GetString(root, "targetLanguageCode");
                var voice = GetString(root, "voice");

                CardSet? sourceSet = null;
                List<CardItem> vocabulary = new();
                if (string.Equals(mode, "course", StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "tense", StringComparison.OrdinalIgnoreCase))
                {
                    sourceSet = _allSets.FirstOrDefault(s => string.Equals(s.Id ?? "", courseId, StringComparison.Ordinal));
                    if (sourceSet == null)
                        throw new InvalidOperationException("Chọn học phần trước khi tạo đối thoại luyện nói.");
                    vocabulary = LoadWritingVocabularyItems(sourceSet);
                }
                else if (string.IsNullOrWhiteSpace(topic))
                {
                    throw new InvalidOperationException("Nhập chủ đề trước khi tạo đối thoại luyện nói.");
                }

                PostSpeaking("speakingBusy", new { busy = true });
                var generated = await GeminiService.GenerateDialogueAsync(
                    sourceSet,
                    vocabulary,
                    topic,
                    count,
                    languageName,
                    languageCode,
                    includeVietnameseAids: true,
                    tense: tense);

                PostSpeaking("speakingPractice", new
                {
                    title = generated.Title,
                    languageKey,
                    languageCode = string.IsNullOrWhiteSpace(languageCode) ? languageKey : languageCode,
                    voice = string.IsNullOrWhiteSpace(voice)
                        ? EdgeTtsRunner.ResolveVoiceByLanguageCode(languageCode)
                        : voice,
                    messages = generated.Messages.Select(x => new
                    {
                        text = x.Text,
                        vietnamese = x.Vietnamese,
                        vietnamesePronunciation = x.VietnamesePronunciation
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                if (SettingsService.IsLikelyApiKeyError(ex.Message))
                    PromptForApiKeysFromFeature();
                PostSpeaking("speakingToast", new { type = "warn", text = ex.Message });
            }
            finally
            {
                PostSpeaking("speakingBusy", new { busy = false });
            }
        }

        private async Task SynthesizeSpeakingLineAsync(string data)
        {
            try
            {
                var root = ParsePayload(data);
                var text = GetString(root, "text");
                var voice = GetString(root, "voice");
                if (string.IsNullOrWhiteSpace(text))
                    return;

                var bytes = await EdgeTtsRunner.SynthesizeMp3Async(text, voice);
                PostSpeaking("speakingAudio", new
                {
                    sessionId = GetString(root, "sessionId"),
                    index = GetInt(root, "index", -1),
                    base64 = Convert.ToBase64String(bytes)
                });
            }
            catch (Exception ex)
            {
                PostSpeaking("speakingToast", new { type = "warn", text = ex.Message });
            }
        }

        private async Task PrepareSpeakingAudioAsync(string data)
        {
            CancelSpeakingAudioPreparation();
            var batchCts = new CancellationTokenSource();
            _speakingAudioCts = batchCts;
            var token = batchCts.Token;

            try
            {
                var root = ParsePayload(data);
                var sessionId = GetString(root, "sessionId");
                var voice = GetString(root, "voice");
                if (!root.TryGetProperty("messages", out var messageList) ||
                    messageList.ValueKind != JsonValueKind.Array)
                {
                    return;
                }

                var lines = messageList.EnumerateArray()
                    .Select(item => new
                    {
                        Index = GetInt(item, "index", -1),
                        Text = GetString(item, "text")
                    })
                    .Where(item => item.Index >= 0 && !string.IsNullOrWhiteSpace(item.Text))
                    .ToList();

                foreach (var line in lines)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var bytes = await EdgeTtsRunner.SynthesizeMp3Async(line.Text, voice, token);
                        token.ThrowIfCancellationRequested();
                        PostSpeaking("speakingAudioReady", new
                        {
                            sessionId,
                            index = line.Index,
                            base64 = Convert.ToBase64String(bytes)
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        PostSpeaking("speakingAudioFailed", new
                        {
                            sessionId,
                            index = line.Index,
                            text = ex.Message
                        });
                    }
                }

                PostSpeaking("speakingAudioBatchDone", new { sessionId });
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                try { batchCts.Dispose(); } catch { }
                if (ReferenceEquals(_speakingAudioCts, batchCts))
                    _speakingAudioCts = null;
            }
        }

        private void CancelSpeakingAudioPreparation()
        {
            try { _speakingAudioCts?.Cancel(); } catch { }
            _speakingAudioCts = null;
        }

        private void PostSpeaking(string action, object data)
        {
            var json = JsonSerializer.Serialize(new { action, data }, WritingJsonOptions);
            ExecuteScript($"if(window.handleSpeakingHostMessage) window.handleSpeakingHostMessage({json});");
        }
    }
}
