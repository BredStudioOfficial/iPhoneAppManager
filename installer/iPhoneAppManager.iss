; Compile using Inno Setup 6.7.4. The application is already self-contained.
#define AppName "iPhone App Manager"
#define AppVersion Trim(FileRead(FileOpen(AddBackslash(SourcePath) + "..\VERSION")))
#define Root AddBackslash(SourcePath) + ".."

[Setup]
AppId={{895B1676-0138-44F6-9246-F3CBC8EE913E}
AppName={#AppName}
AppPublisher=Bred Studio
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
DefaultDirName={localappdata}\Programs\iPhone App Manager
DefaultGroupName={#AppName}
AllowNoIcons=yes
DisableProgramGroupPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
OutputDir={#Root}\DIST
OutputBaseFilename=iPhoneAppManager_Setup_{#AppVersion}_Windows_x64
SetupIconFile={#Root}\src\App.UI\app.ico
UninstallDisplayIcon={app}\iPhoneAppManager.exe
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppNumericVersion}.0
VersionInfoDescription=Установка iPhone App Manager
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=110
SetupLogging=yes
CloseApplications=no
RestartApplications=no
AppMutex=Local\iPhoneAppManager-{username}
InfoBeforeFile={#Root}\installer\BEFORE_INSTALL_RU.txt
InfoAfterFile={#Root}\installer\AFTER_INSTALL_RU.txt
DisableWelcomePage=no
DisableDirPage=no
Uninstallable=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Ярлыки:"; Flags: unchecked

[Files]
Source: "{#Root}\RELEASE\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Root}\installer\AFTER_INSTALL_RU.txt"; DestDir: "{app}"; DestName: "УСТАНОВКА_И_ПРОВЕРКА.txt"; Flags: ignoreversion
Source: "{#Root}\installer\TEST_REPORT_INSTALLER.md"; DestDir: "{app}\resources"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\iPhoneAppManager.exe"; WorkingDir: "{app}"
Name: "{group}\Инструкция"; Filename: "{app}\УСТАНОВКА_И_ПРОВЕРКА.txt"
Name: "{group}\Удалить {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\iPhoneAppManager.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\iPhoneAppManager.exe"; Description: "Запустить iPhone App Manager"; Flags: nowait postinstall skipifsilent unchecked

; User accounts, tokens, IPA files, and the library live outside {app}.
; No [UninstallDelete] section: uninstall must preserve those user data.

