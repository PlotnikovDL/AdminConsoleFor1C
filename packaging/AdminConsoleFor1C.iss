#ifndef PublishDirectory
  #error PublishDirectory is required
#endif
#ifndef ReleaseDirectory
  #error ReleaseDirectory is required
#endif
#ifndef ReleaseVersion
  #error ReleaseVersion is required
#endif
#ifndef InstallerId
  #define InstallerId "PlotnikovDL.AdminConsoleFor1C"
#endif
#ifndef InstallFolderName
  #define InstallFolderName "AdminConsoleFor1C"
#endif
#ifndef DisplayName
  #define DisplayName "Центр администрирования 1С"
#endif
#ifndef InstallerFileName
  #define InstallerFileName "AdminConsoleFor1C-" + ReleaseVersion + "-win-x64-setup"
#endif

[Setup]
AppId={#InstallerId}
AppName={#DisplayName}
AppVersion={#ReleaseVersion}
AppPublisher=PlotnikovDL
AppPublisherURL=https://github.com/PlotnikovDL/AdminConsoleFor1C
AppSupportURL=https://github.com/PlotnikovDL/AdminConsoleFor1C/issues
AppUpdatesURL=https://github.com/PlotnikovDL/AdminConsoleFor1C/releases
DefaultDirName={autopf}\{#InstallFolderName}
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#ReleaseDirectory}
OutputBaseFilename={#InstallerFileName}
SetupIconFile={#PublishDirectory}\Assets\AppIcon.ico
UninstallDisplayIcon={app}\AdminConsoleFor1C.App.exe
UninstallDisplayName={#DisplayName}
VersionInfoVersion={#ReleaseVersion}.0
VersionInfoDescription={#DisplayName}
VersionInfoCompany=PlotnikovDL
VersionInfoProductName=AdminConsoleFor1C
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
ChangesEnvironment=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Remove obsolete directories and files left over from pre-1.3.0 releases on upgrade.
Type: filesandordirs; Name: "{app}\ElevatedWorker"
Type: filesandordirs; Name: "{app}\NpuDetect"
Type: filesandordirs; Name: "{app}\Licenses"
Type: files; Name: "{app}\DirectML.dll"
Type: files; Name: "{app}\onnxruntime*.dll"
Type: files; Name: "{app}\Microsoft.ML.OnnxRuntime.dll"
Type: files; Name: "{app}\SessionHandleIPCProxyStub.dll"
Type: files; Name: "{app}\System.Numerics.Tensors.dll"
Type: files; Name: "{app}\Microsoft.Graphics.Imaging*"
Type: files; Name: "{app}\Microsoft.Graphics.Internal.Imaging.winmd"
Type: files; Name: "{app}\Microsoft.Windows.AI.*"
Type: files; Name: "{app}\Microsoft.Windows.Widgets.*"
Type: files; Name: "{app}\Microsoft.Windows.Workloads.*"
Type: files; Name: "{app}\Microsoft.Windows.Vision*"
Type: files; Name: "{app}\Microsoft.Windows.Internal.Vision.winmd"
Type: files; Name: "{app}\Microsoft.Windows.PrivateCommon.winmd"
Type: files; Name: "{app}\Microsoft.Windows.Private.Workloads.SessionManager.winmd"
Type: files; Name: "{app}\Microsoft.Windows.SemanticSearch.winmd"
Type: files; Name: "{app}\Microsoft.WindowsAppRuntime.Insights.Resource.dll"
Type: files; Name: "{app}\WindowsAppRuntime.DeploymentExtensions.OneCore.dll"
Type: files; Name: "{app}\WindowsAppRuntime.png"
Type: files; Name: "{app}\WindowsAppSdk.AppxDeploymentExtensions.Desktop*"
Type: files; Name: "{app}\workloads*.json"
; Remove unused native WinAppSDK .mui locale folders (only ru-RU and en-us are shipped from 1.3.0).
Type: files; Name: "{app}\af-ZA\*.mui"
Type: dirifempty; Name: "{app}\af-ZA"
Type: files; Name: "{app}\am-ET\*.mui"
Type: dirifempty; Name: "{app}\am-ET"
Type: files; Name: "{app}\ar-SA\*.mui"
Type: dirifempty; Name: "{app}\ar-SA"
Type: files; Name: "{app}\as-IN\*.mui"
Type: dirifempty; Name: "{app}\as-IN"
Type: files; Name: "{app}\az-Latn-AZ\*.mui"
Type: dirifempty; Name: "{app}\az-Latn-AZ"
Type: files; Name: "{app}\bg-BG\*.mui"
Type: dirifempty; Name: "{app}\bg-BG"
Type: files; Name: "{app}\bn-IN\*.mui"
Type: dirifempty; Name: "{app}\bn-IN"
Type: files; Name: "{app}\bs-Latn-BA\*.mui"
Type: dirifempty; Name: "{app}\bs-Latn-BA"
Type: files; Name: "{app}\ca-ES\*.mui"
Type: dirifempty; Name: "{app}\ca-ES"
Type: files; Name: "{app}\ca-Es-VALENCIA\*.mui"
Type: dirifempty; Name: "{app}\ca-Es-VALENCIA"
Type: files; Name: "{app}\cs-CZ\*.mui"
Type: dirifempty; Name: "{app}\cs-CZ"
Type: files; Name: "{app}\cy-GB\*.mui"
Type: dirifempty; Name: "{app}\cy-GB"
Type: files; Name: "{app}\da-DK\*.mui"
Type: dirifempty; Name: "{app}\da-DK"
Type: files; Name: "{app}\de-DE\*.mui"
Type: dirifempty; Name: "{app}\de-DE"
Type: files; Name: "{app}\el-GR\*.mui"
Type: dirifempty; Name: "{app}\el-GR"
Type: files; Name: "{app}\en-GB\*.mui"
Type: dirifempty; Name: "{app}\en-GB"
Type: files; Name: "{app}\es-ES\*.mui"
Type: dirifempty; Name: "{app}\es-ES"
Type: files; Name: "{app}\es-MX\*.mui"
Type: dirifempty; Name: "{app}\es-MX"
Type: files; Name: "{app}\et-EE\*.mui"
Type: dirifempty; Name: "{app}\et-EE"
Type: files; Name: "{app}\eu-ES\*.mui"
Type: dirifempty; Name: "{app}\eu-ES"
Type: files; Name: "{app}\fa-IR\*.mui"
Type: dirifempty; Name: "{app}\fa-IR"
Type: files; Name: "{app}\fi-FI\*.mui"
Type: dirifempty; Name: "{app}\fi-FI"
Type: files; Name: "{app}\fil-PH\*.mui"
Type: dirifempty; Name: "{app}\fil-PH"
Type: files; Name: "{app}\fr-CA\*.mui"
Type: dirifempty; Name: "{app}\fr-CA"
Type: files; Name: "{app}\fr-FR\*.mui"
Type: dirifempty; Name: "{app}\fr-FR"
Type: files; Name: "{app}\ga-IE\*.mui"
Type: dirifempty; Name: "{app}\ga-IE"
Type: files; Name: "{app}\gd-gb\*.mui"
Type: dirifempty; Name: "{app}\gd-gb"
Type: files; Name: "{app}\gl-ES\*.mui"
Type: dirifempty; Name: "{app}\gl-ES"
Type: files; Name: "{app}\gu-IN\*.mui"
Type: dirifempty; Name: "{app}\gu-IN"
Type: files; Name: "{app}\he-IL\*.mui"
Type: dirifempty; Name: "{app}\he-IL"
Type: files; Name: "{app}\hi-IN\*.mui"
Type: dirifempty; Name: "{app}\hi-IN"
Type: files; Name: "{app}\hr-HR\*.mui"
Type: dirifempty; Name: "{app}\hr-HR"
Type: files; Name: "{app}\hu-HU\*.mui"
Type: dirifempty; Name: "{app}\hu-HU"
Type: files; Name: "{app}\hy-AM\*.mui"
Type: dirifempty; Name: "{app}\hy-AM"
Type: files; Name: "{app}\id-ID\*.mui"
Type: dirifempty; Name: "{app}\id-ID"
Type: files; Name: "{app}\is-IS\*.mui"
Type: dirifempty; Name: "{app}\is-IS"
Type: files; Name: "{app}\it-IT\*.mui"
Type: dirifempty; Name: "{app}\it-IT"
Type: files; Name: "{app}\ja-JP\*.mui"
Type: dirifempty; Name: "{app}\ja-JP"
Type: files; Name: "{app}\ka-GE\*.mui"
Type: dirifempty; Name: "{app}\ka-GE"
Type: files; Name: "{app}\kk-KZ\*.mui"
Type: dirifempty; Name: "{app}\kk-KZ"
Type: files; Name: "{app}\km-KH\*.mui"
Type: dirifempty; Name: "{app}\km-KH"
Type: files; Name: "{app}\kn-IN\*.mui"
Type: dirifempty; Name: "{app}\kn-IN"
Type: files; Name: "{app}\kok-IN\*.mui"
Type: dirifempty; Name: "{app}\kok-IN"
Type: files; Name: "{app}\ko-KR\*.mui"
Type: dirifempty; Name: "{app}\ko-KR"
Type: files; Name: "{app}\lb-LU\*.mui"
Type: dirifempty; Name: "{app}\lb-LU"
Type: files; Name: "{app}\lo-LA\*.mui"
Type: dirifempty; Name: "{app}\lo-LA"
Type: files; Name: "{app}\lt-LT\*.mui"
Type: dirifempty; Name: "{app}\lt-LT"
Type: files; Name: "{app}\lv-LV\*.mui"
Type: dirifempty; Name: "{app}\lv-LV"
Type: files; Name: "{app}\mi-NZ\*.mui"
Type: dirifempty; Name: "{app}\mi-NZ"
Type: files; Name: "{app}\mk-MK\*.mui"
Type: dirifempty; Name: "{app}\mk-MK"
Type: files; Name: "{app}\ml-IN\*.mui"
Type: dirifempty; Name: "{app}\ml-IN"
Type: files; Name: "{app}\mr-IN\*.mui"
Type: dirifempty; Name: "{app}\mr-IN"
Type: files; Name: "{app}\ms-MY\*.mui"
Type: dirifempty; Name: "{app}\ms-MY"
Type: files; Name: "{app}\mt-MT\*.mui"
Type: dirifempty; Name: "{app}\mt-MT"
Type: files; Name: "{app}\nb-NO\*.mui"
Type: dirifempty; Name: "{app}\nb-NO"
Type: files; Name: "{app}\ne-NP\*.mui"
Type: dirifempty; Name: "{app}\ne-NP"
Type: files; Name: "{app}\nl-NL\*.mui"
Type: dirifempty; Name: "{app}\nl-NL"
Type: files; Name: "{app}\nn-NO\*.mui"
Type: dirifempty; Name: "{app}\nn-NO"
Type: files; Name: "{app}\or-IN\*.mui"
Type: dirifempty; Name: "{app}\or-IN"
Type: files; Name: "{app}\pa-IN\*.mui"
Type: dirifempty; Name: "{app}\pa-IN"
Type: files; Name: "{app}\pl-PL\*.mui"
Type: dirifempty; Name: "{app}\pl-PL"
Type: files; Name: "{app}\pt-BR\*.mui"
Type: dirifempty; Name: "{app}\pt-BR"
Type: files; Name: "{app}\pt-PT\*.mui"
Type: dirifempty; Name: "{app}\pt-PT"
Type: files; Name: "{app}\quz-PE\*.mui"
Type: dirifempty; Name: "{app}\quz-PE"
Type: files; Name: "{app}\ro-RO\*.mui"
Type: dirifempty; Name: "{app}\ro-RO"
Type: files; Name: "{app}\sk-SK\*.mui"
Type: dirifempty; Name: "{app}\sk-SK"
Type: files; Name: "{app}\sl-SI\*.mui"
Type: dirifempty; Name: "{app}\sl-SI"
Type: files; Name: "{app}\sq-AL\*.mui"
Type: dirifempty; Name: "{app}\sq-AL"
Type: files; Name: "{app}\sr-Cyrl-BA\*.mui"
Type: dirifempty; Name: "{app}\sr-Cyrl-BA"
Type: files; Name: "{app}\sr-Cyrl-RS\*.mui"
Type: dirifempty; Name: "{app}\sr-Cyrl-RS"
Type: files; Name: "{app}\sr-Latn-RS\*.mui"
Type: dirifempty; Name: "{app}\sr-Latn-RS"
Type: files; Name: "{app}\sv-SE\*.mui"
Type: dirifempty; Name: "{app}\sv-SE"
Type: files; Name: "{app}\ta-IN\*.mui"
Type: dirifempty; Name: "{app}\ta-IN"
Type: files; Name: "{app}\te-IN\*.mui"
Type: dirifempty; Name: "{app}\te-IN"
Type: files; Name: "{app}\th-TH\*.mui"
Type: dirifempty; Name: "{app}\th-TH"
Type: files; Name: "{app}\tr-TR\*.mui"
Type: dirifempty; Name: "{app}\tr-TR"
Type: files; Name: "{app}\tt-RU\*.mui"
Type: dirifempty; Name: "{app}\tt-RU"
Type: files; Name: "{app}\ug-CN\*.mui"
Type: dirifempty; Name: "{app}\ug-CN"
Type: files; Name: "{app}\uk-UA\*.mui"
Type: dirifempty; Name: "{app}\uk-UA"
Type: files; Name: "{app}\ur-PK\*.mui"
Type: dirifempty; Name: "{app}\ur-PK"
Type: files; Name: "{app}\uz-Latn-UZ\*.mui"
Type: dirifempty; Name: "{app}\uz-Latn-UZ"
Type: files; Name: "{app}\vi-VN\*.mui"
Type: dirifempty; Name: "{app}\vi-VN"
Type: files; Name: "{app}\zh-CN\*.mui"
Type: dirifempty; Name: "{app}\zh-CN"
Type: files; Name: "{app}\zh-TW\*.mui"
Type: dirifempty; Name: "{app}\zh-TW"

[Files]
Source: "{#PublishDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; Register Windows Event Log source for scheduled backup reporting (EventCreate.exe supports IDs 1..1000 cleanly).
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\AdminConsoleFor1C"; ValueType: expandsz; ValueName: "EventMessageFile"; ValueData: "%SystemRoot%\System32\EventCreate.exe"; Flags: uninsdeletekey
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\AdminConsoleFor1C"; ValueType: dword; ValueName: "TypesSupported"; ValueData: "7"

[Icons]
Name: "{autoprograms}\{#DisplayName}"; Filename: "{app}\AdminConsoleFor1C.App.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\{#DisplayName}"; Filename: "{app}\AdminConsoleFor1C.App.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\AdminConsoleFor1C.App.exe"; Description: "{cm:LaunchProgram,{#DisplayName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\AdminConsoleFor1C.App.exe"; Flags: nowait runasoriginaluser; Check: ShouldLaunchAfterSilentUpdate

[CustomMessages]
russian.NewerVersion=Уже установлена более новая версия. Установка предыдущей версии отменена.
english.NewerVersion=A newer version is already installed. Downgrade was cancelled.

[Code]
function ShouldLaunchAfterSilentUpdate(): Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:LAUNCHAFTERUPDATE|0}') = '1');
end;

function InitializeSetup(): Boolean;
var
  InstalledVersion: String;
  OldVersion, NewVersion: Int64;
begin
  Result := True;
  if RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#InstallerId}_is1',
    'DisplayVersion', InstalledVersion) and StrToVersion(InstalledVersion, OldVersion) and
    StrToVersion('{#ReleaseVersion}', NewVersion) then
  begin
    if ComparePackedVersion(OldVersion, NewVersion) > 0 then
    begin
      SuppressibleMsgBox(CustomMessage('NewerVersion'), mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;
