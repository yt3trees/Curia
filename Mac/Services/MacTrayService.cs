using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.Mac.Services;

/// <summary>
/// メニューバーのアイコンと通知。macOS ではアイコンを押すとメニューが開くだけで、
/// クリックのイベントは来ないので、画面の表示はメニューの「表示」から行う。
/// </summary>
public sealed class MacTrayService : ITrayService, IDisposable
{
    private static readonly Uri AppIconUri = new("avares://Curia.Mac/Assets/app.ico");

    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _captureItem;
    private NativeMenuItem? _proposalsItem;
    private NativeMenuItem? _hotkeyItem;
    private NativeMenuItem? _exitItem;
    private string _hotkeyDisplayText = "";
    private int _badgeCount;
    private volatile bool _disposed;

    public object? AppIcon { get; } = new Bitmap(AssetLoader.Open(AppIconUri));
    public Action? OnActivated { get; set; }
    public Action? OnCaptureActivated { get; set; }
    public Action? OnProposalsActivated { get; set; }
    public Action? OnExitRequested { get; set; }

    public MacTrayService()
    {
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) =>
        {
            if (Dispatcher.UIThread.CheckAccess()) RefreshTexts();
            else Dispatcher.UIThread.Post(RefreshTexts);
        });
    }

    public void Initialize()
    {
        if (_disposed || _trayIcon != null || Application.Current is not { } app) return;

        _showItem = MenuItem(() => OnActivated?.Invoke());
        _captureItem = MenuItem(() => OnCaptureActivated?.Invoke());
        _proposalsItem = MenuItem(() => OnProposalsActivated?.Invoke());
        _hotkeyItem = new NativeMenuItem { IsEnabled = false };
        _exitItem = MenuItem(() => OnExitRequested?.Invoke());

        _trayIcon = new TrayIcon
        {
            Menu = new NativeMenu
            {
                _showItem,
                _captureItem,
                _proposalsItem,
                new NativeMenuItemSeparator(),
                _hotkeyItem,
                new NativeMenuItemSeparator(),
                _exitItem,
            },
        };
        if (OperatingSystem.IsMacOS())
        {
            // テンプレート画像は形だけが使われ、色はメニューバーの明暗に合わせて macOS が決める
            _trayIcon.Icon = CreateTemplateIcon();
            MacOSProperties.SetIsTemplateIcon(_trayIcon, true);
        }
        else
        {
            using var stream = AssetLoader.Open(AppIconUri);
            _trayIcon.Icon = new WindowIcon(stream);
            _trayIcon.Clicked += (_, _) => OnActivated?.Invoke();
        }
        RefreshTexts();
        TrayIcon.SetIcons(app, [_trayIcon]);
    }

    /// <summary>Proposal Inbox の保留件数。UI スレッドから呼ぶ。</summary>
    public void UpdateBadge(int count)
    {
        _badgeCount = Math.Max(0, count);
        RefreshTexts();
    }

    public void UpdateHotkeyDisplay(string text)
    {
        _hotkeyDisplayText = text;
        RefreshTexts();
    }

    /// <summary>macOS の通知を出す。どのスレッドから呼んでもよい。表示時間は OS が決めるので timeoutMs は使わない。</summary>
    public void ShowBalloonTip(string title, string text, int timeoutMs = 3000)
    {
        if (_disposed || !OperatingSystem.IsMacOS()) return;
        try
        {
            // 本文と件名はスクリプトに埋め込まず、引数として渡す
            var psi = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
            foreach (var arg in new[]
                     {
                         "-e", "on run argv",
                         "-e", "display notification (item 1 of argv) with title (item 2 of argv)",
                         "-e", "end run",
                         "--", text, title,
                     })
                psi.ArgumentList.Add(arg);
            using var _ = Process.Start(psi);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MacTrayService] notification failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        WeakReferenceMessenger.Default.Unregister<LanguageChangedMessage>(this);
        if (_trayIcon == null) return;
        if (Application.Current is { } app) TrayIcon.GetIcons(app)?.Remove(_trayIcon);
        _trayIcon.Dispose();
        _trayIcon = null;
    }

    private static NativeMenuItem MenuItem(Action onClick)
    {
        var item = new NativeMenuItem();
        item.Click += (_, _) => onClick();
        return item;
    }

    private void RefreshTexts()
    {
        if (_disposed || _trayIcon == null) return;
        _showItem!.Header = Loc.Get("Str_Tray_Show");
        _captureItem!.Header = Loc.Get("Str_Tray_QuickCapture");
        _proposalsItem!.Header = Loc.Format("Str_Tray_ProposalsFormat", _badgeCount);
        _proposalsItem.IsEnabled = _badgeCount > 0;
        _hotkeyItem!.Header = Loc.Format("Str_Tray_HotkeyFormat",
            string.IsNullOrEmpty(_hotkeyDisplayText) ? Loc.Get("Str_Tray_HotkeyNone") : _hotkeyDisplayText);
        _exitItem!.Header = Loc.Get("Str_Tray_Exit");
        _trayIcon.ToolTipText = _badgeCount > 0
            ? Loc.Format("Str_Tray_TooltipPendingFormat", _badgeCount)
            : Loc.Get("Str_Tray_Tooltip");
    }

    /// <summary>メニューバー用の黒一色のひし形。</summary>
    private static WindowIcon CreateTemplateIcon()
    {
        const int size = 36;
        const double center = size / 2.0;
        const double radius = center - 3;

        var diamond = new StreamGeometry();
        using (var g = diamond.Open())
        {
            g.BeginFigure(new Point(center, center - radius), isFilled: true);
            g.LineTo(new Point(center + radius, center));
            g.LineTo(new Point(center, center + radius));
            g.LineTo(new Point(center - radius, center));
            g.EndFigure(isClosed: true);
        }

        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using (var context = bitmap.CreateDrawingContext())
            context.DrawGeometry(Brushes.Black, null, diamond);

        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        stream.Position = 0;
        return new WindowIcon(stream);
    }
}
