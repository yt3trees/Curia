using CommunityToolkit.Mvvm.ComponentModel;
using Curia.Models;

namespace Curia.ViewModels;

/// <summary>Settings の Hotkeys に並ぶショートカット1つ分。Combo は画面の値で、保存は Apply で行う。</summary>
public partial class ShortcutSetting(
    string name,
    string description,
    Action<string, string> register,
    Func<bool> isRegistered,
    Func<AppSettings, HotkeyConfig> read,
    Action<AppSettings, HotkeyConfig> write) : ObservableObject
{
    public string Name { get; private set; } = name;
    public string Description { get; private set; } = description;
    public Action<string, string> Register { get; } = register;
    public Func<bool> IsRegistered { get; } = isRegistered;
    public Func<AppSettings, HotkeyConfig> Read { get; } = read;
    public Action<AppSettings, HotkeyConfig> Write { get; } = write;

    [ObservableProperty]
    private string combo = "";

    [ObservableProperty]
    private string note = "";

    [ObservableProperty]
    private bool noteIsError;

    private Func<string>? _noteFactory;

    public void SetNote(string text, bool isError)
    {
        _noteFactory = null;
        NoteIsError = isError;
        Note = text;
    }

    /// <summary>言語切り替え時に作り直せる、ローカライズ済みのメモを設定する。</summary>
    public void SetLocalizedNote(Func<string> textFactory, bool isError)
    {
        _noteFactory = textFactory;
        NoteIsError = isError;
        Note = textFactory();
    }

    public void RefreshLocalizedText(string localizedName, string localizedDescription)
    {
        if (Name != localizedName)
        {
            Name = localizedName;
            OnPropertyChanged(nameof(Name));
        }
        if (Description != localizedDescription)
        {
            Description = localizedDescription;
            OnPropertyChanged(nameof(Description));
        }
    }

    public void RefreshLocalizedNote()
    {
        if (_noteFactory != null)
            Note = _noteFactory();
    }

    public static string Join(HotkeyConfig config)
    {
        var mods = Mods(config.Modifiers);
        var ordered = new[] { "Ctrl", "Shift", "Alt", "Win" }.Where(m => mods.Contains(m, StringComparer.OrdinalIgnoreCase));
        return string.Join("+", ordered.Append(config.Key.Trim()));
    }

    public static HotkeyConfig Split(string combo)
    {
        var at = combo.LastIndexOf('+');
        return new HotkeyConfig { Modifiers = at < 0 ? "" : combo[..at], Key = combo[(at + 1)..].Trim() };
    }

    private static string[] Mods(string modifiers)
        => modifiers.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
