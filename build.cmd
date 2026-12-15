@echo off
rem Uses the C# compiler that ships with Windows. Quit the button first if it is running.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32manifest:app.manifest /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:MicButton.exe MicButton.cs
