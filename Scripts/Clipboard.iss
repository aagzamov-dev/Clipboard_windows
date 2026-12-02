#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef AppArchitecture
  #error AppArchitecture is required
#endif
#ifndef SourceDirectory
  #error SourceDirectory is required
#endif
#ifndef OutputDirectory
  #error OutputDirectory is required
#endif

[Setup]
AppId=Clipboard.Windows
AppName=Clipboard
AppVersion={#AppVersion}
AppPublisher=Clipboard
DefaultDirName={localappdata}\Programs\Clipboard
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.22000
#if AppArchitecture == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#elif AppArchitecture == "x64"
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#else
  #error Unsupported AppArchitecture
#endif
OutputDir={#OutputDirectory}
OutputBaseFilename=Clipboard-Windows-{#AppArchitecture}-Setup
SetupIconFile={#SourcePath}..\src\Clipboard.Windows\Assets\Clipboard.ico
UninstallDisplayIcon={app}\Clipboard.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LicenseFile={#SourceDirectory}\LICENSE
AppMutex=Local\Clipboard.Windows
CloseApplications=no
RestartApplications=no
Uninstallable=yes

[Files]
Source: "{#SourceDirectory}\*"; DestDir: "{app}"; Excludes: "Clipboard.package.json,Install.ps1,Uninstall.ps1"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Clipboard (Windows)"; Filename: "{app}\Clipboard.exe"; WorkingDir: "{app}"

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Clipboard.Windows_is1';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  InstallDirectory, RegisteredDirectory, ShortcutPath: String;
  Shell, Shortcut: Variant;
begin
  Result := '';
  InstallDirectory := ExpandConstant('{localappdata}\Programs\Clipboard');
  if CompareText(ExpandConstant('{app}'), InstallDirectory) <> 0 then
  begin
    Result := 'Clipboard must be installed in ' + InstallDirectory + '.';
    Exit;
  end;
  if FileExists(InstallDirectory + '\Clipboard.package.json') then
  begin
    Result := 'A legacy script installation was found. Quit Clipboard and run its Uninstall.ps1 first. Your history and preferences will be preserved.';
    Exit;
  end;
  if DirExists(InstallDirectory) then
    if not RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', RegisteredDirectory) or
      (CompareText(RemoveBackslashUnlessRoot(RegisteredDirectory), InstallDirectory) <> 0) then
    begin
      Result := 'The destination is not a recognized Clipboard Setup installation. Existing files were preserved.';
      Exit;
    end;
  ShortcutPath := ExpandConstant('{userprograms}\Clipboard (Windows).lnk');
  if FileExists(ShortcutPath) then
  begin
    try
      Shell := CreateOleObject('WScript.Shell');
      Shortcut := Shell.CreateShortcut(ShortcutPath);
      if CompareText(Shortcut.TargetPath, InstallDirectory + '\Clipboard.exe') <> 0 then
        Result := 'An unrelated Clipboard Start shortcut exists. Rename it before installing.';
    except
      Result := 'The existing Clipboard Start shortcut could not be checked. It was preserved.';
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes('Local\Clipboard.Windows');
  if not Result then
    MsgBox('Quit Clipboard from its tray menu before uninstalling. History will be preserved.', mbError, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, RunKey, 'Clipboard.Windows', Command) then
      if Command = '"' + ExpandConstant('{app}\Clipboard.exe') + '" --background' then
        RegDeleteValue(HKCU, RunKey, 'Clipboard.Windows');
end;
