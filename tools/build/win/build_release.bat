@echo off

call "%~dp0_build_all.bat" Release auto auto %*
exit /b %ERRORLEVEL%
