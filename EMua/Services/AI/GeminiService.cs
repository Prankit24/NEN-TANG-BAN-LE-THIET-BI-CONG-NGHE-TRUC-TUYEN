
using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EMua.Services.AI
{
    public class GeminiService : IAIService
    {
        public string ProviderName => "Gemini";

        private static DateTimeOffset? _quotaExhaustedUntil;
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        private readonly ILogger<GeminiService> _logger;
        private readonly AiProviderSettingsService? _aiSettings;

        public GeminiService(
            HttpClient httpClient,
            IConfiguration configuration,
            ILogger<GeminiService> logger,
            AiProviderSettingsService? aiSettings = null)
        {
            _httpClient = httpClient;
            _configuration = configuration;
            _logger = logger;
            _aiSettings = aiSettings;
        }

        public Task<string> AskAsync(string message, System.Threading.CancellationToken cancellationToken = default)
            => AskWithSystemPromptAsync(AIPrompts.StoreAssistant, message, expectJson: false, cancellationToken);

        public async Task<string> AskWithSystemPromptAsync(
            string systemPrompt,
            string message,
            bool expectJson = false,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(message))
                throw new ArgumentException(
                    "Câu hỏi không được để trống.");

            // Kiểm tra trạng thái cạn kiệt Quota: Nếu đã bị 429 RESOURCE_EXHAUSTED trước đó, không gọi lại Gemini
            if (_quotaExhaustedUntil.HasValue)
            {
                if (DateTimeOffset.UtcNow < _quotaExhaustedUntil.Value)
                {
                    var waitSec = (int)(_quotaExhaustedUntil.Value - DateTimeOffset.UtcNow).TotalSeconds;
                    _logger.LogWarning("EMUA AI: Gemini API đang cạn kiệt Quota (RESOURCE_EXHAUSTED). Tạm ngưng gọi trong {WaitSec}s để bảo vệ hệ thống.", waitSec);
                    throw new HttpRequestException("Gemini HTTP 429: RESOURCE_EXHAUSTED (Quota Exceeded)", null, System.Net.HttpStatusCode.TooManyRequests);
                }

                _quotaExhaustedUntil = null;
            }

            var effective = _aiSettings?.GetEffectiveSettings();
            if (effective != null && !effective.GeminiEnabled)
                throw new InvalidOperationException("Gemini Provider đang bị tắt trong Admin/System.");

            var apiKey = !string.IsNullOrWhiteSpace(effective?.GeminiApiKey)
                ? effective.GeminiApiKey
                : _configuration["Gemini:ApiKey"]?.Trim();
            var model = !string.IsNullOrWhiteSpace(effective?.GeminiModel)
                ? effective.GeminiModel
                : _configuration["Gemini:Model"]?.Trim();

            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException(
                    "Chưa cấu hình Gemini:ApiKey.");

            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException(
                    "Chưa cấu hình Gemini:Model.");

            if (model.StartsWith(
                "models/", StringComparison.OrdinalIgnoreCase))
            {
                model = model.Substring("models/".Length);
            }

            if (model.Equals("gemini-3.8-flash", StringComparison.OrdinalIgnoreCase))
            {
                model = "gemini-1.5-flash";
            }

            var url =
                "https://generativelanguage.googleapis.com/" +
                "v1beta/models/" +
                Uri.EscapeDataString(model) +
                ":generateContent";

            var generationConfig =
                new System.Collections.Generic.Dictionary<string, object>
                {
                    ["maxOutputTokens"] = expectJson ? 900 : 800,
                    ["temperature"] = expectJson ? 0.1 : 0.3
                };

            if (expectJson)
            {
                generationConfig["responseMimeType"] = "application/json";
            }

            // Tắt suy nghĩ kéo dài (thinking) không cần thiết để phản hồi tức thì
            if (model.StartsWith(
                "gemini-2.5-", StringComparison.OrdinalIgnoreCase))
            {
                generationConfig["thinkingConfig"] =
                    new { thinkingBudget = 0 };
            }
            else if (model.StartsWith(
                "gemini-3", StringComparison.OrdinalIgnoreCase))
            {
                generationConfig["thinkingConfig"] =
                    new { thinkingLevel = "low" };
            }

            var body = new
            {
                systemInstruction = new
                {
                    parts = new[]
                    {
                        new
                        {
                            text = string.IsNullOrWhiteSpace(systemPrompt) ? AIPrompts.StoreAssistant : systemPrompt
                        }
                    }
                },
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[]
                        {
                            new { text = message }
                        }
                    }
                },
                generationConfig
            };

            _logger.LogInformation(
                "EMUA AI: Đang gọi Gemini model {Model}", model);

            HttpResponseMessage response = null!;
            string json = "";

            // Retry tối đa 2 lần (1 attempt + 1 retry) CHỈ khi gặp lỗi tạm thời (429, 503, 504)
            // Không retry lỗi 400, 401, 403, 404
            const int maxRetries = 2;
            for (var attempt = 1; attempt <= maxRetries; attempt++)
            {
                var attemptTimer = System.Diagnostics.Stopwatch.StartNew();
                using var attemptRequest = new HttpRequestMessage(HttpMethod.Post, url);
                attemptRequest.Headers.Add("x-goog-api-key", apiKey);
                attemptRequest.Content = JsonContent.Create(body);

                response?.Dispose();
                try
                {
                    response = await _httpClient.SendAsync(attemptRequest, cancellationToken);
                    json = await response.Content.ReadAsStringAsync(cancellationToken);
                    attemptTimer.Stop();

                    _logger.LogInformation(
                        "EMUA AI: Gemini Attempt {Attempt}/{MaxRetries} hoàn thành sau {ElapsedMs} ms. HTTP: {StatusCode}",
                        attempt,
                        maxRetries,
                        attemptTimer.ElapsedMilliseconds,
                        (int)response.StatusCode);
                }
                catch (Exception ex)
                {
                    attemptTimer.Stop();
                    _logger.LogWarning(
                        ex,
                        "EMUA AI: Gemini Attempt {Attempt}/{MaxRetries} thất bại sau {ElapsedMs} ms",
                        attempt,
                        maxRetries,
                        attemptTimer.ElapsedMilliseconds);
                    throw;
                }

                if (response.IsSuccessStatusCode)
                {
                    _aiSettings?.RecordRuntimeResult("gemini", true, (int)response.StatusCode, 0, "Hoạt động bình thường.");
                    break;
                }

                var statusCode = (int)response.StatusCode;
                _aiSettings?.RecordRuntimeResult("gemini", false, statusCode, 0, $"Gemini gặp lỗi HTTP {statusCode}.");
                var isTransient = statusCode == 503 || statusCode == 429 || statusCode == 504;

                // Kiểm tra xem 429 có phải do cạn hẳn Quota không
                var isExhaustedQuota = false;
                if (statusCode == 429)
                {
                    isExhaustedQuota = true;
                    _quotaExhaustedUntil = DateTimeOffset.UtcNow.AddMinutes(5);
                    _logger.LogWarning("EMUA AI: Phát hiện lỗi 429 RESOURCE_EXHAUSTED / Quota Exceeded. Kích hoạt tạm ngưng gọi Gemini trong 5 phút.");
                }

                if (isTransient && !isExhaustedQuota && attempt < maxRetries)
                {
                    // Đọc Retry-After header nếu có, mặc định 1.5s
                    var delay = TimeSpan.FromMilliseconds(1500);
                    if (response.Headers.RetryAfter != null)
                    {
                        if (response.Headers.RetryAfter.Delta.HasValue)
                        {
                            delay = response.Headers.RetryAfter.Delta.Value;
                        }
                        else if (response.Headers.RetryAfter.Date.HasValue)
                        {
                            var diff = response.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
                            if (diff > TimeSpan.Zero) delay = diff;
                        }
                    }

                    // Không retry nếu delay > 3s để tránh kéo dài request của khách
                    if (delay > TimeSpan.FromSeconds(3))
                    {
                        _logger.LogWarning("Gemini yêu cầu Retry-After quá lâu ({Seconds}s). Hủy retry.", delay.TotalSeconds);
                        break;
                    }

                    _logger.LogWarning("Gemini HTTP {StatusCode} (Attempt {Attempt}/{Max}). Chờ {Ms}ms thử lại...", statusCode, attempt, maxRetries, (int)delay.TotalMilliseconds);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                break;
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    string apiError = "";

                    try
                    {
                        using var errorDoc = JsonDocument.Parse(json);

                        if (errorDoc.RootElement.TryGetProperty(
                                "error", out var error))
                        {
                            var code = error.TryGetProperty(
                                "status", out var status)
                                ? status.GetString()
                                : null;

                            var detail = error.TryGetProperty(
                                "message", out var detailElement)
                                ? detailElement.GetString()
                                : null;

                            apiError = $"{code}: {detail}";
                        }
                    }
                    catch (JsonException)
                    {
                        apiError = "Không đọc được chi tiết lỗi API.";
                    }

                    _logger.LogError(
                        "Gemini HTTP {StatusCode}, model {Model}: {Error}",
                        (int)response.StatusCode,
                        model,
                        apiError);

                    throw new HttpRequestException(
                        $"Gemini HTTP {(int)response.StatusCode}: {apiError}",
                        null,
                        response.StatusCode);
                }
            }

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (!root.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                throw new InvalidOperationException(
                    "Gemini không trả về candidates. " +
                    "Kiểm tra promptFeedback và log API.");
            }

            var candidate = candidates[0];

            if (candidate.TryGetProperty(
                "finishReason", out var finishReason))
            {
                var reason = finishReason.GetString();

                if (reason == "SAFETY")
                    throw new InvalidOperationException(
                        "Gemini từ chối câu hỏi vì giới hạn an toàn.");

                if (reason == "MAX_TOKENS")
                    _logger.LogWarning(
                        "Gemini đã đạt giới hạn output tokens.");
            }

            if (!candidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    "Gemini không trả về nội dung văn bản.");
            }

            var answer = new StringBuilder();

            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("thought", out var thought) &&
                    thought.ValueKind == JsonValueKind.True)
                    continue;

                if (part.TryGetProperty("text", out var text) &&
                    text.ValueKind == JsonValueKind.String)
                {
                    answer.Append(text.GetString());
                }
            }

            var result = answer.ToString().Trim();

            if (string.IsNullOrWhiteSpace(result))
                throw new InvalidOperationException(
                    "Gemini trả về nội dung rỗng.");

            _logger.LogInformation(
                "EMUA AI: Gemini phản hồi thành công.");

            return result;
        }
    }
}
