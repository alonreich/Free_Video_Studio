@echo off
set "FVS_CER=%FVS_SECRETS_DIR%\fvs-dev-root-ca.cer"
if not defined FVS_SECRETS_DIR set "FVS_CER=C:\Software_Development\Projects_Sensitive_Data\FreeVideoStudio\ssl-certificate\fvs-dev-root-ca.cer"
if not exist "%FVS_CER%" set "FVS_CER=%~dp0fvs-dev-root-ca.cer"
certutil -user -addstore Root "%FVS_CER%"
exit /b %ERRORLEVEL%
