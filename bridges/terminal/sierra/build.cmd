@echo off
rem TLADe Terminal for Sierra Chart: builds the calc harnesses (test\*.exe), the smoke render and TLADe_Terminal_64.dll.
rem Run from bash:  cmd //c "C:\TLADe\tools\indicatorV3\sierra\build.cmd" [harness|dll|smoke|all]
setlocal
set VCVARS=
rem vcvars64 itself calls vswhere: the Installer folder goes on PATH. The path goes through a variable (the "(x86)" would
rem close the for's parenthesis).
set "VSINST=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
set "PATH=%VSINST%;%PATH%"
if exist "%VSINST%\vswhere.exe" for /f "usebackq delims=" %%i in (`vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find VC\Auxiliary\Build\vcvars64.bat`) do set "VCVARS=%%i"
if "%VCVARS%"=="" if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" set VCVARS=%ProgramFiles(x86)%\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat
if "%VCVARS%"=="" ( echo vcvars64.bat not found & exit /b 1 )
call "%VCVARS%" >nul || exit /b 1

set HERE=%~dp0
set WHAT=%1
if "%WHAT%"=="" set WHAT=all
set OUT=%HERE%out
if not exist "%OUT%" mkdir "%OUT%"
rem /fp:precise: no contraction into FMA, so the doubles follow .NET's operation by operation.
set CF=/nologo /std:c++17 /O2 /EHsc /fp:precise /utf-8 /W3 /DNOMINMAX /D_CRT_SECURE_NO_WARNINGS
set CALC="%HERE%calc\tlade_dotnet.cpp" "%HERE%calc\tlade_json.cpp" "%HERE%calc\tlade_worldlines.cpp" "%HERE%calc\tlade_structure.cpp" "%HERE%calc\tlade_holdbreak.cpp" "%HERE%calc\tlade_levels.cpp" "%HERE%calc\tlade_view.cpp"

cl > nul 2>&1
cl 2>&1 | findstr /C:"Version"

if /i "%WHAT%"=="dll" goto dll
if /i "%WHAT%"=="smoke" goto smoke

rem ── the calc library, once, then the five harnesses ──
if not exist "%OUT%\obj" mkdir "%OUT%\obj"
pushd "%OUT%\obj"
cl %CF% /c %CALC% || (popd & exit /b 1)
popd
for %%t in (wltest sttest lvtest hbtest viewtest) do (
  cl %CF% /Fe"%OUT%\%%t.exe" /Fo"%OUT%\obj\%%t.obj" "%HERE%test\%%t.cpp" "%OUT%\obj\tlade_*.obj" || exit /b 1
)
if /i "%WHAT%"=="harness" goto end

:smoke
cl %CF% /I"%HERE%." /Fe"%OUT%\smoke.exe" /Fo"%OUT%\obj\smoke.obj" "%HERE%test\smoke.cpp" "%OUT%\obj\tlade_*.obj" gdiplus.lib gdi32.lib user32.lib ole32.lib || exit /b 1
if /i "%WHAT%"=="smoke" goto end

:dll
rem The study DLL, as Sierra's own Visual C++ build does it: a 64-bit DLL from the study source and the ACSIL headers,
rem static CRT (/MT) so Sierra needs no Visual C++ runtime. The calc library is compiled in.
if not exist "%OUT%\dllobj" mkdir "%OUT%\dllobj"
pushd "%OUT%\dllobj"
cl %CF% /MT /LD /I"C:\SierraChart\ACS_Source" /I"%HERE%." "%HERE%TLADe_Terminal.cpp" %CALC% /Fe"%OUT%\TLADe_Terminal_64.dll" /link /DLL gdiplus.lib gdi32.lib user32.lib ole32.lib || (popd & exit /b 1)
popd

:end
endlocal
