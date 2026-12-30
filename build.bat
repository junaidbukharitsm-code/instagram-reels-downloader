@echo off
rem Rebuilds ReelSaver.exe with the compiler that is already part of Windows 10 and 11.
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /optimize+ /platform:x64 /target:winexe /out:ReelSaver.exe /win32icon:src\app.ico src\*.cs ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll ^
 /r:lib\Microsoft.Web.WebView2.Core.dll /r:lib\Microsoft.Web.WebView2.WinForms.dll ^
 /resource:lib\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll ^
 /resource:lib\Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll ^
 /resource:lib\WebView2Loader.dll,WebView2Loader.dll
if errorlevel 1 (echo Build failed.) else (echo Done: ReelSaver.exe)
pause
