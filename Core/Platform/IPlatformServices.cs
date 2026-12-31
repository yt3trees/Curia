using Curia.Models;

namespace Curia.Services;

/// <summary>トレイ (Mac はメニューバー) とシステム通知。</summary>
public interface ITrayService
{
    /// <summary>アプリのアイコン画像。型は画面側のもの (BitmapSource / Bitmap)。</summary>
    object? AppIcon { get; }
    void ShowBalloonTip(string title, string text, int timeoutMs = 3000);
}

/// <summary>グローバルホットキー。</summary>
public interface IHotkeyService
{
    /// <summary>登録できる状態か。できる前は、登録に成功したかを判断できない。</summary>
    bool IsAttached { get; }
    bool HotkeyRegistered { get; }
    bool CaptureHotkeyRegistered { get; }
    bool CommandPaletteHotkeyRegistered { get; }
    string HotkeyDisplayText { get; }
    /// <summary>設定の欄でキーを取り込んでいる間の受け取り手。true を返すと、いつもの動きをしない。</summary>
    Func<string, bool>? Recorder { get; set; }
    Action? OnActivated { get; set; }
    Action? OnCaptureActivated { get; set; }
    Action? OnCommandPaletteActivated { get; set; }
    void Unregister();
    void ReRegister(string modifiers, string key);
    void ReRegisterCapture(string modifiers, string key);
    void ReRegisterCommandPalette(string modifiers, string key);
}

/// <summary>表示言語 (en / ja) の切り替え。</summary>
public interface ILocalizationService
{
    string CurrentLanguage { get; }
    void ApplyLanguage(string language);
}

/// <summary>画面の種類。ViewModel が画面の型を知らずに移動先を指定するために使う。</summary>
public enum AppPage
{
    Dashboard, Editor, Schedule, Timeline, Memory, Wiki, GitRepos, AsanaSync, AgentHub, AgentChat, Setup, Settings
}

/// <summary>コマンドパレットなどから操作するメイン画面。</summary>
public interface IAppShell
{
    void NavigateTo(AppPage page);
    void BringToFront();
    void NavigateToEditor(ProjectInfo project);
    void ShowAddTaskDialog(string? initialProjectName = null);
    void ShowErrorToast(string message);
}
