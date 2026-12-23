@echo off
setlocal
if "%~1"=="" exit /b 2
if not exist "%~1" mkdir "%~1"
pushd "%~1" || exit /b 2
set "opts=/nologo /std:c++20 /utf-8 /EHsc /O2 /MT /W4 /guard:cf"
cl %opts% /DOFFLINE_CHECKS "%~dp0TrafficGuard.cpp" /Fe:TrafficChecks.exe /link /guard:cf || exit /b 1
TrafficChecks.exe || exit /b 1
cl %opts% "%~dp0TrafficGuard.cpp" /Fe:TrafficGuard.exe /link /guard:cf /SUBSYSTEM:WINDOWS /DEPENDENTLOADFLAG:0x800 || exit /b 1
popd
exit /b 0
