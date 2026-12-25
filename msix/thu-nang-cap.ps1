# Cài gói cũ, dùng thử, nâng lên gói mới: dữ liệu (dấu trang, cài đặt) phải còn và app phải mở được.
param([Parameter(Mandatory)] [string]$Cu, [Parameter(Mandatory)] [string]$Moi, [Parameter(Mandatory)] [string]$Out)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\chay-goi.ps1"
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null

function Shot($name) {
    $s = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $b = [System.Drawing.Bitmap]::new($s.Width, $s.Height)
    $g = [System.Drawing.Graphics]::FromImage($b); $g.CopyFromScreen(0, 0, 0, 0, $b.Size)
    $b.Save((Join-Path (Resolve-Path $Out) "$name.png")); $g.Dispose(); $b.Dispose()
}
function Use-App($name) {
    $p = Start-HdPackage
    Start-Sleep 20
    $p.Refresh()
    if ($p.HasExited) { throw "$name`: app tự tắt sau khi mở" }
    $path = $p.MainModule.FileVersionInfo.ProductVersion
    Write-Host "$name`: đang chạy, phiên bản $path, cửa sổ '$($p.MainWindowTitle)'"
    if (-not $p.MainWindowTitle) { throw "$name`: không thấy cửa sổ" }
    Shot $name
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(20000)) { throw "$name`: không đóng được" }
    Start-Sleep 3
}

Install-HdTest $Cu
Use-App '1-ban-cu'
$pfn = (Get-AppxPackage $HdName).PackageFamilyName
$cfg = "$env:LOCALAPPDATA\Packages\$pfn\LocalState\HDBrowser\settings.json"
if (-not (Test-Path $cfg)) { throw "Bản cũ không lưu cài đặt: $cfg" }
$j = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json
$j | Add-Member Bookmarks @(@{ Title = 'Dấu trang bản cũ'; Url = 'https://vi.wikipedia.org/' }) -Force
$j | Add-Member SleepMinutes 17 -Force
[IO.File]::WriteAllText($cfg, ($j | ConvertTo-Json -Depth 20), [Text.UTF8Encoding]::new($false))

$old = (Get-AppxPackage $HdName).Version
Install-HdTest $Moi
$new = (Get-AppxPackage $HdName).Version
Write-Host "Nâng cấp: $old -> $new"
if ([version]$new -le [version]$old) { throw 'Gói mới không cao hơn gói cũ' }
Use-App '2-ban-moi'
$k = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json
if ($k.Bookmarks[0].Title -ne 'Dấu trang bản cũ' -or $k.SleepMinutes -ne 17) { throw 'Mất dấu trang hoặc cài đặt sau khi nâng cấp' }
Write-Host 'ĐẠT: nâng cấp xong, dấu trang và cài đặt còn nguyên.'
