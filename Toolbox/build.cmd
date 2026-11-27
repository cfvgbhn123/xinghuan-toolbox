@echo off
setlocal
cd /d "%~dp0"
dotnet build Toolbox.csproj -c Release
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --self-test
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --kvm-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --kvm-shortcut-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --kvm-secure-client-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --kvm-raw-mouse-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --kvm-cycle-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --keep-awake-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --miio-lan-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --mi-tv-lan-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --xiaomi-cloud-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --home-client-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --pc-control-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --archive-checks
if errorlevel 1 exit /b 1
dotnet bin\Release\net10.0-windows\OrbitToolbox.dll --photo-checks
if errorlevel 1 exit /b 1
dotnet publish Toolbox.csproj -c Release -r win-x64 --self-contained true -o release\OrbitToolbox -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
if errorlevel 1 exit /b 1
copy /y README.md release\OrbitToolbox\README.md >nul
copy /y HomeSetup.md release\OrbitToolbox\HomeSetup.md >nul
copy /y KvmSetup.md release\OrbitToolbox\KvmSetup.md >nul
copy /y bin\Release\net10.0-windows\archive-checks.txt release\OrbitToolbox\archive-checks.txt >nul
copy /y bin\Release\net10.0-windows\photo-checks.txt release\OrbitToolbox\photo-checks.txt >nul
copy /y research\API-调查报告.md release\OrbitToolbox\API-调查报告.md >nul
exit /b 0
