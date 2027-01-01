@echo off
setlocal
pushd "%~dp0"
if not defined SAGE_GCC if exist "..\Toolchain\w64devkit\bin\gcc.exe" set "SAGE_GCC=%~dp0..\Toolchain\w64devkit\bin\gcc.exe"
set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist build mkdir build
if not exist "%CSC%" (echo Install .NET Framework 4.8. & goto error)
call dll\build.bat "%SAGE_GCC%" || goto error
set "FLAGS=/nologo /optimize+ /platform:x86 /codepage:65001 /r:System.Core.dll"
set "BASE=src\Version.cs src\Games.cs"
set "COMMON=%BASE% src\Timing.cs"
set "RUNTIME=%COMMON% src\SteamP2P.cs src\FrameRuntime.cs src\Unlocker.cs"
"%CSC%" %FLAGS% /target:library /out:build\SageFramePacer.Runtime.dll %RUNTIME% || goto error
set "RES=/resource:build\d3d9.dll,d3d9.dll /resource:build\dinput8.dll,dinput8.dll /resource:build\SageFramePacer.Runtime.dll,SageFramePacer.Runtime.dll"
set "UI=/r:System.Drawing.dll /r:System.Windows.Forms.dll"
set "MANAGER=src\Installation.cs src\Steam.cs src\Manager.cs src\MainWindow.cs"
"%CSC%" %FLAGS% %RES% %UI% /target:winexe /out:build\SageFramePacer.exe %BASE% %MANAGER% || goto error
echo Built build\SageFramePacer.exe
if /I "%~1"=="test" (
    "%CSC%" %FLAGS% %RES% %UI% /target:exe /main:Tests /out:build\Tests.exe %RUNTIME% %MANAGER% tests\Tests.cs || goto error
    build\Tests.exe || goto error
)
popd
exit /b 0
:error
popd
exit /b 1
