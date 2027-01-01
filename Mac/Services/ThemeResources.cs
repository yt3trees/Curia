using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curia.Mac.Services;

/// <summary>
/// Windows 版の配色 (Unified.Dark.xaml) と文字列 (Strings/*.xaml) を実行時に読み、
/// Avalonia のリソースにする。値を二重に持たないための仕組み。
/// 使う側は必ず DynamicResource で参照する。
/// </summary>
internal static class ThemeResources
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string[] Areas = ["Common", "Dashboard", "Editor", "Agent", "Dialogs", "Tasks"];
    private static ResourceDictionary? _strings;

    public static void ApplyPalette(Application app)
    {
        var colors = new Dictionary<string, Color>();
        var target = new ResourceDictionary();
        foreach (var e in Load("Themes/Unified.Dark.xaml").Elements())
        {
            if (e.Attribute(X + "Key")?.Value is not { } key) continue;
            if (e.Name.LocalName == "Color")
            {
                target[key] = colors[key] = Color.Parse(e.Value.Trim());
            }
            else if (e.Name.LocalName == "SolidColorBrush")
            {
                var value = e.Attribute("Color")!.Value;
                const string prefix = "{StaticResource ";
                target[key] = new SolidColorBrush(value.StartsWith(prefix)
                    ? colors[value[prefix.Length..^1].Trim()]
                    : Color.Parse(value));
            }
        }
        app.Resources.MergedDictionaries.Add(target);
    }

    public static void ApplyStrings(Application app, string language)
    {
        var target = new ResourceDictionary();
        foreach (var area in Areas)
            MergeStrings(target, $"Strings/{area}.{language}.xaml");

        // Mac 版だけの文言は、共通の文字列を読んだ後に同じキーを上書きする。
        // Windows でも CURIA_MAC_STRINGS=1 で確認できる。
        if (OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("CURIA_MAC_STRINGS") == "1")
            MergeStrings(target, $"Strings/Mac.{language}.xaml");

        if (_strings != null) app.Resources.MergedDictionaries.Remove(_strings);
        app.Resources.MergedDictionaries.Add(target);
        _strings = target;
    }

    private static void MergeStrings(ResourceDictionary target, string name)
    {
        foreach (var e in Load(name).Elements())
            if (e.Attribute(X + "Key")?.Value is { } key)
                target[key] = Normalize(e);
    }

    /// <summary>XAML と同じく、xml:space="preserve" がなければ連続する空白を 1 つにまとめる。</summary>
    private static string Normalize(XElement e)
        => e.Attribute(XNamespace.Xml + "space")?.Value == "preserve"
            ? e.Value
            : string.Join(' ', e.Value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private static XElement Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"Embedded resource not found: {name}");
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace).Root!;
    }
}
