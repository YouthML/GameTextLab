@echo off
setlocal
set "ROOT=%~dp0"
set "APP=%ROOT%GameTextLab.exe"

if not exist "%APP%" (
  echo [ERROR] GameTextLab.exe was not found.
  echo Please extract the complete package and keep the project files together.
  pause
  exit /b 1
)

if not exist "%ROOT%runtime\llama-server.exe" (
  echo [ERROR] The CPU translation runtime was not found.
  pause
  exit /b 1
)

if not exist "%ROOT%vulkan\llama-server.exe" (
  echo [ERROR] The GPU translation runtime was not found.
  pause
  exit /b 1
)

if not exist "%ROOT%Hy-MT3-1.8B-Q4_K_M.gguf" (
  echo [NOTICE] The translation model was not found.
  echo Local machine translation will be unavailable until you download it.
  echo See README.md and the model download instructions.
  ping -n 3 127.0.0.1 >nul
)

start "" "%APP%"
endlocal
