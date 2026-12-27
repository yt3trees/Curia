using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Curia.Services;

public enum ToastKind { Success, Error }

/// <summary>知らせ 1 件。表示は Views/Controls/ToastHost が行う。</summary>
public partial class ToastItem : ObservableObject
{
    [ObservableProperty]
    private ToastKind kind;

    [ObservableProperty]
    private string message = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAction))]
    private string actionLabel = "";

    /// <summary>操作の実行中。ボタンを押せなくして連打を防ぐ。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    private bool isBusy;

    public bool HasAction => ActionLabel.Length > 0;
    public bool CanAct => !IsBusy;

    internal Func<ToastItem, Task>? Action { get; set; }
    internal DispatcherTimer? Timer { get; set; }
    internal bool IsPaused { get; set; }
}

/// <summary>
/// 画面右上の知らせ。新しいものが上で、同時に 4 件まで。
/// 成功は 8 秒で消える。失敗と操作の付いたものは閉じるまで残る。
/// UI スレッドから呼ぶこと。
/// </summary>
public partial class ToastService : ObservableObject
{
    private const int MaxVisible = 4;
    private static readonly TimeSpan SuccessDuration = TimeSpan.FromSeconds(8);

    // 失敗だけで 4 件を超えたときの順番待ち (新しいものが先頭)
    private readonly List<ToastItem> _waiting = [];

    public ObservableCollection<ToastItem> Items { get; } = [];

    /// <summary>右端から空ける幅。Dashboard は Today の列に重ならないように使う。</summary>
    [ObservableProperty]
    private double rightInset;

    public ToastItem ShowSuccess(string message, string actionLabel = "", Func<ToastItem, Task>? action = null)
        => Show(ToastKind.Success, message, actionLabel, action);

    public ToastItem ShowError(string message, string actionLabel = "", Func<ToastItem, Task>? action = null)
        => Show(ToastKind.Error, message, actionLabel, action);

    private ToastItem Show(ToastKind kind, string message, string actionLabel, Func<ToastItem, Task>? action)
    {
        var item = new ToastItem();
        Items.Insert(0, item);
        Update(item, kind, message, actionLabel, action);

        while (Items.Count > MaxVisible)
        {
            // 成功の古いものから下げる。失敗は読まれるまで消さず、順番待ちに回す
            var oldest = Items.LastOrDefault(t => t.Kind == ToastKind.Success && !t.IsBusy);
            if (oldest != null)
            {
                Close(oldest);
                continue;
            }
            oldest = Items[^1];
            Items.Remove(oldest);
            _waiting.Insert(0, oldest);
        }
        return item;
    }

    /// <summary>出ている知らせの中身を、同じ場所のまま差し替える。</summary>
    public void Update(ToastItem item, ToastKind kind, string message,
        string actionLabel = "", Func<ToastItem, Task>? action = null)
    {
        StopTimer(item);
        item.Kind = kind;
        item.Message = message;
        item.Action = action;
        item.ActionLabel = action == null ? "" : actionLabel;

        if (kind != ToastKind.Success || action != null) return;
        item.Timer = new DispatcherTimer { Interval = SuccessDuration };
        item.Timer.Tick += (_, _) => Close(item);
        if (!item.IsPaused) item.Timer.Start();
    }

    /// <summary>ポインターかフォーカスが乗っている間は時間を止める。離れたら 8 秒を数え直す。</summary>
    public void SetPaused(ToastItem item, bool paused)
    {
        item.IsPaused = paused;
        if (item.Timer == null) return;
        item.Timer.Stop();
        if (!paused) item.Timer.Start();
    }

    public async Task RunActionAsync(ToastItem item)
    {
        if (item.IsBusy || item.Action is not { } action) return;
        item.IsBusy = true;
        try
        {
            await action(item);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Toast] Action failed: {ex}");
            Update(item, ToastKind.Error, "Something went wrong. Refresh to see the current state.");
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    public void Close(ToastItem item)
    {
        StopTimer(item);
        _waiting.Remove(item);
        if (!Items.Remove(item)) return;
        if (_waiting.Count == 0 || Items.Count >= MaxVisible) return;
        var next = _waiting[0];
        _waiting.RemoveAt(0);
        Items.Add(next);
    }

    private static void StopTimer(ToastItem item)
    {
        item.Timer?.Stop();
        item.Timer = null;
    }
}
