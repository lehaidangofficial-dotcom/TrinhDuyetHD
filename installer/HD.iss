; Bộ cài Trình duyệt HD — cài riêng cho người dùng hiện tại, không cần quyền quản trị.
; Không đặt làm trình duyệt mặc định, không đăng ký liên kết file hay giao thức.

#define AppName "Trình duyệt HD"
#define AppVersion "1.0.1"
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
; Bấm đúp là cài luôn: không trang hỏi nào, chỉ hiện thanh tiến trình, xong tự mở trình duyệt.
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
; Tự đóng HD đang chạy (xem PrepareToInstall), không hỏi.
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
Name: "{userprograms}\{#AppName} (Ẩn danh)"; Filename: "{app}\{#AppExe}"; Parameters: "--incognito"; IconFilename: "{app}\{#AppExe}"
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

// Đóng HD đang mở trước khi chép đè (đóng êm để HD kịp lưu các tab, rồi mới buộc đóng).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

// Mở trình duyệt sau khi cài: khi bấm đúp bộ cài, hoặc cài im lặng kèm /OPENHD=1.
function WantOpen(): Boolean;
begin
  Result := (not WizardSilent()) or (ExpandConstant('{param:OPENHD|0}') = '1');
end;

// Bấm đúp bộ cài: Inno luôn hiện trang "Ready to Install" khi không còn trang nào khác,
// nên tự bấm nút Install hộ (gửi lệnh bấm sau khi trang đã hiện) -> cài thẳng, không cần bấm gì.
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then
    PostMessage(WizardForm.NextButton.Handle, $00F5, 0, 0);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not DesktopRuntimeInstalled() then
    if MsgBox('Máy chưa có .NET 8 Desktop Runtime (x64). Trình duyệt HD cần nó để chạy.' + #13#10 +
              'Tải tại: https://dotnet.microsoft.com/download/dotnet/8.0' + #13#10#13#10 +
              'Vẫn tiếp tục cài?', mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
end;

