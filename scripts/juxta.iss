; The installer: scripts\build.ps1 -Installer runs this with Inno Setup 7 and passes the values it needs.
; For the current user by default, with no administrator prompt. IT departments can pass /ALLUSERS for Program Files.
#ifndef Version
  #error Run scripts\build.ps1 -Installer
#endif

#define Url "https://github.com/ckarwoski/Juxta-Windows"

[Setup]
; Never change this: it's how a newer version finds the older one.
AppId={{6912588F-55A7-454C-A07F-81FE09FD635F}
AppName=Juxta
AppVersion={#Version}
AppVerName=Juxta {#Version}
AppPublisher=Chris Karwoski
AppPublisherURL={#Url}
AppSupportURL={#Url}/issues
AppUpdatesURL={#Url}/releases
VersionInfoVersion={#FileVersion}
VersionInfoProductTextVersion={#Version}
AppCopyright={#Copyright}
PrivilegesRequired=lowest
; Not "dialog", which would ask everyone who the installation is for.
PrivilegesRequiredOverridesAllowed=commandline
; %LOCALAPPDATA%\Programs\Juxta, or C:\Program Files\Juxta with /ALLUSERS.
DefaultDirName={autopf}\Juxta
DisableDirPage=yes
DisableProgramGroupPage=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041
; Programs in use are found below instead: closing them could lose an unsaved comparison.
CloseApplications=no
ChangesAssociations=yes
ChangesEnvironment=yes
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
SetupIconFile=..\src\Juxta\Assets\Juxta.ico
UninstallDisplayName=Juxta
UninstallDisplayIcon={app}\Juxta.exe
OutputDir=..\build
OutputBaseFilename=Juxta-Windows-{#Version}-{#Arch}-setup

[Tasks]
Name: path; Description: "Add the juxta and juxta-diff commands to PATH"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Juxta"; Filename: "{app}\Juxta.exe"; Comment: "Compare two texts side by side"

; HKA is HKEY_CURRENT_USER, or HKEY_LOCAL_MACHINE with /ALLUSERS. Uninstalling takes .juxta away in the code below,
; since another program may have it by then.
[Registry]
Root: HKA; Subkey: "Software\Classes\.juxta"; ValueType: string; ValueData: "Juxta.Comparison"
Root: HKA; Subkey: "Software\Classes\Juxta.Comparison"; ValueType: string; ValueData: "Juxta comparison"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Juxta.Comparison\DefaultIcon"; ValueType: string; ValueData: """{app}\Juxta.exe"",0"
Root: HKA; Subkey: "Software\Classes\Juxta.Comparison\shell\open\command"; ValueType: string; ValueData: """{app}\Juxta.exe"" ""%1"""

; Not with /ALLUSERS: Juxta would run as administrator if setup was started that way, and couldn't take dropped files.
[Run]
Filename: "{app}\Juxta.exe"; Description: "Open Juxta"; Flags: postinstall nowait skipifsilent; Check: not IsAdminInstallMode

[Code]
// Windows doesn't let anything write to a program that's running, whoever runs it.
function IsInUse(Name: String): Boolean;
var
  Path: String;
  Tries: Integer;
begin
  Path := ExpandConstant('{app}\') + Name;
  Result := FileExists(Path);
  // More than once, since a virus scanner may have it open for a moment.
  for Tries := 1 to 5 do
    if Result then
      try
        TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone).Free;
        Result := False;
      except
        Sleep(200);
      end;
end;

function Running: String;
begin
  Result := '';
  if IsInUse('Juxta.exe') then Result := 'Juxta'
  else if IsInUse('bin\juxta.exe') then Result := 'The juxta command'
  else if IsInUse('bin\juxta-diff.exe') then Result := 'The juxta-diff command';
  if Result <> '' then Result := Result + ' is running. Save your work and close it, then try again.';
end;

// Setup shows the text and stops, with exit code 7 when it's silent.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := Running;
end;

// False stops uninstalling, with exit code 1.
function InitializeUninstall: Boolean;
var
  Message: String;
begin
  repeat
    Message := Running;
    Result := Message = '';
  until Result or UninstallSilent or (MsgBox(Message, mbError, MB_RETRYCANCEL) <> IDRETRY);
end;

// Files an older version had and this one doesn't would stay otherwise. Only in Juxta's usual folder: with /DIR=,
// other things may be in there.
procedure DeleteOldFiles;
var
  Folder: String;
  Found: TFindRec;
begin
  Folder := ExpandConstant('{app}');
  if (CompareText(Folder, ExpandConstant('{autopf}\Juxta')) <> 0) or not FileExists(Folder + '\Juxta.exe') then Exit;
  if FindFirst(Folder + '\*', Found) then
  try
    repeat
      if (Found.Name <> '.') and (Found.Name <> '..') and (Pos('unins', Lowercase(Found.Name)) <> 1) then
        DelTree(Folder + '\' + Found.Name, Found.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0, True, True);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

// Everything else in PATH stays exactly as it was, blank entries and ones like %USERPROFILE%\bin included.
procedure SetPath(Add: Boolean);
var
  Root, Start: Integer;
  Key, Folder, Old, New: String;
begin
  if IsAdminInstallMode then
  begin
    Root := HKEY_LOCAL_MACHINE;
    Key := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end
  else
  begin
    Root := HKEY_CURRENT_USER;
    Key := 'Environment';
  end;
  Folder := ExpandConstant('{app}\bin');
  Old := '';
  // One that's there but can't be read mustn't be replaced.
  if not RegQueryStringValue(Root, Key, 'Path', Old) and RegValueExists(Root, Key, 'Path') then
  begin
    Log('PATH could not be read, so it was left alone.');
    Exit;
  end;
  New := Old;
  Start := Pos(';' + Lowercase(Folder) + ';', ';' + Lowercase(Old) + ';');
  if Add and (Start = 0) then
  begin
    if Old <> '' then New := Old + ';';
    New := New + Folder;
  end;
  if not Add then
    while Start > 0 do
    begin
      // The entry goes with the semicolon before it, or the one after it if it's the first.
      if Start > 1 then Delete(New, Start - 1, Length(Folder) + 1)
      else Delete(New, 1, Length(Folder) + 1);
      Start := Pos(';' + Lowercase(Folder) + ';', ';' + Lowercase(New) + ';');
    end;
  if (New <> Old) and not RegWriteExpandStringValue(Root, Key, 'Path', New) then Log('PATH could not be changed.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then DeleteOldFiles;
  if CurStep = ssPostInstall then SetPath(WizardIsTaskSelected('path'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Kind: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  SetPath(False);
  if RegQueryStringValue(HKA, 'Software\Classes\.juxta', '', Kind) and (Kind = 'Juxta.Comparison') then
  begin
    RegDeleteValue(HKA, 'Software\Classes\.juxta', '');
    RegDeleteKeyIfEmpty(HKA, 'Software\Classes\.juxta');
  end;
end;
