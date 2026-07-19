#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public sealed class SyncResult
    {
        public int Pushed { get; set; }
        public int Pulled { get; set; }
        public int PulledCourses { get; set; }
        public int PulledCards { get; set; }
        public int AddedTopics { get; set; }
        public int UpdatedTopics { get; set; }
        public int AddedCourses { get; set; }
        public int UpdatedCourses { get; set; }
        public int AddedCards { get; set; }
        public int UpdatedCards { get; set; }
        public int RemoteTopics { get; set; }
        public int RemoteCourses { get; set; }
        public int RemoteCards { get; set; }
        public int RemoteReviewStates { get; set; }
        public int LocalTopics { get; set; }
        public int LocalCourses { get; set; }
        public int LocalCards { get; set; }
        public List<string> LogDetails { get; } = new();
        public string? Error { get; set; }
        public bool HasError => Error != null;
        public string DownloadSummary =>
            $"Server: {RemoteTopics} chủ đề • {RemoteCourses} học phần • {RemoteCards} thẻ\n" +
            $"Trên máy: {LocalTopics} chủ đề • {LocalCourses} học phần • {LocalCards} thẻ\n" +
            $"Tải mới: {AddedCourses} học phần • {AddedCards} thẻ; cập nhật: {UpdatedCourses} học phần • {UpdatedCards} thẻ";
        public string DetailedLog => string.Join(Environment.NewLine, LogDetails);
    }

    public sealed partial class SupabaseSyncService
    {
        private static readonly Lazy<SupabaseSyncService> LazyInstance = new(() => new SupabaseSyncService());
        public static SupabaseSyncService Instance => LazyInstance.Value;

        private const string SupabaseUrl = "https://ikmiqdviqgormlzxwfbk.supabase.co";
        private const string AnonKey = "sb_publishable_GlisQgO2oTCwSegzymweFg_YemKTyIr";
        private const int SyncPageSize = 1000;
        private static readonly HttpClient HttpClient = new();

        // TcpListener avoids the Windows URL ACL required by HttpListener on
        // some freshly installed machines.
        private TcpListener? _oauthCallbackListener;
        private string? _codeVerifier;
        private bool _isSyncing;
        private int _remoteApplyDepth;
        private int _liveMutationDepth;
        private DateTime _lastLiveMutationFinishedUtc = DateTime.MinValue;
        private readonly SemaphoreSlim _mutationGate = new(1, 1);
        private readonly object _deferredMutationLock = new();
        private readonly Dictionary<string, DeferredCourseMutation> _deferredCourseMutations = new(StringComparer.Ordinal);

        private bool _isApplyingRemoteChanges;
        public bool IsApplyingRemoteChanges
        {
            get => _isApplyingRemoteChanges;
            set => _isApplyingRemoteChanges = value;
        }

        private bool IsApplyingRemote => Volatile.Read(ref _remoteApplyDepth) > 0 || _isApplyingRemoteChanges;

        private sealed class DeferredCourseMutation
        {
            public CardSet Course { get; set; } = null!;
            public int Depth { get; set; }
            public bool HasChanges { get; set; }
        }
        public event Action<bool>? SyncStateChanged;
        public event Action<string?>? AuthStateChanged;
        public event Action<string>? LiveMutationFailed;
        public event Action? RemoteDataChanged;
        public bool IsSyncing
        {
            get => _isSyncing;
            private set
            {
                if (_isSyncing != value)
                {
                    _isSyncing = value;
                    SyncStateChanged?.Invoke(_isSyncing);
                }
            }
        }

        public bool IsLoggedIn
        {
            get
            {
                var settings = SettingsService.Load();
                return !string.IsNullOrWhiteSpace(settings.Auth?.AccessToken);
            }
        }

        public string CurrentUserEmail
        {
            get
            {
                var settings = SettingsService.Load();
                return settings.Auth?.UserEmail ?? "";
            }
        }

        public string CurrentUserDisplayName
        {
            get
            {
                var settings = SettingsService.Load();
                return settings.Auth?.UserDisplayName ?? "";
            }
        }

        public string CurrentUserAvatarUrl
        {
            get
            {
                var settings = SettingsService.Load();
                return settings.Auth?.UserAvatarUrl ?? "";
            }
        }

        private SupabaseSyncService()
        {
            HttpClient.DefaultRequestHeaders.Add("apikey", AnonKey);
        }

        private static DateTime? GetTokenExpiration(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            var parts = token.Split('.');
            if (parts.Length < 2) return null;
            try
            {
                var payload = parts[1];
                payload = payload.Replace('-', '+').Replace('_', '/');
                switch (payload.Length % 4)
                {
                    case 2: payload += "=="; break;
                    case 3: payload += "="; break;
                }
                var bytes = Convert.FromBase64String(payload);
                var json = Encoding.UTF8.GetString(bytes);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("exp", out var expProp))
                {
                    long expSeconds = expProp.GetInt64();
                    return DateTimeOffset.FromUnixTimeSeconds(expSeconds).UtcDateTime;
                }
            }
            catch { }
            return null;
        }

        private async Task EnsureValidTokenAsync()
        {
            var settings = SettingsService.Load();
            var auth = settings.Auth;
            if (auth == null || string.IsNullOrWhiteSpace(auth.RefreshToken))
                return;

            if (!string.IsNullOrWhiteSpace(auth.AccessToken))
            {
                var exp = GetTokenExpiration(auth.AccessToken);
                if (exp.HasValue && exp.Value > DateTime.UtcNow.AddMinutes(5))
                {
                    return; // Token is still valid for at least 5 minutes
                }
            }

            try
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"{SupabaseUrl}/auth/v1/token?grant_type=refresh_token");
                var body = JsonSerializer.Serialize(new { refresh_token = auth.RefreshToken });
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");

                ServerLogService.Log("HTTP Request: POST /auth/v1/token?grant_type=refresh_token");
                var response = await HttpClient.SendAsync(request);
                ServerLogService.Log($"HTTP Response: POST /auth/v1/token?grant_type=refresh_token => {(int)response.StatusCode} {response.StatusCode}");
                if (response.IsSuccessStatusCode)
                {
                    var responseJson = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(responseJson);
                    var root = doc.RootElement;

                    auth.AccessToken = root.GetProperty("access_token").GetString() ?? "";
                    auth.RefreshToken = root.GetProperty("refresh_token").GetString() ?? "";
                    
                    if (root.TryGetProperty("user", out var userProp))
                    {
                        auth.UserId = userProp.GetProperty("id").GetString() ?? "";
                        auth.UserEmail = userProp.GetProperty("email").GetString() ?? "";
                        if (userProp.TryGetProperty("user_metadata", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
                        {
                            auth.UserDisplayName = metaProp.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "";
                            auth.UserAvatarUrl = metaProp.TryGetProperty("avatar_url", out var av) ? av.GetString() ?? "" : "";
                        }
                    }

                    SettingsService.Save(settings);
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Token refresh LỖI: {ex.Message}");
                Debug.WriteLine($"Token refresh failed: {ex.Message}");
            }
        }

        private async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string path, string? bodyJson = null, string? prefer = null)
        {
            ServerLogService.Log($"HTTP Request: {method} {path}");
            await EnsureValidTokenAsync();
            var settings = SettingsService.Load();
            var auth = settings.Auth;

            var request = new HttpRequestMessage(method, $"{SupabaseUrl}{path}");
            string token = (auth != null && !string.IsNullOrWhiteSpace(auth.AccessToken)) ? auth.AccessToken : AnonKey;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            if (!string.IsNullOrWhiteSpace(bodyJson))
            {
                request.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            }

            if (!string.IsNullOrWhiteSpace(prefer))
            {
                request.Headers.Add("Prefer", prefer);
            }

            var response = await HttpClient.SendAsync(request);
            ServerLogService.Log($"HTTP Response: {method} {path} => {(int)response.StatusCode} {response.StatusCode}");
            return response;
        }

        private async Task<List<Dictionary<string, object>>> FetchAllRowsAsync(
            string path,
            string label,
            SyncResult result)
        {
            var allRows = new List<Dictionary<string, object>>();
            var offset = 0;
            var page = 1;

            while (true)
            {
                var separator = path.Contains('?') ? "&" : "?";
                var pagePath = $"{path}{separator}order=id.asc&limit={SyncPageSize}&offset={offset}";
                using var response = await SendRequestAsync(HttpMethod.Get, pagePath);
                var content = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = content.Length > 500 ? content.Substring(0, 500) + "..." : content;
                    throw new Exception($"Lỗi tải {label} từ máy chủ ({(int)response.StatusCode}): {errorBody}");
                }

                var rows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
                allRows.AddRange(rows);
                LogSyncDetail(result, $"Tải {label}: trang {page} có {rows.Count} bản ghi (tổng {allRows.Count}).");

                if (rows.Count < SyncPageSize)
                    break;

                offset += rows.Count;
                page++;
            }

            return allRows;
        }

        public async Task<string?> SignUpAsync(string email, string password)
        {
            try
            {
                ServerLogService.Log($"Auth: Đăng ký email {email}...");
                var body = JsonSerializer.Serialize(new { email, password });
                var response = await SendRequestAsync(HttpMethod.Post, "/auth/v1/signup", body);
                
                var content = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(content);
                    var errMsg = doc.RootElement.TryGetProperty("msg", out var msgProp) ? msgProp.GetString() : content;
                    ServerLogService.Log($"Auth: Đăng ký LỖI => {errMsg}");
                    return errMsg;
                }

                ServerLogService.Log("Auth: Đăng ký thành công. Đang chờ xác thực OTP.");
                return null;
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Auth: Đăng ký LỖI => {ex.Message}");
                return ex.Message;
            }
        }

        public async Task<string?> VerifySignUpOtpAsync(string email, string token)
        {
            try
            {
                ServerLogService.Log($"Auth: Xác thực mã OTP cho {email}...");
                token = token.Trim();
                if (token.Length != 8 || token.Any(ch => ch < '0' || ch > '9'))
                {
                    ServerLogService.Log("Auth: Xác thực LỖI => Mã xác nhận phải gồm đúng 8 chữ số.");
                    return "Mã xác nhận phải gồm đúng 8 chữ số.";
                }

                var body = JsonSerializer.Serialize(new
                {
                    email = email.Trim(),
                    token,
                    type = "email"
                });
                using var response = await SendRequestAsync(HttpMethod.Post, "/auth/v1/verify", body);
                var content = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    var errMsg = GetAuthError(content);
                    ServerLogService.Log($"Auth: Xác thực LỖI => {errMsg}");
                    return errMsg;
                }

                using var responseDoc = JsonDocument.Parse(content);
                var root = responseDoc.RootElement;
                var settings = SettingsService.Load();
                settings.Auth ??= new AuthAppSettings();
                settings.Auth.AccessToken = root.TryGetProperty("access_token", out var accessToken)
                    ? accessToken.GetString() ?? ""
                    : "";
                settings.Auth.RefreshToken = root.TryGetProperty("refresh_token", out var refreshToken)
                    ? refreshToken.GetString() ?? ""
                    : "";

                if (root.TryGetProperty("user", out var userProp))
                {
                    settings.Auth.UserId = userProp.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
                    settings.Auth.UserEmail = userProp.TryGetProperty("email", out var userEmail) ? userEmail.GetString() ?? "" : "";
                    if (userProp.TryGetProperty("user_metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
                    {
                        settings.Auth.UserDisplayName = metadata.TryGetProperty("full_name", out var name) ? name.GetString() ?? "" : "";
                        settings.Auth.UserAvatarUrl = metadata.TryGetProperty("avatar_url", out var avatar) ? avatar.GetString() ?? "" : "";
                    }
                }

                if (string.IsNullOrWhiteSpace(settings.Auth.AccessToken))
                {
                    ServerLogService.Log("Auth: Xác thực LỖI => Máy chủ không trả về phiên đăng nhập.");
                    return "Mã xác nhận hợp lệ nhưng máy chủ không trả về phiên đăng nhập.";
                }

                SettingsService.Save(settings);
                ServerLogService.Log($"Auth: Xác thực thành công cho {settings.Auth.UserEmail}. Bắt đầu khởi chạy Realtime.");
                AuthStateChanged?.Invoke(settings.Auth.UserEmail);
                _ = StartRealtimeAsync();
                return null;
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Auth: Xác thực LỖI => {ex.Message}");
                return ex.Message;
            }
        }

        public async Task<string?> ResendSignUpOtpAsync(string email)
        {
            try
            {
                ServerLogService.Log($"Auth: Gửi lại mã OTP cho {email}...");
                if (string.IsNullOrWhiteSpace(email))
                {
                    ServerLogService.Log("Auth: Gửi lại OTP LỖI => Email trống.");
                    return "Vui lòng nhập email để gửi lại mã.";
                }

                var body = JsonSerializer.Serialize(new
                {
                    type = "signup",
                    email = email.Trim()
                });
                using var response = await SendRequestAsync(HttpMethod.Post, "/auth/v1/resend", body);
                var content = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode)
                {
                    ServerLogService.Log("Auth: Đã gửi lại mã OTP thành công.");
                    return null;
                }
                else
                {
                    var errMsg = GetAuthError(content);
                    ServerLogService.Log($"Auth: Gửi lại OTP LỖI => {errMsg}");
                    return errMsg;
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Auth: Gửi lại OTP LỖI => {ex.Message}");
                return ex.Message;
            }
        }

        private static string GetAuthError(string content)
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                if (root.TryGetProperty("error_description", out var description))
                    return description.GetString() ?? content;
                if (root.TryGetProperty("msg", out var message))
                    return message.GetString() ?? content;
                if (root.TryGetProperty("error", out var error))
                    return error.GetString() ?? content;
            }
            catch { }

            return content;
        }

        public async Task<string?> SignInAsync(string email, string password)
        {
            try
            {
                ServerLogService.Log($"Auth: Đăng nhập email {email}...");
                var body = JsonSerializer.Serialize(new { email, password });
                var response = await SendRequestAsync(HttpMethod.Post, "/auth/v1/token?grant_type=password", body);
                
                var content = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(content);
                    var errMsg = doc.RootElement.TryGetProperty("error_description", out var descProp) 
                        ? descProp.GetString() 
                        : (doc.RootElement.TryGetProperty("msg", out var msgProp) ? msgProp.GetString() : content);
                    ServerLogService.Log($"Auth: Đăng nhập LỖI => {errMsg}");
                    return errMsg;
                }

                using var responseDoc = JsonDocument.Parse(content);
                var root = responseDoc.RootElement;

                var settings = SettingsService.Load();
                settings.Auth ??= new AuthAppSettings();
                settings.Auth.AccessToken = root.GetProperty("access_token").GetString() ?? "";
                settings.Auth.RefreshToken = root.GetProperty("refresh_token").GetString() ?? "";

                if (root.TryGetProperty("user", out var userProp))
                {
                    settings.Auth.UserId = userProp.GetProperty("id").GetString() ?? "";
                    settings.Auth.UserEmail = userProp.GetProperty("email").GetString() ?? "";
                    if (userProp.TryGetProperty("user_metadata", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
                    {
                        settings.Auth.UserDisplayName = metaProp.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "";
                        settings.Auth.UserAvatarUrl = metaProp.TryGetProperty("avatar_url", out var av) ? av.GetString() ?? "" : "";
                    }
                }

                SettingsService.Save(settings);
                ServerLogService.Log($"Auth: Đăng nhập thành công ({settings.Auth.UserEmail}). Bắt đầu khởi chạy Realtime.");
                AuthStateChanged?.Invoke(settings.Auth.UserEmail);
                _ = StartRealtimeAsync();
                return null;
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Auth: Đăng nhập LỖI => {ex.Message}");
                return ex.Message;
            }
        }

        public async Task SignOutAsync()
        {
            try
            {
                ServerLogService.Log("Auth: Đăng xuất...");
                await SendRequestAsync(HttpMethod.Post, "/auth/v1/logout");
            }
            catch { }

            var settings = SettingsService.Load();
            settings.Auth = new AuthAppSettings();
            SettingsService.Save(settings);
            StopRealtime();
            ServerLogService.Log("Auth: Đã đăng xuất và xóa phiên làm việc.");
            AuthStateChanged?.Invoke(null);
        }

        public void StartGoogleLogin()
        {
            ServerLogService.Log("Auth: Bắt đầu đăng nhập Google OAuth...");
            _codeVerifier = GenerateCodeVerifier();
            var codeChallenge = GenerateCodeChallenge(_codeVerifier);

            StopLocalServer();
            try
            {
                _oauthCallbackListener = new TcpListener(IPAddress.Loopback, 3000);
                _oauthCallbackListener.Start();
                ServerLogService.Log("Auth: Đang mở máy chủ lắng nghe localhost:3000 để xác thực OAuth...");
            }
            catch (SocketException ex)
            {
                StopLocalServer();
                ServerLogService.Log($"Auth: Đăng nhập Google LỖI => Không mở được cổng localhost:3000. {ex.Message}");
                System.Windows.Forms.MessageBox.Show(
                    $"Không thể mở cổng đăng nhập Google (localhost:3000).\n{ex.Message}",
                    "Lỗi xác thực Google",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
                return;
            }

            // Run listener on background thread
            Task.Run(ListenForOAuthCallbackAsync);

            var oauthUrl = $"{SupabaseUrl}/auth/v1/authorize?provider=google&redirect_to=http://localhost:3000/&code_challenge_method=S256&code_challenge={codeChallenge}";
            Process.Start(new ProcessStartInfo
            {
                FileName = oauthUrl,
                UseShellExecute = true
            });
        }

        private async Task ListenForOAuthCallbackAsync()
        {
            var listener = _oauthCallbackListener;
            if (listener == null) return;
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                var requestBuffer = new byte[8192];
                var read = await stream.ReadAsync(requestBuffer, 0, requestBuffer.Length);
                var requestText = Encoding.UTF8.GetString(requestBuffer, 0, read);
                var requestLine = requestText.Split(new[] { "\r\n" }, StringSplitOptions.None).FirstOrDefault() ?? "";
                var requestParts = requestLine.Split(' ');
                var requestTarget = requestParts.Length > 1 ? requestParts[1] : "/";
                var code = GetQueryParameter(requestTarget, "code");
                string responseHtml;

                if (!string.IsNullOrEmpty(code))
                {
                    responseHtml = @"<!DOCTYPE html>
<html>
<head>
  <meta charset='utf-8'>
  <title>Đăng nhập thành công</title>
  <style>
    body { font-family: sans-serif; background-color: #07090d; color: #f8fbff; display: flex; align-items: center; justify-content: center; height: 100vh; margin: 0; }
    .card { background-color: #121824; padding: 30px; border-radius: 12px; text-align: center; border: 1px solid #202634; box-shadow: 0 4px 12px rgba(0,0,0,0.5); }
    h1 { color: #8ee88b; margin-top: 0; }
    p { margin: 8px 0; color: #91a0bd; }
  </style>
</head>
<body>
  <div class='card'>
    <h1>Đăng nhập thành công!</h1>
    <p>Bạn đã đăng nhập thành công vào ứng dụng Flashcard.</p>
    <p>Bây giờ bạn có thể đóng trình duyệt này và quay lại ứng dụng.</p>
  </div>
</body>
</html>";
                    // Complete the token exchange before telling the browser
                    // that the sign-in succeeded. This also ensures the app
                    // receives AuthStateChanged before the user returns to it.
                    await ExchangeCodeForSessionAsync(code);
                }
                else
                {
                    responseHtml = @"<!DOCTYPE html>
<html>
<head>
  <meta charset='utf-8'>
  <title>Đăng nhập thất bại</title>
  <style>
    body { font-family: sans-serif; background-color: #07090d; color: #f8fbff; display: flex; align-items: center; justify-content: center; height: 100vh; margin: 0; }
    .card { background-color: #121824; padding: 30px; border-radius: 12px; text-align: center; border: 1px solid #202634; box-shadow: 0 4px 12px rgba(0,0,0,0.5); }
    h1 { color: #ff6b6b; margin-top: 0; }
    p { margin: 8px 0; color: #91a0bd; }
  </style>
</head>
<body>
  <div class='card'>
    <h1>Đăng nhập thất bại</h1>
    <p>Không tìm thấy mã xác thực trong URL chuyển hướng.</p>
  </div>
</body>
</html>";
                }

                var responseBody = Encoding.UTF8.GetBytes(responseHtml);
                var responseHeaders = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: text/html; charset=utf-8\r\n" +
                    $"Content-Length: {responseBody.Length}\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(responseHeaders, 0, responseHeaders.Length);
                await stream.WriteAsync(responseBody, 0, responseBody.Length);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OAuth Listener error: {ex.Message}");
            }
            finally
            {
                StopLocalServer();
            }
        }

        private static string? GetQueryParameter(string requestTarget, string name)
        {
            if (!Uri.TryCreate("http://localhost:3000" + requestTarget, UriKind.Absolute, out var uri))
                return null;

            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                var key = separator < 0 ? pair : pair[..separator];
                if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.Ordinal))
                    continue;

                var value = separator < 0 ? "" : pair[(separator + 1)..];
                return Uri.UnescapeDataString(value.Replace("+", " "));
            }

            return null;
        }

        private async Task ExchangeCodeForSessionAsync(string code)
        {
            try
            {
                var body = JsonSerializer.Serialize(new
                {
                    auth_code = code,
                    code_verifier = _codeVerifier
                });

                var response = await SendRequestAsync(HttpMethod.Post, "/auth/v1/token?grant_type=pkce", body);
                var content = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode)
                {
                    using var responseDoc = JsonDocument.Parse(content);
                    var root = responseDoc.RootElement;

                    var settings = SettingsService.Load();
                    settings.Auth ??= new AuthAppSettings();
                    settings.Auth.AccessToken = root.GetProperty("access_token").GetString() ?? "";
                    settings.Auth.RefreshToken = root.GetProperty("refresh_token").GetString() ?? "";

                    if (root.TryGetProperty("user", out var userProp))
                    {
                        settings.Auth.UserId = userProp.GetProperty("id").GetString() ?? "";
                        settings.Auth.UserEmail = userProp.GetProperty("email").GetString() ?? "";
                        if (userProp.TryGetProperty("user_metadata", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
                        {
                            settings.Auth.UserDisplayName = metaProp.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "";
                            settings.Auth.UserAvatarUrl = metaProp.TryGetProperty("avatar_url", out var av) ? av.GetString() ?? "" : "";
                        }
                    }

                    SettingsService.Save(settings);
                    
                    AuthStateChanged?.Invoke(settings.Auth.UserEmail);
                    _ = StartRealtimeAsync();
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show($"Lỗi trao đổi token: {content}", "Lỗi xác thực Google", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show($"Lỗi kết nối xác thực: {ex.Message}", "Lỗi hệ thống", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
            }
        }

        private void StopLocalServer()
        {
            try
            {
                if (_oauthCallbackListener != null)
                {
                    _oauthCallbackListener.Stop();
                    _oauthCallbackListener = null;
                }
            }
            catch { }
        }

        private static string GenerateCodeVerifier()
        {
            const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~";
            var bytes = new byte[64];
            RandomNumberGenerator.Fill(bytes);
            var sb = new StringBuilder(64);
            foreach (var b in bytes)
            {
                sb.Append(chars[b % chars.Length]);
            }
            return sb.ToString();
        }

        private static string GenerateCodeChallenge(string codeVerifier)
        {
            using var sha256 = SHA256.Create();
            var challengeBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(codeVerifier));
            return Convert.ToBase64String(challengeBytes)
                .Replace("+", "-")
                .Replace("/", "_")
                .Replace("=", "");
        }

        private void LogSyncDetail(SyncResult result, string message)
        {
            result.LogDetails.Add(message);
            ServerLogService.Log($"Sync: {message}");
        }

        // ==========================================
        // DATA SYNCHRONIZATION ENGINE
        // ==========================================

        public async Task<SyncResult> PullRemoteDataAsync(bool mergeWithLocal)
        {
            if (IsSyncing)
                return new SyncResult { Error = "Đang đồng bộ..." };

            IsSyncing = true;
            ServerLogService.Log($"Sync: Bắt đầu đồng bộ (mergeWithLocal: {mergeWithLocal})...");
            var result = new SyncResult();
            await _mutationGate.WaitAsync();
            try
            {
                await EnsureValidTokenAsync();
                var auth = SettingsService.Load().Auth;
                if (auth == null || string.IsNullOrWhiteSpace(auth.UserId))
                    throw new InvalidOperationException("Chưa đăng nhập để đồng bộ.");

                var ownerId = auth.UserId;
                LogSyncDetail(result, mergeWithLocal
                    ? "Chế độ MERGE: giữ dữ liệu local và tải thêm dữ liệu DB."
                    : "Chế độ THAY THẾ: dữ liệu local được thay bằng dữ liệu DB.");

                // Merge preserves local changes, so upload linked local courses
                // before combining them with the remote snapshot. A replace/pull
                // operation is download-only by definition and must never try to
                // upload stale local ServerIds before clearing local data.
                if (mergeWithLocal && !_isApplyingRemoteChanges)
                {
                    var linkedLocalCourses = CardSetStorage.LoadAllSetsSafe()
                        .Where(course => !string.IsNullOrWhiteSpace(course.ServerId))
                        .ToList();
                    foreach (var course in linkedLocalCourses)
                        await UploadLocalCourseAsync(course);
                    if (linkedLocalCourses.Count > 0)
                        LogSyncDetail(result, $"Đã đẩy tiến độ local của {linkedLocalCourses.Count} học phần lên server trước khi tải dữ liệu.");
                }

                // Download everything successfully before touching local storage.
                var remoteTopics = (await FetchAllRowsAsync($"/rest/v1/topics?owner_id=eq.{ownerId}", "chủ đề", result))
                    .Where(row => !IsRemoteDeleted(row)).ToList();
                
                var allCoursesFetched = await FetchAllRowsAsync($"/rest/v1/courses?owner_id=eq.{ownerId}", "học phần", result);
                var activeCourses = allCoursesFetched.Where(row => !IsRemoteDeleted(row)).ToList();
                var softDeletedCoursesCount = allCoursesFetched.Count - activeCourses.Count;
                var remoteCourses = activeCourses;

                var allCardsFetched = await FetchAllRowsAsync($"/rest/v1/cards?owner_id=eq.{ownerId}", "thẻ", result);
                var activeCards = allCardsFetched.Where(row => !IsRemoteDeleted(row)).ToList();
                var softDeletedCardsCount = allCardsFetched.Count - activeCards.Count;
                var remoteCards = activeCards;

                var remoteReviews = await FetchAllRowsAsync(
                    $"/rest/v1/review_states?owner_id=eq.{ownerId}", "tiến độ ôn tập", result);

                ServerLogService.Log($"Sync: Thống kê máy chủ: học phần: {activeCourses.Count} hoạt động, {softDeletedCoursesCount} đã xóa tạm; thẻ: {activeCards.Count} hoạt động, {softDeletedCardsCount} đã xóa tạm.");

                var activeCourseIds = new HashSet<string>(
                    activeCourses.Select(r => GetStringValue(r.TryGetValue("id", out var id) ? id : null)).Where(id => !string.IsNullOrEmpty(id))!,
                    StringComparer.OrdinalIgnoreCase);

                var cardsWithValidCourses = activeCards.Where(card => {
                    var cid = GetStringValue(card.TryGetValue("course_id", out var courseObj) ? courseObj : null);
                    return !string.IsNullOrEmpty(cid) && activeCourseIds.Contains(cid);
                }).ToList();

                var cardsWithInvalidCoursesCount = activeCards.Count - cardsWithValidCourses.Count;
                if (cardsWithInvalidCoursesCount > 0)
                {
                    ServerLogService.Log($"Sync: Phát hiện {cardsWithInvalidCoursesCount} thẻ hoạt động trên máy chủ thuộc học phần không hoạt động hoặc đã bị xóa. Những thẻ này sẽ không được tải về local.");
                }

                result.RemoteTopics = remoteTopics.Count;
                result.RemoteCourses = remoteCourses.Count;
                result.RemoteCards = remoteCards.Count;
                result.RemoteReviewStates = remoteReviews.Count;

                Interlocked.Increment(ref _remoteApplyDepth);
                try
                {
                    if (!mergeWithLocal)
                        CardSetStorage.ClearActiveDataset();

                    var localTopics = TopicStorage.LoadAllTopics();
                    if (mergeWithLocal)
                    {
                        var remoteTopicIds = new HashSet<string>(
                            remoteTopics
                                .Select(row => GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null))
                                .Where(id => !string.IsNullOrWhiteSpace(id)),
                            StringComparer.OrdinalIgnoreCase);
                        localTopics.RemoveAll(topic =>
                            !string.IsNullOrWhiteSpace(topic.ServerId) &&
                            !remoteTopicIds.Contains(topic.ServerId));
                    }

                    foreach (var row in remoteTopics)
                    {
                        var serverId = GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null);
                        var title = GetStringValue(row.TryGetValue("name", out var nameObj) ? nameObj : null);
                        var topic = localTopics.FirstOrDefault(item =>
                            string.Equals(item.ServerId, serverId, StringComparison.OrdinalIgnoreCase));
                        if (topic == null)
                        {
                            topic = new Topic { Id = BuildSyncedLocalId("topic", serverId), ServerId = serverId };
                            localTopics.Add(topic);
                            result.AddedTopics++;
                        }
                        topic.Title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
                        topic.CreatedAt = ParseRemoteDate(row, "updated_at");
                    }
                    TopicStorage.SaveAllTopics(localTopics);

                    var topicIdByServerId = localTopics
                        .Where(topic => !string.IsNullOrWhiteSpace(topic.ServerId))
                        .GroupBy(topic => topic.ServerId!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);

                    var localCourses = CardSetStorage.LoadAllSetsSafe().ToList();
                    if (mergeWithLocal)
                    {
                        var remoteCourseIds = new HashSet<string>(
                            remoteCourses
                                .Select(row => GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null))
                                .Where(id => !string.IsNullOrWhiteSpace(id)),
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var deletedCourse in localCourses.Where(course =>
                                     !string.IsNullOrWhiteSpace(course.ServerId) &&
                                     !remoteCourseIds.Contains(course.ServerId)).ToList())
                        {
                            CardSetStorage.DeleteSetById(deletedCourse.Id ?? deletedCourse.FolderName);
                        }
                        localCourses = CardSetStorage.LoadAllSetsSafe().ToList();
                    }
                    var remoteTitles = new HashSet<string>(
                        remoteCourses.Select(row => GetStringValue(row.TryGetValue("title", out var titleObj) ? titleObj : null).Trim())
                            .Where(title => !string.IsNullOrWhiteSpace(title)),
                        StringComparer.OrdinalIgnoreCase);

                    if (mergeWithLocal)
                    {
                        foreach (var local in localCourses.Where(course => string.IsNullOrWhiteSpace(course.ServerId)))
                        {
                            local.SyncOrigin = "local";
                            local.HasLocalNameConflict = remoteTitles.Contains((local.Title ?? "").Trim());
                            CardSetStorage.SaveSetJson(local);
                        }
                    }

                    var reviewsByCardId = remoteReviews
                        .Select(row => new
                        {
                            Id = GetStringValue(row.TryGetValue("card_id", out var cardObj) ? cardObj : null),
                            Row = row
                        })
                        .Where(item => !string.IsNullOrWhiteSpace(item.Id))
                        .GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Last().Row, StringComparer.OrdinalIgnoreCase);

                    var cardsByCourseId = remoteCards
                        .GroupBy(row => GetStringValue(row.TryGetValue("course_id", out var courseObj) ? courseObj : null),
                            StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

                    foreach (var row in remoteCourses)
                    {
                        var serverId = GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null);
                        if (string.IsNullOrWhiteSpace(serverId))
                            continue;

                        var course = localCourses.FirstOrDefault(item =>
                            string.Equals(item.ServerId, serverId, StringComparison.OrdinalIgnoreCase));
                        var isNew = course == null;
                        course ??= new CardSet { Id = BuildSyncedLocalId("set", serverId), ServerId = serverId };

                        course.ServerId = serverId;
                        course.Title = GetStringValue(row.TryGetValue("title", out var titleObj) ? titleObj : null);
                        if (string.IsNullOrWhiteSpace(course.Title)) course.Title = "Untitled";
                        course.Description = GetStringValue(row.TryGetValue("description", out var descObj) ? descObj : null);
                        course.Language = GetStringValue(row.TryGetValue("language_name", out var languageObj) ? languageObj : null);
                        course.LanguageCode = GetStringValue(row.TryGetValue("language_code", out var codeObj) ? codeObj : null);
                        course.CreatedAt = ParseRemoteDate(row, "updated_at");
                        course.SyncOrigin = "remote";
                        course.HasLocalNameConflict = false;

                        var topicServerId = GetStringValue(row.TryGetValue("topic_id", out var topicObj) ? topicObj : null);
                        course.TopicId = !string.IsNullOrWhiteSpace(topicServerId) && topicIdByServerId.TryGetValue(topicServerId, out var localTopicId)
                            ? localTopicId
                            : null;

                        cardsByCourseId.TryGetValue(serverId, out var courseCards);
                        course.Items = (courseCards ?? new List<Dictionary<string, object>>())
                            .Select(card => BuildLocalCard(card, reviewsByCardId))
                            .ToList();
                        course.VocabCount = course.Items.Count;
                        CardSetStorage.SaveSetJson(course);

                        if (isNew)
                        {
                            localCourses.Add(course);
                            result.AddedCourses++;
                            result.AddedCards += course.Items.Count;
                        }
                        else
                        {
                            result.UpdatedCourses++;
                            result.UpdatedCards += course.Items.Count;
                        }

                        LogSyncDetail(result, $"• {course.Title}: {course.Items.Count} thẻ từ DB.");
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _remoteApplyDepth);
                }

                var finalTopics = TopicStorage.LoadAllTopics();
                var finalCourses = CardSetStorage.LoadAllSetsSafe();
                result.LocalTopics = finalTopics.Count;
                result.LocalCourses = finalCourses.Count;
                result.LocalCards = finalCourses.Sum(course => CardSetStorage.LoadVocabularyItems(course).Count);
                LogSyncDetail(result, $"Hoàn tất: local có {result.LocalTopics} chủ đề, {result.LocalCourses} học phần, {result.LocalCards} thẻ.");
                ServerLogService.Log("Sync: Đồng bộ dữ liệu hoàn tất thành công.");
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                LogSyncDetail(result, $"LỖI: {ex.Message}");
            }
            finally
            {
                IsSyncing = false;
                _mutationGate.Release();
                try
                {
                    var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sync_log.txt");
                    File.WriteAllText(logPath,
                        $"--- {(mergeWithLocal ? "MERGE" : "PULL REPLACE")} {DateTime.Now:O} ---{Environment.NewLine}" +
                        result.DetailedLog);
                }
                catch { }
            }

            return result;
        }

        private static bool IsRemoteDeleted(Dictionary<string, object> row)
            => !string.IsNullOrWhiteSpace(GetStringValue(row.TryGetValue("deleted_at", out var value) ? value : null));

        private static DateTime ParseRemoteDate(Dictionary<string, object> row, string field)
            => DateTime.TryParse(GetStringValue(row.TryGetValue(field, out var value) ? value : null), out var parsed)
                ? parsed
                : DateTime.Now;

        private static CardItem BuildLocalCard(
            Dictionary<string, object> row,
            Dictionary<string, Dictionary<string, object>> reviewsByCardId)
        {
            var card = new CardItem
            {
                Term = GetStringValue(row.TryGetValue("term", out var termObj) ? termObj : null),
                Definition = GetStringValue(row.TryGetValue("definition", out var definitionObj) ? definitionObj : null),
                Pinyin = GetStringValue(row.TryGetValue("pronunciation", out var pinyinObj) ? pinyinObj : null)
            };
            if (string.IsNullOrWhiteSpace(card.Pinyin)) card.Pinyin = null;

            var cardId = GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null);
            if (!string.IsNullOrWhiteSpace(cardId)) card.Id = cardId;
            if (!string.IsNullOrWhiteSpace(cardId) && reviewsByCardId.TryGetValue(cardId, out var review))
            {
                card.SrsLevel = GetIntValue(review.TryGetValue("level", out var levelObj) ? levelObj : null) ?? 0;
                card.SrsReviewCount = GetIntValue(review.TryGetValue("repetition_count", out var countObj) ? countObj : null) ?? 0;
                card.SrsLapseCount = GetIntValue(review.TryGetValue("wrong_count", out var wrongObj) ? wrongObj : null) ?? 0;
                var due = GetStringValue(review.TryGetValue("next_review_at", out var dueObj) ? dueObj : null);
                var reviewed = GetStringValue(review.TryGetValue("last_reviewed_at", out var reviewedObj) ? reviewedObj : null);
                card.SrsDueDate = DateTime.TryParse(due, out var dueDate) ? dueDate.ToString("O") : null;
                card.SrsLastReviewedAt = DateTime.TryParse(reviewed, out var reviewedDate) ? reviewedDate.ToString("O") : null;
            }
            return card;
        }

        public void NotifyLocalSetSaved(CardSet set)
        {
            if (set == null || !IsLoggedIn || IsApplyingRemote)
                return;

            lock (_deferredMutationLock)
            {
                if (_deferredCourseMutations.TryGetValue(GetCourseMutationKey(set), out var deferred))
                {
                    deferred.Course = set;
                    deferred.HasChanges = true;
                    return;
                }
            }

            _ = RunMutationAsync(() => UploadLocalCourseAsync(set));
        }

        /// <summary>
        /// Defers live sync for one course while a review session is in progress.
        /// The latest local state is uploaded only when EndLocalCourseSyncBatch is called.
        /// </summary>
        public void BeginLocalCourseSyncBatch(CardSet? course)
        {
            if (course == null || !IsLoggedIn || IsApplyingRemote)
                return;

            lock (_deferredMutationLock)
            {
                var key = GetCourseMutationKey(course);
                if (!_deferredCourseMutations.TryGetValue(key, out var deferred))
                {
                    deferred = new DeferredCourseMutation { Course = course };
                    _deferredCourseMutations[key] = deferred;
                }

                deferred.Course = course;
                deferred.Depth++;
            }
        }

        /// <summary>
        /// Completes a deferred review batch and queues one upload containing every SRS change.
        /// </summary>
        public void EndLocalCourseSyncBatch(CardSet? course)
        {
            if (course == null || !IsLoggedIn || IsApplyingRemote)
                return;

            CardSet? courseToUpload = null;
            lock (_deferredMutationLock)
            {
                var key = GetCourseMutationKey(course);
                if (!_deferredCourseMutations.TryGetValue(key, out var deferred))
                    return;

                deferred.Course = course;
                deferred.Depth = Math.Max(0, deferred.Depth - 1);
                if (deferred.Depth == 0)
                {
                    _deferredCourseMutations.Remove(key);
                    if (deferred.HasChanges)
                        courseToUpload = deferred.Course;
                }
            }

            if (courseToUpload != null)
                _ = RunMutationAsync(() => UploadLocalCourseAsync(courseToUpload));
        }

        /// <summary>
        /// Drops a deferred batch when the learner abandons a session. Changes remain local
        /// and can still be sent by a later explicit/manual synchronization.
        /// </summary>
        public void CancelLocalCourseSyncBatch(CardSet? course)
        {
            if (course == null)
                return;

            lock (_deferredMutationLock)
                _deferredCourseMutations.Remove(GetCourseMutationKey(course));
        }

        private static string GetCourseMutationKey(CardSet course)
        {
            if (!string.IsNullOrWhiteSpace(course.ServerId)) return $"server:{course.ServerId}";
            if (!string.IsNullOrWhiteSpace(course.Id)) return $"local:{course.Id}";
            if (!string.IsNullOrWhiteSpace(course.FolderName)) return $"folder:{course.FolderName}";
            return $"path:{course.BaseFolder}";
        }

        public void NotifyLocalSetDeleted(CardSet set)
        {
            if (set == null || !IsLoggedIn || IsApplyingRemote || string.IsNullOrWhiteSpace(set.ServerId))
                return;
            _ = RunMutationAsync(() => SoftDeleteRemoteAsync("courses", set.ServerId!));
        }

        public void NotifyLocalTopicSaved(Topic topic)
        {
            if (topic == null || !IsLoggedIn || IsApplyingRemote)
                return;
            _ = RunMutationAsync(() => UploadLocalTopicAsync(topic));
        }

        public void NotifyLocalTopicDeleted(Topic topic)
        {
            if (topic == null || !IsLoggedIn || IsApplyingRemote || string.IsNullOrWhiteSpace(topic.ServerId))
                return;
            _ = RunMutationAsync(() => SoftDeleteRemoteAsync("topics", topic.ServerId!));
        }

        private async Task RunMutationAsync(Func<Task> mutation)
        {
            await _mutationGate.WaitAsync();
            var mutationStarted = false;
            try
            {
                if (IsLoggedIn && !IsApplyingRemote)
                {
                    Interlocked.Increment(ref _liveMutationDepth);
                    mutationStarted = true;
                    ServerLogService.Log("Mutation: Bắt đầu gửi thay đổi lên server...");
                    await mutation();
                    ServerLogService.Log("Mutation: Gửi thay đổi lên server thành công.");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Supabase live mutation failed: {ex}");
                ServerLogService.Log($"Mutation LỖI: {ex.Message}");
                LiveMutationFailed?.Invoke(ex.Message);
            }
            finally
            {
                if (mutationStarted)
                {
                    Interlocked.Decrement(ref _liveMutationDepth);
                    _lastLiveMutationFinishedUtc = DateTime.UtcNow;
                }
                _mutationGate.Release();
            }
        }

        private async Task UploadLocalTopicAsync(Topic topic)
        {
            var auth = SettingsService.Load().Auth;
            if (auth == null || string.IsNullOrWhiteSpace(auth.UserId)) return;

            var payload = new Dictionary<string, object?>
            {
                ["owner_id"] = auth.UserId,
                ["name"] = topic.Title,
                ["updated_at"] = DateTime.UtcNow.ToString("O"),
                ["deleted_at"] = null
            };
            if (!string.IsNullOrWhiteSpace(topic.ServerId)) payload["id"] = topic.ServerId;

            using var response = await SendRequestAsync(HttpMethod.Post, "/rest/v1/topics",
                JsonSerializer.Serialize(new[] { payload }), "resolution=merge-duplicates,return=representation");
            var content = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new Exception($"Không cập nhật được chủ đề: {content}");

            var returned = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
            var serverId = returned.Select(row => GetStringValue(row.TryGetValue("id", out var id) ? id : null))
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
            if (!string.IsNullOrWhiteSpace(serverId) && !string.Equals(topic.ServerId, serverId, StringComparison.OrdinalIgnoreCase))
            {
                topic.ServerId = serverId;
                Interlocked.Increment(ref _remoteApplyDepth);
                try { TopicStorage.SaveTopic(topic); }
                finally { Interlocked.Decrement(ref _remoteApplyDepth); }
            }
        }

        private async Task UploadLocalCourseAsync(CardSet course)
        {
            var auth = SettingsService.Load().Auth;
            if (auth == null || string.IsNullOrWhiteSpace(auth.UserId)) return;
            var ownerId = auth.UserId;

            string? topicServerId = null;
            if (!string.IsNullOrWhiteSpace(course.TopicId))
            {
                var topic = TopicStorage.LoadAllTopics().FirstOrDefault(item =>
                    string.Equals(item.Id, course.TopicId, StringComparison.OrdinalIgnoreCase));
                if (topic != null)
                {
                    if (string.IsNullOrWhiteSpace(topic.ServerId)) await UploadLocalTopicAsync(topic);
                    topicServerId = topic.ServerId;
                }
            }

            var hasRemoteCourseId = !string.IsNullOrWhiteSpace(course.ServerId);
            var shouldUpdateCourse = true;
            var courseServerId = course.ServerId;

            if (hasRemoteCourseId)
            {
                try
                {
                    var fetchCourseResult = new SyncResult();
                    var remoteCourses = await FetchAllRowsAsync(
                        $"/rest/v1/courses?owner_id=eq.{ownerId}&id=eq.{Uri.EscapeDataString(course.ServerId!)}",
                        "học phần", fetchCourseResult);
                    if (remoteCourses.Count > 0)
                    {
                        var remote = remoteCourses[0];
                        var remoteTitle = GetStringValue(remote.TryGetValue("title", out var t) ? t : null);
                        var remoteDescription = GetStringValue(remote.TryGetValue("description", out var d) ? d : null) ?? "";
                        var remoteLangName = GetStringValue(remote.TryGetValue("language_name", out var ln) ? ln : null) ?? "";
                        var remoteLangCode = GetStringValue(remote.TryGetValue("language_code", out var lc) ? lc : null) ?? "";
                        var remoteTopicId = GetStringValue(remote.TryGetValue("topic_id", out var tp) ? tp : null);

                        if (remoteTitle == course.Title &&
                            remoteDescription == (course.Description ?? "") &&
                            remoteLangName == (course.Language ?? "") &&
                            remoteLangCode == (course.LanguageCode ?? "") &&
                            remoteTopicId == topicServerId)
                        {
                            shouldUpdateCourse = false;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ServerLogService.Log($"Lỗi kiểm tra học phần trên server: {ex.Message}");
                }
            }

            if (shouldUpdateCourse)
            {
                var coursePayload = new Dictionary<string, object?>
                {
                    ["owner_id"] = ownerId,
                    ["title"] = course.Title,
                    ["description"] = course.Description ?? "",
                    ["language_name"] = course.Language ?? "",
                    ["language_code"] = course.LanguageCode ?? "",
                    ["topic_id"] = topicServerId,
                    ["updated_at"] = DateTime.UtcNow.ToString("O"),
                    ["deleted_at"] = null
                };

                var courseMethod = hasRemoteCourseId ? HttpMethod.Patch : HttpMethod.Post;
                var coursePath = hasRemoteCourseId
                    ? $"/rest/v1/courses?id=eq.{Uri.EscapeDataString(course.ServerId!)}"
                    : "/rest/v1/courses";
                var courseBody = hasRemoteCourseId
                    ? JsonSerializer.Serialize(coursePayload)
                    : JsonSerializer.Serialize(new[] { coursePayload });

                using var courseResponse = await SendRequestAsync(
                    courseMethod,
                    coursePath,
                    courseBody,
                    "return=representation");
                var courseContent = await courseResponse.Content.ReadAsStringAsync();
                if (!courseResponse.IsSuccessStatusCode) throw new Exception($"Không cập nhật được học phần: {courseContent}");

                var returnedCourses = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(courseContent) ?? new();
                courseServerId = returnedCourses.Select(row => GetStringValue(row.TryGetValue("id", out var id) ? id : null))
                    .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));

                if (hasRemoteCourseId && string.IsNullOrWhiteSpace(courseServerId))
                {
                    var restorePayload = new Dictionary<string, object?>(coursePayload)
                    {
                        ["id"] = course.ServerId
                    };
                    using var restoreResponse = await SendRequestAsync(
                        HttpMethod.Post,
                        "/rest/v1/courses",
                        JsonSerializer.Serialize(new[] { restorePayload }),
                        "return=representation");
                    var restoreContent = await restoreResponse.Content.ReadAsStringAsync();
                    if (!restoreResponse.IsSuccessStatusCode)
                        throw new Exception($"Không khôi phục được học phần đã mất trên server: {restoreContent}");

                    var restoredCourses = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(restoreContent) ?? new();
                    courseServerId = restoredCourses
                        .Select(row => GetStringValue(row.TryGetValue("id", out var id) ? id : null))
                        .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
                }

                if (string.IsNullOrWhiteSpace(courseServerId)) throw new Exception("Server không trả về ID học phần.");
                course.ServerId = courseServerId;
                course.SyncOrigin = "remote";
                course.HasLocalNameConflict = false;

                Interlocked.Increment(ref _remoteApplyDepth);
                try { CardSetStorage.SaveSetJson(course); }
                finally { Interlocked.Decrement(ref _remoteApplyDepth); }
            }

            var fetchResult = new SyncResult();
            var remoteCards = (await FetchAllRowsAsync(
                    $"/rest/v1/cards?owner_id=eq.{ownerId}&course_id=eq.{courseServerId}", "thẻ học phần", fetchResult))
                .Where(row => !IsRemoteDeleted(row)).ToList();

            var remoteCardsById = remoteCards
                .Where(row => !string.IsNullOrWhiteSpace(GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null)))
                .ToDictionary(
                    row => GetStringValue(row.TryGetValue("id", out var idObj) ? idObj : null),
                    row => row,
                    StringComparer.OrdinalIgnoreCase);

            var unmatchedRemoteCardsByContent = remoteCards
                .GroupBy(RemoteCardKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => new Queue<Dictionary<string, object>>(group),
                    StringComparer.Ordinal);

            var localCards = CardSetStorage.LoadVocabularyItems(course);

            // Merge stable Id and SRS progress from study items (NotYet.txt) if available to prevent drift
            try
            {
                var studyItems = CardSetStorage.LoadStudyItems(course);
                if (studyItems != null && studyItems.Count > 0)
                {
                    var studyMap = new Dictionary<string, CardItem>(StringComparer.Ordinal);
                    foreach (var item in studyItems)
                    {
                        var key = CardSetStorage.BuildCardKey(item);
                        if (!studyMap.ContainsKey(key))
                        {
                            studyMap[key] = item;
                        }
                    }

                    bool localCardsUpdated = false;
                    foreach (var card in localCards)
                    {
                        var key = CardSetStorage.BuildCardKey(card);
                        if (studyMap.TryGetValue(key, out var studyCard))
                        {
                            if (card.Id != studyCard.Id ||
                                card.SrsLevel != studyCard.SrsLevel ||
                                card.SrsDueDate != studyCard.SrsDueDate ||
                                card.SrsLastReviewedAt != studyCard.SrsLastReviewedAt ||
                                card.SrsReviewCount != studyCard.SrsReviewCount ||
                                card.SrsLapseCount != studyCard.SrsLapseCount)
                            {
                                card.Id = studyCard.Id;
                                card.SrsLevel = studyCard.SrsLevel;
                                card.SrsDueDate = studyCard.SrsDueDate;
                                card.SrsLastReviewedAt = studyCard.SrsLastReviewedAt;
                                card.SrsReviewCount = studyCard.SrsReviewCount;
                                card.SrsLapseCount = studyCard.SrsLapseCount;
                                localCardsUpdated = true;
                            }
                        }
                    }

                    if (localCardsUpdated)
                    {
                        Interlocked.Increment(ref _remoteApplyDepth);
                        try { CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards); }
                        finally { Interlocked.Decrement(ref _remoteApplyDepth); }
                    }
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Lỗi đồng bộ SRS nội bộ: {ex.Message}");
            }
            var newCardsPayload = new List<Dictionary<string, object?>>();
            var localCardsSaved = false;

            foreach (var card in localCards)
            {
                Dictionary<string, object>? remoteCard = null;

                // 1. Try matching by stable Id first
                if (!string.IsNullOrWhiteSpace(card.Id) && remoteCardsById.TryGetValue(card.Id, out var matchedById))
                {
                    remoteCard = matchedById;
                    var contentKey = RemoteCardKey(remoteCard);
                    if (unmatchedRemoteCardsByContent.TryGetValue(contentKey, out var queue))
                    {
                        var temp = queue.Where(x => GetStringValue(x.TryGetValue("id", out var id) ? id : null) != card.Id).ToList();
                        unmatchedRemoteCardsByContent[contentKey] = new Queue<Dictionary<string, object>>(temp);
                    }
                    remoteCardsById.Remove(card.Id);
                }
                else
                {
                    // 2. Try matching by content key fallback
                    var contentKey = CardSetStorage.BuildCardKey(card);
                    if (unmatchedRemoteCardsByContent.TryGetValue(contentKey, out var queue) && queue.Count > 0)
                    {
                        remoteCard = queue.Dequeue();
                        var remoteId = GetStringValue(remoteCard.TryGetValue("id", out var idObj) ? idObj : null);
                        if (!string.IsNullOrWhiteSpace(remoteId))
                        {
                            card.Id = remoteId;
                            localCardsSaved = true;
                            remoteCardsById.Remove(remoteId);
                        }
                    }
                }

                // Compute raw_text
                string rawText = string.IsNullOrWhiteSpace(card.Pinyin)
                    ? $"{card.Term}\t{card.Definition}"
                    : $"{card.Term}\t{card.Definition}\t{card.Pinyin}";

                if (remoteCard != null)
                {
                    var remoteTerm = GetStringValue(remoteCard.TryGetValue("term", out var tObj) ? tObj : null);
                    var remoteDefinition = GetStringValue(remoteCard.TryGetValue("definition", out var dObj) ? dObj : null);
                    var remotePronunciation = GetStringValue(remoteCard.TryGetValue("pronunciation", out var pObj) ? pObj : null);
                    var remoteRawText = GetStringValue(remoteCard.TryGetValue("raw_text", out var rObj) ? rObj : null);

                    if (remoteTerm != card.Term || remoteDefinition != card.Definition || remotePronunciation != (card.Pinyin ?? "") || remoteRawText != rawText)
                    {
                        var payload = new Dictionary<string, object?>
                        {
                            ["owner_id"] = ownerId,
                            ["course_id"] = courseServerId,
                            ["term"] = card.Term,
                            ["definition"] = card.Definition,
                            ["pronunciation"] = card.Pinyin ?? "",
                            ["raw_text"] = rawText,
                            ["updated_at"] = DateTime.UtcNow.ToString("O"),
                            ["deleted_at"] = null
                        };

                        using var cardResponse = await SendRequestAsync(
                            HttpMethod.Patch,
                            $"/rest/v1/cards?owner_id=eq.{ownerId}&id=eq.{Uri.EscapeDataString(card.Id)}",
                            JsonSerializer.Serialize(payload),
                            "return=representation");
                        var cardContent = await cardResponse.Content.ReadAsStringAsync();
                        if (!cardResponse.IsSuccessStatusCode)
                            throw new Exception($"Không cập nhật được thẻ: {cardContent}");
                    }
                }
                else
                {
                    // Brand new card
                    if (string.IsNullOrWhiteSpace(card.Id))
                    {
                        card.Id = Guid.NewGuid().ToString();
                    }
                    localCardsSaved = true;

                    var payload = new Dictionary<string, object?>
                    {
                        ["id"] = card.Id,
                        ["owner_id"] = ownerId,
                        ["course_id"] = courseServerId,
                        ["term"] = card.Term,
                        ["definition"] = card.Definition,
                        ["pronunciation"] = card.Pinyin ?? "",
                        ["raw_text"] = rawText,
                        ["updated_at"] = DateTime.UtcNow.ToString("O"),
                        ["deleted_at"] = null
                    };
                    newCardsPayload.Add(payload);
                }
            }

            if (newCardsPayload.Count > 0)
            {
                using var cardsResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/cards",
                    JsonSerializer.Serialize(newCardsPayload), "return=representation");
                var cardsContent = await cardsResponse.Content.ReadAsStringAsync();
                if (!cardsResponse.IsSuccessStatusCode) throw new Exception($"Không thêm được thẻ mới: {cardsContent}");
            }

            if (localCardsSaved)
            {
                Interlocked.Increment(ref _remoteApplyDepth);
                try { CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards); }
                finally { Interlocked.Decrement(ref _remoteApplyDepth); }
            }

            // Deleted cards are those remaining in remoteCardsById
            var removedIds = remoteCardsById.Keys.ToList();
            if (removedIds.Count > 0)
            {
                var idFilter = string.Join(",", removedIds);
                using var deleteCardsResponse = await SendRequestAsync(HttpMethod.Patch,
                    $"/rest/v1/cards?owner_id=eq.{ownerId}&id=in.({idFilter})",
                    JsonSerializer.Serialize(new { deleted_at = DateTime.UtcNow.ToString("O") }));
                if (!deleteCardsResponse.IsSuccessStatusCode)
                    throw new Exception("Không đánh dấu xóa được thẻ trên server.");
            }

            var remoteReviews = await FetchAllRowsAsync(
                $"/rest/v1/review_states?owner_id=eq.{ownerId}", "SRS", fetchResult);
            var reviewByCardId = remoteReviews.GroupBy(row =>
                    GetStringValue(row.TryGetValue("card_id", out var cardId) ? cardId : null), StringComparer.OrdinalIgnoreCase)
                .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

            var reviewsByRemoteCardId = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            var reviewIdsToDelete = new List<string>();

            foreach (var card in localCards)
            {
                var cardId = card.Id;
                if (string.IsNullOrWhiteSpace(cardId)) continue;

                reviewByCardId.TryGetValue(cardId, out var existingReview);
                if (!SpacedRepetitionService.IsReviewed(card))
                {
                    if (existingReview != null)
                    {
                        var existingReviewId = GetStringValue(existingReview.TryGetValue("id", out var existingRid) ? existingRid : null);
                        if (!string.IsNullOrWhiteSpace(existingReviewId))
                            reviewIdsToDelete.Add(existingReviewId);
                    }
                    continue;
                }

                bool srsChanged = false;
                if (existingReview == null)
                {
                    srsChanged = true;
                }
                else
                {
                    var remoteLevel = GetIntValue(existingReview.TryGetValue("level", out var lObj) ? lObj : null) ?? 0;
                    var remoteRepCount = GetIntValue(existingReview.TryGetValue("repetition_count", out var rObj) ? rObj : null) ?? 0;
                    var remoteWrongCount = GetIntValue(existingReview.TryGetValue("wrong_count", out var wObj) ? wObj : null) ?? 0;
                    var remoteNextReview = GetStringValue(existingReview.TryGetValue("next_review_at", out var nObj) ? nObj : null);
                    var remoteLastReviewed = GetStringValue(existingReview.TryGetValue("last_reviewed_at", out var lrObj) ? lrObj : null);

                    var localNextReview = ParseSrsDate(card.SrsDueDate)?.ToString("O");
                    var localLastReviewed = ParseSrsDateTime(card.SrsLastReviewedAt)?.ToString("O");

                    if (remoteLevel != card.SrsLevel ||
                        remoteRepCount != card.SrsReviewCount ||
                        remoteWrongCount != card.SrsLapseCount ||
                        !AreSrsDatesEqual(remoteNextReview, card.SrsDueDate) ||
                        !AreSrsDatesEqual(remoteLastReviewed, card.SrsLastReviewedAt))
                    {
                        srsChanged = true;
                    }
                }

                if (srsChanged)
                {
                    var reviewPayload = new Dictionary<string, object?>
                    {
                        ["owner_id"] = ownerId,
                        ["card_id"] = cardId,
                        ["level"] = card.SrsLevel,
                        ["repetition_count"] = card.SrsReviewCount,
                        ["wrong_count"] = card.SrsLapseCount,
                        ["next_review_at"] = ParseSrsDate(card.SrsDueDate)?.ToString("O"),
                        ["last_reviewed_at"] = ParseSrsDateTime(card.SrsLastReviewedAt)?.ToString("O"),
                        ["updated_at"] = DateTime.UtcNow.ToString("O")
                    };
                    var reviewId = existingReview == null ? "" : GetStringValue(existingReview.TryGetValue("id", out var rid) ? rid : null);
                    if (!string.IsNullOrWhiteSpace(reviewId)) reviewPayload["id"] = reviewId;
                    reviewsByRemoteCardId[cardId] = reviewPayload;
                }
            }

            await DeleteRemoteReviewStatesAsync(ownerId, reviewIdsToDelete);
            var reviewsPayload = reviewsByRemoteCardId.Values.ToList();
            if (reviewsPayload.Count > 0)
            {
                using var reviewsResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/review_states",
                    JsonSerializer.Serialize(reviewsPayload), "resolution=merge-duplicates");
                if (!reviewsResponse.IsSuccessStatusCode)
                    throw new Exception("Không cập nhật được SRS trên server.");
            }

            Interlocked.Increment(ref _remoteApplyDepth);
            try { CardSetStorage.SaveSetJson(course); }
            finally { Interlocked.Decrement(ref _remoteApplyDepth); }
        }

        private static string RemoteCardKey(Dictionary<string, object> row)
            => CardSetStorage.BuildCardKey(new CardItem
            {
                Term = GetStringValue(row.TryGetValue("term", out var term) ? term : null),
                Definition = GetStringValue(row.TryGetValue("definition", out var definition) ? definition : null),
                Pinyin = GetStringValue(row.TryGetValue("pronunciation", out var pinyin) ? pinyin : null)
            });

        private static Dictionary<string, Queue<Dictionary<string, object>>> BuildRemoteCardQueues(
            IEnumerable<Dictionary<string, object>> rows)
            => rows
                .GroupBy(RemoteCardKey, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => new Queue<Dictionary<string, object>>(group.OrderBy(row =>
                        GetStringValue(row.TryGetValue("id", out var id) ? id : null),
                        StringComparer.OrdinalIgnoreCase)),
                    StringComparer.Ordinal);

        private async Task DeleteRemoteReviewStatesAsync(string ownerId, IEnumerable<string> reviewIds)
        {
            var ids = reviewIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ids.Count == 0) return;

            using var response = await SendRequestAsync(HttpMethod.Delete,
                $"/rest/v1/review_states?owner_id=eq.{ownerId}&id=in.({string.Join(",", ids)})");
            if (!response.IsSuccessStatusCode)
                throw new Exception("Không xóa được tiến độ SRS trên server.");
        }

        private async Task SoftDeleteRemoteAsync(string table, string serverId)
        {
            var auth = SettingsService.Load().Auth;
            if (auth == null || string.IsNullOrWhiteSpace(auth.UserId)) return;
            using var response = await SendRequestAsync(HttpMethod.Patch,
                $"/rest/v1/{table}?owner_id=eq.{auth.UserId}&id=eq.{serverId}",
                JsonSerializer.Serialize(new { deleted_at = DateTime.UtcNow.ToString("O"), updated_at = DateTime.UtcNow.ToString("O") }));
            if (!response.IsSuccessStatusCode)
                throw new Exception($"Không xóa được dữ liệu khỏi {table} trên server.");
        }

        public async Task<SyncResult> SyncAllAsync()
        {
            if (IsSyncing) return new SyncResult { Error = "Đang đồng bộ..." };
            IsSyncing = true;

            var result = new SyncResult();
            var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sync_log.txt");
            var sbLog = new StringBuilder();
            sbLog.AppendLine($"--- Sync started at {DateTime.Now} ---");
            try
            {
                await EnsureValidTokenAsync();
                var settings = SettingsService.Load();
                var auth = settings.Auth;
                if (auth == null || string.IsNullOrWhiteSpace(auth.UserId))
                {
                    throw new InvalidOperationException("Chưa đăng nhập để đồng bộ.");
                }

                var ownerId = auth.UserId;
                sbLog.AppendLine($"OwnerId (UserId): {ownerId}");
                sbLog.AppendLine($"UserEmail: {auth.UserEmail}");

                result.LogDetails.Add($"Bắt đầu đồng bộ lúc {DateTime.Now:HH:mm:ss dd/MM/yyyy}.");

                // 1. Sync Topics
                await SyncTopicsAsync(ownerId, result);

                // 2. Sync Courses (CardSets)
                await SyncCoursesAsync(ownerId, result);

                var finalTopics = TopicStorage.LoadAllTopics();
                var finalCourses = CardSetStorage.LoadAllSetsSafe();
                result.LocalTopics = finalTopics.Count;
                result.LocalCourses = finalCourses.Count;
                result.LocalCards = finalCourses.Sum(course => CardSetStorage.LoadVocabularyItems(course).Count);
                result.LogDetails.Add(
                    $"Tổng server: {result.RemoteTopics} chủ đề, {result.RemoteCourses} học phần, " +
                    $"{result.RemoteCards} thẻ, {result.RemoteReviewStates} tiến độ ôn tập.");
                result.LogDetails.Add(
                    $"Thay đổi: thêm {result.AddedTopics} chủ đề, {result.AddedCourses} học phần, {result.AddedCards} thẻ; " +
                    $"cập nhật {result.UpdatedTopics} chủ đề, {result.UpdatedCourses} học phần, {result.UpdatedCards} thẻ; " +
                    $"tải lên {result.Pushed} bản ghi.");
                result.LogDetails.Add(
                    $"Hoàn tất trên máy: {result.LocalTopics} chủ đề, {result.LocalCourses} học phần, {result.LocalCards} thẻ.");

                // 3. Mark last sync time
                auth.LastSyncAt = DateTime.UtcNow.ToString("o");
                SettingsService.Save(settings);
                sbLog.AppendLine("Sync completed successfully.");
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                result.LogDetails.Add($"LỖI: {ex.Message}");
                sbLog.AppendLine($"Sync failed with error: {ex}");
            }
            finally
            {
                IsSyncing = false;
                try
                {
                    sbLog.AppendLine(result.DetailedLog);
                    File.WriteAllText(logPath, sbLog.ToString());
                }
                catch { }
            }

            return result;
        }

        private async Task SyncTopicsAsync(string ownerId, SyncResult result)
        {
            var remoteTopics = await FetchAllRowsAsync(
                $"/rest/v1/topics?owner_id=eq.{ownerId}",
                "chủ đề",
                result);
            result.RemoteTopics = remoteTopics.Count;

            var localTopics = TopicStorage.LoadAllTopics();

            // Fetch remote list map
            var remoteMap = new Dictionary<string, Dictionary<string, object>>();
            var remoteByName = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

            foreach (var rt in remoteTopics)
            {
                var rId = GetStringValue(rt.TryGetValue("id", out var idVal) ? idVal : null);
                if (!string.IsNullOrEmpty(rId))
                {
                    remoteMap[rId] = rt;
                }
                var name = GetStringValue(rt.TryGetValue("name", out var nameVal) ? nameVal : null).Trim().ToLower();
                if (!string.IsNullOrEmpty(name))
                {
                    remoteByName[name] = rt;
                }
            }

            // Sync local topics to remote, or update local from remote
            var toSaveLocal = new List<Topic>();
            var toPushRemote = new List<object>();

            // Process local topics
            foreach (var local in localTopics)
            {
                // Try finding remote by ServerId, or by matching title
                Dictionary<string, object>? matchedRemote = null;
                if (!string.IsNullOrEmpty(local.ServerId) && remoteMap.TryGetValue(local.ServerId, out var rById))
                {
                    matchedRemote = rById;
                }
                else if (remoteByName.TryGetValue(local.Title.Trim().ToLower(), out var rByName))
                {
                    matchedRemote = rByName;
                    // Fix local ServerId to match remote
                    local.ServerId = GetStringValue(matchedRemote.TryGetValue("id", out var remIdObj) ? remIdObj : null);
                }

                if (matchedRemote != null)
                {
                    // Check update timestamp
                    var remoteUpdatedStr = GetStringValue(matchedRemote.TryGetValue("updated_at", out var upObj) ? upObj : null);
                    var remoteUpdated = DateTime.TryParse(remoteUpdatedStr, out var rDt) ? rDt.ToUniversalTime() : DateTime.MinValue;
                    var localUpdated = local.CreatedAt.ToUniversalTime();

                    if (remoteUpdated > localUpdated)
                    {
                        // Remote is newer, update local title
                        local.Title = GetStringValue(matchedRemote.TryGetValue("name", out var nObj) ? nObj : null);
                        local.CreatedAt = remoteUpdated;
                        result.UpdatedTopics++;
                        result.Pulled++;
                    }
                    else if (localUpdated > remoteUpdated)
                    {
                        // Local is newer, need to push update
                        var pushObj = new Dictionary<string, object?>
                        {
                            { "owner_id", ownerId },
                            { "name", local.Title },
                            { "updated_at", local.CreatedAt.ToString("o") }
                        };
                        if (!string.IsNullOrEmpty(local.ServerId))
                        {
                            pushObj["id"] = local.ServerId;
                        }
                        toPushRemote.Add(pushObj);
                        result.Pushed++;
                    }
                }
                else
                {
                    // Topic only exists locally, push it
                    var pushObj = new Dictionary<string, object?>
                    {
                        { "owner_id", ownerId },
                        { "name", local.Title },
                        { "updated_at", local.CreatedAt.ToString("o") }
                    };
                    if (!string.IsNullOrEmpty(local.ServerId))
                    {
                        pushObj["id"] = local.ServerId;
                    }
                    toPushRemote.Add(pushObj);
                    result.Pushed++;
                }

                toSaveLocal.Add(local);
            }

            // Push remote topics (upsert) and get generated ServerIds
            if (toPushRemote.Count > 0)
            {
                var jsonBody = JsonSerializer.Serialize(toPushRemote);
                var pushResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/topics", jsonBody, "resolution=merge-duplicates,return=representation");
                if (pushResponse.IsSuccessStatusCode)
                {
                    var pushContent = await pushResponse.Content.ReadAsStringAsync();
                    var returnedTopics = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(pushContent) ?? new();
                    foreach (var rt in returnedTopics)
                    {
                        var rId = GetStringValue(rt.TryGetValue("id", out var idVal) ? idVal : null);
                        var name = GetStringValue(rt.TryGetValue("name", out var nameVal) ? nameVal : null).Trim();
                        // Find the local topic by title and update its ServerId!
                        var match = toSaveLocal.FirstOrDefault(t => string.Equals(t.Title.Trim(), name, StringComparison.OrdinalIgnoreCase));
                        if (match != null && !string.IsNullOrEmpty(rId))
                        {
                            match.ServerId = rId;
                        }
                    }
                }
                else
                {
                    Debug.WriteLine($"Failed to push topics: {pushResponse.ReasonPhrase}");
                }
            }

            // Process remote-only topics
            foreach (var remoteId in remoteMap.Keys)
            {
                var rt = remoteMap[remoteId];
                var name = GetStringValue(rt.TryGetValue("name", out var nObj) ? nObj : null);
                var deletedAt = GetStringValue(rt.TryGetValue("deleted_at", out var delObj) ? delObj : null);

                if (!string.IsNullOrEmpty(deletedAt)) continue;

                var localExists = toSaveLocal.Any(t => string.Equals(t.ServerId, remoteId, StringComparison.OrdinalIgnoreCase));
                if (!localExists)
                {
                    var newTopic = new Topic
                    {
                        // Date-based model defaults collide when several remote records
                        // are downloaded in the same second. Use the server UUID so every
                        // topic has a stable, unique local identity across sync runs.
                        Id = BuildSyncedLocalId("topic", remoteId),
                        ServerId = remoteId,
                        Title = string.IsNullOrEmpty(name) ? "Untitled" : name,
                        CreatedAt = DateTime.TryParse(GetStringValue(rt.TryGetValue("updated_at", out var upObj) ? upObj : null), out var dt) ? dt : DateTime.Now
                    };
                    toSaveLocal.Add(newTopic);
                    result.AddedTopics++;
                    result.Pulled++;
                }
            }

            // Write local topics
            TopicStorage.SaveAllTopics(toSaveLocal);
        }



        private async Task SyncCoursesAsync(string ownerId, SyncResult result)
        {
            var remoteCourses = await FetchAllRowsAsync(
                $"/rest/v1/courses?owner_id=eq.{ownerId}",
                "học phần",
                result);
            result.RemoteCourses = remoteCourses.Count;

            var localCourses = CardSetStorage.LoadAllSetsSafe().ToList();
            var localTopics = TopicStorage.LoadAllTopics();

            var remoteMap = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            var remoteByTitle = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

            foreach (var rc in remoteCourses)
            {
                var rId = GetStringValue(rc.TryGetValue("id", out var idVal) ? idVal : null);
                if (!string.IsNullOrEmpty(rId))
                {
                    remoteMap[rId] = rc;
                }
                var title = GetStringValue(rc.TryGetValue("title", out var titleVal) ? titleVal : null).Trim().ToLower();
                if (!string.IsNullOrEmpty(title))
                {
                    remoteByTitle[title] = rc;
                }
            }

            var toPushRemote = new List<object>();

            foreach (var local in localCourses)
            {
                Dictionary<string, object>? matchedRemote = null;
                if (!string.IsNullOrEmpty(local.ServerId) && remoteMap.TryGetValue(local.ServerId, out var rById))
                {
                    matchedRemote = rById;
                }
                else if (remoteByTitle.TryGetValue(local.Title.Trim().ToLower(), out var rByTitle))
                {
                    matchedRemote = rByTitle;
                    local.ServerId = GetStringValue(matchedRemote.TryGetValue("id", out var idObj) ? idObj : null);
                }

                if (matchedRemote != null)
                {
                    var remoteUpdatedStr = GetStringValue(matchedRemote.TryGetValue("updated_at", out var upObj) ? upObj : null);
                    var remoteUpdated = DateTime.TryParse(remoteUpdatedStr, out var rDt) ? rDt.ToUniversalTime() : DateTime.MinValue;
                    var localUpdated = local.CreatedAt.ToUniversalTime();

                    if (remoteUpdated > localUpdated)
                    {
                        // Remote wins, update local metadata
                        local.Title = GetStringValue(matchedRemote.TryGetValue("title", out var tObj) ? tObj : null);
                        local.Description = GetStringValue(matchedRemote.TryGetValue("description", out var dObj) ? dObj : null);
                        local.Language = GetStringValue(matchedRemote.TryGetValue("language_name", out var lnObj) ? lnObj : null);
                        local.LanguageCode = GetStringValue(matchedRemote.TryGetValue("language_code", out var lcObj) ? lcObj : null);
                        
                        var topIdVal = GetStringValue(matchedRemote.TryGetValue("topic_id", out var topObj) ? topObj : null);
                        if (!string.IsNullOrEmpty(topIdVal))
                        {
                            var matchingTopic = localTopics.FirstOrDefault(t => string.Equals(t.ServerId, topIdVal, StringComparison.OrdinalIgnoreCase));
                            local.TopicId = matchingTopic?.Id;
                        }
                        else
                        {
                            local.TopicId = null;
                        }

                        local.CreatedAt = remoteUpdated;
                        CardSetStorage.SaveSetJson(local);
                        result.UpdatedCourses++;
                        result.PulledCourses++;
                    }
                    else if (localUpdated > remoteUpdated)
                    {
                        // Local is newer, push to remote
                        string? topicServerId = null;
                        if (!string.IsNullOrEmpty(local.TopicId))
                        {
                            var matchingTopic = localTopics.FirstOrDefault(t => string.Equals(t.Id, local.TopicId, StringComparison.OrdinalIgnoreCase));
                            topicServerId = matchingTopic?.ServerId;
                        }

                        var pushObj = new Dictionary<string, object?>
                        {
                            { "owner_id", ownerId },
                            { "title", local.Title },
                            { "description", local.Description ?? "" },
                            { "language_name", local.Language ?? "" },
                            { "language_code", local.LanguageCode ?? "" },
                            { "topic_id", topicServerId },
                            { "updated_at", local.CreatedAt.ToString("o") }
                        };
                        if (!string.IsNullOrEmpty(local.ServerId))
                        {
                            pushObj["id"] = local.ServerId;
                        }
                        toPushRemote.Add(pushObj);
                        result.Pushed++;
                    }
                }
                else
                {
                    // Local only
                    string? topicServerId = null;
                    if (!string.IsNullOrEmpty(local.TopicId))
                    {
                        var matchingTopic = localTopics.FirstOrDefault(t => string.Equals(t.Id, local.TopicId, StringComparison.OrdinalIgnoreCase));
                        topicServerId = matchingTopic?.ServerId;
                    }

                    var pushObj = new Dictionary<string, object?>
                    {
                        { "owner_id", ownerId },
                        { "title", local.Title },
                        { "description", local.Description ?? "" },
                        { "language_name", local.Language ?? "" },
                        { "language_code", local.LanguageCode ?? "" },
                        { "topic_id", topicServerId },
                        { "updated_at", local.CreatedAt.ToString("o") }
                    };
                    if (!string.IsNullOrEmpty(local.ServerId))
                    {
                        pushObj["id"] = local.ServerId;
                    }
                    toPushRemote.Add(pushObj);
                    result.Pushed++;
                }
            }

            // Push remote courses metadata and retrieve ServerIds
            if (toPushRemote.Count > 0)
            {
                var jsonBody = JsonSerializer.Serialize(toPushRemote);
                var pushResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/courses", jsonBody, "resolution=merge-duplicates,return=representation");
                if (pushResponse.IsSuccessStatusCode)
                {
                    var pushContent = await pushResponse.Content.ReadAsStringAsync();
                    var returnedCourses = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(pushContent) ?? new();
                    foreach (var rc in returnedCourses)
                    {
                        var rId = GetStringValue(rc.TryGetValue("id", out var idVal) ? idVal : null);
                        var title = GetStringValue(rc.TryGetValue("title", out var titleVal) ? titleVal : null).Trim();
                        var match = localCourses.FirstOrDefault(c => string.Equals(c.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
                        if (match != null && !string.IsNullOrEmpty(rId))
                        {
                            match.ServerId = rId;
                            CardSetStorage.SaveSetJson(match);
                        }
                    }
                }
            }
            // Remote only courses
            foreach (var remoteId in remoteMap.Keys)
            {
                var rc = remoteMap[remoteId];
                var deletedAt = GetStringValue(rc.TryGetValue("deleted_at", out var delObj) ? delObj : null);
                if (!string.IsNullOrEmpty(deletedAt)) continue;

                var localExists = localCourses.Any(c => string.Equals(c.ServerId, remoteId, StringComparison.OrdinalIgnoreCase));
                if (!localExists)
                {
                    var title = GetStringValue(rc.TryGetValue("title", out var tObj) ? tObj : null);
                    var topIdVal = GetStringValue(rc.TryGetValue("topic_id", out var topObj) ? topObj : null);
                    string? localTopicId = null;
                    if (!string.IsNullOrEmpty(topIdVal))
                    {
                        var matchingTopic = localTopics.FirstOrDefault(t => string.Equals(t.ServerId, topIdVal, StringComparison.OrdinalIgnoreCase));
                        localTopicId = matchingTopic?.Id;
                    }

                    var newCourse = new CardSet
                    {
                        // CardSet's timestamp-based default ID is shared by all courses
                        // created during a fast pull, causing set.json files to overwrite
                        // one another. Derive the local ID from Supabase's UUID instead.
                        Id = BuildSyncedLocalId("set", remoteId),
                        ServerId = remoteId,
                        Title = string.IsNullOrEmpty(title) ? "Untitled" : title,
                        Description = GetStringValue(rc.TryGetValue("description", out var dObj) ? dObj : null),
                        Language = GetStringValue(rc.TryGetValue("language_name", out var lnObj) ? lnObj : null),
                        LanguageCode = GetStringValue(rc.TryGetValue("language_code", out var lcObj) ? lcObj : null),
                        TopicId = localTopicId,
                        CreatedAt = DateTime.TryParse(GetStringValue(rc.TryGetValue("updated_at", out var upObj) ? upObj : null), out var dt) ? dt : DateTime.Now
                    };

                    CardSetStorage.SaveSetJson(newCourse);
                    localCourses.Add(newCourse);
                    result.AddedCourses++;
                    result.PulledCourses++;
                }
            }

            // Pull every page. PostgREST otherwise caps a request at 1000 rows.
            var remoteReviews = await FetchAllRowsAsync(
                $"/rest/v1/review_states?owner_id=eq.{ownerId}",
                "tiến độ ôn tập",
                result);
            result.RemoteReviewStates = remoteReviews.Count;

            var reviewsByCardId = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in remoteReviews)
            {
                var cid = GetStringValue(r.TryGetValue("card_id", out var cidObj) ? cidObj : null);
                if (!string.IsNullOrEmpty(cid))
                {
                    reviewsByCardId[cid] = r;
                }
            }
            var allRemoteCards = await FetchAllRowsAsync(
                $"/rest/v1/cards?owner_id=eq.{ownerId}",
                "thẻ",
                result);
            result.RemoteCards = allRemoteCards.Count;

            var remoteCardsByCourseId = new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var rc in allRemoteCards)
            {
                var cid = GetStringValue(rc.TryGetValue("course_id", out var cidObj) ? cidObj : null);
                if (!string.IsNullOrEmpty(cid))
                {
                    if (!remoteCardsByCourseId.TryGetValue(cid, out var list))
                    {
                        list = new List<Dictionary<string, object>>();
                        remoteCardsByCourseId[cid] = list;
                    }
                    list.Add(rc);
                }
            }

            // 3. Process courses sequentially but with cached data
            foreach (var course in localCourses)
            {
                if (!string.IsNullOrEmpty(course.ServerId))
                {
                    remoteCardsByCourseId.TryGetValue(course.ServerId, out var courseRemoteCards);
                    var remoteCardCount = courseRemoteCards?.Count ?? 0;
                    var beforeCardCount = CardSetStorage.LoadVocabularyItems(course).Count;
                    var beforePulledCards = result.PulledCards;
                    await SyncCardsForCourseAsync(ownerId, course, courseRemoteCards ?? new(), reviewsByCardId, result);
                    var afterCardCount = CardSetStorage.LoadVocabularyItems(course).Count;
                    var changedCards = result.PulledCards - beforePulledCards;
                    result.LogDetails.Add(
                        $"• {course.Title}: server {remoteCardCount} thẻ; máy {beforeCardCount} → {afterCardCount} thẻ" +
                        (changedCards > 0 ? $" (tải/cập nhật {changedCards})" : ""));
                }
            }
        }

        private async Task SyncCardsForCourseAsync(
            string ownerId,
            CardSet course,
            List<Dictionary<string, object>> remoteCards,
            Dictionary<string, Dictionary<string, object>> reviewsByCardId,
            SyncResult result)
        {
            if (string.IsNullOrEmpty(course.ServerId)) return;

            var localCards = CardSetStorage.LoadVocabularyItems(course);
            var remoteCardQueues = BuildRemoteCardQueues(remoteCards);

            var toPushCards = new List<object>();
            var toPushReviews = new List<object>();
            var mergedCards = new List<CardItem>();
            var newCardsToLinkReviews = new List<CardItem>();

            // Process local cards
            foreach (var local in localCards)
            {
                var key = CardSetStorage.BuildCardKey(local);
                
                Dictionary<string, object>? rc = null;
                if (remoteCardQueues.TryGetValue(key, out var matchingCards) && matchingCards.Count > 0)
                    rc = matchingCards.Dequeue();

                var remoteCardId = rc != null ? GetStringValue(rc.TryGetValue("id", out var idObj) ? idObj : null) : null;
                Dictionary<string, object>? reviewState = null;
                if (!string.IsNullOrEmpty(remoteCardId))
                {
                    reviewsByCardId.TryGetValue(remoteCardId, out reviewState);
                }

                if (rc != null)
                {
                    // Card exists on remote
                    if (reviewState != null)
                    {
                        var remoteLevel = GetIntValue(reviewState.TryGetValue("level", out var lvlObj) ? lvlObj : null) ?? 0;
                        var remoteRepCount = GetIntValue(reviewState.TryGetValue("repetition_count", out var repObj) ? repObj : null) ?? 0;
                        var remoteWrongCount = GetIntValue(reviewState.TryGetValue("wrong_count", out var wrObj) ? wrObj : null) ?? 0;
                        
                        var remoteNextReviewStr = GetStringValue(reviewState.TryGetValue("next_review_at", out var nrObj) ? nrObj : null);
                        var remoteNextReview = DateTime.TryParse(remoteNextReviewStr, out var rNextDt) ? rNextDt.ToUniversalTime() : DateTime.MinValue;
                        
                        var remoteLastReviewedStr = GetStringValue(reviewState.TryGetValue("last_reviewed_at", out var lrObj) ? lrObj : null);
                        var remoteLastReviewed = DateTime.TryParse(remoteLastReviewedStr, out var rLastDt) ? rLastDt.ToUniversalTime() : DateTime.MinValue;

                        var remoteReviewUpdatedStr = GetStringValue(reviewState.TryGetValue("updated_at", out var upObj) ? upObj : null);
                        var remoteReviewUpdated = DateTime.TryParse(remoteReviewUpdatedStr, out var rUpDt) ? rUpDt.ToUniversalTime() : DateTime.MinValue;

                        var localLastReviewed = ParseSrsDateTime(local.SrsLastReviewedAt) ?? DateTime.MinValue;

                        if (remoteReviewUpdated > localLastReviewed.ToUniversalTime() && remoteRepCount >= local.SrsReviewCount)
                        {
                            // Remote review state is newer, update local
                            local.SrsLevel = remoteLevel;
                            local.SrsReviewCount = remoteRepCount;
                            local.SrsLapseCount = remoteWrongCount;
                            local.SrsDueDate = rNextDt != DateTime.MinValue ? rNextDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
                            local.SrsLastReviewedAt = rLastDt != DateTime.MinValue ? rLastDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : null;
                        }
                        else if (localLastReviewed.ToUniversalTime() > remoteReviewUpdated || local.SrsReviewCount > remoteRepCount)
                        {
                            // Local review state is newer, push to remote
                            var pushReview = new Dictionary<string, object?>
                            {
                                { "owner_id", ownerId },
                                { "card_id", remoteCardId },
                                { "level", local.SrsLevel },
                                { "repetition_count", local.SrsReviewCount },
                                { "wrong_count", local.SrsLapseCount },
                                { "next_review_at", ParseSrsDate(local.SrsDueDate)?.ToString("o") },
                                { "last_reviewed_at", ParseSrsDateTime(local.SrsLastReviewedAt)?.ToString("o") },
                                { "updated_at", DateTime.UtcNow.ToString("o") }
                            };
                            toPushReviews.Add(pushReview);
                            result.Pushed++;
                        }
                    }
                    else
                    {
                        // No review state on remote but local has review history
                        if (local.SrsReviewCount > 0 || !string.IsNullOrEmpty(local.SrsLastReviewedAt))
                        {
                            var pushReview = new Dictionary<string, object?>
                            {
                                { "owner_id", ownerId },
                                { "card_id", remoteCardId },
                                { "level", local.SrsLevel },
                                { "repetition_count", local.SrsReviewCount },
                                { "wrong_count", local.SrsLapseCount },
                                { "next_review_at", ParseSrsDate(local.SrsDueDate)?.ToString("o") },
                                { "last_reviewed_at", ParseSrsDateTime(local.SrsLastReviewedAt)?.ToString("o") },
                                { "updated_at", DateTime.UtcNow.ToString("o") }
                            };
                            toPushReviews.Add(pushReview);
                            result.Pushed++;
                        }
                    }

                    // Check if local card metadata was updated (meaning Term, Definition, or Pronunciation differs)
                    var remoteTerm = GetStringValue(rc.TryGetValue("term", out var tObj) ? tObj : null);
                    var remoteDef = GetStringValue(rc.TryGetValue("definition", out var dObj) ? dObj : null);
                    var remotePinyin = GetStringValue(rc.TryGetValue("pronunciation", out var pObj) ? pObj : null);

                    if (local.Term != remoteTerm || local.Definition != remoteDef || (local.Pinyin ?? "") != (remotePinyin ?? ""))
                    {
                        var pushCard = new Dictionary<string, object?>
                        {
                            { "id", remoteCardId },
                            { "owner_id", ownerId },
                            { "course_id", course.ServerId },
                            { "term", local.Term },
                            { "definition", local.Definition },
                            { "pronunciation", local.Pinyin ?? "" },
                            { "updated_at", DateTime.UtcNow.ToString("o") }
                        };
                        toPushCards.Add(pushCard);
                        result.Pushed++;
                    }
                }
                else
                {
                    // Card only exists locally, push it
                    var pushCard = new Dictionary<string, object?>
                    {
                        { "owner_id", ownerId },
                        { "course_id", course.ServerId },
                        { "term", local.Term },
                        { "definition", local.Definition },
                        { "pronunciation", local.Pinyin ?? "" },
                        { "updated_at", DateTime.UtcNow.ToString("o") }
                    };
                    toPushCards.Add(pushCard);
                    newCardsToLinkReviews.Add(local);
                    result.Pushed++;
                }

                mergedCards.Add(local);
            }

            // Every row left in the queues is a remote occurrence that did not
            // match a local occurrence, including repeated cards with equal text.
            foreach (var rc in remoteCardQueues.Values.SelectMany(queue => queue))
            {
                var term = GetStringValue(rc.TryGetValue("term", out var t) ? t : null);
                var definition = GetStringValue(rc.TryGetValue("definition", out var d) ? d : null);
                var pronunciation = GetStringValue(rc.TryGetValue("pronunciation", out var pr) ? pr : null);

                var deletedAt = GetStringValue(rc.TryGetValue("deleted_at", out var delObj) ? delObj : null);
                if (!string.IsNullOrEmpty(deletedAt)) continue;

                var newCard = new CardItem
                {
                    Term = term,
                    Definition = definition,
                    Pinyin = string.IsNullOrEmpty(pronunciation) ? null : pronunciation
                };

                var remoteCardId = GetStringValue(rc.TryGetValue("id", out var idObj) ? idObj : null);
                if (!string.IsNullOrEmpty(remoteCardId) && reviewsByCardId.TryGetValue(remoteCardId, out var reviewState))
                {
                    newCard.SrsLevel = GetIntValue(reviewState.TryGetValue("level", out var lvlObj) ? lvlObj : null) ?? 0;
                    newCard.SrsReviewCount = GetIntValue(reviewState.TryGetValue("repetition_count", out var repObj) ? repObj : null) ?? 0;
                    newCard.SrsLapseCount = GetIntValue(reviewState.TryGetValue("wrong_count", out var wrObj) ? wrObj : null) ?? 0;
                    
                    var nextReviewStr = GetStringValue(reviewState.TryGetValue("next_review_at", out var nrObj) ? nrObj : null);
                    if (DateTime.TryParse(nextReviewStr, out var nextDt))
                    {
                        newCard.SrsDueDate = nextDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                    var lastReviewedStr = GetStringValue(reviewState.TryGetValue("last_reviewed_at", out var lrObj) ? lrObj : null);
                    if (DateTime.TryParse(lastReviewedStr, out var lastDt))
                    {
                        newCard.SrsLastReviewedAt = lastDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    }
                }

                mergedCards.Add(newCard);
                result.AddedCards++;
                result.PulledCards++;
            }

            // Save course cards back to C# Vocabs.txt / config
            course.Items = mergedCards;
            course.VocabCount = mergedCards.Count;
            if (!string.IsNullOrWhiteSpace(course.VocabsFilePath))
            {
                CardSetStorage.WriteCardsToFile(course.VocabsFilePath, mergedCards);
            }
            CardSetStorage.SaveSetJson(course);

            // Push cards and retrieve their ServerIds if there are new cards to link reviews for
            if (toPushCards.Count > 0)
            {
                var cardsJson = JsonSerializer.Serialize(toPushCards);
                var pushResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/cards", cardsJson, "resolution=merge-duplicates,return=representation");
                if (pushResponse.IsSuccessStatusCode)
                {
                    var pushContent = await pushResponse.Content.ReadAsStringAsync();
                    var returnedCards = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(pushContent) ?? new();
                    
                    if (newCardsToLinkReviews.Count > 0)
                    {
                        var returnedCardQueues = BuildRemoteCardQueues(returnedCards);

                        // Now link new reviews to correct card integer IDs
                        foreach (var localCard in newCardsToLinkReviews)
                        {
                            var key = CardSetStorage.BuildCardKey(localCard);
                            if (returnedCardQueues.TryGetValue(key, out var matches) && matches.Count > 0)
                            {
                                var returnedCard = matches.Dequeue();
                                var rId = GetStringValue(returnedCard.TryGetValue("id", out var id) ? id : null);
                                if (string.IsNullOrWhiteSpace(rId)) continue;
                                var pushReview = new Dictionary<string, object?>
                                {
                                    { "owner_id", ownerId },
                                    { "card_id", rId },
                                    { "level", localCard.SrsLevel },
                                    { "repetition_count", localCard.SrsReviewCount },
                                    { "wrong_count", localCard.SrsLapseCount },
                                    { "next_review_at", ParseSrsDate(localCard.SrsDueDate)?.ToString("o") },
                                    { "last_reviewed_at", ParseSrsDateTime(localCard.SrsLastReviewedAt)?.ToString("o") },
                                    { "updated_at", DateTime.UtcNow.ToString("o") }
                                };
                                toPushReviews.Add(pushReview);
                                result.Pushed++;
                            }
                        }
                    }
                }
                else
                {
                    Debug.WriteLine($"Failed to push cards: {pushResponse.ReasonPhrase}");
                }
            }

            // Push reviews
            if (toPushReviews.Count > 0)
            {
                var reviewsJson = JsonSerializer.Serialize(toPushReviews);
                var pushResponse = await SendRequestAsync(HttpMethod.Post, "/rest/v1/review_states", reviewsJson, "resolution=merge-duplicates");
                if (!pushResponse.IsSuccessStatusCode)
                {
                    Debug.WriteLine($"Failed to push reviews: {pushResponse.ReasonPhrase}");
                }
            }
        }

        private static string GetStringValue(object? obj)
        {
            if (obj == null) return "";
            if (obj is string s) return s;
            if (obj is JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.String) return el.GetString() ?? "";
                if (el.ValueKind == JsonValueKind.Number) return el.GetRawText();
                return el.ToString();
            }
            return obj.ToString() ?? "";
        }

        private static string BuildSyncedLocalId(string prefix, string serverId)
        {
            var safeServerId = new string((serverId ?? "")
                .Where(char.IsLetterOrDigit)
                .ToArray());

            if (string.IsNullOrWhiteSpace(safeServerId))
                safeServerId = Guid.NewGuid().ToString("N");

            return $"{prefix}_{safeServerId}";
        }

        private static int? GetIntValue(object? obj)
        {
            if (obj == null) return null;
            if (obj is int i) return i;
            if (obj is long l) return (int)l;
            if (obj is JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)) return val;
                if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var parsed)) return parsed;
            }
            if (int.TryParse(obj.ToString(), out var p)) return p;
            return null;
        }

        private static DateTime? ParseSrsDate(string? dateText)
        {
            return ParseSrsTimestamp(dateText);
        }

        private static DateTime? ParseSrsDateTime(string? dateText)
        {
            return ParseSrsTimestamp(dateText);
        }

        private static DateTime? ParseSrsTimestamp(string? dateText)
        {
            if (string.IsNullOrWhiteSpace(dateText)) return null;

            var value = dateText.Trim();
            if (DateTimeOffset.TryParse(
                    value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
                    out var timestamp))
            {
                return timestamp.UtcDateTime;
            }

            // Compatibility with older local files that used these exact formats.
            var formats = new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss" };
            if (DateTime.TryParseExact(
                    value,
                    formats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out var legacyDate))
            {
                return legacyDate.ToUniversalTime();
            }

            return null;
        }

        private static bool AreSrsDatesEqual(string? d1, string? d2)
        {
            var dt1 = ParseSrsTimestamp(d1);
            var dt2 = ParseSrsTimestamp(d2);
            if (dt1 == null && dt2 == null) return true;
            if (dt1 == null || dt2 == null) return false;
            return Math.Abs((dt1.Value - dt2.Value).TotalSeconds) < 1.0;
        }

        private static Guid GenerateDeterministicGuid(string input)
        {
            using var sha256 = SHA256.Create();
            var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(input));
            var newGuidBytes = new byte[16];
            Array.Copy(hash, 0, newGuidBytes, 0, 16);
            return new Guid(newGuidBytes);
        }
    }
}
