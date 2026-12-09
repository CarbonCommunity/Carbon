@echo off

rem Carbon for Ferrite, Rust's .NET 11 server
call "%~dp0build.bat" Minimal EDGE edge_build -ferrite %*
exit /b %ERRORLEVEL%
