@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
if exist "%~dp0.tools\dotnet\dotnet.exe" (
  set "DOTNET_ROOT=%~dp0.tools\dotnet"
  set "DOTNET_CLI_HOME=%~dp0.tools\home"
  set "NUGET_PACKAGES=%~dp0.tools\packages"
  set "PATH=%~dp0.tools\dotnet;%PATH%"
)
where.exe dotnet.exe >nul 2>&1 || goto failed
dotnet.exe build "src\App\MingCleanUp.csproj" -c Release --nologo -v:q || goto failed
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "$p = Start-Process -FilePath (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source -ArgumentList 'src\App\bin\Release\net10.0-windows\MingCleanUp.dll' -WindowStyle Hidden -WorkingDirectory (Get-Location).Path -PassThru -ErrorAction Stop; if ($p.WaitForExit(700)) {exit $p.ExitCode}"
if errorlevel 1 goto failed
exit /b 0

:failed
echo MingCleanUp failed to start. Check the build messages above.
echo Requires the .NET 10 SDK for Windows. Run setup.cmd in this folder to check prerequisites.
echo https://dotnet.microsoft.com/download/dotnet/10.0
pause
exit /b 1
