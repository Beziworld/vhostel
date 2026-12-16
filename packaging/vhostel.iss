; Vhostel installer (Inno Setup 6). Build: packaging/build-installer.ps1
;
; The program carries its own .NET runtime. Missing Microsoft packages (Visual C++, WebView2)
; are downloaded by the program itself, which verifies their signatures before running them.

#ifndef Version
  #error Pass the version with /DVersion=x.y.z
#endif

[Setup]
AppId={{6E0B1B55-0C8F-4C57-9C39-5D0C3F6C1A77}
AppName=Vhostel
AppVersion={#Version}
AppPublisher=Beziworld
AppPublisherURL=https://github.com/Beziworld/vhostel
DefaultDirName={autopf}\Vhostel
DefaultGroupName=Vhostel
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=Vhostel-{#Version}-x64-setup
SetupIconFile=..\src\Vhostel.App\vhostel.ico
UninstallDisplayIcon={app}\Vhostel.App.exe
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
pl.PackagesGroup=Wymagane pakiety Microsoft (pobierane, jeśli ich brakuje):
en.PackagesGroup=Required Microsoft packages (downloaded when missing):
de.PackagesGroup=Benötigte Microsoft-Pakete (werden bei Bedarf heruntergeladen):
pl.Vc14=Visual C++ 2015-2022: PHP 7.0 i nowsze, bazy danych
en.Vc14=Visual C++ 2015-2022: PHP 7.0 and newer, databases
de.Vc14=Visual C++ 2015-2022: PHP 7.0 und neuer, Datenbanken
pl.Vc2012=Visual C++ 2012: PHP 5.6
en.Vc2012=Visual C++ 2012: PHP 5.6
de.Vc2012=Visual C++ 2012: PHP 5.6
pl.WebView=Edge WebView2: okno programu
en.WebView=Edge WebView2: program window
de.WebView=Edge WebView2: Programmfenster
pl.StartGroup=Uruchamianie:
en.StartGroup=Startup:
de.StartGroup=Start:
pl.Autostart=Uruchamiaj usługi po zalogowaniu do Windows
en.Autostart=Start services after signing in to Windows
de.Autostart=Dienste nach der Windows-Anmeldung starten
pl.Installing=Pobieranie i instalacja: %1
en.Installing=Downloading and installing: %1
de.Installing=Herunterladen und Installieren: %1
pl.PackageFailed=Nie udało się zainstalować pakietu %1. Program pozwoli go pobrać później w Ustawieniach.
en.PackageFailed=Package %1 could not be installed. You can download it later in the program settings.
de.PackageFailed=Paket %1 konnte nicht installiert werden. Sie können es später in den Programmeinstellungen herunterladen.

pl.AsciiOnly=PHP nie działa w katalogu z polskimi znakami. Wybierz ścieżkę bez nich, np. D:\Vhostel. Projekty mogą leżeć w dowolnym katalogu.
en.AsciiOnly=PHP does not work in a directory with non-English characters. Choose a path such as D:\Vhostel. Projects may be stored anywhere.
de.AsciiOnly=PHP funktioniert nicht in einem Verzeichnis mit Umlauten oder anderen Sonderzeichen. Wählen Sie einen Pfad wie D:\Vhostel. Projekte dürfen in jedem Verzeichnis liegen.
pl.DataStays=Pobrane wersje, bazy danych i ustawienia pozostaną w katalogu %1. Możesz go później usunąć ręcznie.
en.DataStays=Downloaded versions, databases and settings will stay in %1. You can delete that directory later.
de.DataStays=Heruntergeladene Versionen, Datenbanken und Einstellungen bleiben in %1. Sie können das Verzeichnis später löschen.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:Autostart}"; GroupDescription: "{cm:StartGroup}"
Name: "vc14"; Description: "{cm:Vc14}"; GroupDescription: "{cm:PackagesGroup}"
Name: "vc2012"; Description: "{cm:Vc2012}"; GroupDescription: "{cm:PackagesGroup}"
Name: "webview2"; Description: "{cm:WebView}"; GroupDescription: "{cm:PackagesGroup}"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs

; Downloaded versions, databases and settings. The program files themselves stay read-only for users.
; The directory is not listed for removal, so uninstalling keeps the databases.
[Dirs]
Name: "{app}\environment"; Permissions: users-modify; Flags: uninsneveruninstall

[Icons]
Name: "{group}\Vhostel"; Filename: "{app}\Vhostel.App.exe"; AppUserModelID: "Beziworld.Vhostel"
Name: "{autodesktop}\Vhostel"; Filename: "{app}\Vhostel.App.exe"; Tasks: desktopicon; AppUserModelID: "Beziworld.Vhostel"

; Name and logo used by notifications; written by the program on its first start.
[Registry]
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\Beziworld.Vhostel"; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\vhostel.exe"; Parameters: "autostart on"; Flags: runhidden runasoriginaluser; Tasks: autostart
Filename: "{app}\Vhostel.App.exe"; Description: "{cm:LaunchProgram,Vhostel}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\vhostel.exe"; Parameters: "autostart remove"; Flags: runhidden; RunOnceId: "Autostart"
Filename: "{app}\vhostel.exe"; Parameters: "stop"; Flags: runhidden; RunOnceId: "Stop"
Filename: "{app}\vhostel.exe"; Parameters: "dns --elevated off"; Flags: runhidden; RunOnceId: "Dns"
Filename: "{app}\vhostel.exe"; Parameters: "hosts clear"; Flags: runhidden; RunOnceId: "Hosts"
Filename: "{app}\vhostel.exe"; Parameters: "defender --elevated off"; Flags: runhidden; RunOnceId: "Defender"

[Code]
function InitializeUninstall: Boolean;
begin
  Result := SuppressibleMsgBox(FmtMessage(CustomMessage('DataStays'), [ExpandConstant('{app}\environment')]), mbInformation, MB_OKCANCEL, IDOK) = IDOK;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Index: Integer;
begin
  Result := True;
  if CurPageID = wpSelectDir then
    for Index := 1 to Length(WizardDirValue) do
      if Ord(WizardDirValue[Index]) > 126 then
      begin
        SuppressibleMsgBox(CustomMessage('AsciiOnly'), mbError, MB_OK, IDOK);
        Result := False;
        Exit;
      end;
end;

procedure InstallPackage(Id, Title: String);
var
  Code: Integer;
begin
  if not WizardIsTaskSelected(Id) then
    Exit;
  WizardForm.StatusLabel.Caption := FmtMessage(CustomMessage('Installing'), [Title]);
  if not Exec(ExpandConstant('{app}\vhostel.exe'), 'packages install ' + Id, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('PackageFailed'), [Title]), mbInformation, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    { The program starts in the language of the installer; an update keeps the language chosen later. }
    if not FileExists(ExpandConstant('{app}\environment\vhostel.yml')) then
      Exec(ExpandConstant('{app}\vhostel.exe'), 'language ' + ActiveLanguage, '', SW_HIDE, ewWaitUntilTerminated, Code);
    InstallPackage('vc14', 'Visual C++ 2015-2022');
    InstallPackage('vc2012', 'Visual C++ 2012');
    InstallPackage('webview2', 'Edge WebView2');
  end;
end;

{ Files in use would block the update, so running services are stopped first. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\vhostel.exe')) then
    ExecAsOriginalUser(ExpandConstant('{app}\vhostel.exe'), 'stop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
