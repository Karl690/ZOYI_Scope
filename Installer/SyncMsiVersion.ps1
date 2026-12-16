# Keeps the setup project's ProductVersion in step with APP_REVISION in revisionHistory.h.
# V1.003 -> ProductVersion 1.0.3. When the version changes, ProductCode and PackageCode get new GUIDs.
# The same UpgradeCode and a higher version let the new MSI replace the installed one.
# RenameMsi.ps1 moves that removal to the start of the install. This script does nothing when the version already matches.

$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$headerPath = [System.IO.Path]::GetFullPath((Join-Path $scriptDirectory "..\revisionHistory.h"))
$setupProjectPath = Join-Path $scriptDirectory "ZoyiScopeSetup.vdproj"

$revision = $null
foreach ($line in Get-Content -LiteralPath $headerPath) {
    if ($line -match '^\s*#define\s+APP_REVISION\s+"V(\d+)\.(\d{3})"') {
        $revision = $Matches
        break
    }
}
if ($null -eq $revision) { throw "APP_REVISION (Vn.nnn) was not found in $headerPath" }

$productVersion = "{0}.0.{1}" -f [int]$revision[1], [int]$revision[2]

$setupText = [System.IO.File]::ReadAllText($setupProjectPath)
$versionPattern = '"ProductVersion" = "8:([^"]*)"'
$versionMatch = [regex]::Match($setupText, $versionPattern)
if (-not $versionMatch.Success) { throw "ProductVersion was not found in $setupProjectPath" }

if ($versionMatch.Groups[1].Value -eq $productVersion) {
    Write-Host "MSI ProductVersion is $productVersion (matches revisionHistory.h)"
    exit 0
}

$newProductCode = "{" + [guid]::NewGuid().ToString().ToUpperInvariant() + "}"
$newPackageCode = "{" + [guid]::NewGuid().ToString().ToUpperInvariant() + "}"

$setupText = [regex]::Replace($setupText, $versionPattern, '"ProductVersion" = "8:' + $productVersion + '"')
$setupText = [regex]::Replace($setupText, '"ProductCode" = "8:\{[0-9A-Fa-f-]+\}"', '"ProductCode" = "8:' + $newProductCode + '"')
$setupText = [regex]::Replace($setupText, '"PackageCode" = "8:\{[0-9A-Fa-f-]+\}"', '"PackageCode" = "8:' + $newPackageCode + '"')

[System.IO.File]::WriteAllText($setupProjectPath, $setupText, (New-Object System.Text.UTF8Encoding($true)))
Write-Host ("MSI ProductVersion {0} -> {1}, new ProductCode {2}" -f $versionMatch.Groups[1].Value, $productVersion, $newProductCode)
