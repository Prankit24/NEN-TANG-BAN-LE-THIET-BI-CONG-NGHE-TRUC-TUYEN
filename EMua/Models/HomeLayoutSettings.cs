namespace EMua.Models;

public class HomeLayoutSection
{
    public string SectionKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public class HomeLayoutSettings
{
    public List<HomeLayoutSection> Sections { get; set; } = new();
}
