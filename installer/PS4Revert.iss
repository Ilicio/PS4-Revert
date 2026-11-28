#define MyAppName "PS4 Revert"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Ilício Júnior · PS4 Revert"
#define MyAppURL "https://github.com/Ilicio/PS4-Revert"
#define MyAppExeName "PS4Revert.App.exe"

[Setup]
AppId={{8D4F69C2-4E8B-4A31-9B7A-9F53E148D001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\PS4 Revert
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=PS4Revert-Setup-{#MyAppVersion}
SetupIconFile=..\src\PS4Revert.App\assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardImageFile=assets\wizard-side-100.bmp,assets\wizard-side-150.bmp,assets\wizard-side-200.bmp
WizardSmallImageFile=assets\wizard-small-100.bmp,assets\wizard-small-150.bmp,assets\wizard-small-200.bmp
WizardImageStretch=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
#ifexist "..\dumps\nor_001_legit_patch.bin"
Name: "copydumps"; Description: "Copiar backups (.bin) da pasta dumps para uso local (opcional)"; GroupDescription: "Arquivos de Trabalho"; Flags: unchecked
#endif

[Files]
Source: "assets\ps4-modelos-banner.bmp"; Flags: dontcopy
Source: "assets\wizard-logo-100.bmp"; Flags: dontcopy
Source: "assets\wizard-logo-150.bmp"; Flags: dontcopy
Source: "assets\wizard-logo-200.bmp"; Flags: dontcopy
Source: "..\publish\win-x64-sc\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\teensy\ps4-teensy-1.58.exe"; DestDir: "{app}\tools\teensy"; Flags: ignoreversion
Source: "..\teensy\*.hex"; DestDir: "{app}\tools\teensy"; Flags: ignoreversion
Source: "..\ps4-wee-tools-pro-1.0.5.exe"; DestDir: "{app}\tools\weetools"; Flags: ignoreversion
#ifexist "..\dumps\*.bin"
Source: "..\dumps\*.bin"; DestDir: "{localappdata}\PS4Revert\dumps"; Flags: ignoreversion onlyifdoesntexist; Tasks: copydumps
#endif

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModelsBannerImage: TBitmapImage;
  InstallPercentLabel: TNewStaticText;

procedure InitializeWizard();
var
  LogoFileName: string;
  TopY, AvailH, AvailW, MaxW, BannerWidth, BannerHeight: Integer;
begin
  { Final screen (wpFinished): show program logo only without ps4-modelos }
  if WizardForm.WizardBitmapImage2.Width >= 280 then
    LogoFileName := 'wizard-logo-200.bmp'
  else if WizardForm.WizardBitmapImage2.Width >= 200 then
    LogoFileName := 'wizard-logo-150.bmp'
  else
    LogoFileName := 'wizard-logo-100.bmp';

  ExtractTemporaryFile(LogoFileName);
  WizardForm.WizardBitmapImage2.Stretch := True;
  WizardForm.WizardBitmapImage2.Bitmap.LoadFromFile(ExpandConstant('{tmp}\' + LogoFileName));

  { Progress screen (wpInstalling): display percentage beside ProgressGauge and ps4-modelos below }
  WizardForm.ProgressGauge.Width := WizardForm.InstallingPage.ClientWidth - WizardForm.ProgressGauge.Left - ScaleX(52);

  InstallPercentLabel := TNewStaticText.Create(WizardForm);
  InstallPercentLabel.Parent := WizardForm.InstallingPage;
  InstallPercentLabel.AutoSize := False;
  InstallPercentLabel.Width := ScaleX(44);
  InstallPercentLabel.Height := WizardForm.ProgressGauge.Height;
  InstallPercentLabel.Left := WizardForm.ProgressGauge.Left + WizardForm.ProgressGauge.Width + ScaleX(8);
  InstallPercentLabel.Top := WizardForm.ProgressGauge.Top + ScaleY(2);
  InstallPercentLabel.Font.Style := [fsBold];
  InstallPercentLabel.Caption := '0%';

  ExtractTemporaryFile('ps4-modelos-banner.bmp');
  TopY := WizardForm.ProgressGauge.Top + WizardForm.ProgressGauge.Height + ScaleY(12);
  AvailW := WizardForm.InstallingPage.ClientWidth;
  MaxW := AvailW - ScaleX(16);
  AvailH := WizardForm.InstallingPage.ClientHeight - TopY - ScaleY(6);

  if AvailH > ScaleY(40) then
  begin
    BannerHeight := AvailH;
    BannerWidth := (BannerHeight * 820) div 394;
    if BannerWidth > MaxW then
    begin
      BannerWidth := MaxW;
      BannerHeight := (BannerWidth * 394) div 820;
    end;

    ModelsBannerImage := TBitmapImage.Create(WizardForm);
    ModelsBannerImage.Parent := WizardForm.InstallingPage;
    ModelsBannerImage.Bitmap.LoadFromFile(ExpandConstant('{tmp}\ps4-modelos-banner.bmp'));
    ModelsBannerImage.AutoSize := False;
    ModelsBannerImage.Stretch := True;
    ModelsBannerImage.Width := BannerWidth;
    ModelsBannerImage.Height := BannerHeight;
    ModelsBannerImage.Left := (AvailW - BannerWidth) div 2;
    ModelsBannerImage.Top := TopY + ((AvailH - BannerHeight) div 2);
  end;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var
  Pct: Integer;
begin
  if (InstallPercentLabel <> nil) and (MaxProgress > 0) then
  begin
    Pct := (CurProgress * 100) div MaxProgress;
    if Pct < 0 then Pct := 0;
    if Pct > 100 then Pct := 100;
    InstallPercentLabel.Caption := IntToStr(Pct) + '%';
  end;
end;
