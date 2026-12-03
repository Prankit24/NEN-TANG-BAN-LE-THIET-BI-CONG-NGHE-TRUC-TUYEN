using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace EMua.Services.AI;

public sealed class AiProviderSettings
{
    public bool GeminiEnabled { get; set; } = true;
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-2.5-flash-lite";
    public bool GroqEnabled { get; set; } = true;
    public string GroqApiKey { get; set; } = string.Empty;
    public string GroqModel { get; set; } = "qwen/qwen3.8-27b";
}

public sealed class AiProviderHealth
{
    public string Status { get; set; } = "Chưa kiểm tra";
    public int HttpStatus { get; set; }
    public long LatencyMs { get; set; }
    public string CheckedAt { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool IsHealthy { get; set; }
}

public sealed class AiProviderSettingsService
{
    private readonly string _filePath;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly object _lock = new();
    private AiProviderSettings? _cached;
    private AiProviderHealth _geminiHealth = new();
    private AiProviderHealth _groqHealth = new();

    public AiProviderSettingsService(
        IWebHostEnvironment env,
        IDataProtectionProvider dataProtection,
        IConfiguration configuration)
    {
        var appData = Path.Combine(env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(appData);
        _filePath = Path.Combine(appData, "ai_provider_settings.dat");
        _protector = dataProtection.CreateProtector("EMua.AiProviderSettings.v1");
        _configuration = configuration;
    }

    public AiProviderSettings GetEffectiveSettings()
    {
        lock (_lock)
        {
            if (_cached == null)
            {
                _cached = LoadFromDisk() ?? new AiProviderSettings();
            }

            return new AiProviderSettings
            {
                GeminiEnabled = _cached.GeminiEnabled,
                GeminiApiKey = !string.IsNullOrWhiteSpace(_cached.GeminiApiKey)
                    ? _cached.GeminiApiKey
                    : (_configuration["Gemini:ApiKey"]?.Trim() ?? string.Empty),
                GeminiModel = !string.IsNullOrWhiteSpace(_cached.GeminiModel)
                    ? _cached.GeminiModel
                    : (_configuration["Gemini:Model"]?.Trim() ?? "gemini-2.5-flash-lite"),
                GroqEnabled = _cached.GroqEnabled,
                GroqApiKey = !string.IsNullOrWhiteSpace(_cached.GroqApiKey)
                    ? _cached.GroqApiKey
                    : (_configuration["Groq:ApiKey"]?.Trim() ?? string.Empty),
                GroqModel = !string.IsNullOrWhiteSpace(_cached.GroqModel)
                    ? _cached.GroqModel
                    : (_configuration["Groq:Model"]?.Trim() ?? "qwen/qwen3.8-27b")
            };
        }
    }

    public void Save(bool geminiEnabled, string? geminiApiKey, string? geminiModel, bool groqEnabled, string? groqApiKey, string? groqModel)
    {
        lock (_lock)
        {
            var current = _cached ?? LoadFromDisk() ?? new AiProviderSettings();
            var updated = new AiProviderSettings
            {
                GeminiEnabled = geminiEnabled,
                GeminiApiKey = !string.IsNullOrWhiteSpace(geminiApiKey) ? geminiApiKey.Trim() : current.GeminiApiKey,
                GeminiModel = !string.IsNullOrWhiteSpace(geminiModel) ? geminiModel.Trim() : current.GeminiModel,
                GroqEnabled = groqEnabled,
                GroqApiKey = !string.IsNullOrWhiteSpace(groqApiKey) ? groqApiKey.Trim() : current.GroqApiKey,
                GroqModel = !string.IsNullOrWhiteSpace(groqModel) ? groqModel.Trim() : current.GroqModel
            };

            var json = JsonSerializer.Serialize(updated);
            var protectedPayload = _protector.Protect(json);
            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, protectedPayload);
            File.Move(tempPath, _filePath, overwrite: true);
            _cached = updated;
            _geminiHealth = new AiProviderHealth { Status = "Chưa kiểm tra", Message = "Vừa cập nhật cấu hình." };
            _groqHealth = new AiProviderHealth { Status = "Chưa kiểm tra", Message = "Vừa cập nhật cấu hình." };
        }
    }

    public AiProviderHealth GetHealth(string provider)
    {
        lock (_lock)
        {
            return string.Equals(provider, "gemini", StringComparison.OrdinalIgnoreCase)
                ? _geminiHealth
                : _groqHealth;
        }
    }

    public void RecordRuntimeResult(string provider, bool success, int httpStatus, long latencyMs, string message)
    {
        var h = new AiProviderHealth
        {
            IsHealthy = success,
            Status = success ? "Hoạt động bình thường" : $"Lỗi HTTP {httpStatus}",
            HttpStatus = httpStatus,
            LatencyMs = latencyMs,
            CheckedAt = EMua.Helpers.TimeZoneHelper.NowVietnam().ToString("HH:mm:ss dd/MM/yyyy"),
            Message = message
        };
        lock (_lock)
        {
            if (string.Equals(provider, "gemini", StringComparison.OrdinalIgnoreCase))
                _geminiHealth = h;
            else
                _groqHealth = h;
        }
    }

    private AiProviderSettings? LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_filePath)) return null;
            var protectedPayload = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(protectedPayload)) return null;
            var json = _protector.Unprotect(protectedPayload);
            return JsonSerializer.Deserialize<AiProviderSettings>(json);
        }
        catch
        {
            return null;
        }
    }
}
