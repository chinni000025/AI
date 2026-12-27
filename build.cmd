@echo off
setlocal enabledelayedexpansion
set TARGET=%~1
if "%TARGET%"=="" set TARGET=all
set CONFIG=%~2
if "%CONFIG%"=="" set CONFIG=Debug

set CONNECTIVITY_SLN=AIEngineConnectivity\AIEngineConnectivity.slnx
set CORE_SLN=AIEngineCore\AIEngineCore.slnx
set GATEWAY_CORE_SLN=AIEngineGatewayCore\AIEngineGatewayCore.slnx
set GATEWAY_SLN=AIEngineGateway\AIEngineGateway.slnx
set GATEWAY_PROJ=AIEngineGateway\AIEngineGateway.csproj
set SPEECH_SLN=AIEngineSpeechRecognition\AIEngineSpeechRecognition.slnx
set SYNTHESIS_SLN=AIEngineSpeechSynthesis\AIEngineSpeechSynthesis.slnx
set INSTALLER_SLN=AIEngineInstaller\AIEngineInstaller.slnx
set INSTALLER_PROJ=AIEngineInstaller\AIEngineInstaller.csproj
set REDIS_SLN=AIEngineRedis\AIEngineRedis.slnx
set NEXUS_SLN=AIEngineNexus\AIEngineNexus.slnx
set BRIDGE_SLN=AIEngineBridge\AIEngineBridge.slnx

if /I "%TARGET%"=="all" goto build_all
if /I "%TARGET%"=="connectivity" goto build_connectivity
if /I "%TARGET%"=="core" goto build_core
if /I "%TARGET%"=="gateway_core" goto build_gateway_core
if /I "%TARGET%"=="gatewaycore" goto build_gateway_core
if /I "%TARGET%"=="aienginegateway_core" goto build_gateway_core
if /I "%TARGET%"=="aienginegatewaycore" goto build_gateway_core
if /I "%TARGET%"=="speech" goto build_speech
if /I "%TARGET%"=="synthesis" goto build_synthesis
if /I "%TARGET%"=="client" goto build_client
if /I "%TARGET%"=="gateway" goto build_gateway
if /I "%TARGET%"=="bridge" goto build_bridge
if /I "%TARGET%"=="installer" goto build_installer
if /I "%TARGET%"=="redis" goto build_redis
if /I "%TARGET%"=="nexus" goto build_nexus

echo Unknown target: %TARGET%
echo Usage: build.cmd [all^|connectivity^|core^|redis^|gateway_core^|speech^|synthesis^|client^|gateway^|bridge^|nexus^|installer] [Release^|Debug]
exit /b 1

:build_all
call :build_connectivity
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_redis
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_core
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_speech
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_synthesis
if !errorlevel! neq 0 exit /b !errorlevel!
if exist "%GATEWAY_CORE_SLN%" (
    call :build_gateway_core
    if !errorlevel! neq 0 exit /b !errorlevel!
)
call :build_client
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_gateway
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_bridge
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_nexus
if !errorlevel! neq 0 exit /b !errorlevel!
call :build_installer
if !errorlevel! neq 0 exit /b !errorlevel!
echo Build completed successfully for target: all
goto end

:build_connectivity
echo.
echo Building AIEngineConnectivity (%CONFIG%)...
dotnet build "%CONNECTIVITY_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
echo Updating AIEngineConnectivity references in dependent solutions...
if not exist "AIEngineCore\libs" mkdir "AIEngineCore\libs"
if not exist "AIEngineGateway\libs" mkdir "AIEngineGateway\libs"
if not exist "AIEngineInstaller\libs" mkdir "AIEngineInstaller\libs"
if not exist "AIEngineGatewayCore\AIEngineGatewayCore\libs" mkdir "AIEngineGatewayCore\AIEngineGatewayCore\libs"
copy /Y "AIEngineConnectivity\bin\%CONFIG%\net10.0\AIEngineConnectivity.*" "AIEngineCore\libs\"
copy /Y "AIEngineConnectivity\bin\%CONFIG%\net10.0\AIEngineConnectivity.*" "AIEngineGateway\libs\"
copy /Y "AIEngineConnectivity\bin\%CONFIG%\net10.0\AIEngineConnectivity.*" "AIEngineInstaller\libs\"
copy /Y "AIEngineConnectivity\bin\%CONFIG%\net10.0\AIEngineConnectivity.*" "AIEngineGatewayCore\AIEngineGatewayCore\libs\"
goto :eof

:build_core
echo.
echo Building AIEngineCore (%CONFIG%)...
dotnet build "%CORE_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
echo Updating AIEngineCore references in dependent solutions...
if not exist "AIEngineGateway\libs" mkdir "AIEngineGateway\libs"
if not exist "AIEngineInstaller\libs" mkdir "AIEngineInstaller\libs"
copy /Y "AIEngineCore\bin\%CONFIG%\net10.0\AIEngineCore.*" "AIEngineGateway\libs\"
copy /Y "AIEngineCore\bin\%CONFIG%\net10.0\AIEngineCore.*" "AIEngineInstaller\libs\"
goto :eof

:build_gateway_core
echo.
echo Building AIEngineGatewayCore (%CONFIG%)...
dotnet build "%GATEWAY_CORE_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
echo Updating AIEngineGatewayCore references in dependent solutions...
if not exist "AIEngineGateway\libs" mkdir "AIEngineGateway\libs"
if not exist "AIEngineInstaller\libs" mkdir "AIEngineInstaller\libs"
copy /Y "AIEngineGatewayCore\AIEngineGatewayCore\bin\%CONFIG%\net10.0\AIEngineGatewayCore.*" "AIEngineGateway\libs\"
copy /Y "AIEngineGatewayCore\AIEngineGatewayCore\bin\%CONFIG%\net10.0\AIEngineGatewayCore.*" "AIEngineInstaller\libs\"
goto :eof

:build_speech
echo.
echo Building AIEngineSpeechRecognition (%CONFIG%)...
dotnet build "%SPEECH_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_synthesis
echo.
echo Building AIEngineSpeechSynthesis (%CONFIG%)...
dotnet build "%SYNTHESIS_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_client
echo.
echo Building AIEngineClient Angular Web App...
pushd AIEngineClient
call npm run build
if !errorlevel! neq 0 (
    popd
    exit /b !errorlevel!
)
popd
goto :eof

:build_gateway
echo.
echo Building AIEngineGateway (%CONFIG%)...
dotnet build "%GATEWAY_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_installer
echo.
echo Building AIEngineInstaller (%CONFIG%)...
dotnet build "%INSTALLER_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_redis
echo.
echo Building AIEngineRedis (%CONFIG%)...
dotnet build "%REDIS_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_bridge
echo.
echo Building AIEngineBridge (%CONFIG%)...
dotnet build "%BRIDGE_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:build_nexus
echo.
echo Building AIEngineNexus (%CONFIG%)...
dotnet build "%NEXUS_SLN%" -c "%CONFIG%"
if !errorlevel! neq 0 exit /b !errorlevel!
goto :eof

:end
endlocal
exit /b 0
