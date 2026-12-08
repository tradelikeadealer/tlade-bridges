@echo off
rem TLADe Terminal for MetaTrader 5: builds TLADe_Terminal_MT5.dll (64-bit, static CRT) from the Sierra port's calc library,
rem host and painter (tools\indicatorV3\sierra), then compiles "TLADe Terminal.mq5" with MetaEditor when it is installed.
rem Run from bash:  cmd //c "C:\TLADe\tools\indicatorV3\mt5\build.cmd"
setlocal
set VCVARS=
set "VSINST=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
set "PATH=%VSINST%;%PATH%"
if exist "%VSINST%\vswhere.exe" for /f "usebackq delims=" %%i in (`vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find VC\Auxiliary\Build\vcvars64.bat`) do set "VCVARS=%%i"
if "%VCVARS%"=="" if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" set VCVARS=%ProgramFiles(x86)%\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat
if "%VCVARS%"=="" ( echo vcvars64.bat not found & exit /b 1 )
call "%VCVARS%" >nul || exit /b 1

set HERE=%~dp0
set SIERRA=%HERE%..\sierra
set OUT=%HERE%out
if not exist "%OUT%\obj" mkdir "%OUT%\obj"
rem /fp:precise: no contraction into FMA, so the doubles follow .NET's operation by operation (as the Sierra build).
set CF=/nologo /std:c++17 /O2 /EHsc /fp:precise /utf-8 /W3 /DNOMINMAX /D_CRT_SECURE_NO_WARNINGS
set CALC="%SIERRA%\calc\tlade_dotnet.cpp" "%SIERRA%\calc\tlade_json.cpp" "%SIERRA%\calc\tlade_worldlines.cpp" "%SIERRA%\calc\tlade_structure.cpp" "%SIERRA%\calc\tlade_holdbreak.cpp" "%SIERRA%\calc\tlade_levels.cpp" "%SIERRA%\calc\tlade_view.cpp"

pushd "%OUT%\obj"
cl %CF% /MT /LD /I"%SIERRA%" "%HERE%TLADe_Terminal_MT5.cpp" %CALC% /Fe"%OUT%\TLADe_Terminal_MT5.dll" /link /DLL gdiplus.lib gdi32.lib user32.lib ole32.lib || (popd & exit /b 1)
popd

set "ME=%ProgramFiles%\MetaTrader 5\MetaEditor64.exe"
if not exist "%ME%" ( echo MetaEditor not found: the .mq5 is not compiled & goto end )
copy /y "%HERE%TLADe Terminal.mq5" "%OUT%\TLADe Terminal.mq5" >nul
"%ME%" /compile:"%OUT%\TLADe Terminal.mq5" /log:"%OUT%\mq5.log"
type "%OUT%\mq5.log" | findstr /C:"Result"

:end
endlocal
