using Curia.Models;

namespace Curia.Platform;

public interface IUiTimer
{
    void Start();
    void Stop();
}

/// <summary>画面側 (Windows は WPF、Mac は Avalonia) が起動時に登録する UI 機能。</summary>
public interface IUiPlatform
{
    /// <summary>UI スレッドが動いていて、処理を渡せる状態か。</summary>
    bool IsAvailable { get; }
    bool CheckAccess();
    void Invoke(Action action);
    Task<T> InvokeAsync<T>(Func<T> func);
    IUiTimer CreateTimer(TimeSpan interval, Action tick);
    string? FindString(string key);
    void SetClipboardText(string text);
    /// <summary>確認ダイアログを出し、閉じるまで待つ。UI スレッドから呼ぶ。</summary>
    bool Confirm(string title, string message, string actionLabel, bool isDelete, string? cancelLabel);
    void ShowWarning(string message);
    Task<string?> PromptAsync(string title, string message, string placeholder);
    Task<(bool Apply, string? Content)> ReviewProposalAsync(FileUpdateProposal proposal, string title, string extraInfo);
}

/// <summary>
/// ViewModel / Service から UI 機能を使う入口。
/// 未登録 (テストや MCP モード) のとき、UI スレッドへの処理は何もしない。
/// </summary>
public static class AppUi
{
    public static IUiPlatform? Platform { get; set; }

    public static bool IsAvailable => Platform is { IsAvailable: true };
    public static bool CheckAccess() => Platform?.CheckAccess() ?? false;

    /// <summary>UI スレッドで実行し、終わるまで待つ。</summary>
    public static void Invoke(Action action)
    {
        if (Platform is not { IsAvailable: true } ui) return;
        if (ui.CheckAccess()) action();
        else ui.Invoke(action);
    }

    /// <summary>UI スレッドの順番待ちに入れる。待たない。</summary>
    public static Task InvokeAsync(Action action)
        => Platform is { IsAvailable: true } ui
            ? ui.InvokeAsync(() => { action(); return true; })
            : Task.CompletedTask;

    public static Task<T> InvokeAsync<T>(Func<T> func)
        => Platform is { IsAvailable: true } ui
            ? ui.InvokeAsync(func)
            : Task.FromException<T>(new InvalidOperationException("UI is not available."));

    public static IUiTimer CreateTimer(TimeSpan interval, Action tick)
        => Platform?.CreateTimer(interval, tick) ?? new NullTimer();

    public static void SetClipboardText(string text) => Require().SetClipboardText(text);

    public static bool Confirm(string title, string message, string actionLabel, bool isDelete, string? cancelLabel = null)
        => Require().Confirm(title, message, actionLabel, isDelete, cancelLabel);

    public static void ShowWarning(string message) => Require().ShowWarning(message);

    public static Task<string?> PromptAsync(string title, string message, string placeholder)
        => Require().PromptAsync(title, message, placeholder);

    public static Task<(bool Apply, string? Content)> ReviewProposalAsync(FileUpdateProposal proposal, string title, string extraInfo)
        => Require().ReviewProposalAsync(proposal, title, extraInfo);

    private static IUiPlatform Require() => Platform ?? throw new InvalidOperationException("UI is not available.");

    private sealed class NullTimer : IUiTimer
    {
        public void Start() { }
        public void Stop() { }
    }
}
