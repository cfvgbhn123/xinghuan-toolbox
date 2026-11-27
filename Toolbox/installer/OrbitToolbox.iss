; 星环工具箱：安装包只收录发布二进制、说明和 7-Zip 发行物。
#ifndef AppVersion
  #define AppVersion "1.5.2"
#endif
#ifndef PublishDir
  #define PublishDir "..\release\OrbitToolbox-" + AppVersion + "-kvm"
#endif
#ifndef SetupOutputDir
  #define SetupOutputDir "..\release"
#endif

[Setup]
AppId={{4CE3C6EC-0421-4FD4-81AA-F937366B7016}
AppName=星环工具箱
AppVersion={#AppVersion}
AppVerName=星环工具箱 {#AppVersion}（KVM 群控）
AppPublisher=OrbitToolbox
DefaultDirName={localappdata}\Programs\OrbitToolbox
DefaultGroupName=星环工具箱
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallDisplayName=星环工具箱
UninstallDisplayIcon={app}\OrbitToolbox.exe
SetupIconFile=..\assets\Orbit.ico
InfoBeforeFile=InstallNotes.zh-CN.txt
OutputDir={#SetupOutputDir}
OutputBaseFilename=OrbitToolbox-{#AppVersion}-Setup-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=115
UsePreviousAppDir=yes
UsePreviousTasks=yes
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "zhcn"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "在桌面创建星环工具箱快捷方式"; GroupDescription: "快捷方式："

[Files]
; 显式文件清单，不打包发布目录中的设置、配对密钥、日志、测试输出或截图。
Source: "{#PublishDir}\OrbitToolbox.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#PublishDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\KvmSetup.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\HomeSetup.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#PublishDir}\tools\7zip\*"; DestDir: "{app}\tools\7zip"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autodesktop}\星环工具箱"; Filename: "{app}\OrbitToolbox.exe"; Tasks: desktopicon; WorkingDir: "{app}"
Name: "{group}\星环工具箱"; Filename: "{app}\OrbitToolbox.exe"; WorkingDir: "{app}"
Name: "{group}\KVM 群控设置"; Filename: "{app}\OrbitToolbox.exe"; Parameters: "--page kvm"; WorkingDir: "{app}"
Name: "{group}\卸载星环工具箱"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\OrbitToolbox.exe"; Parameters: "--page kvm"; Description: "打开星环工具箱的 KVM 群控设置"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeUninstall(): Boolean;
begin
  Result := True;
  if (not UninstallSilent) and RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\OrbitToolboxKvmInput') then
    Result := MsgBox('检测到 KVM 锁屏输入后台服务仍已安装。' + #13#10 + #13#10 +
      '建议先返回星环工具箱的 KVM 页面，点击“移除后台服务”并完成管理员授权，再卸载当前用户程序。' + #13#10 + #13#10 +
      '继续卸载会保留后台服务及其 Program Files 文件。是否继续仅卸载当前用户程序？',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;
