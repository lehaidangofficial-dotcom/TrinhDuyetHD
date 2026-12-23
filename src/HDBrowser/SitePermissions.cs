using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Hỏi người dùng trước khi trang web dùng camera, micro hoặc vị trí. Lựa chọn chỉ nhớ trong
/// phiên đang mở (không lưu vào hồ sơ), mở lại trình duyệt thì trang phải hỏi lại.
/// </summary>
public static class SitePermissions
{
    static readonly CoreWebView2PermissionKind[] Asked =
        [CoreWebView2PermissionKind.Camera, CoreWebView2PermissionKind.Microphone, CoreWebView2PermissionKind.Geolocation];

    static readonly Dictionary<string, bool> SessionChoices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chỉ dùng khi tự kiểm tra: trả lời thay người dùng (trang, quyền) → cho phép?</summary>
    public static Func<string, string, bool>? TestAnswer { get; set; }

    /// <summary>Số lần đã hỏi người dùng (tự kiểm tra đọc).</summary>
    public static int AskCount { get; private set; }

    public static void Attach(CoreWebView2 core, Window owner, bool incognito)
    {
        core.PermissionRequested += (_, e) =>
        {
            if (Array.IndexOf(Asked, e.PermissionKind) < 0)
                return; // quyền khác: giữ cách xử lý mặc định của WebView2
            var origin = Origin(e.Uri);
            var key = (incognito ? "an-danh|" : "") + origin + "|" + e.PermissionKind;
            e.SavesInProfile = false;
            if (SessionChoices.TryGetValue(key, out var prev))
            {
                e.State = prev ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                return;
            }
            var deferral = e.GetDeferral();
            owner.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    AskCount++;
                    var what = Describe(e.PermissionKind);
                    var allow = TestAnswer != null
                        ? TestAnswer(origin, what)
                        : MessageBox.Show(owner,
                            $"Trang {origin} muốn dùng {what} của máy này.\n\nChỉ cho phép nếu bạn tin trang này. Cho phép không?",
                            "Trình duyệt HD – Trang xin quyền", MessageBoxButton.YesNo, MessageBoxImage.Question,
                            MessageBoxResult.No) == MessageBoxResult.Yes;
                    SessionChoices[key] = allow;
                    e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                }
                catch
                {
                    try { e.State = CoreWebView2PermissionState.Deny; } catch { }
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };
    }

    static string Describe(CoreWebView2PermissionKind k) => k switch
    {
        CoreWebView2PermissionKind.Camera => "camera",
        CoreWebView2PermissionKind.Microphone => "micro",
        CoreWebView2PermissionKind.Geolocation => "vị trí",
        _ => "quyền " + k,
    };

    static string Origin(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : uri;
}
