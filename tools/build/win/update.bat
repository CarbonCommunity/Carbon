@echo off

call "%~dp0_runner.bat" tools/build/runners/update.cs %*
exit /b %ERRORLEVEL%
