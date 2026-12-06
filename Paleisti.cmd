@echo off
cd /d "%~dp0"
where dotnet >nul 2>nul || (echo Install .NET 8 SDK first. & pause & exit /b 1)
set KOM_DEMO=1
echo DEMO MODE - localhost only.
echo Open http://localhost:5080 in your browser after the server starts.
dotnet run --project Komunalines.Web --urls http://localhost:5080
pause
