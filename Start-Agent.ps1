$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
Write-Host "Starting RAP Technologies AI Lead Research Agent at http://localhost:5180 ..." -ForegroundColor Cyan
Start-Process "http://localhost:5180"
dotnet run --project "$PSScriptRoot\RapLeadAgent.csproj"
