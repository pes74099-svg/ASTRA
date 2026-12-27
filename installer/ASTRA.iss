; ASTRA — установщик Inno Setup 6 (per-user, без прав администратора).
; Сборка: ISCC.exe /DMyAppVersion=1.2.7 /DMySourceDir=C:/path/to/ASTRA-1.2.7-win-x64-portable /Odist installer\ASTRA.iss

#ifndef MyAppVersion
  #define MyAppVersion "1.2.7"
#endif
#ifndef MySourceDir
  #define MySourceDir "..\..\stage-portable\ASTRA-" + MyAppVersion + "-win-x64-portable"
#endif

#define MyAppName "ASTRA"
#define MyAppPublisher "ASTRA"
#define MyAppURL "https://pes74099-svg.github.io/"
#define MyAppExeName "ASTRA.exe"

[Setup]
AppId={{B7E1D4B2-5C1B-4C1E-9E7A-6A1D2E3F4A5B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL=https://github.com/pes74099-svg/ASTRA/issues
AppUpdatesURL=https://github.com/pes74099-svg/ASTRA/releases
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoDescription={#MyAppName} {#MyAppVersion} — спокойный браузер для Windows
DefaultDirName={autopf}\ASTRA
DefaultGroupName=ASTRA
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=ASTRA-{#MyAppVersion}-win-x64-setup
SetupIconFile=..\Assets\astra.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
WizardStyle=modern
WizardImageFile=wizard-large.bmp
WizardSmallImageFile=wizard-small.bmp
WizardImageStretch=yes
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
MinVersion=10.0.17763

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.CreateDesktopIcon=Создать ярлык на рабочем столе
english.CreateDesktopIcon=Create a desktop shortcut
russian.LaunchAfterInstall=Запустить ASTRA
english.LaunchAfterInstall=Launch ASTRA
russian.WebView2MissingTitle=Нужен компонент WebView2
english.WebView2MissingTitle=WebView2 Runtime is required
russian.WebView2Missing=Для работы ASTRA необходим Microsoft Edge WebView2 Runtime.%n%nОн уже входит в Windows 11 и большинство сборок Windows 10, но на этом компьютере не найден.%n%nОткрыть официальную страницу загрузки WebView2? После установки компонента можно продолжить установку ASTRA.
english.WebView2Missing=ASTRA requires Microsoft Edge WebView2 Runtime.%n%nIt is included in Windows 11 and most Windows 10 PCs, but was not found on this computer.%n%nOpen the official WebView2 download page? You can continue installing ASTRA after installing the runtime.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "portable.flag"

[Icons]
Name: "{autoprograms}\ASTRA"; Filename: "{app}\{#MyAppExeName}"; Comment: "ASTRA - спокойный браузер"
Name: "{autodesktop}\ASTRA"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Comment: "ASTRA - спокойный браузер"

[Registry]
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA"; ValueType: string; ValueName: ""; ValueData: "ASTRA"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "ASTRA"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "ASTRA — спокойный браузер для Windows с живой новой вкладкой"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\URLAssociations"; ValueType: string; ValueName: "http"; ValueData: "ASTRAURL"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\URLAssociations"; ValueType: string; ValueName: "https"; ValueData: "ASTRAURL"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\FileAssociations"; ValueType: string; ValueName: ".htm"; ValueData: "ASTRAHTML"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\FileAssociations"; ValueType: string; ValueName: ".html"; ValueData: "ASTRAHTML"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\FileAssociations"; ValueType: string; ValueName: ".shtml"; ValueData: "ASTRAHTML"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\FileAssociations"; ValueType: string; ValueName: ".xhtml"; ValueData: "ASTRAHTML"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\Capabilities\StartMenu"; ValueType: string; ValueName: "StartMenuInternet"; ValueData: "ASTRA"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Clients\StartMenuInternet\ASTRA\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"""
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "ASTRA"; ValueData: "Software\Clients\StartMenuInternet\ASTRA\Capabilities"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\ASTRAURL"; ValueType: string; ValueName: ""; ValueData: "ASTRA URL"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ASTRAURL"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\ASTRAURL"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "ASTRA URL"
Root: HKCU; Subkey: "Software\Classes\ASTRAURL\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\ASTRAURL\shell"; ValueType: string; ValueName: ""; ValueData: "open"
Root: HKCU; Subkey: "Software\Classes\ASTRAURL\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\ASTRAHTML"; ValueType: string; ValueName: ""; ValueData: "ASTRA HTML Document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ASTRAHTML"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "ASTRA HTML Document"
Root: HKCU; Subkey: "Software\Classes\ASTRAHTML\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\ASTRAHTML\shell"; ValueType: string; ValueName: ""; ValueData: "open"
Root: HKCU; Subkey: "Software\Classes\ASTRAHTML\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchAfterInstall}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WebView2ClientGuid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function WebView2VersionFromRegistry(RootKey: Integer; const SubKey: String): String;
var
  Ver: String;
begin
  Result := '';
  if RegQueryStringValue(RootKey, SubKey + '\' + WebView2ClientGuid, 'pv', Ver) then
    Result := Trim(Ver);
end;

function IsWebView2Installed(): Boolean;
var
  Ver: String;
begin
  Ver := WebView2VersionFromRegistry(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients');
  if Ver = '' then Ver := WebView2VersionFromRegistry(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients');
  if Ver = '' then Ver := WebView2VersionFromRegistry(HKCU, 'Software\Microsoft\EdgeUpdate\Clients');
  Result := (Ver <> '') and (Ver <> '0.0.0.0');
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not IsWebView2Installed() then
  begin
    if MsgBox(ExpandConstant('{cm:WebView2Missing}'), mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;
