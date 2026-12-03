#nullable enable

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using TocflQuiz.Models.WebViews;
using TocflQuiz.Services;

namespace TocflQuiz.Forms
{
    public sealed partial class CardFormWeb
    {
        private void InitializeWebView()
        {
            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

            Controls.Add(_webView);
            _webView.BringToFront();
            InitializeAsync();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_RESTORE = 9;

        private bool _initStarted;

        private async void InitializeAsync()
        {
            if (_initStarted) return;
            _initStarted = true;

            try
            {
                string userData = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FlashCards",
                    "WebView2");
                System.IO.Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await _webView.EnsureCoreWebView2Async(env);

                WebViewAssetService.ConfigureLocalContent(_webView);

                _webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

                SupabaseSyncService.Instance.AuthStateChanged += OnAuthStateChanged;
                SupabaseSyncService.Instance.SyncStateChanged += OnSyncStateChanged;
                SupabaseSyncService.Instance.LiveMutationFailed += OnLiveMutationFailed;
                SupabaseSyncService.Instance.RemoteDataChanged += OnRemoteDataChanged;
                ServerLogService.OnLogAdded += OnServerLogAdded;

                WebViewAssetService.NavigateToPage(_webView, CardFormHomeViewPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Lỗi khởi tạo WebView2:\n{ex.Message}\n\nCần cài WebView2 Runtime từ Microsoft.",
                    "Lỗi",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var json = e.WebMessageAsJson;
                var msg = JsonSerializer.Deserialize<StringWebActionMessage>(json);
                if (msg == null) return;

                switch (msg.Action)
                {
                    case "ready":
                        _isWebReady = true;
                        SendTopicsToWeb();
                        SendCoursesToWeb();
                        SendAuthStatusToWeb();
                        ExecuteScript($"if(window.setNotifyState) window.setNotifyState({(_toastSettings.Enabled ? "true" : "false")});");
                        BeginPrewarmFeatureViews();
                        break;

                    case "getTopics":
                        SendTopicsToWeb();
                        break;

                    case "createTopic":
                        HandleCreateTopic(msg.Data);
                        break;

                    case "updateTopic":
                        HandleUpdateTopic(msg.Data);
                        break;

                    case "deleteTopic":
                        HandleDeleteTopic(msg.Data);
                        break;

                    case "pickTopicCoverImage":
                        HandlePickTopicCoverImage();
                        break;

                    case "selectCourse":
                        HandleSelectCourse(msg.Data);
                        break;

                    case "showFeature":
                        HandleShowFeature(msg.Data);
                        break;

                    case "searchCourses":
                        HandleSearchCourses(msg.Data);
                        break;

                    case "getDashboardStats":
                        SendDashboardStatsToWeb();
                        SendSrsManagerDataToWeb();
                        break;

                    case "getSrsManagerData":
                        SendSrsManagerDataToWeb();
                        break;

                    case "reviewDueTodayFlashcards":
                        ShowDueTodayFlashcards(msg.Data);
                        break;

                    case "reviewDueTodayQuiz":
                        ShowDueTodayQuiz(msg.Data);
                        break;

                    case "updateSrsCard":
                        HandleUpdateSrsCard(msg.Data);
                        break;

                    case "updateSrsCourse":
                        HandleUpdateSrsCourse(msg.Data);
                        break;

                    case "clearSrsCard":
                        HandleClearSrsCard(msg.Data);
                        break;

                    case "clearSrsCourse":
                        HandleClearSrsCourse(msg.Data);
                        break;

                    case "deleteSrsCard":
                        HandleDeleteSrsCard(msg.Data);
                        break;

                    case "startQuiz":
                        if (_selectedSet == null)
                        {
                            SendAlert("Bạn chưa chọn học phần.");
                            return;
                        }

                        ShowQuizWinForms();
                        break;

                    case "showDialogue":
                        ShowDialogueWinForms();
                        break;

                    case "createCourse":
                        {
                            string? topicId = null;
                            if (!string.IsNullOrWhiteSpace(msg.Data))
                            {
                                try
                                {
                                    using var doc = JsonDocument.Parse(msg.Data);
                                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("topicId", out var tIdProp))
                                    {
                                        topicId = tIdProp.GetString();
                                    }
                                }
                                catch { }
                            }
                            ShowCreateCourseWinForms(topicId);
                        }
                        break;

                    case "showNotifications":
                        HandleNotifications();
                        break;

                    case "toggleTheme":
                        HandleToggleTheme(msg.Data);
                        break;

                    case "getGeminiSettings":
                        SendGeminiSettingsToWeb();
                        break;

                    case "loadGeminiModels":
                        _ = LoadGeminiModelsToWebAsync(msg.Data);
                        break;

                    case "testGeminiModels":
                        _ = TestGeminiModelsToWebAsync(msg.Data);
                        break;
                    case "cancelGeminiModelTest":
                        _geminiModelTestCts?.Cancel();
                        break;

                    case "saveGeminiSettings":
                        HandleSaveGeminiSettings(msg.Data);
                        break;

                    case "getAuthStatus":
                        SendAuthStatusToWeb();
                        break;

                    case "submitAuthForm":
                        _ = HandleSubmitAuthFormAsync(msg.Data);
                        break;

                    case "verifySignupOtp":
                        _ = HandleVerifySignupOtpAsync(msg.Data);
                        break;

                    case "resendSignupOtp":
                        _ = HandleResendSignupOtpAsync(msg.Data);
                        break;

                    case "submitGoogleLogin":
                        SupabaseSyncService.Instance.StartGoogleLogin();
                        break;

                    case "triggerAccountSync":
                        _ = HandleTriggerAccountSyncAsync(mergeWithLocal: false);
                        break;

                    case "triggerAccountMerge":
                        _ = HandleTriggerAccountSyncAsync(mergeWithLocal: true);
                        break;

                    case "triggerSignOut":
                        _ = HandleTriggerSignOutAsync();
                        break;

                    case "getServerLogs":
                        SendServerLogsToWeb();
                        break;

                    case "clearServerLogs":
                        ServerLogService.Clear();
                        ExecuteScript("if(window.clearServerLogsDisplay) window.clearServerLogsDisplay();");
                        break;

                    case "openLogFile":
                        HandleOpenLogFile();
                        break;

                    case "exportDatasetBackup":
                        HandleExportDatasetBackup();
                        break;

                    case "importDatasetBackup":
                        HandleImportDatasetBackup();
                        break;

                    case "importDatasetFolder":
                        HandleImportDatasetFolder();
                        break;

                    case "openDatasetFolder":
                        HandleOpenDatasetFolder();
                        break;

                    case "shareDatasetBackup":
                        HandleShareDatasetBackup(msg.Data);
                        break;

                    case "getWritingOptions":
                        SendWritingOptionsToWeb();
                        break;

                    case "getLocalWritingLibrary":
                        SendLocalWritingLibrary();
                        break;

                    case "saveLocalWriting":
                        SaveLocalWriting(msg.Data);
                        break;

                    case "loadLocalWriting":
                        LoadLocalWriting(msg.Data);
                        break;

                    case "getSpeakingOptions":
                        SendSpeakingOptionsToWeb();
                        break;

                    case "generateSpeakingTurn":
                        _ = GenerateSpeakingTurnAsync(msg.Data);
                        break;
                    case "recognizeSpeakingAnswer":
                        _ = RecognizeSpeakingAnswerAsync(msg.Data);
                        break;
                    case "stopSpeakingAnswer":
                        _speakingRecognizer?.RecognizeAsyncStop();
                        break;
                    case "cancelSpeakingTurn":
                        CancelSpeakingTurn();
                        break;

                    case "generateSpeakingPractice":
                        if (!EnsureApiKeysOrPrompt(requireGemini: true, requirePixabay: false))
                            return;
                        _ = GenerateSpeakingPracticeAsync(msg.Data);
                        break;

                    case "synthesizeSpeakingLine":
                        _ = SynthesizeSpeakingLineAsync(msg.Data);
                        break;

                    case "prepareSpeakingAudio":
                        _ = PrepareSpeakingAudioAsync(msg.Data);
                        break;

                    case "cancelSpeakingAudio":
                        CancelSpeakingAudioPreparation();
                        break;

                    case "generateWritingPractice":
                        if (!EnsureApiKeysOrPrompt(requireGemini: true, requirePixabay: false))
                            return;
                        _ = GenerateWritingPracticeAsync(msg.Data);
                        break;

                    case "synthesizeWritingDictation":
                        _ = SynthesizeWritingDictationAsync(msg.Data);
                        break;

                    case "hintWritingPractice":
                        if (!EnsureApiKeysOrPrompt(requireGemini: true, requirePixabay: false))
                            return;
                        _ = GenerateWritingHintAsync(msg.Data);
                        break;

                    case "gradeWritingPractice":
                        if (!EnsureApiKeysOrPrompt(requireGemini: true, requirePixabay: false))
                            return;
                        _ = GradeWritingPracticeAsync(msg.Data);
                        break;

                    case "backToHome":
                        BackToWebHome();
                        break;

                    case "deleteCourse":
                        HandleDeleteCourse(msg.Data);
                        break;

                    case "updateCourse":
                        _ = HandleUpdateCourseAsync(msg.Data);
                        break;

                    case "pickCourseCoverImage":
                        HandlePickCourseCoverImage();
                        break;

                    case "refreshSelectedCourseCover":
                        RefreshSelectedCourseCoverIfNeeded();
                        break;

                    case "openExternalUrl":
                        HandleOpenExternalUrl(msg.Data);
                        break;

                    case "toggleFullScreen":
                        ToggleFullScreen();
                        break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WebMessage error: {ex.Message}");
            }
        }

        private void ExecuteScript(string script)
        {
            if (!_isWebReady) return;
            if (_webView?.CoreWebView2 == null) return;

            try { _webView.CoreWebView2.ExecuteScriptAsync(script); }
            catch { }
        }

        private void SendAlert(string message)
        {
            var escaped = WebViewAssetService.EscapeJavaScriptString(message);
            ExecuteScript($"if(window.__unifiedToast){{window.__unifiedToast('{escaped}','warn');}}else if(window.showToast){{window.showToast('{escaped}','warn');}}else{{alert('{escaped}');}}");
        }

        private bool EnsureApiKeysOrPrompt(bool requireGemini, bool requirePixabay)
        {
            var missingGemini = requireGemini && !SettingsService.HasGeminiApiKey();
            var missingPixabay = requirePixabay && !SettingsService.HasPixabayApiKey();
            if (!missingGemini && !missingPixabay)
                return true;

            PromptForApiKeysFromFeature();
            return false;
        }

        public void PromptForApiKeysFromFeature()
        {
            try
            {
                var result = MessageBox.Show(
                    "Hiện tại chưa có key Gemini hoặc Pixabay, hoặc key không chính xác.\n\nBạn có muốn mở cài đặt API để lấy/dán key không?",
                    "Cần API key",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question);

                if (result != DialogResult.OK)
                    return;

                BackToWebHome();
                BeginInvoke(new Action(() =>
                {
                    ExecuteScript("if(window.openAppSettings) window.openAppSettings();");
                }));
            }
            catch { }
        }

        private void SendGeminiSettingsToWeb()
        {
            var settings = SettingsService.GetGeminiSettings();
            var pixabay = SettingsService.GetPixabaySettings();
            var json = JsonSerializer.Serialize(new
            {
                apiKey = settings.ApiKey ?? "",
                model = string.IsNullOrWhiteSpace(settings.Model)
                    ? SettingsService.DefaultGeminiModel
                    : settings.Model,
                pixabayApiKey = pixabay.ApiKey ?? ""
            });

            ExecuteScript($"if(window.applyGeminiSettings) window.applyGeminiSettings({json});");
        }

        private async System.Threading.Tasks.Task LoadGeminiModelsToWebAsync(string data)
        {
            string requestId = "";
            object response;
            try
            {
                using var document = JsonDocument.Parse(data);
                requestId = document.RootElement.GetProperty("requestId").GetString() ?? "";
                var key = document.RootElement.GetProperty("apiKey").GetString() ?? "";
                var models = await GeminiService.ListModelsAsync(key);
                response = new { requestId, models, error = "" };
            }
            catch (OperationCanceledException)
            {
                response = new { requestId, error = "Tải model quá thời gian. Hãy thử lại." };
            }
            catch (InvalidOperationException error)
            {
                response = new { requestId, error = error.Message };
            }
            catch
            {
                response = new { requestId, error = "Không tải được danh sách model. Kiểm tra kết nối và thử lại." };
            }
            var json = JsonSerializer.Serialize(response);
            ExecuteScript($"if(window.applyGeminiModels) window.applyGeminiModels({json});");
        }

        private System.Threading.CancellationTokenSource? _geminiModelTestCts;

        private async System.Threading.Tasks.Task TestGeminiModelsToWebAsync(string data)
        {
            _geminiModelTestCts?.Cancel();
            using var cts = new System.Threading.CancellationTokenSource();
            _geminiModelTestCts = cts;
            string requestId = "";
            void Post(object result)
            {
                if (IsDisposed || Disposing) return;
                var json = JsonSerializer.Serialize(result);
                ExecuteScript($"if(window.applyGeminiModelTest) window.applyGeminiModelTest({json});");
            }
            try
            {
                using var document = JsonDocument.Parse(data);
                requestId = document.RootElement.GetProperty("requestId").GetString() ?? "";
                var key = document.RootElement.GetProperty("apiKey").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Nhập API key trước khi test.");
                var selected = document.RootElement.GetProperty("selected").GetString();
                var models = (await GeminiService.ListModelsAsync(key, cts.Token)).OrderBy(model => model == selected ? 0 : 1).ToList();
                var completed = 0;
                foreach (var model in models)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    Post(new { requestId, model, status = "Đang thử…", completed, total = models.Count, done = false });
                    var status = await GeminiService.ProbeModelAsync(key, model, cts.Token);
                    completed++;
                    Post(new { requestId, model, status, completed, total = models.Count, done = false });
                    if (status.StartsWith("401")) break;
                    await System.Threading.Tasks.Task.Delay(500, cts.Token);
                }
                Post(new { requestId, done = true });
            }
            catch (OperationCanceledException) { Post(new { requestId, done = true, error = "Đã dừng kiểm tra." }); }
            catch { Post(new { requestId, done = true, error = "Không kiểm tra được model. Kiểm tra API key và kết nối rồi thử lại." }); }
            finally { if (ReferenceEquals(_geminiModelTestCts, cts)) _geminiModelTestCts = null; }
        }

        private void HandleSaveGeminiSettings(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                var apiKey = root.TryGetProperty("apiKey", out var keyProp) ? keyProp.GetString() : "";
                var model = root.TryGetProperty("model", out var modelProp) ? modelProp.GetString() : "";
                var pixabayApiKey = root.TryGetProperty("pixabayApiKey", out var pixabayKeyProp) ? pixabayKeyProp.GetString() : "";
                SettingsService.SaveGeminiSettings(apiKey, model, pixabayApiKey);
            }
            catch { }
        }

        private void HandleOpenExternalUrl(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var url = doc.RootElement.TryGetProperty("url", out var prop) ? prop.GetString() : "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private void HandleOpenLogFile()
        {
            try
            {
                var logPath = ServerLogService.LogFilePath;
                if (!File.Exists(logPath))
                {
                    ServerLogService.Log("Khởi tạo file log giao tiếp Server.");
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = logPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không thể mở file log: {ex.Message}", "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void HandleExportDatasetBackup()
        {
            var result = DatasetBackupService.ExportDataset();
            SendDatasetBackupResultToWeb("export", result);
        }

        private void HandleImportDatasetBackup()
        {
            try
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Chon file Dataset.zip",
                    Filter = "Dataset backup (*.zip)|*.zip|All files (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    SendDatasetBackupResultToWeb("import", new DatasetBackupResult
                    {
                        Success = false,
                        Message = "Da huy import dataset."
                    });
                    return;
                }

                var result = DatasetBackupService.ImportDataset(dialog.FileName);
                RefreshCoursesAfterDatasetImport(result);

                SendDatasetBackupResultToWeb("import", result);
            }
            catch (Exception ex)
            {
                SendDatasetBackupResultToWeb("import", new DatasetBackupResult
                {
                    Success = false,
                    Message = "Khong import duoc dataset: " + ex.Message
                });
            }
        }

        private void HandleImportDatasetFolder()
        {
            try
            {
                using var dialog = new FolderBrowserDialog
                {
                    Description = "Chon thu muc Dataset can import",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = false
                };

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    SendDatasetBackupResultToWeb("import", new DatasetBackupResult
                    {
                        Success = false,
                        Message = "Da huy import dataset."
                    });
                    return;
                }

                var result = DatasetBackupService.ImportDatasetFolder(dialog.SelectedPath);
                RefreshCoursesAfterDatasetImport(result);
                SendDatasetBackupResultToWeb("import", result);
            }
            catch (Exception ex)
            {
                SendDatasetBackupResultToWeb("import", new DatasetBackupResult
                {
                    Success = false,
                    Message = "Khong import duoc dataset: " + ex.Message
                });
            }
        }

        private void RefreshCoursesAfterDatasetImport(DatasetBackupResult result)
        {
            if (!result.Success)
                return;

            DatasetBackupService.NormalizeDialogueFolders();
            DatasetBackupService.EnsureUniqueCourseTitles();
            LoadAllSets();
            if (_selectedSet != null)
            {
                _selectedSet = _allSets.Find(s =>
                    string.Equals(s.Id, _selectedSet.Id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s.FolderName, _selectedSet.FolderName, StringComparison.OrdinalIgnoreCase));
                _toastScheduler?.NotifySelectedSetChanged();
            }

            SendTopicsToWeb();
            SendCoursesToWeb();
            SendDashboardStatsToWeb();
        }

        private void SendDatasetBackupResultToWeb(string operation, DatasetBackupResult result)
        {
            var payload = JsonSerializer.Serialize(new
            {
                operation,
                success = result.Success,
                message = result.Message,
                filePath = result.FilePath,
                folderPath = result.FolderPath
            });

            ExecuteScript($"if(window.applyDatasetBackupResult) window.applyDatasetBackupResult({payload});");
        }

        private void HandleShareDatasetBackup(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                var platform = root.TryGetProperty("platform", out var platformProp)
                    ? platformProp.GetString() ?? ""
                    : "";
                var filePath = root.TryGetProperty("filePath", out var fileProp)
                    ? fileProp.GetString() ?? ""
                    : "";

                if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                    Clipboard.SetText(filePath);

                OpenFileInExplorer(filePath);
            }
            catch { }
        }

        private void HandleOpenDatasetFolder()
        {
            try
            {
                var folder = CardSetStorage.EnsureDir();
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private static void OpenFileInExplorer(string filePath)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{filePath}\"",
                        UseShellExecute = true
                    });
                    return;
                }

                var folder = DatasetBackupService.BackupFolderPath;
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private void OnAuthStateChanged(string? email)
        {
            if (InvokeRequired)
            {
                Invoke(new Action(() => OnAuthStateChanged(email)));
                return;
            }
            if (email != null)
            {
                if (this.WindowState == FormWindowState.Minimized)
                {
                    ShowWindow(this.Handle, SW_RESTORE);
                }
                this.TopMost = true;
                this.TopMost = false;
                SetForegroundWindow(this.Handle);
                this.Activate();
                this.Focus();
                this.BringToFront();
            }
            if (_cfg != null) _cfg.DatasetRoot = SettingsService.Load().DatasetRoot;
            OnRemoteDataChanged();
            SendAuthStatusToWeb();
        }

        private void OnSyncStateChanged(bool isSyncing)
        {
            if (InvokeRequired)
            {
                Invoke(new Action(() => OnSyncStateChanged(isSyncing)));
                return;
            }
            SendAuthStatusToWeb();
        }

        private void OnRemoteDataChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(OnRemoteDataChanged));
                return;
            }

            LoadAllSets();
            SendTopicsToWeb();
            SendCoursesToWeb();
            SendDashboardStatsToWeb();
            SendSrsManagerDataToWeb();

            if (_currentWinView == _flashcardsView && _flashcardsView != null)
            {
                _flashcardsView.RefreshActiveSetIfNeeded();
            }
        }

        private void UnregisterAuthEvents()
        {
            SupabaseSyncService.Instance.AuthStateChanged -= OnAuthStateChanged;
            SupabaseSyncService.Instance.SyncStateChanged -= OnSyncStateChanged;
            SupabaseSyncService.Instance.LiveMutationFailed -= OnLiveMutationFailed;
            SupabaseSyncService.Instance.RemoteDataChanged -= OnRemoteDataChanged;
            ServerLogService.OnLogAdded -= OnServerLogAdded;
        }

        private void OnServerLogAdded(string logLine)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => OnServerLogAdded(logLine)));
                return;
            }
            var json = JsonSerializer.Serialize(logLine);
            ExecuteScript($"if(window.handleIncomingServerLog) window.handleIncomingServerLog({json});");
        }

        private void SendServerLogsToWeb()
        {
            List<string> logsCopy;
            lock (ServerLogService.Logs)
            {
                logsCopy = new List<string>(ServerLogService.Logs);
            }
            var json = JsonSerializer.Serialize(logsCopy);
            ExecuteScript($"if(window.loadServerLogs) window.loadServerLogs({json});");
        }

        private string _lastSyncFailureMessage = "";
        private DateTime _lastSyncFailureAtUtc;

        private void OnLiveMutationFailed(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => OnLiveMutationFailed(message)));
                return;
            }
            if (message == _lastSyncFailureMessage && DateTime.UtcNow - _lastSyncFailureAtUtc < TimeSpan.FromMinutes(1)) return;
            _lastSyncFailureMessage = message;
            _lastSyncFailureAtUtc = DateTime.UtcNow;
            SendAlert($"Không cập nhật được thay đổi lên server: {message}");
        }

        private void SendAuthStatusToWeb()
        {
            var syncService = SupabaseSyncService.Instance;
            var payload = JsonSerializer.Serialize(new
            {
                isLoggedIn = syncService.IsLoggedIn,
                email = syncService.CurrentUserEmail,
                displayName = syncService.CurrentUserDisplayName,
                avatarUrl = syncService.CurrentUserAvatarUrl,
                isSyncing = syncService.IsSyncing
            });
            ExecuteScript($"if(window.updateAuthDisplay) window.updateAuthDisplay({payload});");
        }

        private async Task HandleSubmitAuthFormAsync(string? dataJson)
        {
            if (string.IsNullOrWhiteSpace(dataJson)) return;
            try
            {
                using var doc = JsonDocument.Parse(dataJson);
                var root = doc.RootElement;
                var email = root.GetProperty("email").GetString() ?? "";
                var password = root.GetProperty("password").GetString() ?? "";
                var isSignUp = root.GetProperty("isSignUp").GetBoolean();

                string? error;
                if (isSignUp)
                {
                    error = await SupabaseSyncService.Instance.SignUpAsync(email, password);
                    if (error == null)
                    {
                        var emailJson = JsonSerializer.Serialize(email);
                        ExecuteScript($"if(window.showSignupOtp) window.showSignupOtp({emailJson});");
                        ExecuteScript("if(window.setAuthError) window.setAuthError('Đăng ký thành công! Hãy kiểm tra hộp thư email của bạn để xác thực.');");
                        return;
                    }
                }
                else
                {
                    error = await SupabaseSyncService.Instance.SignInAsync(email, password);
                }

                if (error != null)
                {
                    ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(error)});");
                }
                else
                {
                    ExecuteScript("closeAuthModal();");
                    SendAuthStatusToWeb();
                }
            }
            catch (Exception ex)
            {
                ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(ex.Message)});");
            }
        }

        private async Task HandleVerifySignupOtpAsync(string? dataJson)
        {
            if (string.IsNullOrWhiteSpace(dataJson)) return;
            try
            {
                using var doc = JsonDocument.Parse(dataJson);
                var root = doc.RootElement;
                var email = root.TryGetProperty("email", out var emailProp) ? emailProp.GetString() ?? "" : "";
                var token = root.TryGetProperty("token", out var tokenProp) ? tokenProp.GetString() ?? "" : "";
                var error = await SupabaseSyncService.Instance.VerifySignUpOtpAsync(email, token);

                if (error != null)
                {
                    ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(error)});");
                    return;
                }

                ExecuteScript("closeAuthModal();");
                SendAuthStatusToWeb();
            }
            catch (Exception ex)
            {
                ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(ex.Message)});");
            }
        }

        private async Task HandleResendSignupOtpAsync(string? dataJson)
        {
            if (string.IsNullOrWhiteSpace(dataJson)) return;
            try
            {
                using var doc = JsonDocument.Parse(dataJson);
                var email = doc.RootElement.TryGetProperty("email", out var emailProp)
                    ? emailProp.GetString() ?? ""
                    : "";
                var error = await SupabaseSyncService.Instance.ResendSignUpOtpAsync(email);
                var message = error ?? "Đã gửi lại mã xác nhận. Hãy kiểm tra hộp thư và Spam.";
                ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(message)});");
            }
            catch (Exception ex)
            {
                ExecuteScript($"if(window.setAuthError) window.setAuthError({JsonSerializer.Serialize(ex.Message)});");
            }
        }

        private async Task HandleTriggerAccountSyncAsync(bool mergeWithLocal)
        {
            try
            {
                var syncingPayload = JsonSerializer.Serialize(new
                {
                    isLoggedIn = SupabaseSyncService.Instance.IsLoggedIn,
                    email = SupabaseSyncService.Instance.CurrentUserEmail,
                    displayName = SupabaseSyncService.Instance.CurrentUserDisplayName,
                    avatarUrl = SupabaseSyncService.Instance.CurrentUserAvatarUrl,
                    isSyncing = true,
                    status = "syncing",
                    message = "Đang nhận dữ liệu server và cập nhật cache tài khoản..."
                });
                ExecuteScript($"if(window.updateAuthDisplay) window.updateAuthDisplay({syncingPayload});");

                var result = await SupabaseSyncService.Instance.PullRemoteDataAsync(mergeWithLocal);
                
                if (result.HasError)
                {
                    var errorPayload = JsonSerializer.Serialize(new
                    {
                        isLoggedIn = SupabaseSyncService.Instance.IsLoggedIn,
                        email = SupabaseSyncService.Instance.CurrentUserEmail,
                        displayName = SupabaseSyncService.Instance.CurrentUserDisplayName,
                        avatarUrl = SupabaseSyncService.Instance.CurrentUserAvatarUrl,
                        isSyncing = false,
                        syncSucceeded = false,
                        syncMessage = result.Error,
                        syncDetails = result.DetailedLog
                    });
                    ExecuteScript($"if(window.updateAuthDisplay) window.updateAuthDisplay({errorPayload});");
                }
                else
                {
                    var successPayload = JsonSerializer.Serialize(new
                    {
                        isLoggedIn = SupabaseSyncService.Instance.IsLoggedIn,
                        email = SupabaseSyncService.Instance.CurrentUserEmail,
                        displayName = SupabaseSyncService.Instance.CurrentUserDisplayName,
                        avatarUrl = SupabaseSyncService.Instance.CurrentUserAvatarUrl,
                        isSyncing = false,
                        syncSucceeded = true,
                        syncMessage = result.DownloadSummary,
                        syncDetails = result.DetailedLog
                    });
                    ExecuteScript($"if(window.updateAuthDisplay) window.updateAuthDisplay({successPayload});");

                    LoadAllSets();
                    SendTopicsToWeb();
                    SendCoursesToWeb();
                    SendDashboardStatsToWeb();
                    SendSrsManagerDataToWeb();
                }
            }
            catch (Exception ex)
            {
                var errorPayload = JsonSerializer.Serialize(new
                {
                    isLoggedIn = SupabaseSyncService.Instance.IsLoggedIn,
                    email = SupabaseSyncService.Instance.CurrentUserEmail,
                    displayName = SupabaseSyncService.Instance.CurrentUserDisplayName,
                    avatarUrl = SupabaseSyncService.Instance.CurrentUserAvatarUrl,
                    isSyncing = false,
                    syncSucceeded = false,
                    syncMessage = ex.Message
                });
                ExecuteScript($"if(window.updateAuthDisplay) window.updateAuthDisplay({errorPayload});");
            }
        }

        private async Task HandleTriggerSignOutAsync()
        {
            await SupabaseSyncService.Instance.SignOutAsync();
            LoadAllSets();
            SendTopicsToWeb();
            SendCoursesToWeb();
            SendDashboardStatsToWeb();
            SendSrsManagerDataToWeb();
            SendAuthStatusToWeb();
        }
    }
}
