param(
    [string]$Message = ""
)

$ErrorActionPreference = "Stop"

$status = git status --porcelain
if ([string]::IsNullOrWhiteSpace($status)) {
    Write-Output "No uncommitted changes. Nothing to commit."
    exit 0
}

$timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
if ([string]::IsNullOrWhiteSpace($Message)) {
    $Message = "auto-commit: pre-change checkpoint ($timestamp)"
} else {
    $Message = "auto-commit: $Message ($timestamp)"
}

git add -A
git commit -m $Message
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
Write-Output "Committed pre-change checkpoint: $Message"
