# 星环工具箱安装包

构建脚本从 Toolbox.csproj 的 Version 读取版本号，并传入 Inno Setup。
当前默认发布源：Toolbox/release/OrbitToolbox-1.5.2-kvm。

在 Toolbox 目录执行：

    build-installer.cmd

也可直接执行：

    powershell.exe -NoProfile -ExecutionPolicy Bypass -File installer/Build-Installer.ps1

可选参数：-PublishDirectory、-IsccPath、-OutputDirectory，均接收完整目录或文件路径。
脚本只打包现有、已验证的发布内容，不负责 dotnet publish，不运行应用或安装器。

默认输出（文件名跟随项目版本）：

- release/OrbitToolbox-1.5.2-Setup-x64.exe
- release/OrbitToolbox-1.5.2-Setup-x64.exe.sha256

安装器使用便携 Inno Setup 6.7.4：build/installer-tools/InnoSetup/ISCC.exe。
Windows x64，自包含，当前用户安装到 %LOCALAPPDATA%/Programs/OrbitToolbox。
默认创建桌面快捷方式，同时创建开始菜单入口和标准卸载入口。
1.5.2 新增子端可选的锁屏输入后台服务，必须从 KVM 页面主动安装并完成管理员 UAC 授权；普通桌面控制继续兼容 1.5.0 子端。升级前请先手动退出旧版应用，避免文件占用。
后台服务只由 KvmSecureInstall 显式安装/更新/移除，固定安装到 Program Files/OrbitToolbox/KvmInput，以 LocalSystem 运行；当前用户安装器不会自动执行服务安装或升级。
卸载前应从 KVM 页面移除后台服务；若仍存在固定服务，交互卸载会提示，继续仅移除当前用户程序。
完成页默认勾选打开 --page kvm。应用是否启用 KVM 由应用设置决定；安装器不更改用户设置。

安装文件清单位于 OrbitToolbox.iss：[Files] 只包括主程序、根目录运行库 DLL、明确列出的说明文件及 tools/7zip。
用户设置、配对密钥、缓存、截图、检查报告不会从发布根目录进入安装包。
tools/7zip 必须包含发行物授权与 source/ 源码归档；脚本会校验必需文件及明显的意外状态文件。

卸载由 Inno Setup 管理，只移除安装记录中的程序文件和快捷方式，不递归删除用户数据目录。
脚本不自动关闭现有程序，不修改当前桌面，不试运行安装器。
