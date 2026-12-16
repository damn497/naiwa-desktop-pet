@echo off
setlocal
cd /d %~dp0
powershell -NoProfile -Command "[IO.File]::WriteAllBytes('assets\frog-blank.png',[Convert]::FromBase64String([IO.File]::ReadAllText('assets\frog-blank.png.b64'))); [IO.File]::WriteAllBytes('assets\frog.ico',[Convert]::FromBase64String([IO.File]::ReadAllText('assets\frog.ico.b64')))"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /out:NaiWaPet.exe /win32icon:assets\frog.ico /resource:assets\frog-blank.png,NaiWaPet.frog.png /reference:System.Windows.Forms.dll /reference:System.Drawing.dll src\NaiWaPet.cs
if errorlevel 1 (echo Build failed & pause & exit /b 1)
echo Built NaiWaPet.exe - double click to run.
pause
