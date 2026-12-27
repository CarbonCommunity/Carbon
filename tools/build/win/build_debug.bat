@echo off

call "%~dp0_build_all.bat" Debug auto auto %*
exit /b %ERRORLEVEL%
