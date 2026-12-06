$ErrorActionPreference = "Stop"
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))

Push-Location $projectRoot
try {
    dotnet build "src\Support.Api\Support.Api.csproj" --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "Support API build failed." }

    dotnet build "src\Assignment.Worker\Assignment.Worker.csproj" --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "Assignment Worker build failed." }

    docker compose config --quiet
    if ($LASTEXITCODE -ne 0) { throw "Docker Compose configuration is invalid." }

    Write-Output "Build and Docker Compose validation succeeded."
}
finally {
    Pop-Location
}
