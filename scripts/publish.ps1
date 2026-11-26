<#
.SYNOPSIS
    Builds the portable release: a single self-contained NSFCleaner.exe for 64-bit Windows 10/11.

.DESCRIPTION
    Runs a clean Release publish of src/NsfCleaner.UI for win-x64 into artifacts/publish (ignored by git),
    writes NSFCleaner.exe.sha256 next to it and prints the file size, version and SHA-256 to put in
    the GitHub release notes.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
#>
[CmdletBinding()]
param(
    [string]$Output
)

$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 leaves $PSScriptRoot empty in parameter defaults, so resolve paths here.
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'src\NsfCleaner.UI\NsfCleaner.UI.csproj'
if (-not $Output) {
    $Output = Join-Path $root 'artifacts\publish'
}

if (Test-Path $Output) {
    Remove-Item -Recurse -Force $Output
}

& dotnet publish $project -c Release -r win-x64 -o $Output --nologo -warnaserror
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$exe = Join-Path $Output 'NSFCleaner.exe'
$extra = Get-ChildItem $Output -File | Where-Object { $_.Name -ne 'NSFCleaner.exe' }
if ($extra) {
    throw "Expected only NSFCleaner.exe in $Output, found also: $($extra.Name -join ', ')"
}

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$exe.sha256" -Value "$hash *NSFCleaner.exe" -Encoding ascii -NoNewline

$file = Get-Item $exe
$info = $file.VersionInfo
Write-Host ''
Write-Host "File     : $($file.FullName)"
Write-Host ("Size     : {0:N0} bytes ({1:N1} MB)" -f $file.Length, ($file.Length / 1MB))
Write-Host "Version  : $($info.ProductVersion)"
Write-Host "SHA-256  : $hash"
