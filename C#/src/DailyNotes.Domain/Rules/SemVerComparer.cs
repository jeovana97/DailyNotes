using System.Text.RegularExpressions;

namespace DailyNotes.Domain.Rules;

public static partial class SemVerComparer
{
    [GeneratedRegex(@"^[^\d]*")]
    private static partial Regex LeadingNonDigitsRegex();

    [GeneratedRegex(@"^(\d+)")]
    private static partial Regex LeadingNumberRegex();

    public static (int Major, int Minor, int Patch) Parse(string? versionStr)
    {
        var clean = LeadingNonDigitsRegex().Replace((versionStr ?? string.Empty).Trim(), string.Empty);
        var parts = clean.Split('.');
        Span<int> nums = stackalloc int[3];
        for (var i = 0; i < Math.Min(3, parts.Length); i++)
        {
            var match = LeadingNumberRegex().Match(parts[i]);
            nums[i] = match.Success ? int.Parse(match.Groups[1].Value) : 0;
        }

        return (nums[0], nums[1], nums[2]);
    }

    public static bool IsVersionNewer(string? latestVersion, string? currentVersion)
    {
        var latest = Parse(latestVersion);
        var current = Parse(currentVersion);
        return latest.CompareTo(current) > 0;
    }
}
