@echo off
setlocal
set "GCC=%~1"
if not defined GCC set "GCC=gcc"
pushd "%~dp0.."
if not exist build mkdir build
set "FLAGS=-shared -O2 -s -nostdlib -ffreestanding -fno-asynchronous-unwind-tables -Wl,-e,_DllMain@12 -Wl,--no-insert-timestamp -Wl,--enable-stdcall-fixup dll\proxy.c -lkernel32"
"%GCC%" -DPROXY_D3D9 -o build\d3d9.dll %FLAGS% || goto error
"%GCC%" -DPROXY_DINPUT8 -o build\dinput8.dll %FLAGS% || goto error
popd
exit /b 0
:error
popd
exit /b 1
