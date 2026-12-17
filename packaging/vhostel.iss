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
pl.RemoveTitle=Co zrobić z pobranymi składnikami i danymi?
en.RemoveTitle=What should happen to the downloaded components and data?
de.RemoveTitle=Was soll mit den heruntergeladenen Komponenten und Daten geschehen?
pl.RemoveText=Leżą w katalogu %1. Pliki Twoich stron pozostaną w każdym przypadku.
en.RemoveText=They are stored in %1. Files of your sites stay in every case.
de.RemoveText=Sie liegen in %1. Dateien Ihrer Websites bleiben in jedem Fall erhalten.
pl.RemoveComponents=Usuń składniki%nPHP, serwery i narzędzia. Bazy danych i ustawienia zostaną.
en.RemoveComponents=Remove components%nPHP, servers and tools. Databases and settings stay.
de.RemoveComponents=Komponenten entfernen%nPHP, Server und Werkzeuge. Datenbanken und Einstellungen bleiben.
pl.RemoveEverything=Usuń wszystko%nTakże bazy danych, ich kopie i ustawienia.
en.RemoveEverything=Remove everything%nIncluding databases, their copies and settings.
de.RemoveEverything=Alles entfernen%nAuch Datenbanken, ihre Kopien und Einstellungen.
pl.RemoveNothing=Zostaw wszystko%nPo ponownej instalacji Vhostel będzie działał jak teraz.
en.RemoveNothing=Keep everything%nAfter another installation Vhostel will work as it does now.
de.RemoveNothing=Alles behalten%nNach einer erneuten Installation funktioniert Vhostel wie jetzt.
pl.RemoveConfirm=Bazy danych, ich kopie i ustawienia zostaną trwale usunięte. Tego nie da się cofnąć. Usunąć wszystko?
en.RemoveConfirm=Databases, their copies and settings will be deleted permanently. This cannot be undone. Remove everything?
de.RemoveConfirm=Datenbanken, ihre Kopien und Einstellungen werden endgültig gelöscht. Das lässt sich nicht rückgängig machen. Alles entfernen?
pl.Closing=Zamykanie Vhostela i usuwanie wybranych danych...
en.Closing=Closing Vhostel and removing the selected data...
de.Closing=Vhostel wird geschlossen und die gewählten Daten werden entfernt...
pl.RemoveIncomplete=Części plików nie udało się usunąć. Sprawdź katalog %1.
en.RemoveIncomplete=Some files could not be removed. Check the directory %1.
de.RemoveIncomplete=Einige Dateien konnten nicht entfernt werden. Prüfen Sie das Verzeichnis %1.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:Autostart}"; GroupDescription: "{cm:StartGroup}"
Name: "vc14"; Description: "{cm:Vc14}"; GroupDescription: "{cm:PackagesGroup}"
Name: "vc2012"; Description: "{cm:Vc2012}"; GroupDescription: "{cm:PackagesGroup}"
Name: "webview2"; Description: "{cm:WebView}"; GroupDescription: "{cm:PackagesGroup}"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs

; Downloaded versions, databases and settings. The program files themselves stay read-only for users.
; The uninstaller asks what to do with this directory, therefore it is never removed automatically.
[Dirs]
Name: "{app}\environment"; Permissions: users-modify; Flags: uninsneveruninstall

[Icons]
Name: "{group}\Vhostel"; Filename: "{app}\Vhostel.App.exe"; AppUserModelID: "Vhostel"
Name: "{autodesktop}\Vhostel"; Filename: "{app}\Vhostel.App.exe"; Tasks: desktopicon; AppUserModelID: "Vhostel"

; Name and logo used by notifications; written by the program on its first start.
[Registry]
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\Vhostel"; Flags: dontcreatekey uninsdeletekey
; Identifier of earlier versions.
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\Beziworld.Vhostel"; ValueType: none; Flags: deletekey

[Run]
Filename: "{app}\vhostel.exe"; Parameters: "autostart on"; Flags: runhidden runasoriginaluser; Tasks: autostart
Filename: "{app}\Vhostel.App.exe"; Description: "{cm:LaunchProgram,Vhostel}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
{ Closing the question without an answer, and an unattended removal, keep all data. }
function ChosenRemoval: String;
var
  Data: String;
begin
  Result := 'nothing';
  Data := ExpandConstant('{app}\environment');
  if UninstallSilent or not DirExists(Data) then
    Exit;
  case TaskDialogMsgBox(CustomMessage('RemoveTitle'), FmtMessage(CustomMessage('RemoveText'), [Data]), mbConfirmation, MB_YESNOCANCEL, [CustomMessage('RemoveComponents'), CustomMessage('RemoveEverything'), CustomMessage('RemoveNothing')], 0) of
    IDYES: Result := 'components';
    IDNO: if MsgBox(CustomMessage('RemoveConfirm'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        Result := 'everything';
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Arguments: String;
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    { The program closes itself, reverses its changes in Windows and removes the data while its files still exist. }
    Arguments := '--home "' + ExpandConstant('{app}\environment') + '" remove-program ' + ChosenRemoval;
    if UninstallSilent then
      Arguments := Arguments + ' --silent';
    UninstallProgressForm.StatusLabel.Caption := CustomMessage('Closing');
    if (not Exec(ExpandConstant('{app}\vhostel.exe'), Arguments, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0)) and not UninstallSilent then
      MsgBox(FmtMessage(CustomMessage('RemoveIncomplete'), [ExpandConstant('{app}\environment')]), mbInformation, MB_OK);
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    DeleteFile(ExpandConstant('{app}\uninstalled.marker'));
    RemoveDir(ExpandConstant('{app}'));
  end;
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

{ Files in use would block the update, so the program and its services are closed first. Versions without the command "shutdown" only stop the services. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\vhostel.exe')) then
    if not ExecAsOriginalUser(ExpandConstant('{app}\vhostel.exe'), 'shutdown', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      ExecAsOriginalUser(ExpandConstant('{app}\vhostel.exe'), 'stop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
