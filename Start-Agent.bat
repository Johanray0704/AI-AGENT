@echo off
cd /d "%~dp0"
echo Starting RAP Technologies AI Lead Research Agent...
echo Dashboard will open at http://localhost:5180
start "" http://localhost:5180
dotnet run --project "%~dp0RapLeadAgent.csproj"
pause
