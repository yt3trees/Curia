using System.Windows;

namespace Curia.Helpers;

/// <summary>
/// ResourceDictionary から文字列リソースを引くための静的ヘルパー。
/// キーが見つからない場合はキー自体を返す。
/// </summary>
public static class Loc
{
    public static string CurrentLanguage { get; internal set; } = "en";

    public static string Get(string key)
        => Application.Current?.TryFindResource(key) as string ?? key;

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
