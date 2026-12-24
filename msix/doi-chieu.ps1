# Đọc report.txt của bài tự kiểm; lỗi đã biết do máy chủ đám mây không tính (giống build.yml).
param([Parameter(Mandatory)] [string]$Report)
$known = '^\[LỖI\] AB Download Manager có trên máy', '^\[LỖI\] YouTube ', '^\[LỖI\] Quảng cáo YouTube —', '^\[LỖI\] Tự chuyển hướng sang tên miền quảng cáo'
$r = Get-Content $Report -Encoding UTF8
$r
if ($r -notcontains 'XONG') { throw 'Bài tự kiểm không chạy xong' }
$new = @($r | Where-Object { $l = $_; $l.StartsWith('[LỖI]') -and -not ($known | Where-Object { $l -match $_ }) })
if ($new) { throw "Lỗi mới:`n$($new -join "`n")" }
