; MoLiM's setup (Inno Setup 6). Built by build\make-setup.ps1, which passes AppVersion and PublishDir.
; The user's data (sources, library, keys, cache and the logs for Undo) is in %LOCALAPPDATA%\MoLiM. The setup
; never writes, replaces or removes anything there, not even on uninstall.

#ifndef AppVersion
  #error Build this with build\make-setup.ps1
#endif

[Setup]
; Identifies MoLiM in every version: never change it, or an upgrade becomes a second installation.
AppId={{9D3E5C52-6F0B-4B8E-A1C7-52B0E47F8D16}
AppName=MoLiM
AppVersion={#AppVersion}
AppVerName=MoLiM {#AppVersion}
AppPublisher=MoLiM
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\MoLiM
UsePreviousAppDir=yes
DisableDirPage=no
DisableProgramGroupPage=yes
OutputDir=out
OutputBaseFilename=MoLiM-Setup-{#AppVersion}
SetupIconFile=..\dotnet\Molim.Desktop\MoLiM.ico
UninstallDisplayIcon={app}\MoLiM.exe
UninstallDisplayName=MoLiM
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Held by every running MoLiM (SingleInstance.cs). Setup and uninstall ask to close it and wait; they never
; close it themselves, because it may be in the middle of a change in a library.
AppMutex=MoLiM-running-7C0B
CloseApplications=no
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\MoLiM"; Filename: "{app}\MoLiM.exe"; WorkingDir: "{app}"; Comment: "Movies and series"
Name: "{autodesktop}\MoLiM"; Filename: "{app}\MoLiM.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\MoLiM.exe"; WorkingDir: "{app}"; Description: "Start MoLiM now"; Flags: nowait postinstall skipifsilent

[Messages]
FinishedLabel=MoLiM is installed.%n%nYour source folders, the library and the history for Undo are kept apart from the program. Setups and uninstalling never touch them.

[Code]
{ The program and the data must not be in one folder, or one inside the other. }
function OverlapsData(Dir: String): Boolean;
var
  Data: String;
begin
  Data := AddBackslash(Lowercase(ExpandConstant('{localappdata}\MoLiM')));
  Dir := AddBackslash(Lowercase(ExpandFileName(Dir)));
  Result := (Pos(Data, Dir) = 1) or (Pos(Dir, Data) = 1);
end;

const
  Overlap = 'MoLiM keeps your data in this folder or below it. Choose another folder for the program.';

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and OverlapsData(WizardDirValue) then
  begin
    SuppressibleMsgBox(Overlap, mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if OverlapsData(WizardDirValue) then
    Result := Overlap;
end;
