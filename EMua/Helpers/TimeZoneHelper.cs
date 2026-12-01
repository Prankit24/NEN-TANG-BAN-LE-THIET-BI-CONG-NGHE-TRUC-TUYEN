using System;

namespace EMua.Helpers
{
    public static class TimeZoneHelper
    {
        private static readonly TimeZoneInfo VietnamTimeZone = ResolveVietnamTimeZone();

        private static TimeZoneInfo ResolveVietnamTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");
            }
            catch
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
                }
                catch
                {
                    return TimeZoneInfo.CreateCustomTimeZone("ICT", TimeSpan.FromHours(7), "Indochina Time", "Indochina Time");
                }
            }
        }

        public static DateTime NowVietnam() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTimeZone);

        public static DateTime ToVietnamTime(DateTime dt)
        {
            if (dt.Kind == DateTimeKind.Utc)
                return TimeZoneInfo.ConvertTimeFromUtc(dt, VietnamTimeZone);
            if (dt.Kind == DateTimeKind.Local)
                return TimeZoneInfo.ConvertTime(dt, VietnamTimeZone);
            // Unspecified: assume UTC (PostgreSQL/Supabase standard)
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(dt, DateTimeKind.Utc), VietnamTimeZone);
        }

        public static string FormatVietnamTime(DateTime dt, string format = "HH:mm, dd/MM/yyyy")
            => ToVietnamTime(dt).ToString(format);
    }
}
