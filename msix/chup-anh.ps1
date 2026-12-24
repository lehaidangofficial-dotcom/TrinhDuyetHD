# Chụp ảnh màn hình thật của bản Store cho trang giới thiệu (mỗi ảnh 1600x900).
param([Parameter(Mandatory)] [string]$Dist, [Parameter(Mandatory)] [string]$Out)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\chay-goi.ps1"
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class HdWin {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, a, b, c, d, e, f, g, h;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string n, int m, ref DEVMODE d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref DEVMODE d, int f);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int he, bool r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public static string Resize(int w, int h) {
        var d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        EnumDisplaySettings(null, -1, ref d); d.dmPelsWidth = w; d.dmPelsHeight = h; d.dmFields = 0x180000;
        return "đổi màn hình: " + ChangeDisplaySettings(ref d, 0);
    }
}
'@
[HdWin]::SetProcessDPIAware() | Out-Null
[HdWin]::Resize(1920, 1080)
New-Item -ItemType Directory -Force $Out | Out-Null
$W = 1600; $H = 900
$AE = [System.Windows.Automation.AutomationElement]
$Sub = [System.Windows.Automation.TreeScope]::Descendants

function Find($pid_, $prop, $value, $sec = 10) {
    $c = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($AE::ProcessIdProperty, [int]$pid_),
        [System.Windows.Automation.PropertyCondition]::new($prop, $value))
    foreach ($i in 1..($sec * 2)) { $e = $AE::RootElement.FindFirst($Sub, $c); if ($e) { return $e }; Start-Sleep -Milliseconds 500 }
    throw "Không thấy $value"
}
function Press($e) { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Keys($k, $wait = 1) { [System.Windows.Forms.SendKeys]::SendWait($k); Start-Sleep -Seconds $wait }
function Shot($name) {
    $b = [System.Drawing.Bitmap]::new($W, $H)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.CopyFromScreen(160, 60, 0, 0, $b.Size)
    $b.Save((Join-Path $Out "$name.png")); $g.Dispose(); $b.Dispose()
    Write-Host "ảnh $name"
}
function Open-App($arguments = '', $wait = 12) {
    $p = Start-HdPackage $arguments
    Start-Sleep -Seconds $wait
    $p.Refresh()
    [HdWin]::MoveWindow($p.MainWindowHandle, 160, 60, $W, $H, $true) | Out-Null
    [HdWin]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    Start-Sleep -Seconds 2
    $p
}

Install-HdTest $Dist
$p = Open-App
Shot '1-tab-moi'
Keys '^t'; Keys 'https://vi.wikipedia.org/wiki/{%}C4{%}90{%}C3{%}A0n_b{%}E1{%}BA{%}A7u{ENTER}' 9
Keys '^t'; Keys 'https://hongdangstudio.com{ENTER}' 10
Shot '2-duyet-web'
Keys '^t'; Keys 'https://vi.wikipedia.org/wiki/V{%}E1{%}BB{%}8Bnh_H{%}E1{%}BA{%}A1_Long{ENTER}' 9
Shot '3-wikipedia'
Press (Find $p.Id $AE::AutomationIdProperty 'MenuButton'); Start-Sleep 1
Shot '4-menu'
Keys '{ESC}'
Press (Find $p.Id $AE::AutomationIdProperty 'MenuButton'); Start-Sleep 1
Press (Find $p.Id $AE::NameProperty 'Chia đôi màn hình (xem 2 trang)'); Start-Sleep 12
Shot '5-chia-doi'
Press (Find $p.Id $AE::AutomationIdProperty 'AiButton'); Start-Sleep 2
Press (Find $p.Id $AE::AutomationIdProperty 'MenuButton'); Start-Sleep 1
Press (Find $p.Id $AE::NameProperty 'Chế độ Đọc tập trung'); Start-Sleep 4
Shot '6-doc-tap-trung'
Press (Find $p.Id $AE::AutomationIdProperty 'MenuButton'); Start-Sleep 1
Press (Find $p.Id $AE::NameProperty 'Cài đặt'); Start-Sleep 3
Shot '7-cai-dat'
Keys '{ESC}'
Press (Find $p.Id $AE::AutomationIdProperty 'MenuButton'); Start-Sleep 1
Press (Find $p.Id $AE::NameProperty 'Giao diện sáng'); Start-Sleep 2
Shot '8-giao-dien-sang'
$p.CloseMainWindow() | Out-Null
Start-Sleep 5
$p = Open-App '--incognito'
Shot '9-an-danh'
$p.CloseMainWindow() | Out-Null
