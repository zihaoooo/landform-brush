; The installer that students double-click on Windows. It hands the package to Yak, Rhino's own package tool, so the plugin is the same
; as one installed from the Package Manager. No administrator rights are needed. build.ps1 -Installer builds it.

#ifndef Version
  #error Build this with build.ps1 -Installer
#endif

[Setup]
AppId={{6B0F7C52-3C1E-4C0A-9A5E-2F6D1B7C8E41}
AppName=Landform Brush
AppVersion={#Version}
AppVerName=Landform Brush {#Version} for Rhino 8
AppPublisher=Zihao Zhang
VersionInfoVersion={#Version}
VersionInfoDescription=Landform Brush for Rhino 8
DefaultDirName={localappdata}\Programs\Landform Brush
PrivilegesRequired=lowest
DisableDirPage=yes
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\icon\icon.ico
UninstallDisplayIcon={app}\icon.ico
OutputDir=..\dist
OutputBaseFilename=LandformBrush-{#Version}-Setup
Compression=lzma2
SolidCompression=yes

[Files]
Source: "{#Package}"; DestName: "landform-brush.yak"; Flags: dontcopy
Source: "..\icon\icon.ico"; DestDir: "{app}"
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"

[Run]
Filename: "{code:RhinoFile|Rhino.exe}"; Parameters: "/nosplash /runscript=""_LandformBrush"""; Description: "Open Rhino and start brushing"; Flags: postinstall nowait skipifsilent

[Messages]
ReadyLabel1=Landform Brush adds one command to Rhino 8: LandformBrush.
ReadyLabel2b=Save your work and close Rhino, then click Install.
FinishedHeadingLabel=Landform Brush is ready
FinishedLabelNoIcons=To use it, open Rhino 8, type LandformBrush and press Enter. Then drag on the slope.
FinishedLabel=To use it, open Rhino 8, type LandformBrush and press Enter. Then drag on the slope.
ClickFinish=

[Code]
const
  PackageName = 'landform-brush';

function RhinoFile(Name: String): String;
begin
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\McNeel\Rhinoceros\8.0\Install', 'Path', Result) then
    Result := ExpandConstant('{commonpf64}\Rhino 8\System\');
  Result := AddBackslash(Result) + Name;
end;

function RhinoRuns: Boolean;
var
  Locator, Wmi, Found: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Locator.ConnectServer('.', 'root\CIMV2');
    Found := Wmi.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''Rhino.exe''');
    Result := Found.Count > 0;
  except
    Log('Could not tell whether Rhino runs: ' + GetExceptionMessage);
  end;
end;

// Waits until Rhino is closed, because it holds the files of a plugin in use. False when the user gives up.
function RhinoClosed: Boolean;
begin
  while RhinoRuns do
    if SuppressibleMsgBox('Rhino is open. Save your work, close Rhino, then click Retry.', mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
  Result := True;
end;

function Installed: Boolean;
begin
  Result := DirExists(ExpandConstant('{userappdata}\McNeel\Rhinoceros\packages\8.0\' + PackageName + '\{#Version}'));
end;

function InitializeSetup: Boolean;
begin
  Result := FileExists(RhinoFile('Yak.exe'));
  if not Result then
    SuppressibleMsgBox('Landform Brush needs Rhino 8, which was not found on this computer. Install Rhino 8 first, then run this again.', mbCriticalError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if not RhinoClosed then
  begin
    Result := 'Rhino is still open. Close it and run this installer again.';
    Exit;
  end;
  ExtractTemporaryFile('landform-brush.yak');
  if not Exec(RhinoFile('Yak.exe'), 'install "' + ExpandConstant('{tmp}\landform-brush.yak') + '"', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  Log('Yak returned ' + IntToStr(Code));
  if (Code <> 0) or not Installed then
    Result := 'Rhino''s package tool could not install Landform Brush (code ' + IntToStr(Code) + '). Restart the computer and try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := RhinoClosed;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Code: Integer;
begin
  if Step = usUninstall then
    Exec(RhinoFile('Yak.exe'), 'uninstall ' + PackageName, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
