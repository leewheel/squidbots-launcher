@echo off
rem ===========================================================================
rem mpqtool build script
rem Links StormLib statically and uses static CRT (/MT) so the produced exe
rem runs without any runtime dependency. (Chinese notes: see README.md)
rem Usage: build.bat [StormLibSourceDir] [StormLibBuildDir]
rem Author: leewheel 20261212
rem ===========================================================================
setlocal

set SRC_DIR=%~dp0
if "%~1"=="" (set STORM_SRC=G:\WoWTools\StormLib) else (set STORM_SRC=%~1)
if "%~2"=="" (set STORM_BUILD=G:\WOW-COA\Tempfiles\stormlib-build) else (set STORM_BUILD=%~2)

if not exist "%STORM_SRC%\src\StormLib.h" (
    echo [ERROR] StormLib source not found: %STORM_SRC%
    exit /b 1
)
if not exist "%STORM_BUILD%\Release\StormLib.lib" (
    echo [ERROR] StormLib.lib not found: %STORM_BUILD%\Release
    echo Build it first:
    echo   cmake -S "%STORM_SRC%" -B "%STORM_BUILD%" -G "Visual Studio 18 2026" -A x64 -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded -DSTORM_USE_BUNDLED_LIBRARIES=ON -DBUILD_SHARED_LIBS=OFF
    echo   cmake --build "%STORM_BUILD%" --config Release --parallel 8
    exit /b 1
)

set VCVARS=
for %%p in (
    "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\18\Insiders\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat"
) do if exist %%p set VCVARS=%%~p

if "%VCVARS%"=="" (
    echo [ERROR] vcvars64.bat not found, install MSVC C++ toolchain first
    exit /b 1
)

call "%VCVARS%" >nul
if errorlevel 1 exit /b 1

if not exist "%SRC_DIR%obj" mkdir "%SRC_DIR%obj"

cl /nologo /EHsc /MT /O2 /std:c++17 /D_CRT_SECURE_NO_WARNINGS ^
   /I "%STORM_SRC%\src" ^
   /Fo:"%SRC_DIR%obj\\" ^
   /Fe:"%SRC_DIR%mpqtool.exe" ^
   "%SRC_DIR%mpqtool.cpp" ^
   /link /SUBSYSTEM:CONSOLE "%STORM_BUILD%\Release\StormLib.lib"

if errorlevel 1 (
    echo [ERROR] compile failed
    exit /b 1
)

echo [OK] %SRC_DIR%mpqtool.exe
endlocal
