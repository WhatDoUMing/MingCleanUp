@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "MC_DOTNET=dotnet.exe"
if exist "%~dp0.tools\dotnet\dotnet.exe" (
  set "DOTNET_ROOT=%~dp0.tools\dotnet"
  set "DOTNET_CLI_HOME=%~dp0.tools\home"
  set "NUGET_PACKAGES=%~dp0.tools\packages"
  set "MC_DOTNET=%~dp0.tools\dotnet\dotnet.exe"
)
pushd "%~dp0" || exit /b 1
"%MC_DOTNET%" msbuild "src\Cli\MingCleanUp.Cli.csproj" -restore -t:Build -p:Configuration=Release -nologo -v:q -tl:off "-clp:ErrorsOnly;NoSummary" 1>&2
if errorlevel 1 (
  popd
  echo {"error":"build_failed"}
  exit /b 1
)
if /I "%~1"=="install" (
  "%MC_DOTNET%" msbuild "src\App\MingCleanUp.csproj" -restore -t:Build -p:Configuration=Release -nologo -v:q -tl:off "-clp:ErrorsOnly;NoSummary" 1>&2
  if errorlevel 1 (
    popd
    echo {"error":"build_failed"}
    exit /b 1
  )
)
"%MC_DOTNET%" "%~dp0src\Cli\bin\Release\net10.0-windows\MingCleanUp.Cli.dll" %*
set "MC_EXIT=%errorlevel%"
popd
exit /b %MC_EXIT%
