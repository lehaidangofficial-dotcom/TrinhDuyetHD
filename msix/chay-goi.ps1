# Cài gói thử và mở app bằng danh tính của gói (như khi khách mở từ menu Start), kèm tham số.
# Dùng: . msix/chay-goi.ps1; Install-HdTest dist; $p = Start-HdPackage '--self-test "C:\kq"'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IApplicationActivationManager {
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string aumid, [MarshalAs(UnmanagedType.LPWStr)] string args, int options, out uint pid);
}
[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] class ApplicationActivationManager { }
public static class HdActivate {
    public static uint Run(string aumid, string args) {
        uint pid;
        int hr = ((IApplicationActivationManager)new ApplicationActivationManager()).ActivateApplication(aumid, args, 0, out pid);
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        return pid;
    }
}
'@
$HdId = Get-Content "$PSScriptRoot\identity.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$HdName = if ($HdId.name) { $HdId.name } else { 'HDWebPro.BanThu' }

function Install-HdTest([string]$Dist) {
    Import-Certificate (Join-Path $Dist 'ban-thu.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    Import-Module Appx -UseWindowsPowerShell -ErrorAction SilentlyContinue 3>$null
    Add-AppxPackage (Get-ChildItem (Join-Path $Dist '*BAN-THU.msix')).FullName
    Get-AppxPackage $HdName | Format-List Name, Version, Publisher, PackageFamilyName, InstallLocation, SignatureKind | Out-String | Write-Host
}
function Start-HdPackage([string]$Arguments = '') {
    $pfn = (Get-AppxPackage $HdName).PackageFamilyName
    $id = [HdActivate]::Run("$pfn!App", $Arguments)
    Get-Process -Id $id
}
