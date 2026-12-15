@echo off
setlocal
pushd "%~dp0"
if not defined SAGE_GCC if exist "..\Toolchain\w64devkit\bin\gcc.exe" set "SAGE_GCC=%~dp0..\Toolchain\w64devkit\bin\gcc.exe"
set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist build mkdir build
if not exist "%CSC%" (echo Install .NET Framework 4.8. & goto error)
call dll\build.bat "%SAGE_GCC%" || goto error
set "FLAGS=/nologo /optimize+ /platform:x86 /r:System.Core.dll"
set "COMMON=src\Games.cs src\Timing.cs"
"%CSC%" %FLAGS% /target:library /out:build\SageFramePacer.Runtime.dll %COMMON% src\FrameRuntime.cs src\Unlocker.cs || goto error
echo Built SageFramePacer.
popd
exit /b 0
:error
popd
exit /b 1
