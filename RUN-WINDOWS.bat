@echo off
title Support Ticket System - De Tai 07
echo ==========================================
echo   SUPPORT TICKET SYSTEM - DE TAI 07
echo ==========================================
where docker >nul 2>nul
if errorlevel 1 (
  echo Chua tim thay Docker. Hay cai Docker Desktop va mo no truoc.
  pause
  exit /b 1
)
docker info >nul 2>nul
if errorlevel 1 (
  echo Docker Desktop chua san sang. Hay mo Docker Desktop, doi den khi Running.
  pause
  exit /b 1
)
echo Dang khoi dong he thong, lan dau co the mat vai phut...
docker compose up --build -d
if errorlevel 1 (
  echo Co loi khi khoi dong. Kiem tra log bang: docker compose logs
  pause
  exit /b 1
)
timeout /t 3 >nul
start http://localhost:8080
echo Da khoi dong. Giao dien: http://localhost:8080
pause
