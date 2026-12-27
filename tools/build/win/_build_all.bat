@echo off

rem Builds Carbon, Carbon Vanilla and Carbon for Ferrite (skipped when the Rust branch has no preloader)
call "%~dp0build.bat" %* || exit /b 1
call "%~dp0build.bat" %* -vanilla || exit /b 1
call "%~dp0build.bat" %* -ferrite -optional
exit /b %ERRORLEVEL%
