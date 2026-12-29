#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"   ; overridden by build-installer.ps1 from the .csproj <Version>
#endif

#define MyAppName      "RevoBIM Tools"
#define MyAppPublisher "RevoBIM LTD"
; One Release build per Revit version, made by build-installer.ps1
#define Bin            "..\RevoBIM.Revit\bin"
#define Build2023      Bin + "\Release R23\net48"
#define Build2024      Bin + "\Release R24\net48"
#define Build2025      Bin + "\Release R25\net8.0-windows"
#define Build2026      Bin + "\Release R26\net8.0-windows"
#define Build2027      Bin + "\Release R27\net10.0-windows"
#define Res            "..\RevoBIM.Revit\Resources"
; The RevoBIM Arcade: one self-contained exe for every Revit version, published by build-installer.ps1
#define ArcadeExe      "..\RevoBIM.Arcade\publish\RevoBIM.Arcade.exe"
; The RevoBIM Family Catalogue app (optional, the "catalogue" task): published by build-installer.ps1
#define CatalogueDir   "..\RevoBIM.Catalogue\publish"
; The RevoBIM IFC Converter and RevoBIM Revit Viewer apps (optional, the "ifcapps" task): published by build-installer.ps1
#define IfcDir         "..\RevoBIM.IfcConverter\publish"
#define ViewerDir      "..\RevoBIM.RevitViewer\publish"
; The RevoBIM Night Shift app (optional, the "nightshift" task): published by build-installer.ps1
#define NightShiftDir  "..\RevoBIM.NightShift\publish"
; The Revit Family Recipes app (optional, the "recipes" task), with .NET inside it: published by build-installer.ps1
#define RecipesDir     "..\RevoBIM.FamilyRecipes\publish"
; The RevoBIM Redline app (optional, the "redline" task), with .NET inside it: published by build-installer.ps1
#define RedlineDir     "..\RevoBIM.Redline\publish"
; The Windows keyboard shortcut that opens the app (the "catalogue\hotkey" task): as [Icons] wants it, and as shown.
#define CatalogueHotKey     "ctrl+alt+f"
#define CatalogueHotKeyText "Ctrl+Alt+F"
; The keyboard shortcut list ("XS Pro Sheets Exporter, ..."), written from shortcuts.txt by make-assets.ps1
#include "assets\shortcuts.inc"

[Setup]
; Fixed for the life of the product. Upgrades work because every version shares this AppId.
AppId={{6F1D3A92-4B7E-4C1A-9E8D-2A5B7C0F3E11}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (C) {#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup
UninstallDisplayName={#MyAppName} {#MyAppVersion}
UninstallDisplayIcon={app}\revobim.ico
SetupIconFile=assets\revobim.ico
; Each Revit version gets its own subfolder: {app}\2023, {app}\2024, ...
DefaultDirName={userappdata}\RevoBIM
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
SetupMutex=RevoBIMToolsSetupMutex
OutputDir=..\dist
OutputBaseFilename=RevoBIM_Tools-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
Uninstallable=yes
; Look: dark modern wizard, larger window, RevoBIM artwork (made by make-assets.ps1)
WizardStyle=modern dark
WizardImageBackColor=#151517
WizardSizePercent=115
WizardImageFile=assets\wizard-large.bmp,assets\wizard-large-200.bmp
WizardSmallImageFile=assets\wizard-small.bmp,assets\wizard-small-200.bmp

[Messages]
WelcomeLabel1=Welcome to RevoBIM Tools
WelcomeLabel2=This wizard installs [name/ver] for Autodesk Revit.%n%nIt installs for your Windows user only, so no administrator rights are needed, and it replaces any earlier RevoBIM Tools install in one step.
SelectComponentsLabel2=Choose the Revit versions to install for. Versions found on this PC are already ticked.
FinishedHeadingLabel=RevoBIM Tools is installed
FinishedLabelNoIcons=Start Revit and look for the RevoBIM tab on the ribbon.%n%nOn first launch Revit may show a "Security - Unsigned Add-In" prompt. Choose "Always Load" so the tools stay available.
FinishedLabel=Start Revit and look for the RevoBIM tab on the ribbon.%n%nOn first launch Revit may show a "Security - Unsigned Add-In" prompt. Choose "Always Load" so the tools stay available.

[Types]
Name: "full";   Description: "All Revit versions"
Name: "custom"; Description: "Custom"; Flags: iscustom

[Components]
Name: "r2023"; Description: "Revit 2023"; Types: full custom
Name: "r2024"; Description: "Revit 2024"; Types: full custom
Name: "r2025"; Description: "Revit 2025"; Types: full custom
Name: "r2026"; Description: "Revit 2026"; Types: full custom
Name: "r2027"; Description: "Revit 2027"; Types: full custom

[Tasks]
; Ticked by default. A silent install can leave it off with /TASKS="!shortcuts".
Name: "shortcuts"; Description: "Set the RevoBIM keyboard shortcuts in Revit (listed above)"; GroupDescription: "Keyboard shortcuts"
; Ticked by default, with its two shortcuts. A silent install leaves it out with /TASKS="shortcuts,!catalogue".
; An upgrade remembers the last choice; unticking it removes the app.
Name: "catalogue"; Description: "Install the RevoBIM Family Catalogue app (organise the family library outside Revit)"; GroupDescription: "RevoBIM Windows apps"
; Its two shortcuts, both to the installed exe ({app}\CatalogueApp). Ticking the app ticks them; either can be unticked.
; The keyboard shortcut is a Windows one and lives on the Start menu shortcut, so it makes that shortcut too.
; Silent: /TASKS="shortcuts,catalogue,catalogue\startmenu,catalogue\hotkey".
Name: "catalogue\startmenu"; Description: "Start menu shortcut: RevoBIM Family Catalogue"
Name: "catalogue\hotkey"; Description: "Keyboard shortcut: {#CatalogueHotKeyText} opens the app from anywhere in Windows"
; Ticked by default, with a Start menu shortcut. The Family Catalogue's Request content button opens this app's request form;
; without it that button opens a checklist email. Unticking removes the app; its families and recipes are kept.
; A silent install leaves it out with /TASKS="shortcuts,catalogue,!recipes".
Name: "recipes"; Description: "Install the Revit Family Recipes app (family request form, and recipes from datasheets)"; GroupDescription: "RevoBIM Windows apps"
; The Redline button in Revit opens this app. Unticking removes it; its settings are kept.
Name: "redline"; Description: "Install RevoBIM Redline (look through PDF drawings, mark them up and print to scale)"; GroupDescription: "RevoBIM Windows apps"
Name: "redline\desktop"; Description: "Desktop shortcut: RevoBIM Redline"
Name: "redline\pdf"; Description: "Offer Redline for PDF files (Windows asks you to choose the default yourself)"
Name: "redline\snip"; Description: "Snip the screen with Ctrl+Shift+F (starts with Windows, can be changed in Redline)"
; Ticked by default, with a Start menu shortcut each. The converter opens the viewer, so they go together. Unticking removes both.
; A silent install leaves them out with /TASKS="shortcuts,!ifcapps".
Name: "ifcapps"; Description: "Install the RevoBIM IFC Converter (IFC to Revit) and RevoBIM Revit Viewer (3D) apps"; GroupDescription: "RevoBIM Windows apps"
; Ticked by default, with a Start menu shortcut. Unticking removes it and its tasks in Windows Task Scheduler; the shifts are kept.
; A silent install leaves it out with /TASKS="shortcuts,!nightshift".
Name: "nightshift"; Description: "Install the RevoBIM Night Shift app (opens models at a set time, runs exports and checks)"; GroupDescription: "RevoBIM Windows apps"

[Files]
; Never ship RevitAPI*.dll - the Nice3point packages are reference only.
Source: "assets\revobim.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Build2023}\RevoBIM.Revit.dll"; DestDir: "{app}\2023"; Flags: ignoreversion; Components: r2023
Source: "{#Build2023}\RevoBIM.Revit.pdb"; DestDir: "{app}\2023"; Flags: ignoreversion skipifsourcedoesntexist; Components: r2023
Source: "{#Build2024}\RevoBIM.Revit.dll"; DestDir: "{app}\2024"; Flags: ignoreversion; Components: r2024
Source: "{#Build2024}\RevoBIM.Revit.pdb"; DestDir: "{app}\2024"; Flags: ignoreversion skipifsourcedoesntexist; Components: r2024
Source: "{#Build2025}\RevoBIM.Revit.dll"; DestDir: "{app}\2025"; Flags: ignoreversion; Components: r2025
Source: "{#Build2025}\RevoBIM.Revit.pdb"; DestDir: "{app}\2025"; Flags: ignoreversion skipifsourcedoesntexist; Components: r2025
Source: "{#Build2026}\RevoBIM.Revit.dll"; DestDir: "{app}\2026"; Flags: ignoreversion; Components: r2026
Source: "{#Build2026}\RevoBIM.Revit.pdb"; DestDir: "{app}\2026"; Flags: ignoreversion skipifsourcedoesntexist; Components: r2026
Source: "{#Build2027}\RevoBIM.Revit.dll"; DestDir: "{app}\2027"; Flags: ignoreversion; Components: r2027
Source: "{#Build2027}\RevoBIM.Revit.pdb"; DestDir: "{app}\2027"; Flags: ignoreversion skipifsourcedoesntexist; Components: r2027
; The RevoBIM Arcade goes in silently: no component, no page, no card. Revit starts it (Routines
; dropdown, or three slow clicks on a tool's logo). Its scores and settings live in
; %AppData%\RevoBIM\arcade\ and are never touched by an install or uninstall.
Source: "{#ArcadeExe}"; DestDir: "{app}\ArcadeApp"; Flags: ignoreversion
; The RevoBIM Family Catalogue app, only when its task is ticked: one small .NET Framework 4.8 exe (and its .config).
; Its settings (%AppData%\RevoBIM\family_catalogue.json) are shared with the Revit tool and never touched here.
Source: "{#CatalogueDir}\RevoBIM.Catalogue.exe"; DestDir: "{app}\CatalogueApp"; Flags: ignoreversion; Tasks: catalogue
Source: "{#CatalogueDir}\RevoBIM.Catalogue.exe.config"; DestDir: "{app}\CatalogueApp"; Flags: ignoreversion skipifsourcedoesntexist; Tasks: catalogue
; The IFC Converter and the Revit Viewer: each exe with its WebView2 DLLs and its 3D page (Viewer\). The folder names are
; fixed: the converter looks for the viewer beside itself, in ..\RevitViewerApp.
Source: "{#IfcDir}\*"; DestDir: "{app}\IfcConverterApp"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: ifcapps
Source: "{#ViewerDir}\*"; DestDir: "{app}\RevitViewerApp"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: ifcapps
; The Night Shift app: one small .NET Framework 4.8 exe. Its shifts and reports (%AppData%\RevoBIM\NightShift) are never touched here.
Source: "{#NightShiftDir}\RevoBIM.NightShift.exe"; DestDir: "{app}\NightShiftApp"; Flags: ignoreversion; Tasks: nightshift
Source: "{#NightShiftDir}\RevoBIM.NightShift.exe.config"; DestDir: "{app}\NightShiftApp"; Flags: ignoreversion skipifsourcedoesntexist; Tasks: nightshift
; The Revit Family Recipes app: the whole published folder, .NET included. Its families, recipes and requests
; (%AppData%\RevoBIM\RevitFamilyRecipes, Family requests) are never touched here.
Source: "{#RecipesDir}\*"; DestDir: "{app}\FamilyRecipesApp"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: recipes
; RevoBIM Redline: the whole published folder, .NET included. Its settings (%AppData%\RevoBIM\redline.txt) are never touched here.
Source: "{#RedlineDir}\*"; DestDir: "{app}\RedlineApp"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: redline
; Tool icons for the "What is included" page (wizard only, not installed). The list is generated from
; installer\tools.txt by make-assets.ps1.
#include "assets\tools_files.inc"
; The keyboard shortcut script and its list: run once from the temp folder after the files are in, not installed.
Source: "SetShortcuts.ps1"; Flags: dontcopy
Source: "shortcuts.txt"; Flags: dontcopy
Source: "assets\shortcuts.rtf"; Flags: dontcopy

[Icons]
; The Family Catalogue app's Start menu shortcut, to the installed exe: with the keyboard shortcut on it, or without.
Name: "{userprograms}\RevoBIM Family Catalogue"; Filename: "{app}\CatalogueApp\RevoBIM.Catalogue.exe"; WorkingDir: "{app}\CatalogueApp"; Comment: "Organise the RevoBIM family library"; HotKey: "{#CatalogueHotKey}"; Tasks: catalogue\hotkey
Name: "{userprograms}\RevoBIM Family Catalogue"; Filename: "{app}\CatalogueApp\RevoBIM.Catalogue.exe"; WorkingDir: "{app}\CatalogueApp"; Comment: "Organise the RevoBIM family library"; Tasks: catalogue\startmenu and not catalogue\hotkey
; An upgrade (silent ones too) from a build that had the app but not these two tick boxes: keep the shortcut it made.
Name: "{userprograms}\RevoBIM Family Catalogue"; Filename: "{app}\CatalogueApp\RevoBIM.Catalogue.exe"; WorkingDir: "{app}\CatalogueApp"; Comment: "Organise the RevoBIM family library"; Tasks: catalogue and not catalogue\startmenu and not catalogue\hotkey; Check: CatalogueChoicesUnknown
Name: "{userprograms}\RevoBIM IFC Converter"; Filename: "{app}\IfcConverterApp\RevoBIM.IfcConverter.exe"; WorkingDir: "{app}\IfcConverterApp"; Comment: "Convert IFC files to Revit models"; Tasks: ifcapps
Name: "{userprograms}\RevoBIM Revit Viewer"; Filename: "{app}\RevitViewerApp\RevoBIM.RevitViewer.exe"; WorkingDir: "{app}\RevitViewerApp"; Comment: "View Revit, IFC and NWC models in 3D"; Tasks: ifcapps
Name: "{userprograms}\RevoBIM Night Shift"; Filename: "{app}\NightShiftApp\RevoBIM.NightShift.exe"; WorkingDir: "{app}\NightShiftApp"; Comment: "Open Revit models at a set time and run routines on them"; Tasks: nightshift

Name: "{userprograms}\Revit Family Recipes"; Filename: "{app}\FamilyRecipesApp\RevitFamilyRecipes.exe"; WorkingDir: "{app}\FamilyRecipesApp"; Comment: "Turn datasheets and symbols into family recipes"; Tasks: recipes
Name: "{userprograms}\RevoBIM Redline"; Filename: "{app}\RedlineApp\Redline.exe"; WorkingDir: "{app}\RedlineApp"; Comment: "Look through PDF drawings, mark them up and print to scale"; Tasks: redline
Name: "{userdesktop}\RevoBIM Redline"; Filename: "{app}\RedlineApp\Redline.exe"; WorkingDir: "{app}\RedlineApp"; Comment: "Look through PDF drawings, mark them up and print to scale"; Tasks: redline\desktop

[InstallDelete]
; Revit Family Recipes: an earlier copy goes first, whether it is updated or was unticked. A discipline list the user
; changed is put back beside the new one (KeepDisciplines).
Type: filesandordirs; Name: "{app}\FamilyRecipesApp"
Type: files; Name: "{userprograms}\Revit Family Recipes.lnk"; Tasks: not recipes
; RevoBIM Redline: an earlier copy goes first, whether it is updated or was unticked.
Type: filesandordirs; Name: "{app}\RedlineApp"
Type: files; Name: "{userprograms}\RevoBIM Redline.lnk"; Tasks: not redline
Type: files; Name: "{userdesktop}\RevoBIM Redline.lnk"; Tasks: not redline\desktop
; The IFC Converter and Revit Viewer: an earlier copy goes first, whether they are updated or were unticked.
Type: filesandordirs; Name: "{app}\IfcConverterApp"
Type: filesandordirs; Name: "{app}\RevitViewerApp"
Type: files; Name: "{userprograms}\RevoBIM IFC Converter.lnk"; Tasks: not ifcapps
Type: files; Name: "{userprograms}\RevoBIM Revit Viewer.lnk"; Tasks: not ifcapps
Type: filesandordirs; Name: "{app}\NightShiftApp"; Tasks: not nightshift; BeforeInstall: UnscheduleNightShift
Type: files; Name: "{userprograms}\RevoBIM Night Shift.lnk"; Tasks: not nightshift
; The Family Catalogue app left unticked: an earlier copy goes, so no old build of it stays behind.
Type: filesandordirs; Name: "{app}\CatalogueApp"; Tasks: not catalogue
Type: files; Name: "{userprograms}\RevoBIM Family Catalogue.lnk"; Tasks: not catalogue
; The app kept but both its shortcuts unticked: the Start menu shortcut (and the keyboard shortcut on it) goes.
Type: files; Name: "{userprograms}\RevoBIM Family Catalogue.lnk"; Tasks: catalogue and not catalogue\startmenu and not catalogue\hotkey; Check: not CatalogueChoicesUnknown
; Remove the previous version's files before copying the new ones,
; including the DLL's name before the project was renamed (RevoBIM.Revit2024.dll).
Type: files; Name: "{app}\2023\*.dll"; Components: r2023
Type: files; Name: "{app}\2023\*.pdb"; Components: r2023
Type: files; Name: "{app}\2024\*.dll"; Components: r2024
Type: files; Name: "{app}\2024\*.pdb"; Components: r2024
Type: files; Name: "{app}\2025\*.dll"; Components: r2025
Type: files; Name: "{app}\2025\*.pdb"; Components: r2025
Type: files; Name: "{app}\2026\*.dll"; Components: r2026
Type: files; Name: "{app}\2026\*.pdb"; Components: r2026
Type: files; Name: "{app}\2027\*.dll"; Components: r2027
Type: files; Name: "{app}\2027\*.pdb"; Components: r2027

[UninstallRun]
; Night Shift's tasks in Windows Task Scheduler would go on starting an app that is no longer there.
Filename: "{app}\NightShiftApp\RevoBIM.NightShift.exe"; Parameters: "--unschedule"; RunOnceId: "NightShiftTasks"; Flags: runhidden skipifdoesntexist
; Redline: its snipping helper stops, and Windows forgets that it opens PDFs.
Filename: "{app}\RedlineApp\Redline.exe"; Parameters: "--unregister"; RunOnceId: "RedlineLinks"; Flags: runhidden skipifdoesntexist
[UninstallDelete]
Type: filesandordirs; Name: "{app}\2023"
Type: filesandordirs; Name: "{app}\2024"
Type: filesandordirs; Name: "{app}\2025"
Type: filesandordirs; Name: "{app}\2026"
Type: filesandordirs; Name: "{app}\2027"
Type: filesandordirs; Name: "{app}\ArcadeApp"
Type: filesandordirs; Name: "{app}\NightShiftApp"
Type: filesandordirs; Name: "{app}\FamilyRecipesApp"
Type: filesandordirs; Name: "{app}\RedlineApp"
Type: filesandordirs; Name: "{app}\CatalogueApp"
Type: filesandordirs; Name: "{app}\IfcConverterApp"
Type: filesandordirs; Name: "{app}\RevitViewerApp"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2023\RevoBIM.addin"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2024\RevoBIM.addin"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2025\RevoBIM.addin"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2026\RevoBIM.addin"
Type: files; Name: "{userappdata}\Autodesk\Revit\Addins\2027\RevoBIM.addin"

[Code]
const
  AddinGuid    = '4C8B2E71-5A93-4F0D-B6E2-9D1A7C3E8F54';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1D3A92-4B7E-4C1A-9E8D-2A5B7C0F3E11}_is1';
  // Colours as $00BBGGRR (the RevoBIM palette)
  ColBlue   = $00E3A34F;
  ColOrange = $002D91E8;
  ColGreen  = $005AA73F;
  ColRed    = $006B6BFF;
  ColMuted  = $00A3A39A;

var
  RevitPage: TWizardPage;
  RevitStatus: TNewStaticText;
  // Revit versions that hold an earlier RevoBIM build the user chose to remove rather than update
  // (comma separated, e.g. ',2023,'); cleared in ssPostInstall.
  RemoveYears: String;
  // The earlier install knew nothing of the Family Catalogue app's two shortcut tick boxes (read in InitializeWizard).
  CatalogueLegacy: Boolean;
  CatalogueTicked: Boolean;

// ---------------------------------------------------------------- helpers

// True when the install being replaced saved no choice for the Family Catalogue app's shortcuts: a build from before
// they were tick boxes, which always made the Start menu shortcut. That shortcut is then kept, not taken away.
function CatalogueChoicesUnknown(): Boolean;
begin
  Result := CatalogueLegacy;
end;

procedure ReadCatalogueLegacy();
var
  Sel, Desel: String;
begin
  Sel := '';
  Desel := '';
  RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: Selected Tasks', Sel);
  RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: Deselected Tasks', Desel);
  CatalogueLegacy := (Pos('catalogue\', Sel) = 0) and (Pos('catalogue\', Desel) = 0);
end;

// True when Revit.exe is running. find exits 0 when it finds a match.
function RevitRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'),
       '/C tasklist /FI "IMAGENAME eq Revit.exe" | find /I "Revit.exe" >nul',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := (ResultCode = 0);
end;

function RevitFolderFound(Year: String): Boolean;
begin
  Result := DirExists(ExpandConstant('{commonpf64}\Autodesk\Revit ') + Year);
end;

// Where an earlier install (or a developer build) put one Revit version's DLL. DefaultDirName, spelled
// out: {app} cannot be expanded before the wizard has its directory.
function YearDir(Year: String): String;
begin
  Result := ExpandConstant('{userappdata}\RevoBIM\') + Year;
end;

function ManifestFile(Year: String): String;
begin
  Result := ExpandConstant('{userappdata}\Autodesk\Revit\Addins\') + Year + '\RevoBIM.addin';
end;

// True when this Revit version already loads some RevoBIM build: the manifest or a DLL (including the
// name before the project was renamed) is there.
function RevoBimInstalledFor(Year: String): Boolean;
begin
  Result := FileExists(ManifestFile(Year)) or
            FileExists(YearDir(Year) + '\RevoBIM.Revit.dll') or
            FileExists(YearDir(Year) + '\RevoBIM.Revit2024.dll');
end;

// Take an earlier RevoBIM build out of one Revit version: its manifest (so Revit stops loading it)
// and its DLL folder. Settings and logs in %AppData%\RevoBIM are left alone.
procedure RemoveOldBuild(Year: String);
begin
  DeleteFile(ManifestFile(Year));
  DelTree(YearDir(Year), True, True, True);
  Log('Removed the earlier RevoBIM build from Revit ' + Year);
end;

// A word-wrapped text label placed at pixel position (all values already scaled).
// Color = -1 keeps the theme's text colour.
function AddText(Parent: TWinControl; const Text: String; L, T, W, H, Pt: Integer;
  Bold: Boolean; Color: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Parent;
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.SetBounds(L, T, W, H);
  Result.Caption := Text;
  Result.Font.Size := Pt;
  if Bold then Result.Font.Style := [fsBold];
  if Color <> -1 then Result.Font.Color := Color;
end;

procedure RefreshRevitStatus();
begin
  if RevitRunning() then
  begin
    RevitStatus.Caption := #$25CF + '  Revit is running. Save your work and close every Revit window, then click Re-check.';
    RevitStatus.Font.Color := ColRed;
  end
  else
  begin
    RevitStatus.Caption := #$25CF + '  Revit is closed. You are ready to install.';
    RevitStatus.Font.Color := ColGreen;
  end;
end;

procedure RecheckClick(Sender: TObject);
begin
  RefreshRevitStatus();
end;

// ----------------------------------------------------------------- pages

procedure CreateRevitPage();
var
  Btn: TNewButton;
  W: Integer;
begin
  RevitPage := CreateCustomPage(wpWelcome, 'Before you install',
    'Close Autodesk Revit so the add-in files can be replaced.');
  W := RevitPage.SurfaceWidth;

  AddText(RevitPage.Surface, 'Close Revit first', 0, 0, W, ScaleY(26), 13, True, ColOrange);
  AddText(RevitPage.Surface,
    'Revit locks add-in files while it is open, and it only loads an add-in when it starts. ' +
    'To install or upgrade safely:' + #13#10#13#10 +
    '   1.  Save your work in any open project.' + #13#10 +
    '   2.  Close every Revit window (check the taskbar and system tray).' + #13#10 +
    '   3.  Click Re-check below, then Next.' + #13#10#13#10 +
    'If you are upgrading, the previous version is removed and replaced with this one. ' +
    'Your tool settings are kept.',
    0, ScaleY(32), W, ScaleY(150), 9, False, -1);

  RevitStatus := AddText(RevitPage.Surface, '', 0, ScaleY(196), W, ScaleY(40), 10, True, -1);

  Btn := TNewButton.Create(WizardForm);
  Btn.Parent := RevitPage.Surface;
  Btn.Caption := 'Re-check';
  Btn.SetBounds(0, ScaleY(244), ScaleX(110), ScaleY(28));
  Btn.OnClick := @RecheckClick;
end;

procedure CreateIncludedPage();
var
  Page: TWizardPage;
  Rich: TRichEditViewer;
  Rtf: AnsiString;
  W: Integer;
begin
  Page := CreateCustomPage(RevitPage.ID, 'What is included',
    'Every tool on the RevoBIM ribbon tab, by ribbon panel.');
  W := Page.SurfaceWidth;

  // The list scrolls, so it can grow as tools are added. It is one RTF document built from
  // installer\tools.txt by make-assets.ps1 (a heading per ribbon panel, then icon + name +
  // description per tool); nothing to edit here for a new tool.
  Rich := TRichEditViewer.Create(WizardForm);
  Rich.Parent := Page.Surface;
  Rich.SetBounds(0, 0, W, Page.SurfaceHeight - ScaleY(36));
  Rich.BorderStyle := bsNone;
  Rich.ScrollBars := ssVertical;
  Rich.ReadOnly := True;
  Rich.UseRichEdit := True;
  Rich.Color := $2B2B2B;
  ExtractTemporaryFile('tools.rtf');
  if LoadStringFromFile(ExpandConstant('{tmp}\tools.rtf'), Rtf) then
    Rich.RTFText := Rtf;

  AddText(Page.Surface,
    'Works with Revit 2023, 2024, 2025, 2026 and 2027. More tools arrive as they are converted.',
    0, Page.SurfaceHeight - ScaleY(32), W, ScaleY(32), 9, False, ColMuted);
end;
// Select Tasks page: the shortcuts as a table (shortcut in bold, then the tool), generated from
// shortcuts.txt by make-assets.ps1. The task checkbox list is squeezed to a strip at the bottom.
procedure CreateShortcutTable();
var
  Rich: TRichEditViewer;
  Rtf: AnsiString;
  ListTop, ListH: Integer;
begin
  ListH := ScaleY(262);  // two headings and eleven rows: keyboard shortcuts; Family Catalogue app and its two shortcuts; Family Recipes; Redline with its desktop shortcut, PDF files and snipping; IFC apps; Night Shift
  ListTop := WizardForm.TasksList.Top;
  Rich := TRichEditViewer.Create(WizardForm);
  Rich.Parent := WizardForm.TasksList.Parent;
  Rich.SetBounds(WizardForm.TasksList.Left, ListTop,
    WizardForm.TasksList.Width, WizardForm.TasksList.Height - ListH - ScaleY(6));
  Rich.BorderStyle := bsNone;
  Rich.ScrollBars := ssVertical;
  Rich.ReadOnly := True;
  Rich.UseRichEdit := True;
  Rich.Color := WizardForm.TasksList.Color;
  ExtractTemporaryFile('shortcuts.rtf');
  if LoadStringFromFile(ExpandConstant('{tmp}\shortcuts.rtf'), Rtf) then
    Rich.RTFText := Rtf;
  WizardForm.TasksList.Top := ListTop + Rich.Height + ScaleY(6);
  WizardForm.TasksList.Height := ListH;
end;

procedure InitializeWizard();
var
  PrevVersion: String;
  Years: array[0..4] of String;
  I: Integer;
  AnyFound: Boolean;
begin
  CreateRevitPage();
  CreateIncludedPage();
  CreateShortcutTable();
  RefreshRevitStatus();
  ReadCatalogueLegacy();

  // Tell the user when this is an upgrade.
  if RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', PrevVersion) then
  begin
    if PrevVersion = '{#MyAppVersion}' then
      WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10 +
        'Version ' + PrevVersion + ' is already installed. Setup will reinstall it.'
    else
      WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10 +
        'Version ' + PrevVersion + ' is installed. Setup will replace it with version {#MyAppVersion}.';
  end;

  // Components page: no setup-type combo, tick the Revit versions found on this PC.
  WizardForm.ComponentsList.Height := WizardForm.ComponentsList.Height +
    (WizardForm.ComponentsList.Top - WizardForm.TypesCombo.Top);
  WizardForm.ComponentsList.Top := WizardForm.TypesCombo.Top;
  WizardForm.TypesCombo.Visible := False;
  WizardForm.ComponentsDiskSpaceLabel.Visible := False;

  // Ticked: every Revit version found on this PC, and every version that already has a RevoBIM build,
  // so an upgrade brings them all to this version rather than leaving an old build behind.
  Years[0] := '2023'; Years[1] := '2024'; Years[2] := '2025'; Years[3] := '2026'; Years[4] := '2027';
  AnyFound := False;
  for I := 0 to 4 do
    if RevitFolderFound(Years[I]) or RevoBimInstalledFor(Years[I]) then AnyFound := True;
  if AnyFound then
    for I := 0 to 4 do
    begin
      WizardForm.ComponentsList.Checked[I] := RevitFolderFound(Years[I]) or RevoBimInstalledFor(Years[I]);
      if RevoBimInstalledFor(Years[I]) then
        WizardForm.ComponentsList.ItemCaption[I] := 'Revit ' + Years[I] + '   (RevoBIM installed: will be updated)'
      else if RevitFolderFound(Years[I]) then
        WizardForm.ComponentsList.ItemCaption[I] := 'Revit ' + Years[I] + '   (found on this PC)';
    end;
end;

// An unticked Revit version that still has an earlier RevoBIM build: update it too (Yes, the default,
// also what a silent install does) or take the old build out (No). Never leave a stale build loading.
// False when the user cancels, to stay on the components page.
function SettleOldBuilds(): Boolean;
var
  Years: array[0..4] of String;
  I, Answer: Integer;
begin
  Result := True;
  RemoveYears := ',';
  Years[0] := '2023'; Years[1] := '2024'; Years[2] := '2025'; Years[3] := '2026'; Years[4] := '2027';
  for I := 0 to 4 do
    if RevoBimInstalledFor(Years[I]) and not WizardIsComponentSelected('r' + Years[I]) then
    begin
      Answer := SuppressibleMsgBox('Revit ' + Years[I] + ' still has an earlier RevoBIM Tools build.' + #13#10#13#10 +
        'Yes: update it to version {#MyAppVersion} as well.' + #13#10 +
        'No: remove the old build from Revit ' + Years[I] + ' (your settings are kept).' + #13#10 +
        'Cancel: go back to the list.',
        mbConfirmation, MB_YESNOCANCEL, IDYES);
      if Answer = IDYES then
        WizardSelectComponents('r' + Years[I])
      else if Answer = IDNO then
        RemoveYears := RemoveYears + Years[I] + ','
      else
      begin
        Result := False;
        RemoveYears := ',';
        Exit;
      end;
    end;
end;

// "Ready to install" summary: the chosen Revit versions and where files go
// (the default one also prints a confusing "Setup type" line).
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoComponentsInfo + NewLine + NewLine +
    'Install location:' + NewLine + Space + ExpandConstant('{app}') + NewLine + NewLine +
    'Any existing RevoBIM files for these Revit versions will be replaced.';
  if WizardIsTaskSelected('shortcuts') then
    Result := Result + NewLine + NewLine + 'Keyboard shortcuts to set:' + NewLine + Space + '{#ShortcutList}' +
      NewLine + Space + '(a shortcut already on another command is moved to the RevoBIM one; your old file is kept as a backup)';
  if WizardIsTaskSelected('catalogue') then
  begin
    Result := Result + NewLine + NewLine + 'Also installed:' + NewLine + Space +
      'RevoBIM Family Catalogue app, in ' + ExpandConstant('{app}\CatalogueApp');
    if WizardIsTaskSelected('catalogue\startmenu') or WizardIsTaskSelected('catalogue\hotkey') then
      Result := Result + NewLine + Space + 'Start menu shortcut: RevoBIM Family Catalogue';
    if WizardIsTaskSelected('catalogue\hotkey') then
      Result := Result + NewLine + Space + 'Keyboard shortcut: {#CatalogueHotKeyText} opens the app';
  end;
  if WizardIsTaskSelected('recipes') then
    Result := Result + NewLine + NewLine + 'Revit Family Recipes app, with a Start menu shortcut';
  if WizardIsTaskSelected('redline\desktop') then
    Result := Result + NewLine + NewLine + 'RevoBIM Redline app, with Start menu and desktop shortcuts'
  else if WizardIsTaskSelected('redline') then
    Result := Result + NewLine + NewLine + 'RevoBIM Redline app, with a Start menu shortcut';
  if WizardIsTaskSelected('redline\pdf') then
    Result := Result + NewLine + Space + 'Offered by Windows for PDF files';
  if WizardIsTaskSelected('redline\snip') then
    Result := Result + NewLine + Space + 'Ctrl+Shift+F snips the screen';
  if WizardIsTaskSelected('ifcapps') then
    Result := Result + NewLine + NewLine + 'RevoBIM IFC Converter and RevoBIM Revit Viewer apps, with Start menu shortcuts';
  if WizardIsTaskSelected('nightshift') then
    Result := Result + NewLine + NewLine + 'RevoBIM Night Shift app, with a Start menu shortcut';
end;

// Keep Enter / Next as the default action: stop Re-check grabbing focus on its page.
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = RevitPage.ID then
  begin
    RefreshRevitStatus();
    WizardForm.ActiveControl := WizardForm.NextButton;
  end;
  // An upgrade from a build without the two shortcut tick boxes comes back with the app ticked and both of them
  // empty: tick them once, as that build's shortcut was always made. Later installs remember the user's own choice.
  if (CurPageID = wpSelectTasks) and CatalogueLegacy and not CatalogueTicked then
  begin
    CatalogueTicked := True;
    if WizardIsTaskSelected('catalogue') and not WizardIsTaskSelected('catalogue\startmenu')
       and not WizardIsTaskSelected('catalogue\hotkey') then
      WizardSelectTasks('catalogue\startmenu,catalogue\hotkey');
  end;
end;

// ------------------------------------------------------------- flow checks

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = RevitPage.ID then
  begin
    RefreshRevitStatus();
    if RevitRunning() then
    begin
      MsgBox('Revit is still running. Close every Revit window, then click Next again.', mbError, MB_OK);
      Result := False;
    end;
  end
  else if CurPageID = wpSelectComponents then
  begin
    if WizardSelectedComponents(False) = '' then
    begin
      MsgBox('Tick at least one Revit version to install for.', mbError, MB_OK);
      Result := False;
    end
    else
      Result := SettleOldBuilds();
  end;
end;

// Redline's snipping helper keeps its files open. Ask the installed one to stop (0.5 and later: an older one would take the
// words for a file name). Unticked, it also takes back what it told Windows, while its exe is still there to do it.
procedure ReleaseRedline();
var
  Exe, Say: String;
  Major, Minor: Cardinal;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\RedlineApp\Redline.exe');
  if not FileExists(Exe) then Exit;
  if not GetVersionNumbers(Exe, Major, Minor) then Exit;
  if Major < 5 then Exit;  // 0.5 is 5 in the top number
  if WizardIsTaskSelected('redline') then Say := '--snip-stop' else Say := '--unregister';
  Exec(Exe, Say, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// Tell Windows what was ticked for Redline. None of this can undo an install.
procedure LinkRedline();
var
  Exe: String;
  Code: Integer;
begin
  Exe := ExpandConstant('{app}\RedlineApp\Redline.exe');
  if not WizardIsTaskSelected('redline') then Exit;
  if not FileExists(Exe) then Exit;
  if WizardIsTaskSelected('redline\pdf') then
    Exec(Exe, '--register', '', SW_HIDE, ewWaitUntilTerminated, Code)
  else
    Exec(Exe, '--unregister', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if WizardIsTaskSelected('redline\snip') then
    Exec(Exe, '--snip-on', '', SW_HIDE, ewWaitUntilTerminated, Code)
  else
    Exec(Exe, '--snip-off', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// Last line of defence (also covers silent installs): never write over a loaded DLL.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if RevitRunning() then
    Result := 'Revit is running. Close every Revit window, then run Setup again.'
  else
    ReleaseRedline();
end;

// ------------------------------------------------------------- manifests

// The .addin manifest for one Revit version, pointing at that version's DLL.
procedure WriteManifest(Year: String);
var
  Lines: TArrayOfString;
  AddinDir, ManifestPath, AsmPath: String;
begin
  AddinDir     := ExpandConstant('{userappdata}\Autodesk\Revit\Addins\') + Year;
  ManifestPath := AddinDir + '\RevoBIM.addin';
  AsmPath      := ExpandConstant('{app}\') + Year + '\RevoBIM.Revit.dll';

  ForceDirectories(AddinDir);

  SetArrayLength(Lines, 11);
  Lines[0]  := '<?xml version="1.0" encoding="utf-8"?>';
  Lines[1]  := '<RevitAddIns>';
  Lines[2]  := '  <AddIn Type="Application">';
  Lines[3]  := '    <Name>RevoBIM Tools</Name>';
  Lines[4]  := '    <Assembly>' + AsmPath + '</Assembly>';
  Lines[5]  := '    <AddInId>' + AddinGuid + '</AddInId>';
  Lines[6]  := '    <FullClassName>RevoBIM.App</FullClassName>';
  Lines[7]  := '    <VendorId>RevoBIM</VendorId>';
  Lines[8]  := '    <VendorDescription>RevoBIM LTD</VendorDescription>';
  Lines[9]  := '  </AddIn>';
  Lines[10] := '</RevitAddIns>';

  SaveStringsToFile(ManifestPath, Lines, False);
end;

// ------------------------------------------------------------- shortcuts

// Set the keyboard shortcuts for the chosen Revit versions. SetShortcuts.ps1 edits each version's
// KeyboardShortcuts.xml (Revit is closed, or it would rewrite the file on exit), keeps a backup, and
// logs to %AppData%\RevoBIM\logs\keyboard_shortcuts.txt. It never fails the install.
procedure SetKeyboardShortcuts();
var
  Years: String;
  ResultCode: Integer;
begin
  Years := '';
  if WizardIsComponentSelected('r2023') then Years := Years + ',2023';
  if WizardIsComponentSelected('r2024') then Years := Years + ',2024';
  if WizardIsComponentSelected('r2025') then Years := Years + ',2025';
  if WizardIsComponentSelected('r2026') then Years := Years + ',2026';
  if WizardIsComponentSelected('r2027') then Years := Years + ',2027';
  if Years = '' then Exit;
  Delete(Years, 1, 1);
  try
    ExtractTemporaryFile('SetShortcuts.ps1');
    ExtractTemporaryFile('shortcuts.txt');
    Exec('powershell.exe',
         '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\SetShortcuts.ps1') + '" -Years ' + Years,
         ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  except
    // Shortcuts are a convenience: whatever goes wrong here must not undo an install.
  end;
end;

// Night Shift left unticked on a later install: its tasks go from Windows Task Scheduler while its exe is still there to do it.
procedure UnscheduleNightShift();
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\NightShiftApp\RevoBIM.NightShift.exe')) then
    Exec(ExpandConstant('{app}\NightShiftApp\RevoBIM.NightShift.exe'), '--unschedule', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// The Family Recipes discipline list can be edited beside its exe. Before the old copy goes, set the list aside; once the
// new one is in, put it back as disciplines.previous.json if it was different.
procedure KeepDisciplines(Before: Boolean);
var
  Dir, Kept, Earlier: String;
begin
  Dir := ExpandConstant('{app}\FamilyRecipesApp');
  Kept := ExpandConstant('{tmp}\disciplines.kept.json');
  Earlier := ExpandConstant('{tmp}\disciplines.earlier.json');
  if Before then
  begin
    if FileExists(Dir + '\disciplines.json') then CopyFile(Dir + '\disciplines.json', Kept, False);
    if FileExists(Dir + '\disciplines.previous.json') then CopyFile(Dir + '\disciplines.previous.json', Earlier, False);
    Exit;
  end;
  if not FileExists(Dir + '\disciplines.json') then Exit;
  if FileExists(Earlier) then CopyFile(Earlier, Dir + '\disciplines.previous.json', False);
  if FileExists(Kept) then
    if GetSHA256OfFile(Kept) <> GetSHA256OfFile(Dir + '\disciplines.json') then
      CopyFile(Kept, Dir + '\disciplines.previous.json', False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Years: array[0..4] of String;
  I: Integer;
begin
  if CurStep = ssInstall then KeepDisciplines(True);
  if CurStep = ssPostInstall then
  begin
    KeepDisciplines(False);
    Years[0] := '2023'; Years[1] := '2024'; Years[2] := '2025'; Years[3] := '2026'; Years[4] := '2027';
    for I := 0 to 4 do
      if Pos(',' + Years[I] + ',', RemoveYears) > 0 then RemoveOldBuild(Years[I]);
    if WizardIsComponentSelected('r2023') then WriteManifest('2023');
    if WizardIsComponentSelected('r2024') then WriteManifest('2024');
    if WizardIsComponentSelected('r2025') then WriteManifest('2025');
    if WizardIsComponentSelected('r2026') then WriteManifest('2026');
    if WizardIsComponentSelected('r2027') then WriteManifest('2027');
    if WizardIsTaskSelected('shortcuts') then SetKeyboardShortcuts();
    LinkRedline();
  end;
end;
