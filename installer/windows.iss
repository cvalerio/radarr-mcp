#define AppName "RadarrMcp"
#define AppExe "RadarrMcp.exe"
#define CliExe "radarr-cli.exe"
#define AppURL "https://github.com/cvalerio/radarr-mcp"

[Setup]
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}/releases
DefaultDirName={localappdata}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no
OutputBaseFilename={#AppName}-win-x64-setup
OutputDir=installer-out
Compression=lzma
SolidCompression=yes
; User-level install — no admin rights required
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#AppName}
UninstallDisplayIcon={uninstallexe}

[Types]
Name: "full"; Description: "MCP server and command-line tool"
Name: "mcp"; Description: "MCP server only"
Name: "cli"; Description: "Command-line tool (radarr-cli) only"
Name: "custom"; Description: "Custom installation"; Flags: iscustom

[Components]
Name: "mcp"; Description: "RadarrMcp - MCP server for Claude and other MCP clients"; Types: full mcp
Name: "cli"; Description: "radarr-cli - command-line tool for the same Radarr operations"; Types: full cli

[Files]
; MCP server binary
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion; Components: mcp

; MCP server config - only placed on first install, never overwritten on upgrade
Source: "{#SourceDir}\appsettings.json"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist; Components: mcp

; Command-line tool
Source: "{#CliSourceDir}\{#CliExe}"; DestDir: "{app}"; Flags: ignoreversion; Components: cli

[InstallDelete]
; Re-running setup with a component deselected removes that component's binary
; (appsettings.json is user config and is kept)
Type: files; Name: "{app}\{#AppExe}"; Components: not mcp
Type: files; Name: "{app}\{#CliExe}"; Components: not cli

[Registry]
; Add install dir to user PATH
Root: HKCU; Subkey: "Environment"; ValueType: expandsz; ValueName: "Path"; \
  ValueData: "{olddata};{app}"; Check: PathEntryMissing('{app}')

[Code]

{ Returns true if Dir is not already in the current user PATH }
function PathEntryMissing(Dir: string): Boolean;
var
  Path: string;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Path) then
    Path := '';
  Result := Pos(';' + Uppercase(Dir) + ';',
                ';' + Uppercase(Path) + ';') = 0;
end;

{ Removes all occurrences of Dir from the user PATH using Pos/Delete/Copy }
function RemoveFromPath(Dir: string): string;
var
  Path, NormPath, UpperSep: string;
  P, Len: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Path) then
  begin
    Result := '';
    Exit;
  end;

  { Wrap in semicolons so every entry has the pattern ;entry; }
  NormPath := ';' + Path + ';';
  UpperSep := ';' + Uppercase(Dir) + ';';
  Len := Length(UpperSep) - 1; { characters to delete per hit (keep one semicolon) }

  P := Pos(UpperSep, Uppercase(NormPath));
  while P > 0 do
  begin
    Delete(NormPath, P, Len);
    P := Pos(UpperSep, Uppercase(NormPath));
  end;

  { Strip the leading semicolon we added; trailing one was consumed }
  Result := Copy(NormPath, 2, Length(NormPath) - 1);
  { Remove any trailing semicolons }
  while (Length(Result) > 0) and (Result[Length(Result)] = ';') do
    Delete(Result, Length(Result), 1);
end;

{ Refuse to continue from the components page with nothing selected }
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectComponents) and
     not WizardIsComponentSelected('mcp') and
     not WizardIsComponentSelected('cli') then
  begin
    MsgBox('Select at least one component to install.', mbError, MB_OK);
    Result := False;
  end;
end;

{ Finished page text depends on which components were installed }
procedure CurPageChanged(CurPageID: Integer);
var
  Msg: string;
begin
  if CurPageID <> wpFinished then
    Exit;

  if WizardIsComponentSelected('mcp') and WizardIsComponentSelected('cli') then
    Msg := 'Setup has installed RadarrMcp and radarr-cli and added them to your PATH.'
  else if WizardIsComponentSelected('mcp') then
    Msg := 'Setup has installed RadarrMcp and added it to your PATH.'
  else
    Msg := 'Setup has installed radarr-cli and added it to your PATH.';

  Msg := Msg + #13#10#13#10 + 'Open a new terminal before using it.';

  if WizardIsComponentSelected('mcp') then
    Msg := Msg + #13#10#13#10 + 'Configure the MCP server''s Radarr connection in:' + #13#10#13#10 +
      '    ' + ExpandConstant('{app}') + '\appsettings.json' + #13#10#13#10 +
      'or via the environment variables RADARR__URL and RADARR__APIKEY.';

  if WizardIsComponentSelected('cli') then
    Msg := Msg + #13#10#13#10 + 'Configure radarr-cli with:' + #13#10#13#10 +
      '    radarr-cli config set --url http://your-radarr:7878 --api-key your-api-key' + #13#10#13#10 +
      'To let Claude Code, Cursor or another AI agent use it, run:' + #13#10#13#10 +
      '    radarr-cli skill install';

  WizardForm.FinishedLabel.Caption := Msg;
end;

{ Remove install dir from user PATH when uninstalling }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Path: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    Path := RemoveFromPath(ExpandConstant('{app}'));
    RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Path);
  end;
end;
