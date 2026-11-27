@echo off
setlocal
rem Use the dotnet host to avoid the SDK csc.exe CET incompatibility on older Windows.
for /f "delims=" %%v in ('dotnet --version') do set "NETSENTINEL_SDK=%%v"
for /f "delims=" %%d in ('where dotnet.exe') do if not defined NETSENTINEL_DOTNET set "NETSENTINEL_DOTNET=%%~dpd"
dotnet "%NETSENTINEL_DOTNET%sdk\%NETSENTINEL_SDK%\Roslyn\bincore\csc.dll" %*
