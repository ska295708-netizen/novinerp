using System.Globalization;
using System.Text;

namespace NovinERP.Contracts;

/// <summary>ابزارهای تاریخ شمسی (جلالی) و اعداد فارسی.</summary>
public static class PersianDate
{
    private static readonly PersianCalendar Calendar = new();
    private static readonly TimeZoneInfo Tehran = FindTehran();

    public static readonly string[] MonthNames =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    public static readonly string[] DayNames =
        ["یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه", "شنبه"];

    private static TimeZoneInfo FindTehran()
    {
        foreach (var id in new[] { "Asia/Tehran", "Iran Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("Tehran", TimeSpan.FromHours(3.5), "Tehran", "Tehran");
    }

    /// <summary>تبدیل زمان UTC به وقت محلی تهران.</summary>
    public static DateTime ToLocal(DateTime utc) =>
        utc.Kind == DateTimeKind.Local ? utc : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Tehran);

    public static DateTime ToUtc(DateTime local) =>
        local.Kind == DateTimeKind.Utc ? local : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Tehran);

    public static int Year(DateTime d) => Calendar.GetYear(d);
    public static int Month(DateTime d) => Calendar.GetMonth(d);
    public static int Day(DateTime d) => Calendar.GetDayOfMonth(d);

    /// <summary>1403/05/12</summary>
    public static string ToShamsi(this DateTime date, bool fromUtc = true)
    {
        var d = fromUtc ? ToLocal(date) : date;
        return $"{Calendar.GetYear(d):0000}/{Calendar.GetMonth(d):00}/{Calendar.GetDayOfMonth(d):00}";
    }

    public static string ToShamsi(this DateTime? date, bool fromUtc = true) => date.HasValue ? date.Value.ToShamsi(fromUtc) : "";

    public static string ToShamsi(this DateOnly date) => date.ToDateTime(TimeOnly.MinValue).ToShamsi(false);

    public static string ToShamsi(this DateOnly? date) => date.HasValue ? date.Value.ToShamsi() : "";

    /// <summary>1403/05/12 14:30</summary>
    public static string ToShamsiDateTime(this DateTime date, bool fromUtc = true)
    {
        var d = fromUtc ? ToLocal(date) : date;
        return $"{d.ToShamsi(false)} {d:HH:mm}";
    }

    public static string ToShamsiDateTime(this DateTime? date, bool fromUtc = true) => date.HasValue ? date.Value.ToShamsiDateTime(fromUtc) : "";

    /// <summary>دوشنبه ۱۲ مرداد ۱۴۰۳</summary>
    public static string ToShamsiLong(this DateTime date, bool fromUtc = true)
    {
        var d = fromUtc ? ToLocal(date) : date;
        return ToPersianDigits($"{DayNames[(int)d.DayOfWeek]} {Calendar.GetDayOfMonth(d)} {MonthNames[Calendar.GetMonth(d) - 1]} {Calendar.GetYear(d)}");
    }

    public static bool TryParseShamsi(string? text, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = ToLatinDigits(text.Trim()).Replace('-', '/');
        var parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var dp = parts[0].Split('/');
        if (dp.Length != 3 || !int.TryParse(dp[0], out var y) || !int.TryParse(dp[1], out var m) || !int.TryParse(dp[2], out var day))
            return false;
        if (y < 1000 || m is < 1 or > 12 || day is < 1 or > 31) return false;
        try
        {
            int hh = 0, mm = 0;
            if (parts.Length > 1)
            {
                var tp = parts[1].Split(':');
                int.TryParse(tp[0], out hh);
                if (tp.Length > 1) int.TryParse(tp[1], out mm);
            }
            result = Calendar.ToDateTime(y, m, day, hh, mm, 0, 0);
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    public static DateTime FromShamsi(int year, int month, int day) => Calendar.ToDateTime(year, month, day, 0, 0, 0, 0);

    public static DateTime StartOfShamsiMonth(DateTime d) => FromShamsi(Year(d), Month(d), 1);

    public static string ToPersianDigits(this string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(c is >= '0' and <= '9' ? (char)('۰' + (c - '0')) : c);
        return sb.ToString();
    }

    public static string ToLatinDigits(this string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '۰' and <= '۹') sb.Append((char)('0' + (c - '۰')));
            else if (c is >= '٠' and <= '٩') sb.Append((char)('0' + (c - '٠')));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>نرمال‌سازی حروف عربی به فارسی (ي→ی، ك→ک) برای جست‌وجو.</summary>
    public static string NormalizePersian(this string text) =>
        text.Replace('ي', 'ی').Replace('ك', 'ک').Replace('ى', 'ی').Replace('‌', ' ').Trim();

    public static string ToMoney(this decimal value) => value.ToString("#,0", CultureInfo.InvariantCulture);

    public static string Humanize(TimeSpan span) =>
        span.TotalMinutes < 1 ? "لحظاتی پیش" :
        span.TotalHours < 1 ? $"{(int)span.TotalMinutes} دقیقه" :
        span.TotalDays < 1 ? $"{(int)span.TotalHours} ساعت و {span.Minutes} دقیقه" :
        $"{(int)span.TotalDays} روز";
}
