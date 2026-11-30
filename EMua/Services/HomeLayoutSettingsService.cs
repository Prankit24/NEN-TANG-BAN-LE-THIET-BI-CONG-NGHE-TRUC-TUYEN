using System.Text.Json;
using EMua.Models;

namespace EMua.Services;

public class HomeLayoutSettingsService
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly List<HomeLayoutSection> DefaultSections = new()
    {
        new() { SectionKey = "hero", DisplayName = "Hero Banner & Danh mục nhanh", Description = "Banner chính trang chủ kèm thanh truy cập danh mục nhanh", DisplayOrder = 1, IsEnabled = true },
        new() { SectionKey = "flash_sale", DisplayName = "Flash Sale giá sốc", Description = "Sản phẩm giảm giá sốc kèm đồng hồ đếm ngược và tiến độ bán", DisplayOrder = 2, IsEnabled = true },
        new() { SectionKey = "categories", DisplayName = "Danh mục nổi bật", Description = "Lưới thẻ danh mục sản phẩm có icon lọc nhanh", DisplayOrder = 3, IsEnabled = true },
        new() { SectionKey = "featured_products", DisplayName = "Sản phẩm nổi bật", Description = "Danh sách sản phẩm nổi bật theo tab danh mục", DisplayOrder = 4, IsEnabled = true },
        new() { SectionKey = "ai_advisor", DisplayName = "Trợ lý tư vấn AI EMUA", Description = "Khối giới thiệu và nút mở nhanh Trợ lý AI tư vấn cấu hình", DisplayOrder = 5, IsEnabled = true },
        new() { SectionKey = "commitments", DisplayName = "Cam kết dịch vụ tin cậy", Description = "4 cam kết: Miễn phí vận chuyển, Chính hãng, Đổi trả 30 ngày, Hỗ trợ 24/7", DisplayOrder = 6, IsEnabled = true },
        new() { SectionKey = "brands", DisplayName = "Thương hiệu đối tác chiến lược", Description = "Logo các thương hiệu công nghệ đối tác của EMUA", DisplayOrder = 7, IsEnabled = true }
    };

    public HomeLayoutSettingsService(IWebHostEnvironment env)
    {
        var appData = Path.Combine(env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(appData);
        _filePath = Path.Combine(appData, "home-layout-settings.json");
    }

    public HomeLayoutSettings Get()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
            {
                var defaults = CreateDefault();
                SaveInternal(defaults);
                return defaults;
            }

            try
            {
                var json = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize<HomeLayoutSettings>(json);
                if (loaded?.Sections == null || loaded.Sections.Count == 0)
                    return CreateDefault();

                return MergeWithDefaults(loaded);
            }
            catch
            {
                return CreateDefault();
            }
        }
    }

    public (bool Success, string Message) Save(List<HomeLayoutSection> submittedSections)
    {
        if (submittedSections == null || submittedSections.Count == 0)
            return (false, "Danh sách section không hợp lệ.");

        var allowedKeys = DefaultSections.Select(s => s.SectionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<HomeLayoutSection>();

        foreach (var item in submittedSections.OrderBy(s => s.DisplayOrder))
        {
            var key = item.SectionKey?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!allowedKeys.Contains(key))
                return (false, $"SectionKey '{item.SectionKey}' không được hệ thống hỗ trợ.");

            if (!seen.Add(key))
                return (false, $"SectionKey '{key}' bị trùng lặp.");

            var def = DefaultSections.First(d => d.SectionKey == key);
            normalized.Add(new HomeLayoutSection
            {
                SectionKey = def.SectionKey,
                DisplayName = def.DisplayName,
                Description = def.Description,
                DisplayOrder = normalized.Count + 1,
                IsEnabled = item.IsEnabled
            });
        }

        // Bổ sung nếu thiếu section mặc định nào
        foreach (var def in DefaultSections)
        {
            if (!seen.Contains(def.SectionKey))
            {
                normalized.Add(new HomeLayoutSection
                {
                    SectionKey = def.SectionKey,
                    DisplayName = def.DisplayName,
                    Description = def.Description,
                    DisplayOrder = normalized.Count + 1,
                    IsEnabled = def.IsEnabled
                });
            }
        }

        lock (_lock)
        {
            SaveInternal(new HomeLayoutSettings { Sections = normalized });
        }

        return (true, "Đã lưu bố cục trang chủ thành công.");
    }

    public HomeLayoutSettings ResetToDefault()
    {
        lock (_lock)
        {
            var defaults = CreateDefault();
            SaveInternal(defaults);
            return defaults;
        }
    }

    private static HomeLayoutSettings CreateDefault() => new()
    {
        Sections = DefaultSections.Select(d => new HomeLayoutSection
        {
            SectionKey = d.SectionKey,
            DisplayName = d.DisplayName,
            Description = d.Description,
            DisplayOrder = d.DisplayOrder,
            IsEnabled = d.IsEnabled
        }).ToList()
    };

    private static HomeLayoutSettings MergeWithDefaults(HomeLayoutSettings loaded)
    {
        var allowedMap = DefaultSections.ToDictionary(d => d.SectionKey, StringComparer.OrdinalIgnoreCase);
        var result = new List<HomeLayoutSection>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in loaded.Sections.OrderBy(s => s.DisplayOrder))
        {
            if (allowedMap.TryGetValue(item.SectionKey ?? "", out var def) && seen.Add(def.SectionKey))
            {
                result.Add(new HomeLayoutSection
                {
                    SectionKey = def.SectionKey,
                    DisplayName = def.DisplayName,
                    Description = def.Description,
                    DisplayOrder = result.Count + 1,
                    IsEnabled = item.IsEnabled
                });
            }
        }

        foreach (var def in DefaultSections)
        {
            if (!seen.Contains(def.SectionKey))
            {
                result.Add(new HomeLayoutSection
                {
                    SectionKey = def.SectionKey,
                    DisplayName = def.DisplayName,
                    Description = def.Description,
                    DisplayOrder = result.Count + 1,
                    IsEnabled = def.IsEnabled
                });
            }
        }

        return new HomeLayoutSettings { Sections = result };
    }

    private void SaveInternal(HomeLayoutSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        // Atomic write: ghi vào file tạm rồi replace để tránh corrupt khi concurrent
        var tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
