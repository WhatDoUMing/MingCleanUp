@echo off
setlocal EnableExtensions DisableDelayedExpansion
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NoLogo -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0scripts\Setup.ps1" %*
exit /b %errorlevel%
