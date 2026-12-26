using System;
using System.Globalization;

namespace AgUsage.Core
{
    public static class Fmt
    {
        public static string Tokens(long n)
        {
            bool neg = n < 0;
            double abs = neg ? -(double)n : (double)n;
            string prefix = neg ? "-" : "";

            if (abs < 1000.0)
                return n.ToString(CultureInfo.InvariantCulture);

            if (abs < 1_000_000.0)
            {
                double k = abs / 1000.0;
                if (k >= 999.95)
                    return prefix + (abs / 1_000_000.0).ToString("0.00", CultureInfo.InvariantCulture) + " M";
                if (k >= 100.0)
                    return prefix + k.ToString("0", CultureInfo.InvariantCulture) + " K";
                return prefix + k.ToString("0.0", CultureInfo.InvariantCulture) + " K";
            }

            if (abs < 1_000_000_000.0)
            {
                double m = abs / 1_000_000.0;
                if (m >= 999.995)
                    return prefix + (abs / 1_000_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + " B";
                if (m >= 100.0)
                    return prefix + m.ToString("0.0", CultureInfo.InvariantCulture) + " M";
                return prefix + m.ToString("0.00", CultureInfo.InvariantCulture) + " M";
            }

            double b = abs / 1_000_000_000.0;
            return prefix + b.ToString(b >= 100.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " B";
        }

        public static string Countdown(TimeSpan t)
        {
            if (t.TotalMinutes < 1.0)
                return "<1m";

            long totalMinutes = (long)Math.Floor(t.TotalMinutes);
            long days = totalMinutes / (24 * 60);
            long hours = (totalMinutes / 60) % 24;
            long mins = totalMinutes % 60;

            if (days > 0)
                return days.ToString(CultureInfo.InvariantCulture) + "d " + hours.ToString(CultureInfo.InvariantCulture) + "h";
            if (hours > 0)
                return hours.ToString(CultureInfo.InvariantCulture) + "h " + mins.ToString(CultureInfo.InvariantCulture) + "m";
            return mins.ToString(CultureInfo.InvariantCulture) + "m";
        }

        public static string Percent(double frac)
        {
            if (double.IsNaN(frac))
                frac = 0.0;
            if (frac < 0.0) frac = 0.0;
            if (frac > 1.0) frac = 1.0;
            int pct = (int)Math.Round(frac * 100.0, MidpointRounding.AwayFromZero);
            return pct.ToString(CultureInfo.InvariantCulture) + " %";
        }
    }
}
