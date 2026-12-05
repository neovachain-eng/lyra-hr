using System.Globalization;

namespace LyraHR;

public static class JalaliDate
{
    private static readonly PersianCalendar Calendar = new();

    private static readonly string[] PersianDigits =
        { "۰", "۱", "۲", "۳", "۴", "۵", "۶", "۷", "۸", "۹" };

    public static string FormatDate(DateTime value)
    {
        var year = Calendar.GetYear(value).ToString("0000", CultureInfo.InvariantCulture);
        var month = Calendar.GetMonth(value).ToString("00", CultureInfo.InvariantCulture);
        var day = Calendar.GetDayOfMonth(value).ToString("00", CultureInfo.InvariantCulture);
        return ToPersianDigits(year + "/" + month + "/" + day);
    }

    public static string FormatDateTime(DateTime value) =>
        ToPersianDigits(FormatDate(value) + "  " + value.ToString("HH:mm:ss", CultureInfo.InvariantCulture));

    public static string FileStamp(DateTime value)
    {
        var year = Calendar.GetYear(value).ToString("0000", CultureInfo.InvariantCulture);
        var month = Calendar.GetMonth(value).ToString("00", CultureInfo.InvariantCulture);
        var day = Calendar.GetDayOfMonth(value).ToString("00", CultureInfo.InvariantCulture);
        return year + month + day;
    }

    public static string ToPersianDigits(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var result = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
            result.Append(ch >= '0' && ch <= '9' ? PersianDigits[ch - '0'] : ch);
        return result.ToString();
    }

    public static DateTime StartOfCurrentMonth(DateTime value)
    {
        var year = Calendar.GetYear(value);
        var month = Calendar.GetMonth(value);
        return Calendar.ToDateTime(year, month, 1, 0, 0, 0, 0);
    }

    public static int CurrentYear(DateTime value) => Calendar.GetYear(value);
    public static int CurrentMonth(DateTime value) => Calendar.GetMonth(value);
    public static int DaysInMonth(int year, int month) => Calendar.GetDaysInMonth(year, month);

    public static DateTime CreateDate(int year, int month, int day) =>
        Calendar.ToDateTime(year, month, day, 0, 0, 0, 0);
}
