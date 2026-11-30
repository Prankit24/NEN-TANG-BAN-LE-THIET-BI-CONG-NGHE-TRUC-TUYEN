using System.Text.Json;
using EMua.Models;

namespace EMua.Services;

public class ContactSettingsService
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ContactSettingsService(IWebHostEnvironment env)
    {
        var appData = Path.Combine(env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(appData);
        _filePath = Path.Combine(appData, "contact-settings.json");
    }

    public ContactSettings Get()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
            {
                var defaults = new ContactSettings();
                SaveInternal(defaults);
                return defaults;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                var settings = JsonSerializer.Deserialize<ContactSettings>(json) ?? new ContactSettings();
                NormalizeOrder(settings);
                return settings;
            }
            catch
            {
                return new ContactSettings();
            }
        }
    }

    public void Save(ContactSettings settings)
    {
        lock (_lock)
        {
            NormalizeOrder(settings);
            SaveInternal(settings);
        }
    }

    private static void NormalizeOrder(ContactSettings settings)
    {
        var allowed = new[] { "hotline", "zalo", "messenger" };
        var cleaned = (settings.ChannelOrder ?? new List<string>())
            .Select(x => x?.Trim().ToLowerInvariant() ?? "")
            .Where(x => allowed.Contains(x))
            .Distinct()
            .ToList();

        foreach (var key in allowed)
        {
            if (!cleaned.Contains(key))
                cleaned.Add(key);
        }

        settings.ChannelOrder = cleaned;
    }

    private void SaveInternal(ContactSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        // Atomic write: ghi vào file tạm rồi replace để tránh corrupt khi concurrent
        var tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
