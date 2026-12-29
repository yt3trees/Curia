using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;
using MouseEventArgs    = System.Windows.Input.MouseEventArgs;
using DragEventArgs     = System.Windows.DragEventArgs;
using DragDropEffects   = System.Windows.DragDropEffects;
using Point             = System.Windows.Point;
using Color             = System.Windows.Media.Color;
using Brush             = System.Windows.Media.Brush;
using Brushes           = System.Windows.Media.Brushes;
using Rectangle         = System.Windows.Shapes.Rectangle;
using Cursors           = System.Windows.Input.Cursors;
using ListBox           = System.Windows.Controls.ListBox;
using ListBoxItem       = System.Windows.Controls.ListBoxItem;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Curia.Views.Controls;

/// <summary>
/// 週スケジュール グリッドの描画とインタラクション。
/// ViewModel を ViewModel プロパティ経由で受け取り、
/// TimedBlocks / AllDayBlocks の変化を監視して再描画する。
/// </summary>
public partial class WeekGridControl : WpfUserControl
{
    // --- 定数 ---
    private const double SlotHeight = 24.0;   // 1スロット(30分) の高さ (px)
    private const double SlotMinutes = 30.0;
    private const int    SlotCount = 48;       // 1日のスロット数
    private const double TimeColWidth = 48.0;  // 時刻ラベル列の幅
    private const double HeaderHeight = 40.0;
    private const double AllDayLaneHeight = 28.0; // 1レーンの高さ
    private const double CardInset = 4.0;         // 予定と列の端の間

    // --- ViewModel ---
    private WeeklyScheduleViewModel? _vm;

    public WeeklyScheduleViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm != null)
            {
                _vm.TimedBlocks.CollectionChanged   -= OnBlocksChanged;
                _vm.AllDayBlocks.CollectionChanged  -= OnBlocksChanged;
                _vm.OutlookEvents.CollectionChanged -= OnOutlookEventsChanged;
            }
            _vm = value;
            if (_vm != null)
            {
                _vm.TimedBlocks.CollectionChanged   += OnBlocksChanged;
                _vm.AllDayBlocks.CollectionChanged  += OnBlocksChanged;
                _vm.OutlookEvents.CollectionChanged += OnOutlookEventsChanged;
            }
            Refresh();
        }
    }

    // --- 状態 ---
    private double _dayColWidth;
    private DispatcherTimer? _clockTimer;
    private bool _refreshPending;

    // Outlook イベントコールバック (WeeklySchedulePage がセット)
    public Action<Curia.Models.OutlookEvent>? OnLogMeetingNotes { get; set; }
    public Action<string>? OnOpenAsanaUrl { get; set; }
    public Action<Curia.Models.ProjectInfo, string>? OnOpenInEditorCallback { get; set; }

    // タスク選択ポップアップ
    private Popup? _taskPickerPopup;
    private DateTime _pendingTimedStart;
    private int _pendingTimedSlots;

    // 時間範囲ドラッグ
    private bool _isDraggingTimeRange;
    private int _dragStartSlot;
    private int _dragStartDay;
    private Rectangle? _selectionRect;

    // ブロック移動ドラッグ
    private ScheduleBlock? _movingBlock;
    private Point _moveStartPoint;
    private double _moveStartCanvasTop;
    private double _moveStartCanvasLeft;
    private bool _isMovingAllDay;

    // AllDay 範囲ドラッグ (空セルをマウスで横にスワイプ → タスク選択)
    private bool _isDraggingAllDayRange;
    private int _allDayDragStartDay;
    private Popup? _allDayTaskPickerPopup;
    private DateTime _pendingAllDayStart;

    // Outlook イベントツールチップ: ホバー中のイベント切り替え検知用
    private bool _outlookTooltipsInitialized;
    private Curia.Models.OutlookEvent? _lastTimedTooltipEvent;
    private Curia.Models.OutlookEvent? _lastAllDayTooltipEvent;
    private DateTime _pendingAllDayEnd;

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
    }

    // ─── ライフサイクル ──────────────────────────────────────────────

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _clockTimer.Tick += (_, _) => RenderCurrentTimeIndicator();
        _clockTimer.Start();

        SetupOutlookTooltips();
        Refresh();
        ScrollToCurrentTime();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _refreshPending = false;
        _clockTimer?.Stop();
        _clockTimer = null;
        if (_vm != null)
        {
            _vm.TimedBlocks.CollectionChanged   -= OnBlocksChanged;
            _vm.AllDayBlocks.CollectionChanged  -= OnBlocksChanged;
            _vm.OutlookEvents.CollectionChanged -= OnOutlookEventsChanged;
        }
    }

    private void OnBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => ScheduleRefresh();

    private void OnOutlookEventsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => ScheduleRefresh();

    // 同一ディスパッチャターン内の連続変更 (Clear→逐次Add 等) を 1 回の描画に集約する
    private void ScheduleRefresh()
    {
        if (!IsLoaded || _refreshPending) return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            if (!_refreshPending) return;
            _refreshPending = false;
            Refresh();
        });
    }

    // ─── リフレッシュ ────────────────────────────────────────────────

    public void Refresh()
    {
        _refreshPending = false;
        if (!IsLoaded) return;
        _dayColWidth = (RootGrid.ActualWidth - TimeColWidth) / 7.0;
        if (_dayColWidth <= 0) return;

        DrawHeader();
        DrawAllDayLane();
        DrawTimeGrid();
        RenderTimedBlocks();
        RenderOutlookTimedEvents();
        RenderCurrentTimeIndicator();
    }

    private void OnTimeGridSizeChanged(object sender, SizeChangedEventArgs e) => Refresh();
    private void OnAllDaySizeChanged(object sender, SizeChangedEventArgs e) => DrawAllDayLane();

    // ─── ヘッダー描画 ───────────────────────────────────────────────

    private void DrawHeader()
    {
        HeaderCanvas.Children.Clear();
        if (_vm == null) return;

        var weekStart = _vm.WeekStart;
        var today = DateTime.Today;

        // 曜日ヘッダー
        var dayNames = new[]
        {
            Loc.Get("Str_Schedule_DayMon"),
            Loc.Get("Str_Schedule_DayTue"),
            Loc.Get("Str_Schedule_DayWed"),
            Loc.Get("Str_Schedule_DayThu"),
            Loc.Get("Str_Schedule_DayFri"),
            Loc.Get("Str_Schedule_DaySat"),
            Loc.Get("Str_Schedule_DaySun"),
        };
        for (int i = 0; i < 7; i++)
        {
            var date = weekStart.AddDays(i);
            var isToday = date.Date == today;

            var container = new Border
            {
                Width = _dayColWidth,
                Height = HeaderHeight,
                Child = new TextBlock
                {
                    Text = _dayColWidth < 48 ? $"{date.Day}" : $"{dayNames[i]} {date.Day}",
                    ToolTip = $"{dayNames[i]}, {DayText(date)}",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = GetBrush(isToday ? "AppBlue" : "AppText"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            Canvas.SetLeft(container, TimeColWidth + i * _dayColWidth);
            Canvas.SetTop(container, 0);
            HeaderCanvas.Children.Add(container);
        }
    }

    // ─── All-day レーン描画 ──────────────────────────────────────────

    private void DrawAllDayLane()
    {
        AllDayBgCanvas.Children.Clear();
        AllDayBlockCanvas.Children.Clear();
        OutlookAllDayCanvas.Children.Clear();

        if (_vm == null) return;

        var allDayBlocks = _vm.AllDayBlocks
            .Where(b => b.StartDate.HasValue && b.EndDate.HasValue)
            .ToList();
        var outlookAllDay = _vm.OutlookEvents.Where(e => e.IsAllDay).ToList();

        var laneCount = AssignAllDayLanes(allDayBlocks);
        var outlookLaneCount = AssignOutlookAllDayLanes(outlookAllDay);
        var totalLanes = Math.Max(1, laneCount + outlookLaneCount);
        var laneHeight = totalLanes * AllDayLaneHeight;

        AllDayBorder.Height = laneHeight + 5;

        // 背景: "All day" ラベル
        var allDayLabel = new TextBlock
        {
            Text = Loc.Get("Str_Schedule_AllDay"),
            FontSize = 12,
            Foreground = GetBrush("AppSubtext0"),
        };
        Canvas.SetLeft(allDayLabel, 4);
        Canvas.SetTop(allDayLabel, 8);
        AllDayBgCanvas.Children.Add(allDayLabel);

        // AllDay ブロックカード
        var weekStart = _vm.WeekStart;
        var weekEnd = weekStart.AddDays(7);
        foreach (var block in allDayBlocks)
        {
            if (!block.StartDate.HasValue || !block.EndDate.HasValue) continue;

            // 週境界クリップ
            var drawStart = block.StartDate.Value.Date < weekStart ? weekStart : block.StartDate.Value.Date;
            var drawEnd   = block.EndDate.Value.Date >= weekEnd ? weekEnd.AddDays(-1) : block.EndDate.Value.Date;
            if (drawStart > drawEnd) continue;

            var startDayIdx = (drawStart - weekStart).Days;
            var spanDays = (drawEnd - drawStart).Days + 1;

            bool continuesLeft  = block.StartDate.Value.Date < weekStart;
            bool continuesRight = block.EndDate.Value.Date >= weekEnd;

            int laneIdx = GetLaneIndex(block);
            var card = CreateAllDayCard(block, spanDays, continuesLeft, continuesRight);

            Canvas.SetLeft(card, TimeColWidth + startDayIdx * _dayColWidth + CardInset);
            Canvas.SetTop(card, laneIdx * AllDayLaneHeight + 4);
            AllDayBlockCanvas.Children.Add(card);
        }

        // Outlook 終日イベント (Curia レーンの下に続けて描画)
        foreach (var ev in outlookAllDay)
        {
            var drawStart = ev.Start.Date < weekStart ? weekStart : ev.Start.Date;
            var drawEnd   = ev.End.Date > weekEnd ? weekEnd.AddDays(-1) : ev.End.AddDays(-1).Date;
            if (ev.IsAllDay && ev.End.Date == ev.Start.Date.AddDays(1))
                drawEnd = ev.Start.Date; // 終日イベントの End は翌日 0:00 のため調整

            drawEnd = drawEnd < drawStart ? drawStart : drawEnd;
            if (drawStart >= weekEnd) continue;

            var startDayIdx = (drawStart - weekStart).Days;
            var spanDays = (drawEnd - drawStart).Days + 1;
            bool continuesLeft  = ev.Start.Date < weekStart;
            bool continuesRight = ev.End.Date > weekEnd;

            int laneIdx = GetOutlookAllDayLane(ev) + laneCount; // Curia レーンの下に続ける
            var card = CreateOutlookAllDayCard(ev, spanDays, continuesLeft, continuesRight);

            Canvas.SetLeft(card, TimeColWidth + startDayIdx * _dayColWidth + CardInset);
            Canvas.SetTop(card, laneIdx * AllDayLaneHeight + 4);
            OutlookAllDayCanvas.Children.Add(card);
        }
    }

    // ─── 時刻グリッド描画 ────────────────────────────────────────────

    private void DrawTimeGrid()
    {
        TimeGridBgCanvas.Children.Clear();
        TimeGridBgCanvas.Width = TimeGridContainer.ActualWidth;
        TimeGridBgCanvas.Height = SlotCount * SlotHeight;

        if (_vm == null) return;

        var today = DateTime.Today;
        var weekStart = _vm.WeekStart;

        // 定時外 (09:00 前 / 18:00 以降) を暗くするオーバーレイ
        const int WorkStartSlot = 9 * 2;  // 09:00 = slot 18
        const int WorkEndSlot   = 18 * 2; // 18:00 = slot 36
        double offHoursDimWidth = Math.Max(0, TimeGridContainer.ActualWidth - TimeColWidth);
        var offHoursBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x00, 0x00, 0x00));

        // 00:00 〜 09:00
        var preWorkRect = new Rectangle
        {
            Width  = offHoursDimWidth,
            Height = WorkStartSlot * SlotHeight,
            Fill   = offHoursBrush,
        };
        Canvas.SetLeft(preWorkRect, TimeColWidth);
        Canvas.SetTop(preWorkRect, 0);
        TimeGridBgCanvas.Children.Add(preWorkRect);

        // 18:00 〜 24:00
        var postWorkRect = new Rectangle
        {
            Width  = offHoursDimWidth,
            Height = (SlotCount - WorkEndSlot) * SlotHeight,
            Fill   = offHoursBrush,
        };
        Canvas.SetLeft(postWorkRect, TimeColWidth);
        Canvas.SetTop(postWorkRect, WorkEndSlot * SlotHeight);
        TimeGridBgCanvas.Children.Add(postWorkRect);

        // 今日の列を薄くハイライト
        for (int d = 0; d < 7; d++)
        {
            var date = weekStart.AddDays(d);
            if (date.Date == today)
            {
                var todayBg = new Rectangle
                {
                    Width = _dayColWidth,
                    Height = SlotCount * SlotHeight,
                    Fill = new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x91, 0xFF)),
                };
                Canvas.SetLeft(todayBg, TimeColWidth + d * _dayColWidth);
                Canvas.SetTop(todayBg, 0);
                TimeGridBgCanvas.Children.Add(todayBg);
            }
        }

        // 水平線 (30分ごと)
        for (int slot = 0; slot <= SlotCount; slot++)
        {
            double y = slot * SlotHeight;
            bool isHour = slot % 2 == 0;

            var line = new Line
            {
                X1 = isHour ? 0 : TimeColWidth,
                Y1 = y,
                X2 = TimeGridContainer.ActualWidth,
                Y2 = y,
                Stroke = GetBrush("AppBorderSubtle"),
                StrokeThickness = isHour ? 1 : 0.4,
            };
            TimeGridBgCanvas.Children.Add(line);

            // 時刻ラベル (1時間ごと)
            if (isHour && slot < SlotCount)
            {
                var hour = slot / 2;
                var label = new TextBlock
                {
                    Text = $"{hour}:00",
                    FontSize = 12,
                    Foreground = GetBrush("AppSubtext0"),
                };
                Canvas.SetLeft(label, 8);
                Canvas.SetTop(label, y + 4);
                TimeGridBgCanvas.Children.Add(label);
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
            double top = slotIdx * SlotHeight;
            double left = TimeColWidth + dayIdx * _dayColWidth + CardInset;
            double height = block.DurationSlots * SlotHeight;
            double width = Math.Max(4, _dayColWidth - CardInset * 2);

            var card = CreateTimedCard(block, width, height);
            Canvas.SetLeft(card, left);
            Canvas.SetTop(card, top);
            TimeBlockCanvas.Children.Add(card);
        }
    }

    // ─── Outlook Timed イベント描画 ──────────────────────────────────

    private void RenderOutlookTimedEvents()
    {
        OutlookCanvas.Children.Clear();
        if (_vm == null) return;

        var weekStart = _vm.WeekStart;
        var timedEvents = _vm.OutlookEvents.Where(e => !e.IsAllDay).ToList();

        foreach (var ev in timedEvents)
        {
            var startAt = ev.Start;
            var endAt   = ev.End;

            // 週範囲チェック
            if (startAt.Date >= weekStart.AddDays(7) || endAt <= weekStart) continue;

            // 開始が週の前なら月曜 00:00 にクリップ
            if (startAt < weekStart) startAt = weekStart;
            // 終了が週を超えるなら日曜 24:00 にクリップ
            if (endAt > weekStart.AddDays(7)) endAt = weekStart.AddDays(7);

            int dayIdx = (startAt.Date - weekStart.Date).Days;
            double top = startAt.TimeOfDay.TotalMinutes / SlotMinutes * SlotHeight;
            double height = Math.Max(SlotHeight, (endAt - startAt).TotalMinutes / SlotMinutes * SlotHeight);
            double left = TimeColWidth + dayIdx * _dayColWidth + CardInset;
            double width = _dayColWidth - CardInset * 2;

            var card = CreateOutlookTimedCard(ev, width, height);
            Canvas.SetLeft(card, left);
            Canvas.SetTop(card, top);
            OutlookCanvas.Children.Add(card);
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
            IsHitTestVisible = ev.HasLinkedTask,
            Child = BuildCardContent(ev.Subject, ev.Start, height, ev.HasLinkedTask),
        };

        if (ev.HasLinkedTask)
            card.ContextMenu = BuildOutlookEventContextMenu(ev);

        return card;
    }

    /// <summary>予定の題名と開始時刻。タスクにつながる外の予定には鎖の印を付ける。</summary>
    private Grid BuildCardContent(string titleText, DateTime? start, double height, bool isLinked = false)
    {
        var text = new StackPanel
        {
            Margin = new Thickness(8, height >= 40 ? 4 : 0, 8, 0),
            VerticalAlignment = height >= 40 ? VerticalAlignment.Top : VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        text.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 12,
            LineHeight = 16,
            FontWeight = FontWeights.SemiBold,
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

        var content = new Grid();
        content.Children.Add(text);
        if (isLinked)
            content.Children.Add(new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.Link16,
                FontSize = 16,
                Foreground = GetBrush("AppBlue"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
                IsHitTestVisible = false,
            });
        return content;
    }

    /// <summary>終日の予定の題名。週の外へ続く側に矢印を付ける。</summary>
    private DockPanel BuildAllDayContent(string titleText, bool continuesLeft, bool continuesRight, bool isLinked = false)
    {
        var panel = new DockPanel { Margin = new Thickness(8, 0, 8, 0), IsHitTestVisible = false };
        void AddIcon(Wpf.Ui.Controls.SymbolRegular symbol, Dock dock, string brushKey)
        {
            var icon = new Wpf.Ui.Controls.SymbolIcon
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
        if (continuesLeft)  AddIcon(Wpf.Ui.Controls.SymbolRegular.ChevronLeft16, Dock.Left, "AppText");
        if (continuesRight) AddIcon(Wpf.Ui.Controls.SymbolRegular.ChevronRight16, Dock.Right, "AppText");
        if (isLinked)       AddIcon(Wpf.Ui.Controls.SymbolRegular.Link16, Dock.Right, "AppBlue");
        panel.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("AppText"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    private Border CreateOutlookAllDayCard(OutlookEvent ev, int spanDays,
        bool continuesLeft, bool continuesRight)
    {
        var allDayCard = new Border
        {
            Width = Math.Max(4, spanDays * _dayColWidth - CardInset * 2),
            Height = AllDayLaneHeight - 4,
            Background = Brushes.Transparent,
            BorderBrush = GetBrush("AppOverlay0"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(
                continuesLeft ? 0 : 4,
                continuesRight ? 0 : 4,
                continuesRight ? 0 : 4,
                continuesLeft ? 0 : 4),
            ClipToBounds = true,
            IsHitTestVisible = ev.HasLinkedTask,
            Child = BuildAllDayContent(ev.Subject, continuesLeft, continuesRight, ev.HasLinkedTask),
        };
        if (ev.HasLinkedTask)
            allDayCard.ContextMenu = BuildOutlookEventContextMenu(ev);
        return allDayCard;
    }

    private void RenderCurrentTimeIndicator()
    {
        // 既存のインジケータを削除 (Line + Ellipse の両方を対象にする)
        for (int i = TimeBlockCanvas.Children.Count - 1; i >= 0; i--)
            if (TimeBlockCanvas.Children[i] is FrameworkElement fe && fe.Tag is string s && s == "CurrentTime")
                TimeBlockCanvas.Children.RemoveAt(i);

        if (_vm == null) return;

        var today = DateTime.Today;
        var weekStart = _vm.WeekStart;
        if (today < weekStart || today >= weekStart.AddDays(7)) return;

        int dayIdx = (today - weekStart).Days;
        var now = DateTime.Now.TimeOfDay;
        double top = now.TotalMinutes / SlotMinutes * SlotHeight;
        double left = TimeColWidth + dayIdx * _dayColWidth;

        // 週を通した細い線と、今日の列の太い線
        var week = new Line
        {
            Tag = "CurrentTime",
            X1 = TimeColWidth, Y1 = top,
            X2 = TimeColWidth + 7 * _dayColWidth, Y2 = top,
            Stroke = GetBrush("AppRed"),
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        var line = new Line
        {
            Tag = "CurrentTime",
            X1 = left, Y1 = top,
            X2 = left + _dayColWidth, Y2 = top,
            Stroke = GetBrush("AppRed"),
            StrokeThickness = 2,
            IsHitTestVisible = false,
        };
        var dot = new Ellipse
        {
            Tag = "CurrentTime",
            Width = 8, Height = 8,
            Fill = GetBrush("AppRed"),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(dot, left - 4);
        Canvas.SetTop(dot, top - 4);
        TimeBlockCanvas.Children.Add(week);
        TimeBlockCanvas.Children.Add(line);
        TimeBlockCanvas.Children.Add(dot);
    }

    private void ScrollToCurrentTime()
    {
        // 7:30 を先頭に表示 (slot 15 = 7.5h * 2)
        const double startHour = 7.5;
        var targetTop = startHour * 60 / SlotMinutes * SlotHeight;
        TimeScrollViewer.ScrollToVerticalOffset(targetTop);
    }

    // ─── カード生成: Timed ───────────────────────────────────────────

    private Border CreateTimedCard(ScheduleBlock block, double width, double height)
    {
        var content = BuildCardContent(block.TitleSnapshot, block.StartAt, height);

        // cardRef は後で card を代入する前方参照。クロージャが card を間接キャプチャする。
        Border? cardRef = null;

        // リサイズ Thumb (上端) — DragDelta でカード直接更新、DragCompleted でモデル確定
        var topThumb = CreateResizeThumb();
        topThumb.DragDelta += (s, e) =>
        {
            if (cardRef == null) return;
            double curTop    = Canvas.GetTop(cardRef);
            double curHeight = cardRef.Height;
            double newTop    = curTop + e.VerticalChange;
            double snapped   = Math.Round(newTop / SlotHeight) * SlotHeight;
            double newHeight = curHeight - (snapped - curTop);
            if (newHeight < SlotHeight || snapped < 0) return;
            Canvas.SetTop(cardRef, snapped);
            cardRef.Height = newHeight;
        };
        topThumb.DragCompleted += (s, e) =>
        {
            if (cardRef == null || _vm == null) return;
            double top  = Canvas.GetTop(cardRef);
            double left = Canvas.GetLeft(cardRef);
            int dayIdx  = Math.Max(0, Math.Min(6, (int)Math.Round((left - TimeColWidth) / _dayColWidth)));
            int slotIdx = Math.Max(0, Math.Min(SlotCount - 1, (int)Math.Round(top / SlotHeight)));
            int slots   = Math.Max(1, Math.Min(SlotCount - slotIdx, (int)Math.Round(cardRef.Height / SlotHeight)));
            _vm.ResizeTimedBlock(block.Id,
                _vm.WeekStart.AddDays(dayIdx).AddMinutes(slotIdx * SlotMinutes), slots);
        };

        // リサイズ Thumb (下端)
        var bottomThumb = CreateResizeThumb();
        bottomThumb.DragDelta += (s, e) =>
        {
            if (cardRef == null) return;
            double curTop = Canvas.GetTop(cardRef);
            double maxHeight = Math.Max(SlotHeight, SlotCount * SlotHeight - curTop);
            double snapped = Math.Round((cardRef.Height + e.VerticalChange) / SlotHeight) * SlotHeight;
            snapped = Math.Max(SlotHeight, Math.Min(maxHeight, snapped));
            cardRef.Height = snapped;
        };
        bottomThumb.DragCompleted += (s, e) =>
        {
            if (cardRef == null || _vm == null) return;
            double curTop = Canvas.GetTop(cardRef);
            int startSlot = Math.Max(0, Math.Min(SlotCount - 1, (int)Math.Round(curTop / SlotHeight)));
            int maxSlots = Math.Max(1, SlotCount - startSlot);
            int slots = Math.Max(1, Math.Min(maxSlots, (int)Math.Round(cardRef.Height / SlotHeight)));
            _vm.ResizeTimedBlock(block.Id, null, slots);
        };

        var grid = new Grid();
        topThumb.VerticalAlignment = VerticalAlignment.Top;
        bottomThumb.VerticalAlignment = VerticalAlignment.Bottom;
        // つまみは題名の上に重ね、30分の予定でも題名が切れないようにする
        grid.Children.Add(content);
        grid.Children.Add(topThumb);
        grid.Children.Add(bottomThumb);

        var card = new Border
        {
            Width = width,
            Height = height,
            Background = GetBlockFill(block.ColorKey),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Cursor = Cursors.SizeAll,
            Child = grid,
        };

        // forward-reference クロージャへの代入: この行より上の DragDelta/DragCompleted が card を参照できる
        cardRef = card;

        card.MouseLeftButtonDown += (s, e) => OnTimedCardMouseDown(card, block, e);
        card.ContextMenu = BuildBlockContextMenu(block);
        card.ToolTip = BuildBlockToolTip(block);
        ToolTipService.SetShowDuration(card, 10000);
        ToolTipService.SetInitialShowDelay(card, 400);
        return card;
    }

    /// <summary>予定の上下の端で長さを変えるつまみ。重ねたときだけ見える。</summary>
    private Thumb CreateResizeThumb()
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var thumb = new Thumb
        {
            Height = 5,
            Cursor = Cursors.SizeNS,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = face },
        };
        thumb.MouseEnter += (_, _) => thumb.Background = GetBrush("AppOverlay0");
        thumb.MouseLeave += (_, _) => thumb.Background = Brushes.Transparent;
        return thumb;
    }

    // ─── カード生成: AllDay ──────────────────────────────────────────

    private Border CreateAllDayCard(ScheduleBlock block, int spanDays,
        bool continuesLeft, bool continuesRight)
    {
        double width = spanDays * _dayColWidth - CardInset * 2;

        var card = new Border
        {
            Width = Math.Max(4, width),
            Height = AllDayLaneHeight - 4,
            Background = GetBlockFill(block.ColorKey),
            CornerRadius = new CornerRadius(
                continuesLeft ? 0 : 4,
                continuesRight ? 0 : 4,
                continuesRight ? 0 : 4,
                continuesLeft ? 0 : 4),
            ClipToBounds = true,
            Cursor = Cursors.SizeAll,
            Child = BuildAllDayContent(block.TitleSnapshot, continuesLeft, continuesRight),
        };

        card.MouseLeftButtonDown += (s, e) => OnAllDayCardMouseDown(card, block, e);
        card.ContextMenu = BuildBlockContextMenu(block);
        card.ToolTip = BuildBlockToolTip(block);
        ToolTipService.SetShowDuration(card, 10000);
        ToolTipService.SetInitialShowDelay(card, 400);
        return card;
    }

    // ─── ツールチップ ────────────────────────────────────────────────

    // ─── Outlook イベント ツールチップ ──────────────────────────────

    private void SetupOutlookTooltips()
    {
        if (_outlookTooltipsInitialized) return;
        _outlookTooltipsInitialized = true;

        var timedTip = new System.Windows.Controls.ToolTip();
        TimeDropCanvas.ToolTip = timedTip;
        ToolTipService.SetShowDuration(TimeDropCanvas, 10000);
        ToolTipService.SetInitialShowDelay(TimeDropCanvas, 400);
        TimeDropCanvas.ToolTipOpening += (_, e) =>
        {
            var pos = Mouse.GetPosition(TimeDropCanvas);
            var ev = FindOutlookTimedEventAt(pos);
            if (ev == null) { e.Handled = true; return; }
            timedTip.Content = BuildOutlookEventToolTipPanel(ev);
        };
        // ToolTip は「同じ要素上に留まる限り一度しか開かない」ため、
        // ホバー対象イベントが切り替わったタイミングで明示的に閉じて再オープンする。
        // IsOpen を false→true と同一ティックで切り替えると再オープンが無視され
        // 前回の内容のまま表示され続けるため、Content を直接更新したうえで
        // 再オープンを 1 ディスパッチサイクル遅延させる。
        TimeDropCanvas.PreviewMouseMove += (_, e) =>
        {
            var ev = FindOutlookTimedEventAt(e.GetPosition(TimeDropCanvas));
            if (ReferenceEquals(ev, _lastTimedTooltipEvent)) return;
            _lastTimedTooltipEvent = ev;
            timedTip.IsOpen = false;
            if (ev == null) return;
            timedTip.Content = BuildOutlookEventToolTipPanel(ev);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(_lastTimedTooltipEvent, ev)) timedTip.IsOpen = true;
            }), System.Windows.Threading.DispatcherPriority.Input);
        };
        TimeDropCanvas.MouseLeave += (_, _) =>
        {
            _lastTimedTooltipEvent = null;
            timedTip.IsOpen = false;
        };

        var allDayTip = new System.Windows.Controls.ToolTip();
        AllDayCanvas.ToolTip = allDayTip;
        ToolTipService.SetShowDuration(AllDayCanvas, 10000);
        ToolTipService.SetInitialShowDelay(AllDayCanvas, 400);
        AllDayCanvas.ToolTipOpening += (_, e) =>
        {
            var pos = Mouse.GetPosition(AllDayCanvas);
            var ev = FindOutlookAllDayEventAt(pos);
            if (ev == null) { e.Handled = true; return; }
            allDayTip.Content = BuildOutlookEventToolTipPanel(ev);
        };
        AllDayCanvas.PreviewMouseMove += (_, e) =>
        {
            var ev = FindOutlookAllDayEventAt(e.GetPosition(AllDayCanvas));
            if (ReferenceEquals(ev, _lastAllDayTooltipEvent)) return;
            _lastAllDayTooltipEvent = ev;
            allDayTip.IsOpen = false;
            if (ev == null) return;
            allDayTip.Content = BuildOutlookEventToolTipPanel(ev);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(_lastAllDayTooltipEvent, ev)) allDayTip.IsOpen = true;
            }), System.Windows.Threading.DispatcherPriority.Input);
        };
        AllDayCanvas.MouseLeave += (_, _) =>
        {
            _lastAllDayTooltipEvent = null;
            allDayTip.IsOpen = false;
        };
    }

    private OutlookEvent? FindOutlookTimedEventAt(Point pos)
    {
        if (_vm == null) return null;
        var weekStart = _vm.WeekStart;

        foreach (var ev in _vm.OutlookEvents.Where(e => !e.IsAllDay))
        {
            var startAt = ev.Start;
            var endAt   = ev.End;
            if (startAt.Date >= weekStart.AddDays(7) || endAt <= weekStart) continue;
            if (startAt < weekStart) startAt = weekStart;
            if (endAt > weekStart.AddDays(7)) endAt = weekStart.AddDays(7);

            int dayIdx = (startAt.Date - weekStart.Date).Days;
            double top    = startAt.TimeOfDay.TotalMinutes / SlotMinutes * SlotHeight;
            double height = Math.Max(SlotHeight, (endAt - startAt).TotalMinutes / SlotMinutes * SlotHeight);
            double left   = TimeColWidth + dayIdx * _dayColWidth + CardInset;
            double width  = _dayColWidth - CardInset * 2;

            if (pos.X >= left && pos.X <= left + width &&
                pos.Y >= top  && pos.Y <= top  + height)
                return ev;
        }
        return null;
    }

    private OutlookEvent? FindOutlookAllDayEventAt(Point pos)
    {
        if (_vm == null) return null;
        var weekStart = _vm.WeekStart;

        int dayIdx = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        if (dayIdx < 0 || dayIdx > 6) return null;
        var cursorDate = weekStart.AddDays(dayIdx);

        return _vm.OutlookEvents
            .Where(e => e.IsAllDay &&
                        e.Start.Date <= cursorDate &&
                        cursorDate < e.End.Date)
            .FirstOrDefault();
    }

    private StackPanel BuildOutlookEventToolTipPanel(OutlookEvent ev)
    {
        var panel = new StackPanel { Margin = new Thickness(0) };

        // カレンダー名
        if (!string.IsNullOrEmpty(ev.CalendarName))
        {
            panel.Children.Add(new TextBlock
            {
                Text = ev.CalendarName,
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
            });
        }

        // 件名
        panel.Children.Add(new TextBlock
        {
            Text = ev.Subject,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("AppText"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 260,
        });

        // 時刻 / 日付
        string rangeText = ev.IsAllDay
            ? ev.Start.Date == ev.End.Date.AddDays(-1)
                ? DayText(ev.Start)
                : $"{DayText(ev.Start)} – {DayText(ev.End.AddDays(-1))}"
            : $"{ev.Start:H:mm} – {ev.End:H:mm}";

        panel.Children.Add(new TextBlock
        {
            Text = rangeText,
            FontSize = 12,
            Foreground = GetBrush("AppSubtext0"),
            Margin = new Thickness(0, 4, 0, 0),
        });

        // 場所
        if (!string.IsNullOrWhiteSpace(ev.Location))
        {
            panel.Children.Add(new TextBlock
            {
                Text = ev.Location,
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 260,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        // リンク済みタスク情報
        if (ev.HasLinkedTask)
        {
            panel.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Height = 1,
                Fill = GetBrush("AppBorderSubtle"),
                Margin = new Thickness(0, 8, 0, 4),
            });
            panel.Children.Add(new TextBlock
            {
                Text = Loc.Format("Str_Schedule_LinkedFormat", ev.LinkedProjectShortName ?? "", ev.LinkedTaskTitle ?? ev.LinkedAsanaGid),
                FontSize = 12,
                Foreground = GetBrush("AppBlue"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 260,
            });
            panel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Str_Schedule_RightClickLogNotes"),
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        return panel;
    }

    private System.Windows.Controls.ContextMenu BuildOutlookEventContextMenu(OutlookEvent ev)
    {
        var menu = new System.Windows.Controls.ContextMenu();

        if (!string.IsNullOrEmpty(ev.LinkedAsanaGid))
        {
            var logItem = new System.Windows.Controls.MenuItem
            {
                Header = Loc.Get("Str_Schedule_LogMeetingNotes"),
                FontWeight = FontWeights.SemiBold,
            };
            logItem.Click += (_, _) => OnLogMeetingNotes?.Invoke(ev);
            menu.Items.Add(logItem);

            var asanaItem = new System.Windows.Controls.MenuItem
            {
                Header = Loc.Get("Str_Schedule_OpenTaskInAsana"),
            };
            asanaItem.Click += (_, _) =>
            {
                var url = $"https://app.asana.com/0/0/{ev.LinkedAsanaGid}";
                OnOpenAsanaUrl?.Invoke(url);
            };
            menu.Items.Add(asanaItem);

            if (ev.LinkedProject != null)
            {
                var editorItem = new System.Windows.Controls.MenuItem
                {
                    Header = Loc.Get("Str_Schedule_OpenProjectInEditor"),
                };
                var capturedProject = ev.LinkedProject;
                var capturedFocus = capturedProject.FocusFile ?? "";
                editorItem.Click += (_, _) => OnOpenInEditorCallback?.Invoke(capturedProject, capturedFocus);
                menu.Items.Add(editorItem);
            }
        }

        return menu;
    }

    private System.Windows.Controls.ToolTip BuildBlockToolTip(ScheduleBlock block)
    {
        var panel = new StackPanel { Margin = new Thickness(0) };

        // プロジェクト名
        if (!string.IsNullOrEmpty(block.ProjectShortName))
        {
            panel.Children.Add(new TextBlock
            {
                Text = block.ProjectShortName,
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
            });
        }

        // タスクタイトル
        panel.Children.Add(new TextBlock
        {
            Text = block.TitleSnapshot,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("AppText"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 260,
        });

        // 時刻 / 日付
        string rangeText = block.Kind == ScheduleBlockKind.Timed
            ? GetTimedBlockTimeText(block)
            : block.StartDate.HasValue && block.EndDate.HasValue
                ? block.StartDate.Value.Date == block.EndDate.Value.Date
                    ? DayText(block.StartDate.Value)
                    : $"{DayText(block.StartDate.Value)} – {DayText(block.EndDate.Value)}"
                : "";

        if (!string.IsNullOrEmpty(rangeText))
        {
            panel.Children.Add(new TextBlock
            {
                Text = rangeText,
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        // メモ
        if (!string.IsNullOrWhiteSpace(block.Note))
        {
            panel.Children.Add(new TextBlock
            {
                Text = block.Note,
                FontSize = 12,
                Foreground = GetBrush("AppSubtext0"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 260,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        return new System.Windows.Controls.ToolTip
        {
            Content = panel,
        };
    }

    // ─── コンテキストメニュー ────────────────────────────────────────

    private ContextMenu BuildBlockContextMenu(ScheduleBlock block)
    {
        var menu = new ContextMenu();

        // ブロックタイトル (無効行として表示)
        var detailItem = new MenuItem { Header = $"[{block.ProjectShortName}] {block.TitleSnapshot}" };
        detailItem.IsEnabled = false;
        menu.Items.Add(detailItem);

        menu.Items.Add(new Separator());

        var unscheduleItem = new MenuItem { Header = Loc.Get("Str_Schedule_Unschedule") };
        unscheduleItem.Click += (_, _) => _vm?.RemoveBlock(block.Id);
        menu.Items.Add(unscheduleItem);

        return menu;
    }

    // ─── Timed ブロック移動 ──────────────────────────────────────────

    private void OnTimedCardMouseDown(Border card, ScheduleBlock block, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            return;
        }
        // ContextMenu は左クリックで開かない
        if (e.ChangedButton != MouseButton.Left) return;

        _movingBlock = block;
        _moveStartPoint = e.GetPosition(TimeBlockCanvas);
        _moveStartCanvasLeft = Canvas.GetLeft(card);
        _moveStartCanvasTop = Canvas.GetTop(card);
        _isMovingAllDay = false;

        if (!card.CaptureMouse())
        {
            _movingBlock = null;
            return;
        }
        card.MouseMove += OnTimedCardMouseMove;
        card.MouseLeftButtonUp += OnTimedCardMouseUp;
        card.LostMouseCapture += OnTimedCardLostMouseCapture;
        e.Handled = true;
    }

    private void OnTimedCardMouseMove(object sender, MouseEventArgs e)
    {
        if (_movingBlock == null || sender is not Border card) return;
        var current = e.GetPosition(TimeBlockCanvas);
        double dx = current.X - _moveStartPoint.X;
        double dy = current.Y - _moveStartPoint.Y;

        double newLeft = _moveStartCanvasLeft + dx;
        double newTop  = _moveStartCanvasTop  + dy;

        // スナップ
        newTop = Math.Round(newTop / SlotHeight) * SlotHeight;
        int dayIdx = (int)Math.Round((newLeft - TimeColWidth) / _dayColWidth);
        dayIdx = Math.Max(0, Math.Min(6, dayIdx));
        newLeft = TimeColWidth + dayIdx * _dayColWidth + CardInset;

        Canvas.SetLeft(card, newLeft);
        Canvas.SetTop(card, Math.Max(0, Math.Min(SlotCount * SlotHeight - card.Height, newTop)));
        e.Handled = true;
    }

    private void OnTimedCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border card) return;
        DetachTimedCardDragHandlers(card);
        card.ReleaseMouseCapture();
        var movingBlock = _movingBlock;
        _movingBlock = null;
        if (movingBlock == null || _vm == null || _dayColWidth <= 0) return;

        double newLeft = Canvas.GetLeft(card);
        double newTop  = Canvas.GetTop(card);
        int dayIdx  = Math.Max(0, Math.Min(6, (int)Math.Round((newLeft - TimeColWidth) / _dayColWidth)));
        int slotIdx = Math.Max(0, Math.Min(SlotCount - 1, (int)Math.Round(newTop / SlotHeight)));

        var newStartAt = _vm.WeekStart.AddDays(dayIdx).AddMinutes(slotIdx * SlotMinutes);
        _vm.MoveTimedBlock(movingBlock.Id, newStartAt);
        e.Handled = true;
    }

    private void OnTimedCardLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is not Border card) return;
        DetachTimedCardDragHandlers(card);
        if (_movingBlock == null || _isMovingAllDay) return;
        _movingBlock = null;
        RenderTimedBlocks();
    }

    private void DetachTimedCardDragHandlers(Border card)
    {
        card.MouseMove -= OnTimedCardMouseMove;
        card.MouseLeftButtonUp -= OnTimedCardMouseUp;
        card.LostMouseCapture -= OnTimedCardLostMouseCapture;
    }

    // ─── AllDay ブロック移動 ─────────────────────────────────────────

    private void OnAllDayCardMouseDown(Border card, ScheduleBlock block, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _movingBlock = block;
        _moveStartPoint = e.GetPosition(AllDayBlockCanvas);
        _moveStartCanvasLeft = Canvas.GetLeft(card);
        _isMovingAllDay = true;

        if (!card.CaptureMouse())
        {
            _movingBlock = null;
            return;
        }
        card.MouseMove += OnAllDayCardMouseMove;
        card.MouseLeftButtonUp += OnAllDayCardMouseUp;
        card.LostMouseCapture += OnAllDayCardLostMouseCapture;
        e.Handled = true;
    }

    private void OnAllDayCardMouseMove(object sender, MouseEventArgs e)
    {
        if (_movingBlock == null || !_isMovingAllDay || sender is not Border card) return;
        var current = e.GetPosition(AllDayBlockCanvas);
        double dx = current.X - _moveStartPoint.X;
        int dayDelta = (int)Math.Round(dx / _dayColWidth);
        double newLeft = _moveStartCanvasLeft + dayDelta * _dayColWidth;
        Canvas.SetLeft(card, newLeft);
        e.Handled = true;
    }

    private void OnAllDayCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border card) return;
        DetachAllDayCardDragHandlers(card);
        card.ReleaseMouseCapture();
        var movingBlock = _movingBlock;
        _movingBlock = null;
        if (movingBlock == null || !_isMovingAllDay) return;

        int delta = 0;
        if (_dayColWidth > 0)
        {
            double newLeft = Canvas.GetLeft(card);
            int origDrawDay = Math.Max(0, Math.Min(6, (int)Math.Round((_moveStartCanvasLeft - TimeColWidth - CardInset) / _dayColWidth)));
            int newDay = Math.Max(0, Math.Min(6, (int)Math.Round((newLeft - TimeColWidth - CardInset) / _dayColWidth)));
            delta = newDay - origDrawDay;
        }
        if (delta != 0)
            _vm?.MoveAllDayBlock(movingBlock.Id, delta);
        else
            DrawAllDayLane(); // 元の位置に戻す
        e.Handled = true;
    }

    private void OnAllDayCardLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is not Border card) return;
        DetachAllDayCardDragHandlers(card);
        if (_movingBlock == null || !_isMovingAllDay) return;
        _movingBlock = null;
        DrawAllDayLane();
    }

    private void DetachAllDayCardDragHandlers(Border card)
    {
        card.MouseMove -= OnAllDayCardMouseMove;
        card.MouseLeftButtonUp -= OnAllDayCardMouseUp;
        card.LostMouseCapture -= OnAllDayCardLostMouseCapture;
    }

    // ─── AllDay 空セル 範囲ドラッグ (横スワイプ → タスク選択) ────────

    private void OnAllDayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var pos = e.GetPosition(AllDayCanvas);
        int dayIdx = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        _allDayDragStartDay = Math.Max(0, Math.Min(6, dayIdx));
        _isDraggingAllDayRange = true;
        AllDayCanvas.CaptureMouse();
        UpdateAllDaySelectionOverlay(_allDayDragStartDay, _allDayDragStartDay);
        e.Handled = true;
    }

    private void OnAllDayMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingAllDayRange) return;
        var pos = e.GetPosition(AllDayCanvas);
        int curDay = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        curDay = Math.Max(0, Math.Min(6, curDay));
        int startDay = Math.Min(_allDayDragStartDay, curDay);
        int endDay   = Math.Max(_allDayDragStartDay, curDay);
        UpdateAllDaySelectionOverlay(startDay, endDay);
        e.Handled = true;
    }

    private void OnAllDayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingAllDayRange) return;
        _isDraggingAllDayRange = false;
        AllDayCanvas.ReleaseMouseCapture();
        AllDaySelectionCanvas.Children.Clear();
        e.Handled = true;
    }

    private void OnAllDayLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingAllDayRange) return;
        _isDraggingAllDayRange = false;
        AllDaySelectionCanvas.Children.Clear();
    }

    private void OnAllDayRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        var pos = e.GetPosition(AllDayCanvas);
        int dayIdx = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        dayIdx = Math.Max(0, Math.Min(6, dayIdx));
        _pendingAllDayStart = _vm.WeekStart.AddDays(dayIdx).Date;
        _pendingAllDayEnd   = _pendingAllDayStart;
        ShowAllDayTaskPickerPopup(e.GetPosition(this));
        e.Handled = true;
    }

    private void UpdateAllDaySelectionOverlay(int startDay, int endDay)
    {
        AllDaySelectionCanvas.Children.Clear();
        double left   = TimeColWidth + startDay * _dayColWidth;
        double width  = (endDay - startDay + 1) * _dayColWidth - 2;
        double height = AllDayBorder.ActualHeight - 2;

        var rect = new Rectangle
        {
            Width  = Math.Max(2, width),
            Height = Math.Max(2, height),
            Fill   = new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x91, 0xFF)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x91, 0xFF)),
            StrokeThickness = 1,
        };
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, 0);
        AllDaySelectionCanvas.Children.Add(rect);
    }

    private void ShowAllDayTaskPickerPopup(Point pos)
    {
        if (_vm == null) return;

        if (_allDayTaskPickerPopup != null) _allDayTaskPickerPopup.IsOpen = false;

        var startLabel = _pendingAllDayStart == _pendingAllDayEnd
            ? DayText(_pendingAllDayStart)
            : $"{DayText(_pendingAllDayStart)} – {DayText(_pendingAllDayEnd)}";

        _allDayTaskPickerPopup = CreateTaskPicker(Loc.Format("Str_Schedule_AddAllDayBlockFormat", startLabel),
            task => _vm.AddAllDayBlock(task, _pendingAllDayStart, _pendingAllDayEnd));
    }

    // ─── DragDrop: 左ペインからのドロップ ───────────────────────────

    private void OnTimeDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("Curia.TaskDragPayload"))
            e.Effects = DragDropEffects.Copy;
        else if (e.Data.GetDataPresent("Curia.BlockMoveDragPayload"))
            e.Effects = DragDropEffects.Move;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTimeDrop(object sender, DragEventArgs e)
    {
        if (_vm == null) return;
        var pos = e.GetPosition(TimeDropCanvas);
        var (dayIdx, slotIdx) = PositionToCell(pos);
        var startAt = _vm.WeekStart.AddDays(dayIdx).AddMinutes(slotIdx * SlotMinutes);

        if (e.Data.GetData("Curia.TaskDragPayload") is TaskDragPayload payload)
        {
            _vm.AddTimedBlock(payload.Task, startAt, durationSlots: 2);
        }
        e.Handled = true;
    }

    private void OnAllDayDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("Curia.TaskDragPayload"))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnAllDayDrop(object sender, DragEventArgs e)
    {
        if (_vm == null) return;
        var pos = e.GetPosition(AllDayCanvas);
        int dayIdx = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        dayIdx = Math.Max(0, Math.Min(6, dayIdx));
        var date = _vm.WeekStart.AddDays(dayIdx).Date;

        if (e.Data.GetData("Curia.TaskDragPayload") is TaskDragPayload payload)
        {
            _vm.AddAllDayBlock(payload.Task, date, date);
        }
        e.Handled = true;
    }

    // ─── 時刻グリッド 時間範囲ドラッグ ──────────────────────────────

    private void OnTimeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var pos = e.GetPosition(TimeDropCanvas);
        (_dragStartDay, _dragStartSlot) = PositionToCell(pos);
        _isDraggingTimeRange = true;
        _selectionRect = null;
        TimeDropCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnTimeMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingTimeRange) return;
        var pos = e.GetPosition(TimeDropCanvas);
        var (curDay, curSlot) = PositionToCell(pos);

        // 同じ列のみ縦ドラッグ
        if (curDay != _dragStartDay)
        {
            TimeSelectionCanvas.Children.Clear();
            return;
        }

        int startSlot = Math.Min(_dragStartSlot, curSlot);
        int endSlot   = Math.Max(_dragStartSlot, curSlot) + 1;

        TimeSelectionCanvas.Children.Clear();
        _selectionRect = new Rectangle
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x91, 0xFF)),
            Stroke = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x91, 0xFF)),
            StrokeThickness = 1,
            Width = Math.Max(0, _dayColWidth - 2),
            Height = (endSlot - startSlot) * SlotHeight,
        };
        Canvas.SetLeft(_selectionRect, TimeColWidth + curDay * _dayColWidth);
        Canvas.SetTop(_selectionRect, startSlot * SlotHeight);
        TimeSelectionCanvas.Children.Add(_selectionRect);
        e.Handled = true;
    }

    private void OnTimeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingTimeRange) return;
        _isDraggingTimeRange = false;
        TimeDropCanvas.ReleaseMouseCapture();
        TimeSelectionCanvas.Children.Clear();
        e.Handled = true;
    }

    private void OnTimeLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingTimeRange) return;
        _isDraggingTimeRange = false;
        TimeSelectionCanvas.Children.Clear();
    }

    private void OnTimeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        var pos = e.GetPosition(TimeDropCanvas);
        var (dayIdx, slotIdx) = PositionToCell(pos);
        _pendingTimedStart = _vm.WeekStart.AddDays(dayIdx).AddMinutes(slotIdx * SlotMinutes);
        _pendingTimedSlots = 2; // デフォルト 1 時間
        ShowTaskPickerPopup(e.GetPosition(this));
        e.Handled = true;
    }

    // ─── タスク選択ポップアップ ──────────────────────────────────────

    private void ShowTaskPickerPopup(Point screenPos)
    {
        if (_vm == null) return;

        if (_taskPickerPopup != null) _taskPickerPopup.IsOpen = false;

        var end = _pendingTimedStart.AddMinutes(_pendingTimedSlots * SlotMinutes);
        _taskPickerPopup = CreateTaskPicker(Loc.Format("Str_Schedule_AssignTaskFormat", $"{_pendingTimedStart:H:mm}", $"{end:H:mm}"),
            task => _vm.AddTimedBlock(task, _pendingTimedStart, _pendingTimedSlots));
    }

    /// <summary>プロジェクトごとにタスクを並べ、ダブルクリックで選ぶ小さな一覧を開く。</summary>
    private Popup CreateTaskPicker(string title, Action<TodayQueueTask> onPick)
    {
        var listBox = new ListBox
        {
            MaxHeight = 320,
            ItemContainerStyle = (Style)FindResource("PickRow"),
        };
        listBox.SetResourceReference(StyleProperty, "PickList");

        var scheduledIdentities = _vm!.TimedBlocks
            .Select(b => b.TaskIdentity)
            .Concat(_vm.AllDayBlocks.Select(b => b.TaskIdentity))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var group in _vm.AllTaskGroups)
        {
            listBox.Items.Add(new ListBoxItem
            {
                IsEnabled = false,
                Height = 32,
                Content = new TextBlock
                {
                    Text = group.ProjectShortName,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = GetBrush("AppSubtext0"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            });
            foreach (var task in group.Tasks)
            {
                var isScheduled = scheduledIdentities.Contains(WeeklyScheduleViewModel.BuildIdentity(task));
                listBox.Items.Add(new ListBoxItem
                {
                    Tag = task,
                    Height = 32,
                    ToolTip = task.DisplayMainTitle,
                    Content = new TextBlock
                    {
                        Text = isScheduled
                            ? $"{task.DisplayMainTitle} {Loc.Get("Str_Schedule_ScheduledSuffix")}"
                            : task.DisplayMainTitle,
                        FontSize = 14,
                        Foreground = GetBrush(isScheduled ? "AppSubtext0" : "AppText"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                });
            }
        }

        var popup = new Popup
        {
            StaysOpen = false,
            AllowsTransparency = true,
            Placement = PlacementMode.MousePoint,
        };
        listBox.MouseDoubleClick += (_, _) =>
        {
            if (listBox.SelectedItem is ListBoxItem { Tag: TodayQueueTask task })
            {
                onPick(task);
                popup.IsOpen = false;
            }
        };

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
                        FontWeight = FontWeights.SemiBold,
                        Foreground = GetBrush("AppText"),
                        Margin = new Thickness(8, 4, 8, 0),
                    },
                    new TextBlock
                    {
                        Text = Loc.Get("Str_Schedule_DoubleClickTaskHint"),
                        FontSize = 12,
                        Foreground = GetBrush("AppSubtext0"),
                        Margin = new Thickness(8, 4, 8, 8),
                    },
                    listBox,
                }
            },
        };
        TextElement.SetFontFamily(card, FontFamily);
        popup.Child = card;
        popup.IsOpen = true;
        return popup;
    }

    // ─── ユーティリティ ──────────────────────────────────────────────

    private (int day, int slot) PositionToCell(Point pos)
    {
        int dayIdx = (int)Math.Floor((pos.X - TimeColWidth) / _dayColWidth);
        int slotIdx = (int)Math.Floor(pos.Y / SlotHeight);
        return (
            Math.Max(0, Math.Min(6, dayIdx)),
            Math.Max(0, Math.Min(SlotCount - 1, slotIdx)));
    }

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

    private static Color GetBlockColor(string? colorKey)
    {
        if (colorKey != null && ColorMap.TryGetValue(colorKey, out var c)) return c;
        return ColorMap["blue"];
    }

    /// <summary>予定の面。その色を24%、カードの面 (AppSurface0) に重ねた不透明な色。</summary>
    private Brush GetBlockFill(string? colorKey)
    {
        const double Amount = 0.24;
        var c = GetBlockColor(colorKey);
        var under = GetBrush("AppSurface0") is SolidColorBrush s ? s.Color : Color.FromRgb(0x1C, 0x1C, 0x1E);
        byte Mix(byte over, byte below) => (byte)Math.Round(over * Amount + below * (1 - Amount));
        return new SolidColorBrush(Color.FromRgb(Mix(c.R, under.R), Mix(c.G, under.G), Mix(c.B, under.B)));
    }

    private Brush GetBrush(string key)
    {
        return TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    // AllDay レーン割り当て: greedy アルゴリズム。spec §7-1 参照。
    private static int AssignAllDayLanes(List<ScheduleBlock> blocks)
    {
        _laneIndexMap.Clear();
        var lanes = new List<DateTime>();

        foreach (var b in blocks.Where(x => x.StartDate.HasValue && x.EndDate.HasValue).OrderBy(x => x.StartDate))
        {
            int placed = -1;
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] <= b.StartDate!.Value.Date)
                {
                    placed = i;
                    break;
                }
            }
            if (placed < 0) { placed = lanes.Count; lanes.Add(DateTime.MinValue); }
            lanes[placed] = b.EndDate!.Value.Date.AddDays(1);
            _laneIndexMap[b.Id] = placed;
        }
        return lanes.Count;
    }

    // block.Id → lane index マップ (AllDay 描画のため)
    private static readonly Dictionary<string, int> _laneIndexMap = [];

    private static int GetLaneIndex(ScheduleBlock block)
        => _laneIndexMap.TryGetValue(block.Id, out var idx) ? idx : 0;

    // Outlook 終日イベントのレーン割り当て
    private static readonly Dictionary<string, int> _outlookLaneIndexMap = [];

    private static int AssignOutlookAllDayLanes(List<OutlookEvent> events)
    {
        _outlookLaneIndexMap.Clear();
        var lanes = new List<DateTime>();

        foreach (var ev in events.OrderBy(x => x.Start))
        {
            var startDate = ev.Start.Date;
            var endDate   = ev.IsAllDay ? ev.End.AddDays(-1).Date : ev.End.Date;

            int placed = -1;
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] <= startDate)
                {
                    placed = i;
                    break;
                }
            }
            if (placed < 0) { placed = lanes.Count; lanes.Add(DateTime.MinValue); }
            lanes[placed] = endDate.AddDays(1);
            _outlookLaneIndexMap[ev.EntryId] = placed;
        }
        return lanes.Count;
    }

    private static int GetOutlookAllDayLane(OutlookEvent ev)
        => _outlookLaneIndexMap.TryGetValue(ev.EntryId, out var idx) ? idx : 0;
}

/// <summary>左ペインのタスク項目をドラッグする際のペイロード。</summary>
public record TaskDragPayload(TodayQueueTask Task);
