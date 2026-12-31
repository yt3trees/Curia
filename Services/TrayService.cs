// TrayService は System.Windows.Forms.NotifyIcon を使用します。
// .csproj に <UseWindowsForms>true</UseWindowsForms> が必要です。
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using WinForms = System.Windows.Forms;

namespace Curia.Services;

public class TrayService : ITrayService, IDisposable
{
    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ToolStripMenuItem? _showMenuItem;
    private WinForms.ToolStripMenuItem? _quickCaptureMenuItem;
    private WinForms.ToolStripMenuItem? _hotkeyMenuItem;
    private WinForms.ToolStripMenuItem? _proposalsMenuItem;
    private WinForms.ToolStripMenuItem? _updatesMenuItem;
    private WinForms.ToolStripMenuItem? _exitMenuItem;
    private string _hotkeyDisplayText = "";
    private Icon? _currentIcon;
    private IntPtr _currentIconHandle;
    private int _badgeCount;
    private volatile bool _disposed;

    public TrayService()
    {
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => RefreshLocalizedTexts());
    }

    public Action? OnActivated { get; set; }
    public Action? OnCaptureActivated { get; set; }
    public Action? OnProposalsActivated { get; set; }
    public Action? OnUpdatesActivated { get; set; }
    public Action? OnExitRequested { get; set; }

    public BitmapSource? DiamondBitmapSource { get; private set; }
    object? ITrayService.AppIcon => DiamondBitmapSource;

    public void Initialize(Window window)
    {
        DiamondBitmapSource = CreateDiamondBitmapSource();
        SwapIcon(CreateTrayIcon(badgeCount: 0));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _currentIcon,
            Text = Loc.Get("Str_Tray_Tooltip"),
            Visible = true,
        };

        var contextMenu = new WinForms.ContextMenuStrip();

        _showMenuItem = new WinForms.ToolStripMenuItem(Loc.Get("Str_Tray_Show"));
        _showMenuItem.Click += (_, _) => OnActivated?.Invoke();
        contextMenu.Items.Add(_showMenuItem);

        _quickCaptureMenuItem = new WinForms.ToolStripMenuItem(Loc.Get("Str_Tray_QuickCapture"));
        _quickCaptureMenuItem.Click += (_, _) => OnCaptureActivated?.Invoke();
        contextMenu.Items.Add(_quickCaptureMenuItem);

        _proposalsMenuItem = new WinForms.ToolStripMenuItem(Loc.Format("Str_Tray_ProposalsFormat", 0)) { Enabled = false };
        _proposalsMenuItem.Click += (_, _) => OnProposalsActivated?.Invoke();
        contextMenu.Items.Add(_proposalsMenuItem);

        contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        _hotkeyMenuItem = new WinForms.ToolStripMenuItem(
            Loc.Format("Str_Tray_HotkeyFormat", Loc.Get("Str_Tray_HotkeyNone"))) { Enabled = false };
        contextMenu.Items.Add(_hotkeyMenuItem);

        _updatesMenuItem = new WinForms.ToolStripMenuItem(Loc.Get("Str_Tray_Updates")) { Visible = false };
        _updatesMenuItem.Click += (_, _) => OnUpdatesActivated?.Invoke();
        contextMenu.Items.Add(_updatesMenuItem);

        contextMenu.Items.Add(new WinForms.ToolStripSeparator());

        _exitMenuItem = new WinForms.ToolStripMenuItem(Loc.Get("Str_Tray_Exit"));
        _exitMenuItem.Click += (_, _) =>
        {
            if (OnExitRequested != null)
                OnExitRequested.Invoke();
            else
            {
                Dispose();
                System.Windows.Application.Current.Shutdown();
            }
        };
        contextMenu.Items.Add(_exitMenuItem);

        _notifyIcon.ContextMenuStrip = contextMenu;
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                OnActivated?.Invoke();
        };
    }

    public void UpdateHotkeyDisplay(string hotkeyText)
    {
        _hotkeyDisplayText = hotkeyText;
        if (_hotkeyMenuItem != null)
        {
            var display = string.IsNullOrEmpty(hotkeyText) ? Loc.Get("Str_Tray_HotkeyNone") : hotkeyText;
            _hotkeyMenuItem.Text = Loc.Format("Str_Tray_HotkeyFormat", display);
        }
    }

    private void RefreshLocalizedTexts()
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(RefreshLocalizedTexts);
            return;
        }
        if (_disposed || _notifyIcon == null) return;

        if (_showMenuItem != null) _showMenuItem.Text = Loc.Get("Str_Tray_Show");
        if (_quickCaptureMenuItem != null) _quickCaptureMenuItem.Text = Loc.Get("Str_Tray_QuickCapture");
        if (_exitMenuItem != null) _exitMenuItem.Text = Loc.Get("Str_Tray_Exit");
        if (_proposalsMenuItem != null)
            _proposalsMenuItem.Text = Loc.Format("Str_Tray_ProposalsFormat", _badgeCount);
        if (_hotkeyMenuItem != null)
        {
            var display = string.IsNullOrEmpty(_hotkeyDisplayText) ? Loc.Get("Str_Tray_HotkeyNone") : _hotkeyDisplayText;
            _hotkeyMenuItem.Text = Loc.Format("Str_Tray_HotkeyFormat", display);
        }
        _notifyIcon.Text = _badgeCount > 0
            ? Loc.Format("Str_Tray_TooltipPendingFormat", _badgeCount)
            : Loc.Get("Str_Tray_Tooltip");
    }

    /// <summary>
    /// Proposal Inbox の Pending 件数バッジを更新する。
    /// NotifyIcon を生成した UI スレッドから呼ぶこと。
    /// </summary>
    public void UpdateBadge(int count)
    {
        if (_disposed || _notifyIcon == null) return;
        count = Math.Max(0, count);
        if (count == _badgeCount) return;
        _badgeCount = count;

        SwapIcon(CreateTrayIcon(count));
        _notifyIcon.Icon = _currentIcon;
        _notifyIcon.Text = count > 0
            ? Loc.Format("Str_Tray_TooltipPendingFormat", count)
            : Loc.Get("Str_Tray_Tooltip");

        if (_proposalsMenuItem != null)
        {
            _proposalsMenuItem.Text = Loc.Format("Str_Tray_ProposalsFormat", count);
            _proposalsMenuItem.Enabled = count > 0;
        }
    }

    /// <summary>
    /// トレイメニューの更新通知項目を更新する。
    /// NotifyIcon を生成した UI スレッドから呼ぶこと。
    /// </summary>
    public void UpdateUpdateStatus(bool visible, string text)
    {
        if (_disposed || _updatesMenuItem == null) return;
        _updatesMenuItem.Visible = visible;
        _updatesMenuItem.Text = text;
    }

    public void ShowBalloonTip(string title, string text, int timeoutMs = 3000)
    {
        if (_disposed) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ShowBalloonTip(title, text, timeoutMs));
            return;
        }

        if (_disposed || _notifyIcon is not { } notifyIcon) return;

        try
        {
            notifyIcon.ShowBalloonTip(timeoutMs, title, text, WinForms.ToolTipIcon.Info);
        }
        catch (ObjectDisposedException)
        {
            // 終了処理との競合で破棄済みの場合は無視する
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        WeakReferenceMessenger.Default.Unregister<LanguageChangedMessage>(this);

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        SwapIcon(null);
    }

    /// <summary>現在のトレイ Icon を差し替え、旧 Icon の GDI ハンドルを解放する。</summary>
    private void SwapIcon((Icon icon, IntPtr handle)? next)
    {
        var oldIcon = _currentIcon;
        var oldHandle = _currentIconHandle;

        _currentIcon = next?.icon;
        _currentIconHandle = next?.handle ?? IntPtr.Zero;

        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero)
            NativeMethods.DestroyIcon(oldHandle);
    }

    // -----------------------------------------------------------------------
    // アイコン描画
    // -----------------------------------------------------------------------

    // 左上から光が当たる立体ダイヤの配色。Assets/app.ico (GenerateAppIcon.ps1) と揃えること。
    private static readonly Color DiamondLight = Color.FromArgb(255, 0x93, 0xc5, 0xfd);
    private static readonly Color DiamondMid = Color.FromArgb(255, 0x4c, 0x8d, 0xff);
    private static readonly Color DiamondDark = Color.FromArgb(255, 0x25, 0x63, 0xeb);

    /// <summary>4 面に塗り分けた立体ダイヤを、指定した正方形の範囲いっぱいに描く。</summary>
    private static void DrawDiamond(Graphics g, Rectangle bounds)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        // 座標をピクセル境界に合わせ、面の継ぎ目がにじまないようにする
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;

        var center = new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var top = new System.Drawing.Point(center.X, bounds.Top);
        var right = new System.Drawing.Point(bounds.Right, center.Y);
        var bottom = new System.Drawing.Point(center.X, bounds.Bottom);
        var left = new System.Drawing.Point(bounds.Left, center.Y);

        using var light = new SolidBrush(DiamondLight);
        using var mid = new SolidBrush(DiamondMid);
        using var dark = new SolidBrush(DiamondDark);
        g.FillPolygon(light, new[] { left, top, center });
        g.FillPolygon(mid, new[] { top, right, center });
        g.FillPolygon(mid, new[] { left, center, bottom });
        g.FillPolygon(dark, new[] { right, bottom, center });
    }

    /// <summary>
    /// WPF 表示用のダイヤモンド BitmapSource を 32x32 で生成する。
    /// タイトルバー上で文字と重心を合わせるため、少し上に寄せて描く。
    /// </summary>
    private static BitmapSource CreateDiamondBitmapSource()
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            DrawDiamond(g, new Rectangle(2, 0, size - 4, size - 4));
        }

        var hBitmap = bmp.GetHbitmap();
        var bitmapSource = Imaging.CreateBitmapSourceFromHBitmap(
            hBitmap, IntPtr.Zero, Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        bitmapSource.Freeze();
        NativeMethods.DeleteObject(hBitmap);
        return bitmapSource;
    }

    /// <summary>
    /// トレイ用のダイヤモンド Icon を生成する。badgeCount > 0 のとき右下に
    /// オレンジのバッジ (1 桁なら数字入り) を重ねる。
    /// </summary>
    private static (Icon icon, IntPtr handle) CreateTrayIcon(int badgeCount)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            DrawDiamond(g, new Rectangle(2, 2, size - 4, size - 4));

            if (badgeCount > 0)
            {
                const int badgeSize = 18;
                var badgeRect = new Rectangle(size - badgeSize, size - badgeSize, badgeSize, badgeSize);
                using var badgeBrush = new SolidBrush(Color.FromArgb(255, 0xf0, 0x88, 0x3e)); // orange
                g.FillEllipse(badgeBrush, badgeRect);

                if (badgeCount <= 9)
                {
                    using var font = new Font("Segoe UI", 10f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var textBrush = new SolidBrush(Color.White);
                    var format = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center,
                    };
                    g.DrawString(badgeCount.ToString(), font, textBrush, badgeRect, format);
                }
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
