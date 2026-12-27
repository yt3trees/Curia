using System.Windows;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

/// <summary>
/// アプリの表示言語 (en / ja) を管理し、Resources/Strings/*.xaml を差し替える。
/// </summary>
public class LocalizationService
{
    private static readonly string[] Areas = ["Common", "Dashboard", "Editor", "Agent", "Dialogs"];

    public string CurrentLanguage { get; private set; } = "en";

    /// <summary>
    /// 言語を正規化する ("ja" で始まる値は "ja"、それ以外は "en")。
    /// </summary>
    public static string NormalizeLanguage(string? language)
        => !string.IsNullOrWhiteSpace(language)
           && language.TrimStart().StartsWith("ja", StringComparison.OrdinalIgnoreCase)
            ? "ja"
            : "en";

    public void ApplyLanguage(string language)
    {
        var normalized = NormalizeLanguage(language);
        CurrentLanguage = normalized;
        Loc.CurrentLanguage = normalized;
        SwapStringDictionaries(normalized);
        WeakReferenceMessenger.Default.Send(new LanguageChangedMessage(normalized));
    }

    private static void SwapStringDictionaries(string language)
    {
        var app = Application.Current;
        if (app == null) return;

        var merged = app.Resources.MergedDictionaries;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString;
            if (string.IsNullOrEmpty(source)) continue;

            foreach (var area in Areas)
            {
                if (!IsStringDictionary(source, area)) continue;

                var uri = new Uri(
                    $"pack://application:,,,/Curia;component/Resources/Strings/{area}.{language}.xaml",
                    UriKind.Absolute);
                merged[i] = new ResourceDictionary { Source = uri };
                break;
            }
        }
    }

    private static bool IsStringDictionary(string source, string area)
    {
        var normalized = source.Replace('\\', '/');
        return normalized.Contains($"Resources/Strings/{area}.en.", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains($"Resources/Strings/{area}.ja.", StringComparison.OrdinalIgnoreCase);
    }
}
