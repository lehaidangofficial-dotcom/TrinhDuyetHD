using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HDBrowser;

/// <summary>
/// Cửa sổ nhỏ mở bảng điều khiển (popup) hoặc trang tuỳ chọn của một tiện ích.
/// WebView2 không có thanh nút tiện ích như Chrome nên HD mở trang đó ở đây, cùng hồ sơ với các tab.
/// </summary>
public sealed class ExtensionPageWindow : Window
{
    readonly WebView2 _view = new();
    public CoreWebView2? Core => _view.CoreWebView2;
    public string Url { get; }
    public bool Loaded2 { get; private set; }
    public bool LoadedOk { get; private set; }

    public ExtensionPageWindow(MainWindow owner, string url, string name)
    {
        Url = url;
        Title = name + " – Tiện ích – Trình duyệt HD";
        Width = 440;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = owner.Icon;
        SetResourceReference(BackgroundProperty, "ToolbarBrush");
        Content = _view;
        Loaded += async (_, _) =>
        {
            try
            {
                await _view.EnsureCoreWebView2Async(await owner.Environment);
                DevToolsLock.Apply(_view.CoreWebView2);
                _view.CoreWebView2.NavigationCompleted += (_, e) => { Loaded2 = true; LoadedOk = e.IsSuccess; };
                _view.CoreWebView2.NewWindowRequested += (_, e) =>
                {
                    e.Handled = true;
                    if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "chrome-extension")
                        _ = owner.NewTabAsync(e.Uri);
                };
                _view.CoreWebView2.WindowCloseRequested += (_, _) => Close();
                _view.CoreWebView2.Navigate(url);
            }
            catch (Exception ex)
            {
                Loaded2 = true;
                MessageBox.Show(this, "Không mở được trang của tiện ích: " + ex.Message, "Tiện ích", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
            }
        };
        Closed += (_, _) => _view.Dispose();
    }
}
