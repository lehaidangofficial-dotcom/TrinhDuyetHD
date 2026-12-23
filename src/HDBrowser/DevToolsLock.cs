using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Khoá công cụ nhà phát triển trên mọi tab và khung AI: không mở được DevTools (F12,
/// Ctrl+Shift+I/J/C, chuột phải "Kiểm tra") và không xem được mã nguồn trang (Ctrl+U,
/// địa chỉ view-source:). Lệnh DevTools nội bộ của app (nút Tông, tự kiểm tra) vẫn chạy.
/// </summary>
public static class DevToolsLock
{
    static readonly string[] BlockedMenuItems = ["inspectElement", "viewPageSource"];

    /// <summary>Tắt DevTools và mục "Kiểm tra"/"Xem nguồn trang" trong menu chuột phải.</summary>
    public static void Apply(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.ContextMenuRequested += (_, e) =>
        {
            try
            {
                var items = e.MenuItems;
                for (var i = items.Count - 1; i >= 0; i--)
                {
                    if (Array.Exists(BlockedMenuItems, n => string.Equals(n, items[i].Name, StringComparison.OrdinalIgnoreCase)))
                        items.RemoveAt(i);
                }
            }
            catch { }
        };
    }

    /// <summary>Địa chỉ xem mã nguồn hoặc trang DevTools.</summary>
    public static bool IsBlockedUrl(string? uri) =>
        !string.IsNullOrEmpty(uri) &&
        (uri.TrimStart().StartsWith("view-source:", StringComparison.OrdinalIgnoreCase) ||
         uri.TrimStart().StartsWith("devtools:", StringComparison.OrdinalIgnoreCase));

    /// <summary>F12, Ctrl+Shift+I / J / C và Ctrl+U.</summary>
    public static bool IsBlockedKey(Key key, ModifierKeys mods)
    {
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var shift = mods.HasFlag(ModifierKeys.Shift);
        if (key == Key.F12)
            return true;
        if (ctrl && shift && key is Key.I or Key.J or Key.C)
            return true;
        return ctrl && !shift && key == Key.U;
    }
}
