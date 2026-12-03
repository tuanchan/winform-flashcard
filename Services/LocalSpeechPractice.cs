using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using NAudio.Wave;

namespace TocflQuiz.Services;

// One recorder per WebView; closing/navigating cancels only its own work.
internal sealed class LocalSpeechPractice : IDisposable
{
    private readonly WebView2 view;
    private WaveInEvent? recorder;
    private MemoryStream? audio;
    private WaveFileWriter? writer;
    private TaskCompletionSource<bool>? stopped;
    private CancellationTokenSource? session;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object audioLock = new();
    private bool disposed;
    private string requestId = "";
    private static string Python => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashCardsSpeech/venv/Scripts/python.exe"))
            ? "FlashCardsSpeech/venv/Scripts/python.exe" : "ToeicSpeech/venv/Scripts/python.exe");

    public static void Attach(WebView2 view)
    {
        var practice = new LocalSpeechPractice(view);
        view.CoreWebView2.WebMessageReceived += practice.Message;
        view.CoreWebView2.NavigationStarting += (_, _) => practice.Cancel();
        view.Disposed += (_, _) => practice.Dispose();
        view.CoreWebView2.NavigationCompleted += async (_, _) =>
        {
            if (view.IsDisposed || !WebViewAssetService.IsLocalContentUri(view.Source?.ToString())) return;
            await view.CoreWebView2.ExecuteScriptAsync("(()=>{if(document.getElementById('local-speech-script'))return;const s=document.createElement('script');s.id='local-speech-script';s.src='https://app/Webviews/src/local-speech.js';document.head.appendChild(s)})()");
        };
    }

    private LocalSpeechPractice(WebView2 view) { this.view = view; }

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!WebViewAssetService.IsLocalContentUri(e.Source)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
        if (!doc.RootElement.TryGetProperty("action", out var action) || action.GetString() != "localSpeech") return;
        var data = doc.RootElement.GetProperty("data");
        using var payload = JsonDocument.Parse(data.GetString() ?? "{}");
        var p = payload.RootElement;
        var command = p.GetProperty("command").GetString();
        if (command == "cancel") { Cancel(); return; }
        await gate.WaitAsync();
        if (disposed) { gate.Release(); return; }
        var id = p.GetProperty("id").GetString() ?? "";
        try
        {
            if (command == "inputs")
            {
                var inputs = Enumerable.Range(0, WaveIn.DeviceCount).Select(i => new { id = i, label = WaveIn.GetCapabilities(i).ProductName }).ToArray();
                Send(id, "inputs", new { inputs });
            }
            else if (command == "start")
            {
                Cancel();
                requestId = id;
                session = new CancellationTokenSource();
                var language = p.GetProperty("language").GetString()!.ToLowerInvariant().Replace('_', '-').Split('-')[0];
                if (!new[] { "en", "de", "ja", "zh", "ko" }.Contains(language))
                    throw new InvalidOperationException("Pronunciada hỗ trợ tiếng Anh, Đức, Nhật, Trung và Hàn.");
                if (!File.Exists(Python) || (language != "en" && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashCardsSpeech/ready"))))
                    throw new InvalidOperationException("Chạy setup_speech.bat của FlashCards để cài bộ chấm Pronunciada.");
                var device = p.GetProperty("device").GetInt32();
                if (WaveIn.DeviceCount == 0) throw new InvalidOperationException("Không tìm thấy microphone.");
                recorder = new WaveInEvent { DeviceNumber = device >= 0 && device < WaveIn.DeviceCount ? device : -1, WaveFormat = new WaveFormat(16000, 16, 1) };
                audio = new MemoryStream();
                writer = new WaveFileWriter(audio, recorder.WaveFormat);
                stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var completion = stopped;
                recorder.DataAvailable += (_, args) =>
                {
                    lock (audioLock)
                    {
                        if (writer == null) return;
                        var count = (int)Math.Min(args.BytesRecorded, Math.Max(0, 959936 - writer.Length));
                        writer.Write(args.Buffer, 0, count);
                    }
                };
                recorder.RecordingStopped += (_, args) => { if (args.Exception != null) completion.TrySetException(args.Exception); else completion.TrySetResult(true); };
                recorder.StartRecording();
                Send(id, "recording", new { });
                _ = LimitRecordingAsync(session.Token, id);
            }
            else if (command == "assess")
            {
                if (session == null || recorder == null || requestId != id) return;
                var token = session.Token;
                recorder.StopRecording();
                await stopped!.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                writer!.Flush();
                // Disposing finalizes the RIFF header before reading the WAV.
                writer.Dispose(); writer = null;
                var bytes = audio!.ToArray();
                recorder.Dispose(); recorder = null;
                if (bytes.Length < 3244 || bytes.Length > 960044) throw new InvalidOperationException("Bản ghi cần dài hơn 0,1 giây và không quá 30 giây.");
                var text = p.GetProperty("text").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(text) || text.Length > 1500) throw new InvalidOperationException("Chọn đoạn văn từ 1 đến 1500 ký tự.");
                Send(id, "busy", new { });
                var start = new ProcessStartInfo(Python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                start.ArgumentList.Add("-X"); start.ArgumentList.Add("utf8");
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Speech", "speech-score.py"));
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Không mở được bộ chấm.");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                using var registration = timeout.Token.Register(() => { try { process.Kill(true); } catch { } });
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { text, audio = Convert.ToBase64String(bytes), language = p.GetProperty("language").GetString() }));
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                await errors;
                if (process.ExitCode != 0) throw new InvalidOperationException("Bộ chấm chưa hoàn tất. Kiểm tra cài đặt và mạng tải model lần đầu.");
                using var result = JsonDocument.Parse(await output);
                token.ThrowIfCancellationRequested();
                Send(id, "score", result.RootElement.Clone());
            }
        }
        catch (OperationCanceledException) { if (session?.IsCancellationRequested == false) Send(id, "error", new { message = "Bộ chấm quá thời gian. Hãy thử đoạn ngắn hơn." }); }
        catch (Exception error) { Send(id, "error", new { message = error.Message }); Cancel(); }
        finally { gate.Release(); }
    }

    private async Task LimitRecordingAsync(CancellationToken token, string id)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), token); if (recorder != null && requestId == id) { recorder.StopRecording(); Send(id, "limit", new { }); } }
        catch (OperationCanceledException) { }
    }

    private void Send(string id, string kind, object data)
    {
        if (!disposed && !view.IsDisposed && view.CoreWebView2 != null)
            view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { action = "localSpeech", id, kind, data }));
    }
    private void Cancel()
    {
        session?.Cancel(); session?.Dispose(); session = null;
        // WaveInEvent.Dispose stops callbacks before disposing their writer.
        recorder?.Dispose(); recorder = null;
        lock (audioLock) { writer?.Dispose(); writer = null; }
        audio?.Dispose(); audio = null;
    }
    public void Dispose() { disposed = true; Cancel(); }
}
