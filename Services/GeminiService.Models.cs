using System.Net;
using System.Text.Json;

namespace TocflQuiz.Services;

public static partial class GeminiService
{
    public static async Task<string> ProbeModelAsync(string apiKey, string model, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
            request.Headers.Add("x-goog-api-key", apiKey.Trim());
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                contents = new[] { new { parts = new[] { new { text = "Return only this JSON object: {\"ok\":true}" } } } },
                generationConfig = new { responseMimeType = "application/json", maxOutputTokens = 256 }
            }), System.Text.Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return (int)response.StatusCode switch
            {
                503 => "503 · quá tải", 429 => "429 · giới hạn lượt dùng", 403 => "403 · không có quyền",
                401 => "401 · key không hợp lệ", 400 => "400 · không hỗ trợ yêu cầu JSON",
                404 => "404 · model không khả dụng", _ => $"HTTP {(int)response.StatusCode}"
            };
            var content = await response.Content.ReadAsStringAsync(timeout.Token);
            using var document = JsonDocument.Parse(content);
            var output = ExtractText(content);
            if (string.IsNullOrWhiteSpace(output)) return "Không có nội dung trả về";
            using var json = JsonDocument.Parse(CleanJson(output));
            return json.RootElement.ValueKind == JsonValueKind.Object ? "OK" : "Phản hồi không đúng JSON object";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return "Quá 15 giây"; }
        catch (HttpRequestException) { return "Lỗi kết nối"; }
        catch (JsonException) { return "Phản hồi không đúng JSON"; }
        catch (InvalidOperationException) { return "Model không trả nội dung phù hợp"; }
    }

    public static async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("Nhập API key trước khi tải model.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var models = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pageToken = "";
        do
        {
            if (!visited.Add(pageToken)) throw new InvalidOperationException("Không tải được đầy đủ danh sách model. Hãy thử lại.");
            var url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000";
            if (pageToken.Length > 0) url += "&pageToken=" + Uri.EscapeDataString(pageToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-goog-api-key", apiKey.Trim());
            using var response = await Http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode switch
                {
                    HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized => "API key không hợp lệ hoặc yêu cầu bị từ chối. Kiểm tra lại key.",
                    HttpStatusCode.Forbidden => "API key chưa được cấp quyền truy cập Gemini API hoặc bị giới hạn.",
                    HttpStatusCode.TooManyRequests => "Gemini đang giới hạn yêu cầu. Hãy đợi rồi tải lại.",
                    _ => "Chưa tải được danh sách model từ Gemini. Hãy thử lại sau."
                });
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (document.RootElement.TryGetProperty("models", out var items))
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("supportedGenerationMethods", out var methods) ||
                        !methods.EnumerateArray().Any(method => method.GetString() == "generateContent")) continue;
                    var name = item.GetProperty("name").GetString() ?? "";
                    if (name.StartsWith("models/", StringComparison.Ordinal)) name = name[7..];
                    if (name.Length > 0) models.Add(name);
                }
            pageToken = document.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() ?? "" : "";
        } while (pageToken.Length > 0);
        return models.ToArray();
    }
}
