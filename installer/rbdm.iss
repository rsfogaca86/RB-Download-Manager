; Instalador do RB Download Manager (Inno Setup 6).
; Gerado por scripts/publicar.ps1, que informa a versão e a pasta do pacote universal:
;   ISCC.exe /DAppVersion=0.5.0 /DSourceDir=..\dist\RBDM-0.5.0-win-x86-x64-autonomo /DOutputDir=..\dist\Entrega rbdm.iss

#ifndef AppVersion
  #error Informe /DAppVersion=X.Y.Z
#endif
#ifndef SourceDir
  #error Informe /DSourceDir com a pasta do pacote universal
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\Entrega"
#endif

#define AppName "RB Download Manager"
#define AppExe "RBDM.exe"
#define BridgeHost "com.rbdownloadmanager.bridge"

[Setup]
AppId={{33DC326A-B079-4A9D-82DD-136F03A802C3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=RB
AppPublisherURL=https://github.com/rsfogaca86/RB-Download-Manager
AppSupportURL=https://github.com/rsfogaca86/RB-Download-Manager/issues
AppUpdatesURL=https://github.com/rsfogaca86/RB-Download-Manager/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
; Instalação só para a conta atual: não pede administrador e permite que o RBDM se atualize sozinho.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
OutputDir={#OutputDir}
OutputBaseFilename=RBDM-Setup-{#AppVersion}
SetupIconFile=..\src\Rbdm.Desktop\Rbdm.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
MinVersion=10.0

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Registra a ponte dos navegadores (Native Messaging) apontando para esta instalação.
Filename: "{app}\{#AppExe}"; Parameters: "--register"; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Devolve os links magnet e os arquivos .torrent, só se ainda forem do RBDM.
Filename: "{app}\{#AppExe}"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "RBDMTorrents"

[Registry]
; Remove na desinstalação o início com o Windows e o registro da ponte criados pelo aplicativo.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "RBDM"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Google\Chrome\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Opera Software\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Opera Software\Opera Stable\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Mozilla\NativeMessagingHosts\{#BridgeHost}"; Flags: uninsdeletekey dontcreatekey

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\RBDM\tools"
; Pasta fixa da extensão e manifestos da ponte criados pelo aplicativo.
Type: filesandordirs; Name: "{localappdata}\RBDM\extensao"
Type: filesandordirs; Name: "{localappdata}\RBDM\integration"
