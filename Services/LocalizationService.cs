namespace MultiViewStudio.Services;

/// <summary>
/// Lightweight Korean / English UI localization helper.
/// </summary>
public static class L10n
{
    public static string Lang { get; set; } = "ko";
    public static bool IsEn => string.Equals(Lang, "en", StringComparison.OrdinalIgnoreCase);

    public static string T(string ko, string en) => IsEn ? en : ko;
}
