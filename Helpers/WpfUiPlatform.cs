using System.Windows;
using System.Windows.Threading;
using Curia.Models;
using Curia.Platform;
using Curia.Views;
using Curia.Views.Controls;

namespace Curia.Helpers;

/// <summary>Curia.Core から使う UI 機能の WPF 実装。</summary>
public sealed class WpfUiPlatform : IUiPlatform
{
    private static Dispatcher? Dispatcher => Application.Current?.Dispatcher;

    public bool IsAvailable => Dispatcher is { HasShutdownStarted: false };
    public bool CheckAccess() => Dispatcher?.CheckAccess() ?? false;
    public void Invoke(Action action) => Dispatcher?.Invoke(action);

    public Task<T> InvokeAsync<T>(Func<T> func)
        => Dispatcher?.InvokeAsync(func).Task
           ?? Task.FromException<T>(new InvalidOperationException("UI is not available."));

    public IUiTimer CreateTimer(TimeSpan interval, Action tick)
    {
        var timer = Dispatcher is { } dispatcher
            ? new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = interval }
            : new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) => tick();
        return new WpfTimer(timer);
    }

    public string? FindString(string key) => Application.Current?.TryFindResource(key) as string;

    public void SetClipboardText(string text) => System.Windows.Clipboard.SetText(text);

    public bool Confirm(string title, string message, string actionLabel, bool isDelete, string? cancelLabel)
        => AppDialog.Confirm(AppDialog.FindOwner(), title, message, actionLabel, isDelete, cancelLabel);

    public void ShowWarning(string message)
        => MessageBox.Show(message, "Curia", MessageBoxButton.OK, MessageBoxImage.Warning);

    public Task<string?> PromptAsync(string title, string message, string placeholder)
    {
        var dialog = new AppDialog(title, AppDialog.FindOwner());
        var input = new Wpf.Ui.Controls.TextBox { PlaceholderText = placeholder };
        dialog.Add(DialogParts.Text(message));
        dialog.Add(input, gap: 8);
        dialog.AddAction(Loc.Get("Str_Common_Ok"), DialogAction.Primary, isDefault: true).Click += (_, _) => dialog.Accept();
        dialog.AddCancel();
        dialog.Loaded += (_, _) => input.Focus();
        return Task.FromResult(dialog.ShowDialog() == true ? input.Text : null);
    }

    public Task<(bool Apply, string? Content)> ReviewProposalAsync(FileUpdateProposal proposal, string title, string extraInfo)
        => ProposalReviewDialog.ShowAsync(Application.Current.MainWindow, proposal, title, extraInfo: extraInfo);

    private sealed class WpfTimer(DispatcherTimer timer) : IUiTimer
    {
        public void Start() => timer.Start();
        public void Stop() => timer.Stop();
    }
}
