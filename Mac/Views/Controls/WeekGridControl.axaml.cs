using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Curia.Mac.Views.Controls;

/// <summary>
/// 週スケジュール グリッドの描画とインタラクション。
/// ViewModel を ViewModel プロパティ経由で受け取り、
/// TimedBlocks / AllDayBlocks の変化を監視して再描画する。
/// </summary>
public partial class WeekGridControl : UserControl
{
    // --- 定数 ---
    private const double SlotHeight = 24.0;   // 1スロット(30分) の高さ (px)
    private const double SlotMinutes = 30.0;
    private const int    SlotCount = 48;       // 1日のスロット数
    private const double TimeColWidth = 48.0;  // 時刻ラベル列の幅
    private const double HeaderHeight = 40.0;
    private const double AllDayLaneHeight = 28.0; // 1レーンの高さ
    private const double CardInset = 4.0;         // 予定と列の端の間

    private WeeklyScheduleViewModel? _vm;
    private WeeklyScheduleViewModel? _subscribed;

    public WeeklyScheduleViewModel? ViewModel
    {
        get => _vm;
        set
        {
            _vm = value;
            if (!IsLoaded) return;
            Subscribe(value);
            Refresh();
        }
    }

    // --- 状態 ---
    private double _dayColWidth;
    private DispatcherTimer? _clockTimer;
    private bool _refreshPending;

    // Outlook イベントコールバック (WeeklySchedulePage がセット)
    public Action<OutlookEvent>? OnLogMeetingNotes { get; set; }
    public Action<string>? OnOpenAsanaUrl { get; set; }
    public Action<ProjectInfo, string>? OnOpenInEditorCallback { get; set; }

    // タスク選択ポップアップ
    private Popup? _taskPickerPopup;

    // 時間範囲ドラッグ
    private bool _isDraggingTimeRange;
    private int _dragStartSlot;
    private int _dragStartDay;

    // 終日の空セルの範囲ドラッグ
    private bool _isDraggingAllDayRange;
    private int _allDayDragStartDay;

    // ブロックの移動と長さ変更
    private ScheduleBlock? _movingBlock;
    private Border? _movingCard;
    private Point _moveStartPoint;
    private double _moveStartCanvasTop;
    private double _moveStartCanvasLeft;
    private double _moveStartHeight;

    // --- カラーマップ ---
    private static readonly Dictionary<string, Color> ColorMap = new()
    {
        ["blue"]   = Color.FromRgb(0x00, 0x91, 0xFF),
        ["green"]  = Color.FromRgb(0x30, 0xD1, 0x58),
        ["orange"] = Color.FromRgb(0xFF, 0x92, 0x30),
        ["purple"] = Color.FromRgb(0xDB, 0x34, 0xF2),
        ["teal"]   = Color.FromRgb(0x00, 0xD2, 0xE0),
        ["pink"]   = Color.FromRgb(0xFF, 0x37, 0x5F),
        ["cyan"]   = Color.FromRgb(0x3C, 0xD3, 0xFE),
        ["red"]    = Color.FromRgb(0xFF, 0x42, 0x45),
    };

    public WeekGridControl()
    {
        InitializeComponent();
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) =>
        {
            if (IsLoaded) Refresh();
        });

        TimeGridContainer.SizeChanged += (_, _) => Refresh();
        RootGrid.SizeChanged += (_, _) => Refresh();
        AllDayBorder.SizeChanged += (_, _) => DrawAllDayLane();

        TimeDropCanvas.PointerPressed += OnTimePointerPressed;
        TimeDropCanvas.PointerMoved += OnTimePointerMoved;
        TimeDropCanvas.PointerReleased += (_, e) => EndTimeRange(e.Pointer);
        TimeDropCanvas.PointerCaptureLost += (_, _) => EndTimeRange(null);
        TimeDropCanvas.ContextRequested += OnTimeContextRequested;

        AllDayCanvas.PointerPressed += OnAllDayPointerPressed;
        AllDayCanvas.PointerMoved += OnAllDayPointerMoved;
        AllDayCanvas.PointerReleased += (_, e) => EndAllDayRange(e.Pointer);
        AllDayCanvas.PointerCaptureLost += (_, _) => EndAllDayRange(null);
        AllDayCanvas.ContextRequested += OnAllDayContextRequested;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // ─── ライフサイクル ──────────────────────────────────────────────

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _clockTimer?.Stop();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _clockTimer.Tick += (_, _) => RenderCurrentTimeIndicator();
        _clockTimer.Start();

        Subscribe(_vm);
        Refresh();
        // スクロール量はレイアウトの後でないと効かない
        Dispatcher.UIThread.Post(ScrollToCurrentTime, DispatcherPriority.Background);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _refreshPending = false;
        _clockTimer?.Stop();
        _clockTimer = null;
        if (_taskPickerPopup != null) _taskPickerPopup.IsOpen = false;
        Subscribe(null);
    }

    private void Subscribe(WeeklyScheduleViewModel? vm)
    {
        if (_subscribed != null)
        {
            _subscribed.TimedBlocks.CollectionChanged   -= OnCollectionChanged;
            _subscribed.AllDayBlocks.CollectionChanged  -= OnCollectionChanged;
            _subscribed.OutlookEvents.CollectionChanged -= OnCollectionChanged;
        }
        _subscribed = vm;
        if (vm != null)
        {
            vm.TimedBlocks.CollectionChanged   += OnCollectionChanged;
            vm.AllDayBlocks.CollectionChanged  += OnCollectionChanged;
            vm.OutlookEvents.CollectionChanged += OnCollectionChanged;
        }
    }

    // 連続する変更 (Clear→逐次Add 等) を 1 回の描画に集約する
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsLoaded || _refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_refreshPending) return;
            Refresh();
        }, DispatcherPriority.Normal);
    }

    // ─── リフレッシュ ────────────────────────────────────────────────

    public void Refresh()
    {
        _refreshPending = false;
        if (!IsLoaded) return;
        _dayColWidth = (RootGrid.Bounds.Width - TimeColWidth) / 7.0;
        if (_dayColWidth <= 0) return;

        DrawHeader();
        DrawAllDayLane();
        DrawTimeGrid();
        RenderTimedBlocks();
        RenderOutlookTimedEvents();
        RenderCurrentTimeIndicator();
    }

    // ─── ヘッダー描画 ───────────────────────────────────────────────

    private void DrawHeader()
    {
        HeaderCanvas.Children.Clear();
        if (_vm == null) return;

        var weekStart = _vm.WeekStart;
        var today = DateTime.Today;

        string[] dayNames =
        [
            Loc.Get("Str_Schedule_DayMon"),
            Loc.Get("Str_Schedule_DayTue"),
            Loc.Get("Str_Schedule_DayWed"),
            Loc.Get("Str_Schedule_DayThu"),
            Loc.Get("Str_Schedule_DayFri"),
            Loc.Get("Str_Schedule_DaySat"),
            Loc.Get("Str_Schedule_DaySun"),
        ];
        for (int i = 0; i < 7; i++)
        {
            var date = weekStart.AddDays(i);
            var text = new TextBlock
            {
                Text = _dayColWidth < 48 ? $"{date.Day}" : $"{dayNames[i]} {date.Day}",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = GetBrush(date.Date == today ? "AppBlue" : "AppText"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(text, $"{dayNames[i]}, {DayText(date)}");
            Place(HeaderCanvas, new Border { Width = _dayColWidth, Height = HeaderHeight, Child = text },
                TimeColWidth + i * _dayColWidth, 0);
        }
    }

    // ─── All-day レーン描画 ──────────────────────────────────────────

    private void DrawAllDayLane()
    {
        AllDayBgCanvas.Children.Clear();
        AllDayBlockCanvas.Children.Clear();
        OutlookAllDayCanvas.Children.Clear();

        if (_vm == null || !IsLoaded || _dayColWidth <= 0) return;

        var blocks = _vm.AllDayBlocks
            .Where(b => b.StartDate.HasValue && b.EndDate.HasValue)
            .OrderBy(b => b.StartDate)
            .ToList();
        var events = _vm.OutlookEvents.Where(e => e.IsAllDay).OrderBy(e => e.Start).ToList();

        var (blockLanes, laneCount) = AssignLanes(
            blocks.Select(b => (b.StartDate!.Value.Date, b.EndDate!.Value.Date)));
        var (eventLanes, eventLaneCount) = AssignLanes(
            events.Select(e => (e.Start.Date, e.End.AddDays(-1).Date)));
        var totalLanes = Math.Max(1, laneCount + eventLaneCount);

        AllDayBorder.Height = totalLanes * AllDayLaneHeight + 5;

        Place(AllDayBgCanvas, new TextBlock
        {
            Text = Loc.Get("Str_Schedule_AllDay"),
            FontSize = 12,
            Foreground = GetBrush("AppSubtext0"),
        }, 4, 8);

        var weekStart = _vm.WeekStart;
        var weekEnd = weekStart.AddDays(7);
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var start = block.StartDate!.Value.Date;
            var end = block.EndDate!.Value.Date;

            // 週境界クリップ
            var drawStart = start < weekStart ? weekStart : start;
            var drawEnd   = end >= weekEnd ? weekEnd.AddDays(-1) : end;
            if (drawStart > drawEnd) continue;

            var card = CreateAllDayCard(block, (drawEnd - drawStart).Days + 1, start < weekStart, end >= weekEnd);
            Place(AllDayBlockCanvas, card,
                TimeColWidth + (drawStart - weekStart).Days * _dayColWidth + CardInset,
                blockLanes[i] * AllDayLaneHeight + 4);
        }

        // Outlook 終日イベント (Curia レーンの下に続けて描画)
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            var drawStart = ev.Start.Date < weekStart ? weekStart : ev.Start.Date;
            var drawEnd   = ev.End.Date > weekEnd ? weekEnd.AddDays(-1) : ev.End.AddDays(-1).Date;
            if (ev.End.Date == ev.Start.Date.AddDays(1))
                drawEnd = ev.Start.Date; // 終日イベントの End は翌日 0:00 のため調整

            drawEnd = drawEnd < drawStart ? drawStart : drawEnd;
            if (drawStart >= weekEnd) continue;

            var card = CreateOutlookAllDayCard(ev, (drawEnd - drawStart).Days + 1,
                ev.Start.Date < weekStart, ev.End.Date > weekEnd);
            Place(OutlookAllDayCanvas, card,
                TimeColWidth + (drawStart - weekStart).Days * _dayColWidth + CardInset,
                (eventLanes[i] + laneCount) * AllDayLaneHeight + 4);
        }
    }

    // 開始日の順に、空いている最初のレーンへ入れる
    private static (List<int> Lanes, int Count) AssignLanes(IEnumerable<(DateTime Start, DateTime End)> ranges)
    {
        var free = new List<DateTime>();
        var lanes = new List<int>();
        foreach (var (start, end) in ranges)
        {
            int placed = free.FindIndex(d => d <= start);
            if (placed < 0) { placed = free.Count; free.Add(DateTime.MinValue); }
            free[placed] = end.AddDays(1);
            lanes.Add(placed);
        }
        return (lanes, free.Count);
    }

    // ─── 時刻グリッド描画 ────────────────────────────────────────────

    private void DrawTimeGrid()
    {
        TimeGridBgCanvas.Children.Clear();
        if (_vm == null) return;

        var today = DateTime.Today;
        var weekStart = _vm.WeekStart;
        var width = TimeGridContainer.Bounds.Width;

        // 定時外 (09:00 前 / 18:00 以降) を暗くするオーバーレイ
        const int WorkStartSlot = 9 * 2;
        const int WorkEndSlot   = 18 * 2;
        var offHours = new SolidColorBrush(Color.FromArgb(0x28, 0x00, 0x00, 0x00));
        var dimWidth = Math.Max(0, width - TimeColWidth);

        Place(TimeGridBgCanvas, new Rectangle { Width = dimWidth, Height = WorkStartSlot * SlotHeight, Fill = offHours },
            TimeColWidth, 0);
        Place(TimeGridBgCanvas, new Rectangle { Width = dimWidth, Height = (SlotCount - WorkEndSlot) * SlotHeight, Fill = offHours },
            TimeColWidth, WorkEndSlot * SlotHeight);

        // 今日の列を薄くハイライト
        for (int d = 0; d < 7; d++)
        {
            if (weekStart.AddDays(d).Date != today) continue;
            Place(TimeGridBgCanvas, new Rectangle
            {
                Width = _dayColWidth,
                Height = SlotCount * SlotHeight,
                Fill = new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x91, 0xFF)),
            }, TimeColWidth + d * _dayColWidth, 0);
        }

        // 水平線 (30分ごと)
        for (int slot = 0; slot <= SlotCount; slot++)
        {
            double y = slot * SlotHeight;
            bool isHour = slot % 2 == 0;

            TimeGridBgCanvas.Children.Add(new Line
            {
                StartPoint = new Point(isHour ? 0 : TimeColWidth, y),
                EndPoint = new Point(width, y),
                Stroke = GetBrush("AppBorderSubtle"),
                StrokeThickness = isHour ? 1 : 0.4,
            });

            // 時刻ラベル (1時間ごと)
            if (isHour && slot < SlotCount)
            {
                Place(TimeGridBgCanvas, new TextBlock
                {
                    Text = $"{slot / 2}:00",
                    FontSize = 12,
                    Foreground = GetBrush("AppSubtext0"),
                }, 8, y + 4);
            }
        }
    }

    // ─── Timed ブロック描画 ──────────────────────────────────────────

    private void RenderTimedBlocks()
    {
        TimeBlockCanvas.Children.Clear();
        if (_vm == null) return;

        var weekStart = _vm.WeekStart;

        foreach (var block in _vm.TimedBlocks)
        {
            if (!block.StartAt.HasValue) continue;

            var startAt = block.StartAt.Value;
            if (startAt.Date < weekStart || startAt.Date >= weekStart.AddDays(7)) continue;

            int dayIdx = (startAt.Date - weekStart.Date).Days;
            int slotIdx = (int)(startAt.TimeOfDay.TotalMinutes / 30);

            var card = CreateTimedCard(block,
                Math.Max(4, _dayColWidth - CardInset * 2), block.DurationSlots * SlotHeight);
            Place(TimeBlockCanvas, card, TimeColWidth + dayIdx * _dayColWidth + CardInset, slotIdx * SlotHeight);
        }
    }

    // ─── Outlook Timed イベント描画 ──────────────────────────────────

    private void RenderOutlookTimedEvents()
    {
        OutlookCanvas.Children.Clear();
        if (_vm == null) return;

        var weekStart = _vm.WeekStart;

        foreach (var ev in _vm.OutlookEvents.Where(e => !e.IsAllDay))
        {
            var startAt = ev.Start;
            var endAt   = ev.End;

            if (startAt.Date >= weekStart.AddDays(7) || endAt <= weekStart) continue;

            // 週の外にはみ出す分は切る
            if (startAt < weekStart) startAt = weekStart;
            if (endAt > weekStart.AddDays(7)) endAt = weekStart.AddDays(7);

            int dayIdx = (startAt.Date - weekStart.Date).Days;
            double top = startAt.TimeOfDay.TotalMinutes / SlotMinutes * SlotHeight;
            double height = Math.Max(SlotHeight, (endAt - startAt).TotalMinutes / SlotMinutes * SlotHeight);

            var card = CreateOutlookTimedCard(ev, _dayColWidth - CardInset * 2, height);
            Place(OutlookCanvas, card, TimeColWidth + dayIdx * _dayColWidth + CardInset, top);
        }
    }

    private Border CreateOutlookTimedCard(OutlookEvent ev, double width, double height)
    {
        // 外の予定は塗らず、輪郭だけで Curia の予定と見分ける
        var card = new Border
        {
            Width = Math.Max(4, width),
            Height = height,
            Background = Brushes.Transparent,
            BorderBrush = GetBrush("AppOverlay0"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = BuildCardContent(ev.Subject, ev.Start, height, ev.HasLinkedTask),
        };
        SetCardToolTip(card, BuildOutlookEventToolTipPanel(ev));

        // カードの上からでも、空いた所と同じ操作ができる
        card.PointerPressed += OnTimePointerPressed;
        if (ev.HasLinkedTask)
            card.ContextMenu = BuildOutlookEventContextMenu(ev);
        else
            card.ContextRequested += OnTimeContextRequested;

        return card;
    }

    /// <summary>予定の題名と開始時刻。タスクにつながる外の予定には鎖の印を付ける。</summary>
    private Grid BuildCardContent(string titleText, DateTime? start, double height, bool isLinked = false)
    {
        var text = new StackPanel
        {
            Margin = new Thickness(8, height >= 40 ? 4 : 0, 8, 0),
            VerticalAlignment = height >= 40 ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        text.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 12,
            LineHeight = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetBrush("AppText"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, isLinked ? 16 : 0, 0),
        });
        if (height >= 40 && start.HasValue)
            text.Children.Add(new TextBlock
            {
                Text = $"{start.Value:H:mm}",
                FontSize = 12,
                LineHeight = 16,
                Foreground = GetBrush("AppText"),
            });

        var content = new Grid { IsHitTestVisible = false };
        content.Children.Add(text);
        if (isLinked)
            content.Children.Add(new SymbolIcon
            {
                Symbol = Symbol.Link,
                FontSize = 16,
                Foreground = GetBrush("AppBlue"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
            });
        return content;
    }

    /// <summary>終日の予定の題名。週の外へ続く側に矢印を付ける。</summary>
    private DockPanel BuildAllDayContent(string titleText, bool continuesLeft, bool continuesRight, bool isLinked = false)
    {
        var panel = new DockPanel { Margin = new Thickness(8, 0, 8, 0), IsHitTestVisible = false };
        void AddIcon(Symbol symbol, Dock dock, string brushKey)
        {
            var icon = new SymbolIcon
            {
                Symbol = symbol,
                FontSize = 16,
                Foreground = GetBrush(brushKey),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = dock == Dock.Left ? new Thickness(-4, 0, 0, 0) : new Thickness(0, 0, -4, 0),
            };
            DockPanel.SetDock(icon, dock);
            panel.Children.Add(icon);
        }
        if (continuesLeft)  AddIcon(Symbol.ChevronLeft, Dock.Left, "AppText");
        if (continuesRight) AddIcon(Symbol.ChevronRight, Dock.Right, "AppText");
        if (isLinked)       AddIcon(Symbol.Link, Dock.Right, "AppBlue");
        panel.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = GetBrush("AppText"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    private static CornerRadius AllDayCorner(bool continuesLeft, bool continuesRight)
        => new(continuesLeft ? 0 : 4, continuesRight ? 0 : 4, continuesRight ? 0 : 4, continuesLeft ? 0 : 4);

    private Border CreateOutlookAllDayCard(OutlookEvent ev, int spanDays, bool continuesLeft, bool continuesRight)
    {
        var card = new Border
        {
            Width = Math.Max(4, spanDays * _dayColWidth - CardInset * 2),
            Height = AllDayLaneHeight - 4,
            Background = Brushes.Transparent,
            BorderBrush = GetBrush("AppOverlay0"),
            BorderThickness = new Thickness(1),
            CornerRadius = AllDayCorner(continuesLeft, continuesRight),
            ClipToBounds = true,
            Child = BuildAllDayContent(ev.Subject, continuesLeft, continuesRight, ev.HasLinkedTask),
        };
        SetCardToolTip(card, BuildOutlookEventToolTipPanel(ev));
        card.PointerPressed += OnAllDayPointerPressed;
        if (ev.HasLinkedTask)
            card.ContextMenu = BuildOutlookEventContextMenu(ev);
        else
            card.ContextRequested += OnAllDayContextRequested;
        return card;
    }

    private void RenderCurrentTimeIndicator()
    {
        for (int i = TimeBlockCanvas.Children.Count - 1; i >= 0; i--)
            if (TimeBlockCanvas.Children[i].Tag is "CurrentTime")
                TimeBlockCanvas.Children.RemoveAt(i);

        if (_vm == null || _dayColWidth <= 0) return;

        var today = DateTime.Today;
        var weekStart = _vm.WeekStart;
        if (today < weekStart || today >= weekStart.AddDays(7)) return;

        int dayIdx = (today - weekStart).Days;
        double top = DateTime.Now.TimeOfDay.TotalMinutes / SlotMinutes * SlotHeight;
        double left = TimeColWidth + dayIdx * _dayColWidth;

        // 週を通した細い線と、今日の列の太い線
        TimeBlockCanvas.Children.Add(new Line
        {
            Tag = "CurrentTime",
            StartPoint = new Point(TimeColWidth, top),
            EndPoint = new Point(TimeColWidth + 7 * _dayColWidth, top),
            Stroke = GetBrush("AppRed"),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        });
        TimeBlockCanvas.Children.Add(new Line
        {
            Tag = "CurrentTime",
            StartPoint = new Point(left, top),
            EndPoint = new Point(left + _dayColWidth, top),
            Stroke = GetBrush("AppRed"),
            StrokeThickness = 2,
            IsHitTestVisible = false,
        });
        Place(TimeBlockCanvas, new Ellipse
        {
            Tag = "CurrentTime",
            Width = 8, Height = 8,
            Fill = GetBrush("AppRed"),
            IsHitTestVisible = false,
        }, left - 4, top - 4);
    }

    // 7:30 を先頭に表示
    private void ScrollToCurrentTime()
        => TimeScrollViewer.Offset = new Vector(0, 7.5 * 60 / SlotMinutes * SlotHeight);

    // ─── カード生成: Timed ───────────────────────────────────────────

    private Border CreateTimedCard(ScheduleBlock block, double width, double height)
    {
        var card = new Border
        {
            Width = width,
            Height = height,
            Background = GetBlockFill(block.ColorKey),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Cursor = new Cursor(StandardCursorType.SizeAll),
        };

        // つまみは題名の上に重ね、30分の予定でも題名が切れないようにする
        var grid = new Grid();
        grid.Children.Add(BuildCardContent(block.TitleSnapshot, block.StartAt, height));
        grid.Children.Add(CreateResizeHandle(card, block, isTop: true));
        grid.Children.Add(CreateResizeHandle(card, block, isTop: false));
        card.Child = grid;

        card.PointerPressed += (_, e) =>
        {
            if (!BeginCardDrag(card, block, e, TimeBlockCanvas)) return;
            e.Pointer.Capture(card);
        };
        card.PointerMoved += (_, e) =>
        {
            if (_movingCard != card) return;
            var delta = e.GetPosition(TimeBlockCanvas) - _moveStartPoint;
            double top = Math.Round((_moveStartCanvasTop + delta.Y) / SlotHeight) * SlotHeight;
            int day = Math.Clamp((int)Math.Round((_moveStartCanvasLeft + delta.X - TimeColWidth) / _dayColWidth), 0, 6);
            Canvas.SetLeft(card, TimeColWidth + day * _dayColWidth + CardInset);
            Canvas.SetTop(card, Math.Max(0, Math.Min(SlotCount * SlotHeight - card.Height, top)));
            e.Handled = true;
        };
        card.PointerReleased += (_, e) =>
        {
            if (_movingCard != card) return;
            EndCardDrag(e.Pointer);
            e.Handled = true;
            if (_vm == null || _dayColWidth <= 0) return;
            double left = Canvas.GetLeft(card), top = Canvas.GetTop(card);
            if (left == _moveStartCanvasLeft && top == _moveStartCanvasTop) return; // 動いていない

            int day  = Math.Clamp((int)Math.Round((left - TimeColWidth) / _dayColWidth), 0, 6);
            int slot = Math.Clamp((int)Math.Round(top / SlotHeight), 0, SlotCount - 1);
            _vm.MoveTimedBlock(block.Id, _vm.WeekStart.AddDays(day).AddMinutes(slot * SlotMinutes));
            Refresh(); // ツールチップと時刻の表示を合わせる
        };
        card.PointerCaptureLost += (_, _) =>
        {
            if (_movingCard != card) return;
            _movingCard = null;
            _movingBlock = null;
            RenderTimedBlocks();
            RenderCurrentTimeIndicator();
        };

        card.ContextMenu = BuildBlockContextMenu(block);
        SetCardToolTip(card, BuildBlockToolTip(block));
        return card;
    }

    private bool BeginCardDrag(Border card, ScheduleBlock block, PointerPressedEventArgs e, Canvas canvas)
    {
        if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return false;
        e.Handled = true;
        if (e.ClickCount == 2) return false;

        ToolTip.SetIsOpen(card, false);
        _movingBlock = block;
        _movingCard = card;
        _moveStartPoint = e.GetPosition(canvas);
        _moveStartCanvasLeft = Canvas.GetLeft(card);
        _moveStartCanvasTop = Canvas.GetTop(card);
        _moveStartHeight = card.Height;
        return true;
    }

    // 状態を先に消してから離すので、CaptureLost では元に戻さない
    private void EndCardDrag(IPointer pointer)
    {
        _movingCard = null;
        _movingBlock = null;
        pointer.Capture(null);
    }

    /// <summary>予定の上下の端で長さを変えるつまみ。重ねたときだけ見える。</summary>
    private Border CreateResizeHandle(Border card, ScheduleBlock block, bool isTop)
    {
        var handle = new Border
        {
            Height = 5,
            Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
            Background = Brushes.Transparent,
            VerticalAlignment = isTop ? VerticalAlignment.Top : VerticalAlignment.Bottom,
        };
        bool dragging = false;
        handle.PointerEntered += (_, _) => handle.Background = GetBrush("AppOverlay0");
        handle.PointerExited += (_, _) => handle.Background = Brushes.Transparent;
        handle.PointerPressed += (_, e) =>
        {
            if (!BeginCardDrag(card, block, e, TimeBlockCanvas)) return;
            // カードの移動とは別の操作にする
            _movingCard = null;
            dragging = true;
            e.Pointer.Capture(handle);
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            double dy = e.GetPosition(TimeBlockCanvas).Y - _moveStartPoint.Y;
            if (isTop)
            {
                double top = Math.Round((_moveStartCanvasTop + dy) / SlotHeight) * SlotHeight;
                double height = _moveStartCanvasTop + _moveStartHeight - top;
                if (height >= SlotHeight && top >= 0)
                {
                    Canvas.SetTop(card, top);
                    card.Height = height;
                }
            }
            else
            {
                double max = Math.Max(SlotHeight, SlotCount * SlotHeight - _moveStartCanvasTop);
                double height = Math.Round((_moveStartHeight + dy) / SlotHeight) * SlotHeight;
                card.Height = Math.Max(SlotHeight, Math.Min(max, height));
            }
            e.Handled = true;
        };
        handle.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            EndCardDrag(e.Pointer);
            e.Handled = true;
            if (_vm == null) return;
            double top = Canvas.GetTop(card);
            if (top == _moveStartCanvasTop && card.Height == _moveStartHeight) return;

            int slot = Math.Clamp((int)Math.Round(top / SlotHeight), 0, SlotCount - 1);
            int slots = Math.Clamp((int)Math.Round(card.Height / SlotHeight), 1, SlotCount - slot);
            DateTime? startAt = null;
            if (isTop)
            {
                int day = Math.Clamp((int)Math.Round((Canvas.GetLeft(card) - TimeColWidth) / _dayColWidth), 0, 6);
                startAt = _vm.WeekStart.AddDays(day).AddMinutes(slot * SlotMinutes);
            }
            _vm.ResizeTimedBlock(block.Id, startAt, slots);
            Refresh();
        };
        handle.PointerCaptureLost += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            _movingBlock = null;
            RenderTimedBlocks();
            RenderCurrentTimeIndicator();
        };
        return handle;
    }

    // ─── カード生成: AllDay ──────────────────────────────────────────

    private Border CreateAllDayCard(ScheduleBlock block, int spanDays, bool continuesLeft, bool continuesRight)
    {
        var card = new Border
        {
            Width = Math.Max(4, spanDays * _dayColWidth - CardInset * 2),
            Height = AllDayLaneHeight - 4,
            Background = GetBlockFill(block.ColorKey),
            CornerRadius = AllDayCorner(continuesLeft, continuesRight),
            ClipToBounds = true,
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = BuildAllDayContent(block.TitleSnapshot, continuesLeft, continuesRight),
        };

        card.PointerPressed += (_, e) =>
        {
            if (!BeginCardDrag(card, block, e, AllDayBlockCanvas)) return;
            e.Pointer.Capture(card);
        };
        card.PointerMoved += (_, e) =>
        {
            if (_movingCard != card) return;
            double dx = e.GetPosition(AllDayBlockCanvas).X - _moveStartPoint.X;
            Canvas.SetLeft(card, _moveStartCanvasLeft + (int)Math.Round(dx / _dayColWidth) * _dayColWidth);
            e.Handled = true;
        };
        card.PointerReleased += (_, e) =>
        {
            if (_movingCard != card) return;
            EndCardDrag(e.Pointer);
            e.Handled = true;

            int DayOf(double left) => Math.Clamp((int)Math.Round((left - TimeColWidth - CardInset) / _dayColWidth), 0, 6);
            int delta = _dayColWidth > 0 ? DayOf(Canvas.GetLeft(card)) - DayOf(_moveStartCanvasLeft) : 0;
            if (delta != 0)
                _vm?.MoveAllDayBlock(block.Id, delta);
            DrawAllDayLane(); // 動かなければ元の位置に戻る
        };
        card.PointerCaptureLost += (_, _) =>
        {
            if (_movingCard != card) return;
            _movingCard = null;
            _movingBlock = null;
            DrawAllDayLane();
        };

        card.ContextMenu = BuildBlockContextMenu(block);
        SetCardToolTip(card, BuildBlockToolTip(block));
        return card;
    }

    // ─── ツールチップ ────────────────────────────────────────────────

    private static void SetCardToolTip(Control card, Control content)
    {
        ToolTip.SetTip(card, content);
        ToolTip.SetShowDelay(card, 400);
    }

    private StackPanel BuildOutlookEventToolTipPanel(OutlookEvent ev)
    {
        var panel = new StackPanel();

        if (!string.IsNullOrEmpty(ev.CalendarName))
            panel.Children.Add(TipText(ev.CalendarName));

        panel.Children.Add(TipTitle(ev.Subject));

        string rangeText = ev.IsAllDay
            ? ev.Start.Date == ev.End.Date.AddDays(-1)
                ? DayText(ev.Start)
                : $"{DayText(ev.Start)} – {DayText(ev.End.AddDays(-1))}"
            : $"{ev.Start:H:mm} – {ev.End:H:mm}";
        panel.Children.Add(TipText(rangeText, top: 4));

        if (!string.IsNullOrWhiteSpace(ev.Location))
            panel.Children.Add(TipText(ev.Location, top: 4));

        // リンク済みタスク情報
        if (ev.HasLinkedTask)
        {
            panel.Children.Add(new Rectangle
            {
                Height = 1,
                Fill = GetBrush("AppBorderSubtle"),
                Margin = new Thickness(0, 8, 0, 4),
            });
            panel.Children.Add(TipText(
                Loc.Format("Str_Schedule_LinkedFormat", ev.LinkedProjectShortName ?? "", ev.LinkedTaskTitle ?? ev.LinkedAsanaGid ?? ""),
                "AppBlue"));
            panel.Children.Add(TipText(Loc.Get("Str_Schedule_RightClickLogNotes"), top: 4));
        }

        return panel;
    }

    private StackPanel BuildBlockToolTip(ScheduleBlock block)
    {
        var panel = new StackPanel();

        if (!string.IsNullOrEmpty(block.ProjectShortName))
            panel.Children.Add(TipText(block.ProjectShortName));

        panel.Children.Add(TipTitle(block.TitleSnapshot));

        string rangeText = block.Kind == ScheduleBlockKind.Timed
            ? GetTimedBlockTimeText(block)
            : block.StartDate.HasValue && block.EndDate.HasValue
                ? block.StartDate.Value.Date == block.EndDate.Value.Date
                    ? DayText(block.StartDate.Value)
                    : $"{DayText(block.StartDate.Value)} – {DayText(block.EndDate.Value)}"
                : "";

        if (!string.IsNullOrEmpty(rangeText))
            panel.Children.Add(TipText(rangeText, top: 4));

        if (!string.IsNullOrWhiteSpace(block.Note))
            panel.Children.Add(TipText(block.Note, top: 4));

        return panel;
    }

    private TextBlock TipText(string text, string brushKey = "AppSubtext0", double top = 0) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = GetBrush(brushKey),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 260,
        Margin = new Thickness(0, top, 0, 0),
    };

    private TextBlock TipTitle(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Foreground = GetBrush("AppText"),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 260,
    };

    // ─── コンテキストメニュー ────────────────────────────────────────

    private ContextMenu BuildOutlookEventContextMenu(OutlookEvent ev)
    {
        var menu = new ContextMenu();

        var logItem = new MenuItem
        {
            Header = Loc.Get("Str_Schedule_LogMeetingNotes"),
            FontWeight = FontWeight.SemiBold,
        };
        logItem.Click += (_, _) => OnLogMeetingNotes?.Invoke(ev);
        menu.Items.Add(logItem);

        var asanaItem = new MenuItem { Header = Loc.Get("Str_Schedule_OpenTaskInAsana") };
        asanaItem.Click += (_, _) => OnOpenAsanaUrl?.Invoke($"https://app.asana.com/0/0/{ev.LinkedAsanaGid}");
        menu.Items.Add(asanaItem);

        if (ev.LinkedProject is { } project)
        {
            var editorItem = new MenuItem { Header = Loc.Get("Str_Schedule_OpenProjectInEditor") };
            editorItem.Click += (_, _) => OnOpenInEditorCallback?.Invoke(project, project.FocusFile ?? "");
            menu.Items.Add(editorItem);
        }

        return menu;
    }

    private ContextMenu BuildBlockContextMenu(ScheduleBlock block)
    {
        var menu = new ContextMenu();

        // ブロックタイトル (無効行として表示)。「_」がアクセスキーにならないよう TextBlock で渡す
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = $"[{block.ProjectShortName}] {block.TitleSnapshot}" },
            IsEnabled = false,
        });
        menu.Items.Add(new Separator());

        var unscheduleItem = new MenuItem { Header = Loc.Get("Str_Schedule_Unschedule") };
        unscheduleItem.Click += (_, _) => _vm?.RemoveBlock(block.Id);
        menu.Items.Add(unscheduleItem);

        return menu;
    }

    // ─── タスク一覧からのドロップ ────────────────────────────────────

    /// <summary>
    /// タスク一覧からドラッグ中のポインターが予定表の上にあれば true。
    /// commit なら、その位置にブロックを足す。
    /// </summary>
    public bool DropTask(TodayQueueTask task, PointerEventArgs e, bool commit)
    {
        if (_vm == null || _dayColWidth <= 0) return false;

        if (IsOver(TimeScrollViewer, e))
        {
            if (commit)
            {
                var (day, slot) = PositionToCell(e.GetPosition(TimeDropCanvas));
                _vm.AddTimedBlock(task, _vm.WeekStart.AddDays(day).AddMinutes(slot * SlotMinutes), durationSlots: 2);
            }
            return true;
        }
        if (IsOver(AllDayCanvas, e))
        {
            if (commit)
            {
                var date = _vm.WeekStart.AddDays(DayAt(e.GetPosition(AllDayCanvas).X)).Date;
                _vm.AddAllDayBlock(task, date, date);
            }
            return true;
        }
        return false;

        static bool IsOver(Control target, PointerEventArgs e)
            => new Rect(target.Bounds.Size).Contains(e.GetPosition(target));
    }

    // ─── 時刻グリッド 時間範囲ドラッグ ──────────────────────────────

    private void OnTimePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        (_dragStartDay, _dragStartSlot) = PositionToCell(e.GetPosition(TimeDropCanvas));
        _isDraggingTimeRange = true;
        e.Pointer.Capture(TimeDropCanvas);
        e.Handled = true;
    }

    private void OnTimePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingTimeRange) return;
        var (curDay, curSlot) = PositionToCell(e.GetPosition(TimeDropCanvas));

        TimeSelectionCanvas.Children.Clear();
        if (curDay != _dragStartDay) return; // 同じ列のみ縦ドラッグ

        int startSlot = Math.Min(_dragStartSlot, curSlot);
        int endSlot   = Math.Max(_dragStartSlot, curSlot) + 1;
        Place(TimeSelectionCanvas, new Rectangle
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x91, 0xFF)),
            Stroke = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x91, 0xFF)),
            StrokeThickness = 1,
            Width = Math.Max(0, _dayColWidth - 2),
            Height = (endSlot - startSlot) * SlotHeight,
        }, TimeColWidth + curDay * _dayColWidth, startSlot * SlotHeight);
        e.Handled = true;
    }

    private void EndTimeRange(IPointer? pointer)
    {
        if (!_isDraggingTimeRange) return;
        _isDraggingTimeRange = false;
        pointer?.Capture(null);
        TimeSelectionCanvas.Children.Clear();
    }

    private void OnTimeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm == null || !e.TryGetPosition(TimeDropCanvas, out var pos)) return;
        var (day, slot) = PositionToCell(pos);
        var start = _vm.WeekStart.AddDays(day).AddMinutes(slot * SlotMinutes);
        const int slots = 2; // デフォルト 1 時間
        ShowTaskPicker(
            Loc.Format("Str_Schedule_AssignTaskFormat", $"{start:H:mm}", $"{start.AddMinutes(slots * SlotMinutes):H:mm}"),
            task => _vm.AddTimedBlock(task, start, slots));
        e.Handled = true;
    }

    // ─── 終日の空セル 範囲ドラッグ ───────────────────────────────────

    private void OnAllDayPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _allDayDragStartDay = DayAt(e.GetPosition(AllDayCanvas).X);
        _isDraggingAllDayRange = true;
        e.Pointer.Capture(AllDayCanvas);
        UpdateAllDaySelection(_allDayDragStartDay, _allDayDragStartDay);
        e.Handled = true;
    }

    private void OnAllDayPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingAllDayRange) return;
        int curDay = DayAt(e.GetPosition(AllDayCanvas).X);
        UpdateAllDaySelection(Math.Min(_allDayDragStartDay, curDay), Math.Max(_allDayDragStartDay, curDay));
        e.Handled = true;
    }

    private void EndAllDayRange(IPointer? pointer)
    {
        if (!_isDraggingAllDayRange) return;
        _isDraggingAllDayRange = false;
        pointer?.Capture(null);
        AllDaySelectionCanvas.Children.Clear();
    }

    private void OnAllDayContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm == null || !e.TryGetPosition(AllDayCanvas, out var pos)) return;
        var date = _vm.WeekStart.AddDays(DayAt(pos.X)).Date;
        ShowTaskPicker(Loc.Format("Str_Schedule_AddAllDayBlockFormat", DayText(date)),
            task => _vm.AddAllDayBlock(task, date, date));
        e.Handled = true;
    }

    private void UpdateAllDaySelection(int startDay, int endDay)
    {
        AllDaySelectionCanvas.Children.Clear();
        Place(AllDaySelectionCanvas, new Rectangle
        {
            Width  = Math.Max(2, (endDay - startDay + 1) * _dayColWidth - 2),
            Height = Math.Max(2, AllDayBorder.Bounds.Height - 2),
            Fill   = new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x91, 0xFF)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x91, 0xFF)),
            StrokeThickness = 1,
        }, TimeColWidth + startDay * _dayColWidth, 0);
    }

    // ─── タスク選択ポップアップ ──────────────────────────────────────

    /// <summary>プロジェクトごとにタスクを並べ、ダブルクリックか Enter で選ぶ小さな一覧を開く。</summary>
    private void ShowTaskPicker(string title, Action<TodayQueueTask> onPick)
    {
        if (_vm == null) return;
        if (_taskPickerPopup != null) _taskPickerPopup.IsOpen = false;

        var list = DialogParts.PickList(title, 320);

        var scheduled = _vm.TimedBlocks
            .Select(b => b.TaskIdentity)
            .Concat(_vm.AllDayBlocks.Select(b => b.TaskIdentity))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var group in _vm.AllTaskGroups)
        {
            list.Items.Add(new ListBoxItem
            {
                IsEnabled = false,
                Height = 32,
                Content = new TextBlock
                {
                    Text = group.ProjectShortName,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = GetBrush("AppSubtext0"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            });
            foreach (var task in group.Tasks)
            {
                var isScheduled = scheduled.Contains(WeeklyScheduleViewModel.BuildIdentity(task));
                var item = new ListBoxItem
                {
                    Tag = task,
                    Height = 32,
                    Content = new TextBlock
                    {
                        Text = isScheduled
                            ? $"{task.DisplayMainTitle} {Loc.Get("Str_Schedule_ScheduledSuffix")}"
                            : task.DisplayMainTitle,
                        FontSize = 14,
                        Foreground = GetBrush(isScheduled ? "AppSubtext0" : "AppText"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                };
                ToolTip.SetTip(item, task.DisplayMainTitle);
                list.Items.Add(DialogParts.Named(item, task.DisplayMainTitle));
            }
        }

        var card = new Border
        {
            Background = GetBrush("AppSurface1"),
            BorderBrush = GetBrush("AppBorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            Width = 320,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 14,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = GetBrush("AppText"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(8, 4, 8, 0),
                    },
                    new TextBlock
                    {
                        Text = Loc.Get("Str_Schedule_DoubleClickTaskHint"),
                        FontSize = 12,
                        Foreground = GetBrush("AppSubtext0"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(8, 4, 8, 8),
                    },
                    list,
                },
            },
        };

        var popup = new Popup
        {
            IsLightDismissEnabled = true,
            Placement = PlacementMode.Pointer,
            PlacementTarget = this,
            Child = card,
        };
        popup.Closed += (_, _) =>
        {
            RootGrid.Children.Remove(popup);
            if (_taskPickerPopup == popup) _taskPickerPopup = null;
        };
        DialogParts.PickOnDoubleClick(list, () =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: TodayQueueTask task }) return;
            popup.IsOpen = false;
            onPick(task);
        });
        card.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            popup.IsOpen = false;
            e.Handled = true;
        };

        _taskPickerPopup = popup;
        RootGrid.Children.Add(popup);
        popup.IsOpen = true;
        // 矢印キーと Enter で選べるよう、最初のタスクにフォーカスを置く
        Dispatcher.UIThread.Post(() =>
        {
            list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag != null);
            DialogParts.FocusSelected(list);
        }, DispatcherPriority.Background);
    }

    // ─── ユーティリティ ──────────────────────────────────────────────

    private static void Place(Canvas canvas, Control element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        canvas.Children.Add(element);
    }

    private int DayAt(double x) => Math.Clamp((int)Math.Floor((x - TimeColWidth) / _dayColWidth), 0, 6);

    private (int day, int slot) PositionToCell(Point pos)
        => (DayAt(pos.X), Math.Clamp((int)Math.Floor(pos.Y / SlotHeight), 0, SlotCount - 1));

    private static string GetTimedBlockTimeText(ScheduleBlock block)
    {
        if (!block.StartAt.HasValue) return "";
        var end = block.StartAt.Value.AddMinutes(block.DurationSlots * SlotMinutes);
        return $"{block.StartAt.Value:H:mm} – {end:H:mm}";
    }

    private static string DayText(DateTime date)
        => Loc.CurrentLanguage == "ja"
            ? date.ToString("M月d日", System.Globalization.CultureInfo.GetCultureInfo("ja-JP"))
            : date.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>予定の面。その色を24%、カードの面 (AppSurface0) に重ねた不透明な色。</summary>
    private IBrush GetBlockFill(string? colorKey)
    {
        const double Amount = 0.24;
        var c = colorKey != null && ColorMap.TryGetValue(colorKey, out var found) ? found : ColorMap["blue"];
        var under = GetBrush("AppSurface0") is ISolidColorBrush s ? s.Color : Color.FromRgb(0x1C, 0x1C, 0x1E);
        byte Mix(byte over, byte below) => (byte)Math.Round(over * Amount + below * (1 - Amount));
        return new SolidColorBrush(Color.FromRgb(Mix(c.R, under.R), Mix(c.G, under.G), Mix(c.B, under.B)));
    }

    private IBrush GetBrush(string key)
        => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : Brushes.Gray;
}
