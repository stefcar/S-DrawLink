; ==========================================================================
;  S-DrawLink - script dell'installer (Inno Setup 6)
;  Compilato da build.bat, una volta per ciascun pacchetto:
;    ISCC.exe /DKind=PC      /DArch=x64   /DAppVersion=0.5.0.1 /DSourceDir=... S-DrawLink.iss
;    ISCC.exe /DKind=Surface /DArch=x64   ...
;    ISCC.exe /DKind=Surface /DArch=arm64 ...
;  - installazione nella cartella Programmi (serve l'amministratore)
;  - .NET 10 Desktop Runtime NON incluso: se manca viene scaricato da Microsoft e installato
;  - italiano e inglese: propone la lingua di Windows e la passa a S-DrawLink nel registro
;  - stesso AppId di PenLink (nome fino alla 0.4): l'installazione sostituisce PenLink e ne toglie
;    cartella, collegamenti, regola del firewall, avvio automatico e attività pianificate
; ==========================================================================

#ifndef AppVersion
  #define AppVersion "0.0.0.0"
#endif
#ifndef Kind
  #define Kind "PC"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\S-DrawLink-" + Kind + "-" + Arch
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#if Kind == "PC"
  #define AppName "S-DrawLink"
  #define AppExe "S-DrawLink.exe"
  #define OldName "PenLink"
  #define OldExe "PenLink.exe"
  #define AppIdGuid "{{3B7E1C42-6A9D-4F18-8E2B-0C5D7A9F1E63}"
#else
  #define AppName "S-DrawLink Surface"
  #define AppExe "S-DrawLink-Surface.exe"
  #define OldName "PenLink Surface"
  #define OldExe "PenLinkSurface.exe"
  #define AppIdGuid "{{9D4A2E71-3C58-4B06-A1F7-6E2B8C0D5F94}"
#endif

#define DotNetMajor "10"
; link sempre aggiornato all'ultima versione 10.0.x del Desktop Runtime
#define DotNetUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-" + Arch + ".exe"
; riserva, versione fissa
#define DotNetUrlFallback "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-" + Arch + ".exe"
#define DotNetPage "https://dotnet.microsoft.com/download/dotnet/10.0"

[Setup]
AppId={#AppIdGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Stefano C.
AppCopyright=© Stefano C.
VersionInfoCompany=Stefano C.
VersionInfoCopyright=© Stefano C.
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName}
DefaultDirName={autopf}\{#AppName}
; la cartella di PenLink non va riusata: il programma ora sta in "{#AppName}"
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=S-DrawLink-{#Kind}-{#Arch}-Setup-{#AppVersion}
SetupIconFile=s-drawlink.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage

[Languages]
; la prima vale quando la lingua di Windows non è tra queste
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"

[CustomMessages]
en.Shortcuts=Shortcuts:
it.Shortcuts=Collegamenti:
en.DesktopIcon=Create a desktop icon
it.DesktopIcon=Crea un'icona sul desktop
en.StartupGroup=Startup:
it.StartupGroup=Avvio:
en.AutoStart=Start S-DrawLink when signing in to Windows (in the background, next to the clock)
it.AutoStart=Avvia S-DrawLink all'accesso a Windows (in background, accanto all'orologio)
en.Launch=Start %1
it.Launch=Avvia %1
en.DlTitolo=.NET download
it.DlTitolo=Download di .NET
en.DlTesto=%1 needs the Microsoft .NET 10 Desktop Runtime, which is not on this PC.
it.DlTesto=%1 richiede il .NET 10 Desktop Runtime di Microsoft, che non è presente su questo PC.
en.DotNetInst=Installing .NET 10 Desktop Runtime...
it.DotNetInst=Installazione di .NET 10 Desktop Runtime...
en.DlErrore=.NET 10 Desktop Runtime could not be downloaded (an Internet connection is required).%n%nOpen the Microsoft page to download it by hand? %1 setup continues anyway.
it.DlErrore=Non è stato possibile scaricare .NET 10 Desktop Runtime (serve una connessione a Internet).%n%nVuoi aprire la pagina di Microsoft per scaricarlo a mano? L'installazione di %1 continua comunque.
en.DotNetErrore=.NET 10 Desktop Runtime was not installed.%n%1 will be installed, but it needs .NET to start: Windows will offer to download it the first time.
it.DotNetErrore=.NET 10 Desktop Runtime non è stato installato.%n%1 verrà installato, ma per avviarlo serve .NET: al primo avvio Windows proporrà di scaricarlo.
en.EliminaDati=Also delete S-DrawLink settings, paired devices and logs?%n(%1)
it.EliminaDati=Vuoi eliminare anche impostazioni, abbinamenti e log di S-DrawLink?%n(%1)

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Shortcuts}"
#if Kind == "PC"
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:StartupGroup}"
#endif

[InstallDelete]
; PenLink, il nome fino alla versione 0.4
Type: filesandordirs; Name: "{autopf}\{#OldName}"
Type: files; Name: "{autoprograms}\{#OldName}.lnk"
Type: files; Name: "{autodesktop}\{#OldName}.lnk"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "data\*"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; lingua confermata qui: S-DrawLink la usa finché non se ne sceglie un'altra nel programma
Root: HKLM; Subkey: "Software\S-DrawLink"; ValueType: string; ValueName: "Lingua"; ValueData: "{language}"; Flags: uninsdeletekey
#if Kind == "PC"
; avvio automatico (lo stesso valore che imposta S-DrawLink da Informazioni › Avvio)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "S-DrawLink"; ValueData: """{app}\{#AppExe}"" --background"; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "S-DrawLink"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "PenLink"; Flags: deletevalue dontcreatekey
#endif

[Run]
#if Kind == "PC"
; regola del firewall: il Surface deve poter trovare e raggiungere il PC su qualsiasi rete (anche via cavo)
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PenLink"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""S-DrawLink"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""S-DrawLink"" dir=in action=allow program=""{app}\{#AppExe}"" enable=yes profile=any"; Flags: runhidden waituntilterminated
; attività pianificate del monitor virtuale create da PenLink: S-DrawLink le ricrea con il nuovo percorso
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""PenLink\Monitor virtuale acceso"" /F"; Flags: runhidden waituntilterminated
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""PenLink\Monitor virtuale spento"" /F"; Flags: runhidden waituntilterminated
#endif
Filename: "{app}\{#AppExe}"; Description: "{cm:Launch,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "KillApp"
#if Kind == "PC"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""S-DrawLink"""; Flags: runhidden; RunOnceId: "Firewall"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""S-DrawLink\VirtualMonitorOn"" /F"; Flags: runhidden; RunOnceId: "TaskOn"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""S-DrawLink\VirtualMonitorOff"" /F"; Flags: runhidden; RunOnceId: "TaskOff"
#endif

[Code]
var
  DownloadPage: TDownloadWizardPage;

{ Il .NET Desktop Runtime 10 è già installato? Si cerca nelle cartelle standard di dotnet. }
function DotNetDesktopInstalled(): Boolean;
var
  FindRec: TFindRec;
  Roots: array of String;
  I: Integer;
begin
  Result := False;
  SetArrayLength(Roots, 2);
  Roots[0] := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\');
  Roots[1] := ExpandConstant('{localappdata}\Microsoft\dotnet\shared\Microsoft.WindowsDesktop.App\');
  for I := 0 to GetArrayLength(Roots) - 1 do
  begin
    if FindFirst(Roots[I] + '{#DotNetMajor}.*', FindRec) then
    begin
      try
        repeat
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          begin
            Result := True;
            Exit;
          end;
        until not FindNext(FindRec);
      finally
        FindClose(FindRec);
      end;
    end;
  end;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(CustomMessage('DlTitolo'), FmtMessage(CustomMessage('DlTesto'), ['{#AppName}']),
    @OnDownloadProgress);
end;

function DownloadRuntime(): Boolean;
begin
  Result := False;
  DownloadPage.Clear;
  DownloadPage.Add('{#DotNetUrl}', 'dotnet-desktop-runtime.exe', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      Result := True;
    except
      Log('Download dal link principale non riuscito: ' + GetExceptionMessage);
      DownloadPage.Clear;
      DownloadPage.Add('{#DotNetUrlFallback}', 'dotnet-desktop-runtime.exe', '');
      try
        DownloadPage.Download;
        Result := True;
      except
        Log('Download di riserva non riuscito: ' + GetExceptionMessage);
      end;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

function InstallRuntime(): Boolean;
var
  ResultCode: Integer;
  Installer: String;
begin
  Result := False;
  Installer := ExpandConstant('{tmp}\dotnet-desktop-runtime.exe');
  WizardForm.StatusLabel.Caption := CustomMessage('DotNetInst');
  if Exec(Installer, '/install /quiet /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0) or (ResultCode = 3010) or (ResultCode = 1638) or DotNetDesktopInstalled()
  else
    Log('Avvio dell''installazione di .NET non riuscito: ' + SysErrorMessage(ResultCode));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCodeDummy: Integer;
begin
  Result := True;
  if (CurPageID = wpReady) and not DotNetDesktopInstalled() then
  begin
    if not DownloadRuntime() then
    begin
      if MsgBox(FmtMessage(CustomMessage('DlErrore'), ['{#AppName}']), mbConfirmation, MB_YESNO) = IDYES then
        ShellExecAsOriginalUser('open', '{#DotNetPage}', '', '', SW_SHOWNORMAL, ewNoWait, ResultCodeDummy);
      Exit;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssInstall) and not DotNetDesktopInstalled() and FileExists(ExpandConstant('{tmp}\dotnet-desktop-runtime.exe')) then
  begin
    if not InstallRuntime() then
      MsgBox(FmtMessage(CustomMessage('DotNetErrore'), ['{#AppName}']), mbError, MB_OK);
  end;
end;

{ PenLink (versioni fino alla 0.4) e S-DrawLink vanno chiusi prima di installare. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  R: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#OldExe}', '', SW_HIDE, ewWaitUntilTerminated, R);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, R);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\S-DrawLink');
    if DirExists(DataDir) and not UninstallSilent then
      if MsgBox(FmtMessage(CustomMessage('EliminaDati'), [DataDir]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
