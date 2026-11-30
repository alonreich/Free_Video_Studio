@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-qa-tests.ps1" %*
exit /b %ERRORLEVEL%
