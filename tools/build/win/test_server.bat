@echo off
setlocal EnableDelayedExpansion

:: Builds Carbon (Debug), deploys it into a local Rust server under .tmp\servers\<branch>
:: and starts it on QAIsland. The server is downloaded with DepotDownloader on first run.
::
:: Usage: test_server.bat [-ferrite] [-nobuild] [-hooks] [-update] [-branch <steam branch>] [-level <server.level>]
::   -ferrite  Carbon for Ferrite on Rust's .NET 11 server
::   -nobuild  skip the Carbon build, deploy what's already in release\.tmp\Debug
::   -hooks    regenerate Carbon.Hooks.Oxide from the local OPJ and build it (HOOKGEN)
::             instead of downloading the published protocol hooks
::   -update   re-download / validate the Rust server before starting
::   -branch   Steam branch (default: the one matching the git branch, else main's)
::   -level    server.level (default: QAIsland)

:: shift (argument parsing below) also shifts %0, so take the script folder first
set "SCRIPTS=%~dp0"
for %%I in ("%SCRIPTS%..\..\..") do set "ROOT=%%~fI"

set "FERRITE=0"
set "BUILD=1"
set "HOOKS=0"
set "UPDATE=0"
set "BRANCH="
set "LEVEL=QAIsland"

:args
if "%~1"=="" goto args_done
if /i "%~1"=="-ferrite" set "FERRITE=1"
if /i "%~1"=="-nobuild" set "BUILD=0"
if /i "%~1"=="-hooks" set "HOOKS=1"
if /i "%~1"=="-update" set "UPDATE=1"
if /i "%~1"=="-branch" set "BRANCH=%~2" & shift
if /i "%~1"=="-level" set "LEVEL=%~2" & shift
shift
goto args
:args_done

set "BRANCH_ARGS="
if "%FERRITE%"=="1" set "BRANCH_ARGS=-ferrite"
if not defined BRANCH (
	for /f "tokens=1,2 delims==" %%A in ('call "%SCRIPTS%_runner.bat" tools/build/runners/branch.cs %BRANCH_ARGS%') do if "%%A"=="rust-branch" set "BRANCH=%%B"
)
if not defined BRANCH (
	echo ** Could not resolve the Steam branch, pass one with -branch
	exit /b 1
)

set "SERVER=%ROOT%\.tmp\servers\%BRANCH%"
set "RELEASE=%ROOT%\release\.tmp\Debug"
set "FLAVOR="
set "CARBON_DLL=carbon\managed\Carbon.dll"
set "EXE=RustDedicated.exe"
if "%FERRITE%"=="1" (
	set "RELEASE=%ROOT%\release\.tmp\Debug.Ferrite"
	set "FLAVOR=-ferrite"
	set "CARBON_DLL=preload\Carbon.Ferrite.dll"
)

echo ---------------------------------------------------------------------------
echo   Steam branch: %BRANCH%
if "%FERRITE%"=="1" echo         Flavor: Ferrite
echo         Server: %SERVER%
echo          Level: %LEVEL%
echo ---------------------------------------------------------------------------

:: Rust server
if not exist "%SERVER%\RustDedicated.exe" set "UPDATE=1"
if "%UPDATE%"=="1" (
	echo ** Downloading Rust server [%BRANCH%]
	dotnet build "%ROOT%\tools\depot\DepotDownloader" -v q -nologo || exit /b 1
	dotnet run --no-build --project "%ROOT%\tools\depot\DepotDownloader" -- ^
		-app 258550 -os windows -branch %BRANCH% -validate -dir "%SERVER%" || exit /b 1
)

:: Carbon
if "%BUILD%"=="1" (
	if "%HOOKS%"=="1" (
		echo ** Generating Oxide hooks from the local OPJ
		set "GEN=%ROOT%\src\Carbon.Hooks\Carbon.Hooks.Generator"
		set "OXIDE_SRC=%ROOT%\src\Carbon.Hooks\Carbon.Hooks.Oxide\src"
		set "MANAGED=%ROOT%\rust\windows\RustDedicated_Data\Managed"
		set "PORT_ARGS="
		if "%FERRITE%"=="1" (
			set "OXIDE_SRC=!OXIDE_SRC!-ferrite"
			set PORT_ARGS=--port-from "!MANAGED!"
			set "MANAGED=%ROOT%\rust\windows_ferrite\bin"
		)
		del /q "!OXIDE_SRC!\*.cs" 2>NUL
		dotnet run --project "!GEN!\src" -- --input "!GEN!\.rust\Rust.opj" !PORT_ARGS! ^
			--managed "!MANAGED!" --output "!OXIDE_SRC!" || exit /b 1

		echo ** Building Carbon [Debug, HOOKGEN] %FLAVOR%
		call "%SCRIPTS%build.bat" Debug HOOKGEN auto -noarchive %FLAVOR% || exit /b 1
	) else (
		echo ** Building Carbon [Debug] %FLAVOR%
		call "%SCRIPTS%build.bat" Debug auto auto -noarchive %FLAVOR% || exit /b 1
	)
)

if not exist "%RELEASE%\%CARBON_DLL%" (
	echo ** No Carbon build at '%RELEASE%', run without -nobuild
	exit /b 1
)

echo ** Deploying Carbon to the server
robocopy "%RELEASE%" "%SERVER%" /E /NFL /NDL /NJH /NJS /NP >NUL
if %ERRORLEVEL% GEQ 8 (
	echo ** Deploy failed [robocopy %ERRORLEVEL%]
	exit /b 1
)

:: Local builds are unversioned; keep the preloader / runtime from replacing them with edge
echo ** Disabling self-updating in carbon\config.json
powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path $env:SERVER 'carbon\config.json'; if (Test-Path $p) { $c = Get-Content $p -Raw | ConvertFrom-Json } else { $c = [pscustomobject]@{} }; if (-not $c.SelfUpdating) { $c | Add-Member -NotePropertyName SelfUpdating -NotePropertyValue ([pscustomobject]@{}) -Force }; $c.SelfUpdating | Add-Member -NotePropertyName Enabled -NotePropertyValue $false -Force; $c.SelfUpdating | Add-Member -NotePropertyName HookUpdates -NotePropertyValue $false -Force; $c | ConvertTo-Json -Depth 32 | Set-Content $p -Encoding UTF8" || exit /b 1

echo ** Starting the server
pushd "%SERVER%"
"%SERVER%\%EXE%" -nographics -batchmode -logs -silent-crashes ^
	-server.hostname "Carbon Test Server" ^
	-server.identity "carbon" ^
	-server.level "%LEVEL%" ^
	-server.port 28015 ^
	-server.queryport 28016 ^
	-rcon.port 28017 ^
	-rcon.password "carbondev" ^
	-rcon.web true ^
	-server.maxplayers 10 ^
	-server.saveinterval 400 ^
	-chat.serverlog 1 ^
	+baseboat.generate_paths 0 ^
	-logfile "carbon_log.txt"
set "EXIT_CODE=%ERRORLEVEL%"

popd

endlocal & exit /b %EXIT_CODE%
