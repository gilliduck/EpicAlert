$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'src\EpicAlert.App\EpicAlert.App.csproj'
$output  = Join-Path $PSScriptRoot 'publish'

Write-Host "Publishing EpicAlert (Release, win-x64) to $output..." -ForegroundColor Cyan
dotnet publish $project -c Release -r win-x64 -o $output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Write-Host "Done! Run: $(Join-Path $output 'EpicAlert.App.exe')" -ForegroundColor Green
