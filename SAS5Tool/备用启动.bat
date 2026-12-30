@echo off
chcp 65001 >nul
set "APP=%~dp0sas5_gui.py"
set "PYW=%LOCALAPPDATA%\Programs\Python\Launcher\pyw.exe"

if not exist "%APP%" (
    echo 找不到 sas5_gui.py，请保持工具文件完整。
    pause
    exit /b 1
)

if exist "%~dp0runtime\pythonw.exe" (
    set "PYTHONHOME=%~dp0runtime"
    set "PYTHONNOUSERSITE=1"
    set "PYTHONUTF8=1"
    set "PYTHONPATH="
    set "TCL_LIBRARY="
    set "TK_LIBRARY="
    start "" "%~dp0runtime\pythonw.exe" "%APP%" %*
    exit /b 0
)

if exist "%PYW%" (
    start "" "%PYW%" -3 "%APP%" %*
    exit /b 0
)

where pyw >nul 2>nul
if not errorlevel 1 (
    start "" pyw -3 "%APP%" %*
    exit /b 0
)

where pythonw >nul 2>nul
if not errorlevel 1 (
    start "" pythonw "%APP%" %*
    exit /b 0
)

where py >nul 2>nul
if not errorlevel 1 (
    start "" py -3 "%APP%" %*
    exit /b 0
)

echo 未找到可用的 Python 3 图形启动器。
echo 请安装 Python 3（保留 Tcl/Tk 和 py 启动器）后重试。
pause
exit /b 1
