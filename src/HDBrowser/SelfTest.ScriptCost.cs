using System.Text.Json;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>Đo phần RAM (bộ nhớ JavaScript của trang) mà mã của Trình duyệt HD chèn vào trang chiếm thêm.</summary>
public sealed partial class SelfTest
{
    static async Task<double> HeapMb(CoreWebView2 core)
    {
        try
        {
            await core.CallDevToolsProtocolMethodAsync("HeapProfiler.collectGarbage", "{}");
            await Task.Delay(500);
            using var d = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.getHeapUsage", "{}"));
            return d.RootElement.GetProperty("usedSize").GetDouble() / 1048576.0;
        }
        catch { return -1; }
    }

    async Task TestScriptCost()
    {
        var env = await w.Environment;
        var hwnd = new WindowInteropHelper(w).Handle;
        var controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
        controller.Bounds = new System.Drawing.Rectangle(0, 0, 1200, 800);
        controller.IsVisible = false;
        var bare = controller.CoreWebView2;
        try
        {
            foreach (var url in new[] { _server!.Base + "page.html?ram", "https://vnexpress.net/", "https://kenh14.vn/" })
            {
                var done = new TaskCompletionSource();
                void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
                bare.NavigationCompleted += Completed;
                bare.Navigate(url);
                await Task.WhenAny(done.Task, Task.Delay(40000));
                bare.NavigationCompleted -= Completed;
                await Task.Delay(6000);
                var bareMb = await HeapMb(bare);

                var tab = await w.NewTabAsync(url);
                if (tab.Core != null)
                {
                    for (var i = 0; i < 80 && tab.IsLoading; i++)
                        await Task.Delay(500);
                }
                await Task.Delay(6000);
                var tabMb = tab.Core != null ? await HeapMb(tab.Core) : -1;
                var injected = tab.Core != null ? JsonSerializer.Deserialize<string>(await Eval(tab.Core,
                    "[window.__hdSetVol ? 'âm lượng' : '', window.__hdGestures ? 'cử chỉ chuột' : '', window.__hdPw ? 'mật khẩu' : '', document.getElementById('hd-cosmetic') ? 'ẩn quảng cáo (CSS)' : ''].filter(Boolean).join(', ')")) ?? "" : "";
                Log($"  {url}: trang trần {bareMb:0.0} MB, trong Trình duyệt HD {tabMb:0.0} MB (chênh {tabMb - bareMb:+0.0;-0.0} MB; mã đang chạy: {injected})");
                w.CloseTab(tab);
            }
            Check("Đo bộ nhớ trang do mã chèn của Trình duyệt HD", true);
        }
        finally
        {
            try { controller.Close(); } catch { }
        }
    }
}
