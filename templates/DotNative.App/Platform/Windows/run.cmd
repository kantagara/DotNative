@echo off
setlocal
if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" goto launch
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%vswhere%" goto missing
set "vsroot="
for /f "usebackq delims=" %%V in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vsroot=%%V"
if not defined vsroot goto missing
call "%vsroot%\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64
if errorlevel 1 exit /b 1
:launch
cd /d "%~dp0..\.." || exit /b 1
dotnet tool exec %1 -- run windows --hot-reload --project .
exit /b %errorlevel%
:missing
echo Install Visual Studio Build Tools with Desktop development with C++ and a Windows SDK. 1>&2
exit /b 1
