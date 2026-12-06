$ErrorActionPreference = "Stop"
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$gitRoot = (& git -C $projectRoot rev-parse --show-toplevel 2>$null)
if ($LASTEXITCODE -ne 0) { throw "Initialize a Git repository in the project folder first." }
if (-not [string]::Equals([IO.Path]::GetFullPath($gitRoot.Trim()), $projectRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to commit: Git root must be the project folder."
}
git -C $projectRoot add --all -- .
if ($LASTEXITCODE -ne 0) { throw "Could not stage project files." }
git -C $projectRoot commit -m "feat(workflow): track ticket lifecycle"
if ($LASTEXITCODE -ne 0) { throw "Commit failed. Check git status and Git identity." }
