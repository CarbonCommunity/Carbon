@echo off

rem Carbon for Ferrite, Rust's .NET 11 server
call "%~dp0build.bat" Debug EDGE edge_build -ferrite %*
exit /b %ERRORLEVEL%
