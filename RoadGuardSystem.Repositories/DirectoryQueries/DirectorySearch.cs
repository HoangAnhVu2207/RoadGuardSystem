namespace RoadGuardSystem.Repositories.DirectoryQueries;

public static class DirectorySearch
{
    public const string NameOrder = "Vietnamese_100_CI_AS";
    public const string Search = "Latin1_General_100_CI_AI";
    public const string Binary = "Latin1_General_100_BIN2";

    public static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Accent-insensitive Vietnamese collations still distinguish the separate letter Đ.
    public static string? FoldStroke(string? value) => value?.Replace('Đ', 'D').Replace('đ', 'd');

    public static Guid? ExactId(string? value) => Guid.TryParseExact(value, "D", out var id) ? id : null;
}

public sealed record DirectoryNamePosition(string Name, Guid Id);
