# 星环工具箱 · ORBIT

Windows 桌面工具箱。软件源码位于 `Toolbox/`，共享的网络监控和备忘录代码位于仓库根目录及 `DailyMemo/`。

详细功能与使用说明见 [Toolbox/README.md](Toolbox/README.md)。

## 构建

需要 Windows 及 .NET 10 SDK。在 `Toolbox` 目录运行 `build.cmd`，或执行：

```cmd
dotnet build Toolbox/Toolbox.csproj -c Release
```

本次导入包含当前本地源码、构建所需依赖、资源和测试夹具；不包含本地账号配置、运行数据、编译缓存及发布安装包。
