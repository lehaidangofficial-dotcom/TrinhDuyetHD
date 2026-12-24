# Dựng gói MSIX từ thư mục đã publish. Dùng: pwsh msix/dong-goi.ps1 -Publish publish_store -Out dist
param([Parameter(Mandatory)] [string]$Publish, [Parameter(Mandatory)] [string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $sdk) { throw 'Không thấy makeappx.exe (Windows SDK)' }
$bin = $sdk.Directory.FullName
Write-Host "Windows SDK: $bin"

[xml]$p = Get-Content "$root\src\HDBrowser\HDBrowser.csproj" -Encoding UTF8
$ver = ($p.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
$id = Get-Content "$PSScriptRoot\identity.json" -Raw -Encoding UTF8 | ConvertFrom-Json
New-Item -ItemType Directory -Force $Out | Out-Null

function New-Package($file, $name, $publisher, $publisherDisplay, $display) {
    $lay = Join-Path ([IO.Path]::GetTempPath()) ("msix-" + [guid]::NewGuid().ToString('N'))
    Copy-Item $Publish $lay -Recurse
    Get-ChildItem $lay -Recurse -Include *.pdb, 'Microsoft.Web.WebView2.*.xml' | Remove-Item
    python "$root\tools\make_store_assets.py" "$lay\Assets"
    if ($LASTEXITCODE) { throw 'make_store_assets lỗi' }
    Remove-Item "$lay\Assets\SplashScreen*"
    $esc = { param($s) [Security.SecurityElement]::Escape($s) }
    $x = Get-Content "$PSScriptRoot\AppxManifest.xml" -Raw -Encoding UTF8
    $x = $x.Replace('@NAME@', (& $esc $name)).Replace('@PUBLISHER@', (& $esc $publisher)).Replace('@VERSION@', "$ver.0").
        Replace('@PUBLISHERDISPLAY@', (& $esc $publisherDisplay)).Replace('@DISPLAY@', (& $esc $display))
    [IO.File]::WriteAllText("$lay\AppxManifest.xml", $x, [Text.UTF8Encoding]::new($false))
    $cfg = "$lay.priconfig.xml"
    & "$bin\makepri.exe" createconfig /cf $cfg /dq vi-VN /pv 10.0.0 /o | Out-Null
    & "$bin\makepri.exe" new /pr $lay /cf $cfg /of "$lay\resources.pri" /mn "$lay\AppxManifest.xml" /o | Select-Object -Last 4
    if ($LASTEXITCODE) { throw 'makepri lỗi' }
    & "$bin\makeappx.exe" pack /d $lay /p $file /o /h SHA256 | Select-Object -Last 3
    if ($LASTEXITCODE) { throw 'makeappx lỗi' }
}

# Gói nộp: đủ 3 giá trị của Partner Center thì dựng. Không cần ký, Store ký lại.
$test = Join-Path $Out "TrinhDuyetHD-$ver-BAN-THU.msix"
if ($id.name -and $id.publisher -and $id.publisherDisplayName) {
    $pub = $id.publisher
    $store = Join-Path $Out "TrinhDuyetHD-$ver-store.msix"
    New-Package $store $id.name $pub $id.publisherDisplayName $id.displayName
    Copy-Item $store $test
} else {
    Write-Host 'identity.json chưa đủ giá trị của Partner Center: chỉ có gói thử.'
    $pub = 'CN=Trinh duyet HD BAN THU'
    New-Package $test 'HDWebPro.BanThu' $pub 'BAN THU' $id.displayName
}

# Gói thử: cùng nội dung, ký bằng chứng chỉ tự tạo dùng một lần, chỉ để cài thử và chạy tự kiểm.
$cert = New-SelfSignedCertificate -Type Custom -Subject $pub -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddDays(7)
& "$bin\signtool.exe" sign /fd SHA256 /sha1 $cert.Thumbprint $test
if ($LASTEXITCODE) { throw 'signtool lỗi' }
Export-Certificate -Cert $cert -FilePath (Join-Path $Out 'ban-thu.cer') | Out-Null
Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)"

Get-ChildItem $Out | ForEach-Object { '{0}  {1:N0} byte  {2}' -f $_.Name, $_.Length, (Get-FileHash $_.FullName).Hash }
