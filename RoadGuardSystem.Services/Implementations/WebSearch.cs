using System.Globalization;

namespace RoadGuardSystem.Services;

internal static class WebSearch
{
    private static readonly CompareInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN").CompareInfo;
    internal static bool Contains(string? term, params object?[] values)
    {
        if (string.IsNullOrWhiteSpace(term)) return true;
        if (Guid.TryParse(term, out var id)) return values.Any(v => v is Guid key && key == id);
        static string Fold(string value) => value.Replace('đ', 'd').Replace('Đ', 'D');
        var query = Fold(term.Trim());
        return values.Any(value => value is not null && Vietnamese.IndexOf(Fold(value.ToString()!), query,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }
}
