@echo off

call "%~dp0_build_all.bat" Minimal auto auto -noarchive %*
exit /b %ERRORLEVEL%
