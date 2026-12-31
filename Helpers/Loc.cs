using Curia.Platform;

namespace Curia.Helpers;

/// <summary>
/// ResourceDictionary から文字列リソースを引くための静的ヘルパー。
/// キーが見つからない場合はキー自体を返す。
/// </summary>
public static class Loc
{
    public static string CurrentLanguage { get; internal set; } = "en";

    /// <summary>
    /// 言語を正規化する ("ja" で始まる値は "ja"、それ以外は "en")。
    /// </summary>
    public static string NormalizeLanguage(string? language)
        => !string.IsNullOrWhiteSpace(language)
           && language.TrimStart().StartsWith("ja", StringComparison.OrdinalIgnoreCase)
            ? "ja"
            : "en";

    public static string Get(string key)
        => AppUi.Platform?.FindString(key) ?? key;

    public static string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }
}
