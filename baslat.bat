@echo off
rem DeckOS sunucusunu derler ve arka planda baslatir (konsol penceresi kalmaz; saatin yanindaki simgeden yonetilir).
rem Yonetici olarak calistirmak icin: sag tik > Yonetici olarak calistir (CPU sicakligi, fan icin).
cd /d "%~dp0"
title DeckOS
echo DeckOS derleniyor...
dotnet build "%~dp0src\DeckOS.Server" -c Release -nologo -v q
if errorlevel 1 (
  pause
  exit /b 1
)
start "" "%~dp0src\DeckOS.Server\bin\Release\net10.0-windows10.0.19041.0\DeckOS.exe"
