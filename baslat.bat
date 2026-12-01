@echo off
rem PcCompanion sunucusunu baslatir. Cift tiklayin; hangi klasorden calistirildigi onemli degil.
rem Yonetici olarak calistirmak icin: sag tik > Yonetici olarak calistir (CPU sicakligi, fan icin).
cd /d "%~dp0"
title PcCompanion
dotnet run --project "%~dp0src\PcCompanion.Server" -c Release
if errorlevel 1 pause
