using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Curia.Helpers;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Curia.Mac.Views.Controls;

/// <summary>小窓の本文を C# で組むときの部品。Windows 版の DialogParts と同じ API。</summary>
public static class DialogParts
{
    public static readonly FontFamily Mono = new("JetBrains Mono, SF Mono, Menlo, Cascadia Mono, Consolas, monospace");

    public static T Styled<T>(T element, string styleKey) where T : StyledElement
    {
        element.Classes.Add(styleKey);
        return element;
    }

    public static T Named<T>(T element, string name) where T : StyledElement
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    // 色はテーマのリソースに結び付ける
    private static void Paint(Control target, AvaloniaProperty property, string colorKey)
        => target[!property] = target.GetResourceObservable(colorKey).ToBinding();

    // ===== 文字とアイコン =====

    public static TextBlock Text(string text, string colorKey = "AppText")
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Paint(block, TextBlock.ForegroundProperty, colorKey);
        return block;
    }

    public static TextBlock Heading(string text)
    {
        var block = Text(text);
        block.FontWeight = FontWeight.SemiBold;
        return block;
    }

    /// <summary>12 の補足。</summary>
    public static TextBlock Caption(string text, string colorKey = "AppSubtext0")
    {
        var block = Text(text, colorKey);
        block.FontSize = 12;
        block.LineHeight = 16;
        return block;
    }

    public static SymbolIcon Icon(Symbol symbol, double size = 20, string colorKey = "AppSubtext0")
    {
        var icon = new SymbolIcon { Symbol = symbol, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        Paint(icon, SymbolIcon.ForegroundProperty, colorKey);
        return icon;
    }

    /// <summary>AI が作った内容の印。作った範囲の先頭に置く。</summary>
    public static StackPanel AiLabel(string? text = null)
    {
        var icon = Icon(Symbol.Sparkle, 16);
        icon.Margin = new Thickness(0, 0, 4, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, Caption(text ?? Loc.Get("Str_Common_AiGenerated")) } };
    }

    public static Border Badge(string text, string styleKey = "Badge") => Styled(new Border
    {
        VerticalAlignment = VerticalAlignment.Center,
        Child = Styled(new TextBlock { Text = text }, "BadgeText"),
    }, styleKey);

    // ===== ボタン =====

    public static Button Button(string label, string styleKey = "SecondaryButton")
        => Styled(new Button { Content = label, VerticalAlignment = VerticalAlignment.Center }, styleKey);

    /// <summary>アイコンだけのボタン。名前はツールチップと読み上げに使う。</summary>
    public static Button IconButton(Symbol symbol, string name)
    {
        var button = new Avalonia.Controls.Button
        {
            Content = new SymbolIcon { Symbol = symbol, FontSize = 20 },
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, name);
        return Named(Styled(button, "IconButton"), name);
    }

    public static void Press(Button button)
    {
        if (button.IsEffectivelyEnabled) button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }

    /// <summary>複数行の欄で、Ctrl+Enter (Mac は Cmd+Enter) を実行のボタンに結び付ける。</summary>
    public static void PressOnCtrlEnter(Control scope, Button button)
        => scope.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
            e.Handled = true;
            Press(button);
        }, RoutingStrategies.Tunnel);

    // ===== 入力 =====

    public static TextBox Input(string text = "") => Styled(new TextBox { Text = text }, "InputTextBox");

    public static TextBox TextArea(double height, string text = "", bool mono = false)
    {
        var box = Styled(new TextBox
        {
            Text = text, Height = height, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
        }, "InputTextBox");
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        if (mono) box.FontFamily = Mono;
        return box;
    }

    /// <summary>空のときだけ見える例を、欄の中に重ねる。</summary>
    public static Grid WithExample(TextBox box, TextBlock example)
    {
        example.IsHitTestVisible = false;
        example[!TextBlock.FontSizeProperty] = box[!TemplatedControl.FontSizeProperty];
        example[!TextBlock.FontFamilyProperty] = box[!TemplatedControl.FontFamilyProperty];
        Paint(example, TextBlock.ForegroundProperty, "AppSubtext0");

        // 欄の内側の余白はテーマが決めるので、変わるたびに合わせる
        void Update()
        {
            var padding = box.Padding;
            var border = box.BorderThickness;
            example.Margin = new Thickness(padding.Left + border.Left, padding.Top + border.Top,
                padding.Right + border.Right, padding.Bottom + border.Bottom);
            example.VerticalAlignment = box.VerticalContentAlignment;
            example.IsVisible = string.IsNullOrEmpty(box.Text);
        }
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty || e.Property == TemplatedControl.PaddingProperty
                || e.Property == TemplatedControl.BorderThicknessProperty
                || e.Property == TextBox.VerticalContentAlignmentProperty) Update();
        };
        Update();
        return new Grid { Children = { box, example } };
    }

    /// <summary>等幅の読み取り専用。選んでコピーできる。</summary>
    public static TextBox ReadOnlyText(string text, bool wrap)
    {
        var box = Styled(new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, FontFamily = Mono,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = VerticalAlignment.Top,
        }, "ReadOnlyTextBox");
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(box, wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        return box;
    }

    public static ComboBox Combo(params object[] items)
    {
        // WPF と同じく、置いた場所の幅いっぱいに広げる
        var combo = Styled(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }, "InputComboBox");
        foreach (var item in items) combo.Items.Add(item);
        if (items.Length > 0) combo.SelectedIndex = 0;
        return combo;
    }

    /// <remarks>ファイル名の「_」がアクセスキーの印として消えないよう、TextBlock で渡す。</remarks>
    public static CheckBox Check(string label, bool isChecked = false)
        => Named(Styled(new CheckBox
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            IsChecked = isChecked,
        }, "InputCheckBox"), label);

    /// <summary>2〜5 個から 1 つを選ぶ切り替え。</summary>
    public static Border Segments(string name, IReadOnlyList<string> labels, Action<int> onSelect, int selected = 0)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var item = Styled(new ToggleButton { Content = labels[i], IsChecked = i == selected }, "SegmentItem");
            item.Click += (_, _) =>
            {
                foreach (var other in row.Children.OfType<ToggleButton>()) other.IsChecked = other == item;
                onSelect(index);
            };
            row.Children.Add(item);
        }
        return Named(Styled(new Border { Child = row }, "SegmentTrack"), name);
    }

    // ===== 並べ方 =====

    /// <summary>横に並べる。部品どうしは 8。</summary>
    public static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (row.Children.Count > 0)
                child.Margin = new Thickness(8, child.Margin.Top, child.Margin.Right, child.Margin.Bottom);
            row.Children.Add(child);
        }
        return row;
    }

    /// <summary>右の部品を先に置き、残りの幅を main に渡す。</summary>
    public static DockPanel WithTrailing(Control main, Control trailing)
    {
        DockPanel.SetDock(trailing, Dock.Right);
        trailing.Margin = new Thickness(8, 0, 0, 0);
        return new DockPanel { Children = { trailing, main } };
    }

    /// <summary>短い 2 つの欄を同じ幅で並べる。</summary>
    public static Grid Columns(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>回る表示と文。待っている間に出す。</summary>
    public static DockPanel Busy(TextBlock message)
    {
        var ring = Spinner();
        ring.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(ring, Dock.Left);
        return new DockPanel { Children = { ring, message } };
    }

    // Avalonia には ProgressRing がないので、弧を回す
    private static Arc Spinner()
    {
        var arc = new Arc
        {
            Width = 20, Height = 20, StrokeThickness = 2.5, SweepAngle = 270,
            StrokeLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
        };
        Paint(arc, Shape.StrokeProperty, "AppBlue");
        arc.Styles.Add(new Style(s => s.OfType<Arc>())
        {
            Animations =
            {
                new Animation
                {
                    Duration = TimeSpan.FromSeconds(1),
                    IterationCount = IterationCount.Infinite,
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RotateTransform.AngleProperty, 0d) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, 360d) } },
                    },
                },
            },
        });
        return arc;
    }

    /// <summary>小窓の中の一段沈んだ面。一覧や長い文を入れる。</summary>
    public static Border Panel(Control child, double padding = 12)
    {
        var panel = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(padding), Child = child };
        Paint(panel, Border.BackgroundProperty, "AppSurface0");
        return panel;
    }

    public static Border Divider()
    {
        var line = new Border { Height = 1 };
        Paint(line, Border.BackgroundProperty, "AppBorderSubtle");
        return line;
    }

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        Focusable = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>選ぶ一覧。選択は面の色とチェックで示す。</summary>
    public static ListBox PickList(string name, double maxHeight = 248)
    {
        var list = new ListBox { MaxHeight = maxHeight };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        return Named(Styled(list, "PickList"), name);
    }

    public static ListBoxItem PickItem(string text, object? tag = null)
    {
        var item = new ListBoxItem
        {
            Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            Tag = tag,
        };
        ToolTip.SetTip(item, text);
        return Named(item, text);
    }

    /// <summary>一覧の行の 2 度押しと Enter で決める。</summary>
    public static void PickOnDoubleClick(ListBox list, Action pick)
    {
        // 行の外 (スクロールバーなど) では決めない
        static bool OnRow(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null;

        list.DoubleTapped += (_, e) =>
        {
            if (OnRow(e.Source)) pick();
        };
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !OnRow(e.Source)) return;
            e.Handled = true;
            pick();
        }, RoutingStrategies.Tunnel);
    }

    public static void FocusSelected(ListBox list)
    {
        if (list.SelectedItem is not { } item) return;
        list.ScrollIntoView(item);
        list.UpdateLayout();
        list.ContainerFromItem(item)?.Focus();
    }

    /// <summary>AI の結果の 1 行。先頭の印、題と対象、理由、右に Open。</summary>
    public static Grid ResultRow(Control lead, string title, string target, string reason,
        IBrush text, IBrush subtext, Action open)
    {
        TextBlock Line() => new() { FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap };

        var heading = Line();
        heading.FontWeight = FontWeight.SemiBold;
        heading.Foreground = text;
        heading.Inlines!.Add(new Run(title));
        if (target.Length > 0)
            heading.Inlines.Add(new Run($" · {target}") { FontWeight = FontWeight.Normal, Foreground = subtext });
        var body = new StackPanel { Children = { heading } };
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var detail = Line();
            detail.Text = reason;
            detail.Foreground = subtext;
            body.Children.Add(detail);
        }

        var openButton = Named(Button(Loc.Get("Str_Common_Open")), Loc.Format("Str_Common_OpenNamedFormat", title));
        openButton.Click += (_, _) => open();
        openButton.VerticalAlignment = VerticalAlignment.Top;
        openButton.Margin = new Thickness(16, 0, 0, 0);
        lead.VerticalAlignment = VerticalAlignment.Top;

        var row = new Grid { Margin = new Thickness(0, 12, 0, 12), ColumnDefinitions = new ColumnDefinitions("28,*,Auto") };
        Grid.SetColumn(body, 1);
        Grid.SetColumn(openButton, 2);
        row.Children.Add(lead);
        row.Children.Add(body);
        row.Children.Add(openButton);
        return row;
    }

    /// <summary>クリップボードに入れ、ボタンの文字で伝える。</summary>
    public static void CopyOnClick(Button button, Func<string> text)
        => button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(button)?.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(text());
            button.Content = Loc.Get("Str_Common_Copied");
        };

    public static string JoinDebugLog(params (string Title, string? Text)[] sections)
        => string.Join(Environment.NewLine + Environment.NewLine,
            sections.Select(s => $"=== {s.Title} ==={Environment.NewLine}{s.Text}"));
}

/// <summary>
/// 期限の欄の中身。日付、時刻の有無、早押し、時と分を 1 つにまとめる。
/// </summary>
public sealed class DueDateInput
{
    private readonly CalendarDatePicker _picker =
        DialogParts.Styled(new CalendarDatePicker { Width = 160 }, "InputDatePicker");
    private readonly CheckBox _setTime = DialogParts.Check(Loc.Get("Str_Common_SetTime"));
    private readonly ComboBox _hour =
        DialogParts.Named(DialogParts.Combo([.. Enumerable.Range(0, 24).Select(h => h.ToString("00"))]), Loc.Get("Str_Common_Hour"));
    private readonly ComboBox _minute =
        DialogParts.Named(DialogParts.Combo("00", "15", "30", "45"), Loc.Get("Str_Common_Minute"));

    public DialogField Field { get; }

    /// <param name="hasShortcuts">Today、Tomorrow、This Friday のボタンを出すか。</param>
    public DueDateInput(string? label = null, DateTime? initial = null, bool initialHasTime = false,
        bool hasShortcuts = true)
    {
        label ??= Loc.Get("Str_Common_DueDate");
        _setTime.Margin = new Thickness(16, 0, 0, 0);
        _hour.Width = _minute.Width = 80;
        _hour.SelectedIndex = 9; // 既定は 09:00

        var colon = DialogParts.Text(":");
        colon.Margin = new Thickness(4, 0, 4, 0);
        var timeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0),
            Children = { _hour, colon, _minute },
        };

        var rows = new List<Control>
        {
            new StackPanel { Orientation = Orientation.Horizontal, Children = { _picker, _setTime } },
        };
        if (hasShortcuts)
        {
            var shortcuts = DialogParts.Row(
                Shortcut(Loc.Get("Str_Common_Today"), () => DateTime.Today),
                Shortcut(Loc.Get("Str_Common_Tomorrow"), () => DateTime.Today.AddDays(1)),
                Shortcut(Loc.Get("Str_Common_ThisFriday"), () => DateTime.Today.AddDays((DayOfWeek.Friday - DateTime.Today.DayOfWeek + 7) % 7)));
            shortcuts.Margin = new Thickness(0, 8, 0, 0);
            rows.Add(shortcuts);
        }
        rows.Add(timeRow);
        Field = new DialogField(label, _picker, [.. rows]);

        _picker.SelectedDate = initial?.Date;
        if (initialHasTime && initial is { } at)
        {
            // 選べる分は 15 分きざみ。元の時刻に近いものを選ぶ
            _hour.SelectedIndex = at.Hour;
            _minute.SelectedIndex = Math.Min((int)Math.Round(at.Minute / 15.0), 3);
            _setTime.IsChecked = true;
        }

        void UpdateTimeRow() => timeRow.IsVisible = _setTime.IsChecked == true;
        UpdateTimeRow();
        _setTime.IsCheckedChanged += (_, _) => { UpdateTimeRow(); Field.ClearError(); Changed?.Invoke(); };
        _picker.SelectedDateChanged += (_, _) => { Field.ClearError(); Changed?.Invoke(); };
        _hour.SelectionChanged += (_, _) => Changed?.Invoke();
        _minute.SelectionChanged += (_, _) => Changed?.Invoke();
    }

    public event Action? Changed;

    public DateTime? Date
    {
        get => _picker.SelectedDate;
        set => _picker.SelectedDate = value;
    }

    public bool HasTime => _setTime.IsChecked == true;

    public string Time => HasTime ? $"{_hour.SelectedItem}:{_minute.SelectedItem}" : "";

    public void ClearTime() => _setTime.IsChecked = false;

    /// <summary>時刻だけで日付がないとき、欄の下に出して false を返す。</summary>
    public bool Validate()
    {
        if (!HasTime || Date != null) return true;
        Field.ShowError(Loc.Get("Str_Common_SelectDueDateFirst"));
        return false;
    }

    /// <summary>Asana に渡す形。時刻があるときは dueAt だけ、ないときは dueOn だけが入る。</summary>
    public (string DueOn, string DueAt) ToAsana()
    {
        if (Date is not { } date) return ("", "");
        if (!HasTime) return (date.ToString("yyyy-MM-dd"), "");
        var at = new DateTimeOffset(date.Year, date.Month, date.Day,
            _hour.SelectedIndex, _minute.SelectedIndex * 15, 0, DateTimeOffset.Now.Offset);
        return ("", at.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"));
    }

    private Button Shortcut(string label, Func<DateTime> date)
    {
        var button = DialogParts.Button(label);
        button.Click += (_, _) => _picker.SelectedDate = date();
        return button;
    }
}
