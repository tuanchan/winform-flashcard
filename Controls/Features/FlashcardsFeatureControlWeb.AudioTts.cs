#nullable enable

using NAudio.Wave;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Services;

namespace TocflQuiz.Controls.Features
{
    public sealed partial class FlashcardsFeatureControlWeb
    {
        private SpeechSynthesizer? _systemTts;
        private string _systemTtsLanguageCode = "";

        private async Task PlaySoundAsync()
        {
            if (_set?.Items == null || _order.Count == 0) return;

            var itemIndex = _order[_index];
            var item = _set.Items[itemIndex];
            var text = item.Term ?? "";

            await PlayTextAsync(text);
        }

        private async Task PlayChineseTermAsync()
        {
            if (!_ttsEnabled) return;
            if (_set?.Items == null || _order.Count == 0) return;

            var itemIndex = _order[_index];
            var item = _set.Items[itemIndex];
            var text = item.Term ?? "";

            await PlayTextAsync(text);
        }

        private async Task PlayItemAudioAsync(int itemIndex)
        {
            if (_set?.Items == null) return;
            if (itemIndex < 0 || itemIndex >= _set.Items.Count) return;

            var text = _set.Items[itemIndex].Term ?? "";
            await PlayTextAsync(text);
        }

        private async Task PlayTextAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            _ttsCts?.Cancel();
            _ttsCts = new CancellationTokenSource();

            var token = _ttsCts.Token;

            try
            {
                var audioMp3 = await GetOrCreateAudioAsync(text, token);
                if (token.IsCancellationRequested) return;
                if (audioMp3.Length == 0)
                    throw new InvalidOperationException("TTS không trả về dữ liệu âm thanh.");

                BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested) return;

                    try
                    {
                        PlayMp3(audioMp3);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"MP3 playback failed, using Windows TTS: {ex.Message}");
                        PlayWithWindowsTts(text);
                    }
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine($"Audio generation/loading failed, using Windows TTS: {ex.Message}");
                if (token.IsCancellationRequested || IsDisposed || Disposing) return;

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!token.IsCancellationRequested)
                            PlayWithWindowsTts(text);
                    }));
                }
                catch (Exception fallbackEx)
                {
                    Debug.WriteLine($"Cannot start Windows TTS fallback: {fallbackEx.Message}");
                }
            }
        }

        private void PlayMp3(byte[] audioMp3)
        {
            StopMp3Playback();
            StopWindowsTts();

            _currentSoundStream = new MemoryStream(audioMp3, writable: false);
            _waveReader = new Mp3FileReader(_currentSoundStream);
            _waveOut = new WaveOutEvent();
            _waveOut.Init(_waveReader);
            _waveOut.Play();
        }

        private void PlayWithWindowsTts(string text)
        {
            try
            {
                StopMp3Playback();

                var languageCode = (_set?.LanguageCode ?? "").Trim();
                if (_systemTts == null ||
                    !string.Equals(_systemTtsLanguageCode, languageCode, StringComparison.OrdinalIgnoreCase))
                {
                    StopWindowsTts();
                    _systemTts = new SpeechSynthesizer();
                    _systemTtsLanguageCode = languageCode;
                    SelectInstalledVoice(_systemTts, languageCode);
                }

                _systemTts.SpeakAsyncCancelAll();
                _systemTts.SpeakAsync(text);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Windows TTS playback failed: {ex.Message}");
                PlayWithWebTts(text);
            }
        }

        private static void SelectInstalledVoice(SpeechSynthesizer synthesizer, string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode)) return;

            try
            {
                var normalized = languageCode.Trim();
                var separator = normalized.IndexOf('-');
                var language = separator > 0 ? normalized.Substring(0, separator) : normalized;
                var installedVoices = synthesizer.GetInstalledVoices()
                    .Where(item => item.Enabled)
                    .Select(item => item.VoiceInfo)
                    .ToList();
                var voice = installedVoices.FirstOrDefault(info =>
                        string.Equals(info.Culture.Name, normalized, StringComparison.OrdinalIgnoreCase))
                    ?? installedVoices.FirstOrDefault(info =>
                        string.Equals(info.Culture.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));

                if (voice != null)
                    synthesizer.SelectVoice(voice.Name);
            }
            catch (Exception ex)
            {
                // Some Windows installations expose only the default SAPI voice.
                // Keep that default voice instead of aborting audio playback.
                Debug.WriteLine($"Cannot enumerate installed TTS voices, using Windows default: {ex.Message}");
            }
        }

        private void StopMp3Playback()
        {
            try { _waveOut?.Stop(); } catch { }
            try { _waveOut?.Dispose(); } catch { }
            _waveOut = null;

            try { _waveReader?.Dispose(); } catch { }
            _waveReader = null;

            try { _currentSoundStream?.Dispose(); } catch { }
            _currentSoundStream = null;
        }

        private void StopWindowsTts()
        {
            try { _systemTts?.SpeakAsyncCancelAll(); } catch { }
            try { _systemTts?.Dispose(); } catch { }
            _systemTts = null;
            _systemTtsLanguageCode = "";
        }

        private void PlayWithWebTts(string text)
        {
            var textJson = JsonSerializer.Serialize(text);
            var languageJson = JsonSerializer.Serialize(_set?.LanguageCode ?? "");
            ExecuteScript($"window.playFlashcardTtsFallback?.({textJson}, {languageJson});");
        }

        private async Task HandleAutoPronounceFlipAsync()
        {
            if (!_autoPronounce) return;
            await PlayChineseTermAsync();
        }

        private async Task<byte[]> GetOrCreateAudioAsync(string text, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Array.Empty<byte>();

            var voice = EdgeTtsRunner.ResolveVoiceByLanguageCode(_set?.LanguageCode);
            var cacheKey = $"{voice}|{text}";

            if (_ttsCache.TryGetValue(cacheKey, out var cached))
                return cached;

            var mp3 = await CourseAudioService.GetOrCreateAudioAsync(_sourceSet ?? _set, text, token);
            _ttsCache[cacheKey] = mp3;
            return mp3;
        }
    }
}
