; B? c�i Tr�nh duy?t HD � c�i ri�ng cho ngu?i d�ng hi?n t?i, kh�ng c?n quy?n qu?n tr?.
; Kh�ng d?t l�m tr�nh duy?t m?c d?nh, kh�ng dang k� li�n k?t file hay giao th?c.

#define AppName "Tr�nh duy?t HD"
#define AppVersion "1.0.11"
#define AppExe "HDBrowser.exe"

[Setup]
AppId={{6B0E8F4C-3D2A-4E7B-9C51-4D0000000001}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=HD
DefaultDirName={localappdata}\Programs\TrinhDuyetHD
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; B?m d�p l� c�i lu�n: kh�ng trang h?i n�o, ch? hi?n thanh ti?n tr�nh, xong t? m? tr�nh duy?t.
DisableWelcomePage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=HD-Setup-{#AppVersion}
SetupIconFile=..\src\HDBrowser\Assets\hd.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; T? d�ng HD dang ch?y (xem PrepareToInstall), kh�ng h?i.
CloseApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"


[Files]
Source: "..\publish\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{app}\HDBrowser.pdb"
Type: files; Name: "{app}\Microsoft.Web.WebView2.*.xml"

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"
Name: "{userprograms}\{#AppName} (?n danh)"; Filename: "{app}\{#AppExe}"; Parameters: "--incognito"; IconFilename: "{app}\{#AppExe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppExe}"

[Run]
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: WantOpen

[Code]
function DesktopRuntimeInstalled(): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

// ��ng HD dang m? tru?c khi ch�p d� (d�ng �m d? HD k?p luu c�c tab, r?i m?i bu?c d�ng).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

// M? tr�nh duy?t sau khi c�i: khi b?m d�p b? c�i, ho?c c�i im l?ng k�m /OPENHD=1.
function WantOpen(): Boolean;
begin
  Result := (not WizardSilent()) or (ExpandConstant('{param:OPENHD|0}') = '1');
end;

// B?m d�p b? c�i: Inno lu�n hi?n trang "Ready to Install" khi kh�ng c�n trang n�o kh�c,
// n�n t? b?m n�t Install h? (g?i l?nh b?m sau khi trang d� hi?n) -> c�i th?ng, kh�ng c?n b?m g�.
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then
    PostMessage(WizardForm.NextButton.Handle, $00F5, 0, 0);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not DesktopRuntimeInstalled() then
    if MsgBox('M�y chua c� .NET 8 Desktop Runtime (x64). Tr�nh duy?t HD c?n n� d? ch?y.' + #13#10 +
              'T?i t?i: https://dotnet.microsoft.com/download/dotnet/8.0' + #13#10#13#10 +
              'V?n ti?p t?c c�i?', mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
end;

