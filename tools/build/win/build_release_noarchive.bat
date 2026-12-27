@echo off

call "%~dp0_build_all.bat" Release auto auto -noarchive %*
exit /b %ERRORLEVEL%
