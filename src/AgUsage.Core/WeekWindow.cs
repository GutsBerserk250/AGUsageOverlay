using System;

namespace AgUsage.Core
{
    public static class WeekWindow
    {
        public static DateTime StartUtc(WeekMode mode, DateTime nowUtc, DateTime? weeklyResetUtc)
        {
            DateTime now = EnsureUtc(nowUtc);
            switch (mode)
            {
                case WeekMode.QuotaCycle:
                    if (weeklyResetUtc.HasValue)
                        return EnsureUtc(weeklyResetUtc.Value).AddDays(-7);
                    return now.AddDays(-7);

                case WeekMode.CalendarWeekMonday:
                    DateTime local = now.ToLocalTime();
                    int daysSinceMonday = ((int)local.DayOfWeek + 6) % 7;
                    DateTime mondayLocal = DateTime.SpecifyKind(local.Date.AddDays(-daysSinceMonday), DateTimeKind.Local);
                    return mondayLocal.ToUniversalTime();

                case WeekMode.Rolling7Days:
                default:
                    return now.AddDays(-7);
            }
        }

        internal static DateTime EnsureUtc(DateTime dt)
        {
            if (dt.Kind == DateTimeKind.Utc)
                return dt;
            if (dt.Kind == DateTimeKind.Local)
                return dt.ToUniversalTime();
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        }
    }
}
