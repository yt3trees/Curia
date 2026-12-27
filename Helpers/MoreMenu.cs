using System.Windows;
using System.Windows.Controls.Primitives;

namespace Curia.Helpers;

/// <summary>「…」ボタンに付けた ContextMenu を、左クリックで真下に開く。</summary>
public static class MoreMenu
{
    public static void Open(object sender)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
