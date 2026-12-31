using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Platform;

namespace Curia.Mac.Services;

/// <summary>Curia.Core から使う UI 機能の Avalonia 実装。</summary>
public sealed class AvaloniaUiPlatform : IUiPlatform
{
    public bool IsAvailable => Application.Current != null;
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();
    public void Invoke(Action action) => Dispatcher.UIThread.Invoke(action);
    public Task<T> InvokeAsync<T>(Func<T> func) => Dispatcher.UIThread.InvokeAsync(func).GetTask();

    public IUiTimer CreateTimer(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        timer.Tick += (_, _) => tick();
        return new UiTimer(timer);
    }

    public string? FindString(string key)
        => Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value as string : null;

    public void SetClipboardText(string text)
    {
        if (AppDialog.FindOwner()?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(text);
    }

    public bool Confirm(string title, string message, string actionLabel, bool isDelete, string? cancelLabel)
    {
        // ViewModel はプロパティの変更中にも確認を求めるので、閉じるまで入れ子のループで待つ
        var frame = new DispatcherFrame();
        var task = AppDialog.ConfirmAsync(AppDialog.FindOwner(), title, message, actionLabel, isDelete, cancelLabel);
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        if (!task.IsCompleted) Dispatcher.UIThread.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    public void ShowWarning(string message)
        => _ = AppDialog.ForText(AppDialog.FindOwner(), "Curia", message, wrap: true).ShowModalAsync();

    public async Task<string?> PromptAsync(string title, string message, string placeholder)
    {
        var dialog = new AppDialog(title, AppDialog.FindOwner());
        var input = DialogParts.Input();
        input.PlaceholderText = placeholder;
        dialog.Add(DialogParts.Text(message));
        dialog.Add(input, gap: 8);
        dialog.AddAction(Loc.Get("Str_Common_Ok"), DialogAction.Primary, isDefault: true).Click += (_, _) => dialog.Accept();
        dialog.AddCancel();
        dialog.Opened += (_, _) => input.Focus();
        return await dialog.ShowModalAsync() ? input.Text : null;
    }

    public Task<(bool Apply, string? Content)> ReviewProposalAsync(FileUpdateProposal proposal, string title, string extraInfo)
        => ProposalReviewDialog.ShowAsync(AppDialog.FindOwner(), proposal, title, extraInfo);

    private sealed class UiTimer(DispatcherTimer timer) : IUiTimer
    {
        public void Start() => timer.Start();
        public void Stop() => timer.Stop();
    }
}
