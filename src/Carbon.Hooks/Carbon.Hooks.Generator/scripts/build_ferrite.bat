@echo off
setlocal EnableDelayedExpansion

:: Builds the Ferrite hooks: generates Carbon.Hooks.Oxide from Unity's Rust.opj, fitted to Rust's Ferrite branch,
:: builds Carbon for Ferrite with HOOKGEN for <target> and its Unix variant and stages the hook DLLs under
:: ftp\server\<target>_ferrite[unix]\<protocol>\carbon\managed\hooks, the folders Carbon.Hooks.Oxide downloads from.
::
:: Usage: build_ferrite.bat <Debug|Release> <protocol> [unity steam branch, default matches the git branch] [opj url, default local Rust.opj]
::                          [ferrite steam branch, default the unity branch's counterpart]
:: Exits with 3 when the Ferrite branch has no preloader yet

for %%I in ("%~dp0..") do set "WORKDIR=%%~fI"
for %%I in ("%WORKDIR%\..\..\..") do set "ROOT=%%~fI"

set "TARGET=%~1"
set "PROTOCOL=%~2"
set "STEAM_TARGET=%~3"
set "RUST_OPJ=%~4"
set "FERRITE_TARGET=%~5"
set "ID=Carbon.Hooks.Oxide"
set "CARBON_REDIST=%WORKDIR%\ftp"
set "OUT_CSFILES=%ROOT%\src\Carbon.Hooks\%ID%\src-ferrite"

if "%TARGET%"=="" set /p TARGET=Target: 
if "%PROTOCOL%"=="" set /p PROTOCOL=Carbon Protocol: 
if "%STEAM_TARGET%"=="" (
	for /f "tokens=1,2 delims==" %%A in ('call "%ROOT%\tools\build\win\_runner.bat" tools/build/runners/branch.cs') do if "%%A"=="rust-branch" set "STEAM_TARGET=%%B"
)
if "%STEAM_TARGET%"=="" (
	echo ** Could not resolve the Steam branch, pass one as the third argument
	exit /b 1
)

set "UPDATE_ARGS="
if not "%FERRITE_TARGET%"=="" set "UPDATE_ARGS=-unity"

echo ** Initializing Carbon Ferrite hook build for protocol %PROTOCOL%

if not exist "%CARBON_REDIST%\logs" mkdir "%CARBON_REDIST%\logs"

pushd "%ROOT%"

echo ** Carbon Bootstrap [STEAM: %STEAM_TARGET%]
dotnet run --project "src\Carbon.Tools\Carbon.Runner" "tools\build\runners\bootstrap.cs" || goto :fail
dotnet run --project "src\Carbon.Tools\Carbon.Runner" "tools\build\runners\update.cs" %STEAM_TARGET% %UPDATE_ARGS% || goto :fail
if not "%FERRITE_TARGET%"=="" (
	dotnet run --project "src\Carbon.Tools\Carbon.Runner" "tools\build\runners\update.cs" %FERRITE_TARGET% || goto :fail
)

if not exist "%ROOT%\rust\windows_ferrite\bin\Assembly-CSharp.dll" goto :fail
if not exist "%ROOT%\rust\windows_ferrite\bin\Ferrite.Mods.Preload.dll" goto :no_preloader

if not "%RUST_OPJ%"=="" (
	echo ** Downloading OPJ file from '%RUST_OPJ%'
	curl -fSL -o "%WORKDIR%\.rust\Rust.opj" "%RUST_OPJ%" || goto :fail
) else (
	echo ** No OPJ endpoint, using the local Rust.opj
)

echo ** Generate the hooks from Rust.opj, fitted to Ferrite
del /q "%OUT_CSFILES%\*.cs" 2>NUL
del /q "%OUT_CSFILES%\*.txt" 2>NUL
dotnet run --project "%WORKDIR%\src" -- ^
	--input "%WORKDIR%\.rust\Rust.opj" ^
	--port-from "%ROOT%\rust\windows\RustDedicated_Data\Managed" ^
	--managed "%ROOT%\rust\windows_ferrite\bin" --output "%OUT_CSFILES%" || goto :fail

for %%T in (%TARGET%Unix %TARGET%) do (
	set "WORKING_TARGET=%%T"
	set "CDN_TARGET=%%T"
	set "CDN_TARGET=!CDN_TARGET:Unix=!"
	set "CDN_SUFFIX="
	if /i not "%%T"=="%TARGET%" set "CDN_SUFFIX=unix"
	for %%L in (debug release) do if /i "!CDN_TARGET!"=="%%L" set "CDN_TARGET=%%L"
	set "CDN_TARGET=!CDN_TARGET!_ferrite!CDN_SUFFIX!"
	set "OUT_LOG=%CARBON_REDIST%\logs\log_!CDN_TARGET!_%STEAM_TARGET%.txt"
	set "OUT_HOOKS=%ROOT%\release\.tmp\%%T.Ferrite\carbon\managed\hooks"
	set "OUT_FTP=%CARBON_REDIST%\server\!CDN_TARGET!\%PROTOCOL%\carbon\managed\hooks"

	echo ---------------------------------------------------------------------------
	echo   Configuration: %%T [Ferrite, %STEAM_TARGET%]
	echo      CDN target: !CDN_TARGET!
	echo ---------------------------------------------------------------------------

	echo ** Build Carbon for Ferrite [HOOKGEN]
	dotnet run --project "src\Carbon.Tools\Carbon.Runner" "tools\build\runners\build.cs" %%T HOOKGEN edge_build -ferrite -noarchive > "!OUT_LOG!" 2>&1 || (
		type "!OUT_LOG!"
		goto :fail
	)

	echo ** Release the dlls
	if not exist "!OUT_FTP!" mkdir "!OUT_FTP!"
	for %%D in (Carbon.Hooks.Oxide.dll Carbon.Hooks.Community.dll) do (
		if not exist "!OUT_HOOKS!\%%D" (
			echo ** Missing build output: !OUT_HOOKS!\%%D
			goto :fail
		)
		copy /y "!OUT_HOOKS!\%%D" "!OUT_FTP!\%%D" >NUL || goto :fail
	)
)

:: Uploading happens in the "SFTP - Upload Hooks" step of .github/workflows/hook-build.yml
popd
endlocal & exit /b 0

:fail
popd
endlocal & exit /b 1

:no_preloader
echo ** Rust's Ferrite branch has no Ferrite preloader yet
popd
endlocal & exit /b 3
