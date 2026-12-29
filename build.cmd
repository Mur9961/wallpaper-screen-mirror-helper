@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework 4.x csc.exe not found.
  exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize+ /out:ScreenMirrorHelper.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll ScreenMirrorHelper.cs
if errorlevel 1 exit /b 1
echo Built ScreenMirrorHelper.exe
