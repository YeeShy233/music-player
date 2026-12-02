@echo off
chcp 65001 >nul
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=C:\Windows\Microsoft.NET\Framework\v4.0.30319
"%FW%\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ ^
  /out:"%~dp0dist\WhalePlayer.exe" ^
  /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" ^
  /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /win32icon:"%~dp0tools\whaleplayer.ico" ^
  "%~dp0src\WhalePlayer.cs"
