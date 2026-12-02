@echo off

call "%~dp0_runner.bat" tools/build/runners/update_ferrite.cs %*
exit /b %ERRORLEVEL%
