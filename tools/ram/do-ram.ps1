# Đo RAM của Trình duyệt HD với cùng một bộ trang: mỗi trang mở riêng một lần, hồ sơ mới tinh,
# chờ 45 giây rồi cộng bộ nhớ của tiến trình chính và mọi tiến trình WebView2.
param([Parameter(Mandatory)] [string]$Exe, [Parameter(Mandatory)] [string]$Label)
$urls = @('', 'https://vnexpress.net/', 'https://vi.wikipedia.org/wiki/Vi%E1%BB%87t_Nam', 'https://www.youtube.com/', 'https://kenh14.vn/')
foreach ($u in $urls) {
  $env:HD_DATA_DIR = Join-Path $env:RUNNER_TEMP ("ram-" + $Label + "-" + [guid]::NewGuid().ToString('N'))
  if ($u) { $p = Start-Process $Exe -ArgumentList $u -PassThru } else { $p = Start-Process $Exe -PassThru }
  Start-Sleep 45
  $procs = @(Get-Process HDBrowser, msedgewebview2 -ErrorAction SilentlyContinue)
  $ws = [int](($procs | Measure-Object WorkingSet64 -Sum).Sum / 1MB)
  $pm = [int](($procs | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
  $main = $procs | Where-Object { $_.ProcessName -eq 'HDBrowser' } | Select-Object -First 1
  $mainPm = if ($main) { [int]($main.PrivateMemorySize64 / 1MB) } else { 0 }
  $name = if ($u) { $u } else { 'tab mới' }
  "$Label | $name | làm việc $ws MB | riêng $pm MB | tiến trình chính $mainPm MB | $($procs.Count) tiến trình"
  $procs | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 6
}
