@echo off
rem Compila MDViewer.exe con el compilador de C# incluido en Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu /win32manifest:"%~dp0src\app.manifest" /win32icon:"%~dp0src\MDViewer.ico" /resource:"%~dp0src\MDViewer.ico",MDViewer.ico /out:"%~dp0MDViewer.exe" "%~dp0src\*.cs"
