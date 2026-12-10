; Installeur Windows de Medgeek (Inno Setup 6, gratuit).
; Compilé automatiquement par GitHub Actions : ISCC /DAppVersion=1.0.N packaging\Medgeek.iss
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6F3C2A51-8E0B-4E52-9C6B-4D1B7A3F5C21}
AppName=Medgeek
AppVersion={#AppVersion}
AppVerName=Medgeek {#AppVersion}
AppPublisher=CLIC 58
AppPublisherURL=https://github.com/Yowann9/Medgeek
AppSupportURL=https://github.com/Yowann9/Medgeek
AppCopyright=© CLIC 58
VersionInfoVersion={#AppVersion}
VersionInfoCompany=CLIC 58
VersionInfoDescription=Installation de Medgeek
DefaultDirName={autopf}\Medgeek
DefaultGroupName=Medgeek
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\installer
OutputBaseFilename=Medgeek-Setup
SetupIconFile=art\Medgeek.ico
UninstallDisplayIcon={app}\Medgeek.exe
UninstallDisplayName=Medgeek
WizardStyle=modern
WizardImageFile=art\wizard-large.bmp
WizardSmallImageFile=art\wizard-small.bmp
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,Lancer-test-auto.cmd,autotest\*,logs\*"

[Dirs]
; Medgeek écrit ses réglages, journaux et rapports à côté de l'exe : dossier modifiable
Name: "{app}"; Permissions: users-modify

[Icons]
Name: "{group}\Medgeek"; Filename: "{app}\Medgeek.exe"; Comment: "Maintenance et diagnostic du PC"
Name: "{group}\Désinstaller Medgeek"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Medgeek"; Filename: "{app}\Medgeek.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Medgeek.exe"; Description: "Lancer Medgeek"; Flags: nowait postinstall skipifsilent shellexec

[UninstallDelete]
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{app}\autotest"
