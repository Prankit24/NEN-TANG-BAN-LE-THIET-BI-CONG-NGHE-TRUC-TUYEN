namespace EMua.Models;

public class ContactSettings
{
    public bool IsEnabled { get; set; } = true;
    public string Hotline { get; set; } = "1800 2005";
    public bool ShowHotline { get; set; } = true;
    public string ZaloUrl { get; set; } = "https://zalo.me/18002005";
    public bool ShowZalo { get; set; } = true;
    public string MessengerUrl { get; set; } = "https://m.me/emuatechstore";
    public bool ShowMessenger { get; set; } = true;
    public List<string> ChannelOrder { get; set; } = new() { "hotline", "zalo", "messenger" };
}
