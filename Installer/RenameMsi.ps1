param(
    [string]$MsiPath = ""
)

# Visual Studio schedules RemoveExistingProducts at 6550, after the new files are installed.
# The old ZOYI Scope still owns those files, so Windows tells you to uninstall first.
# 1525 is after InstallInitialize (1500) and before ProcessComponents (1600).
function Move-PreviousProductRemovalEarly {
    param([string]$BuiltMsiPath)

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($BuiltMsiPath, 1)) # 1 = transact
    $selectView = $null
    $updateView = $null
    $sequenceRecord = $null
    try {
        $selectSql = "SELECT Sequence FROM InstallExecuteSequence WHERE Action='RemoveExistingProducts'"
        $selectView = $database.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $database, @($selectSql))
        $selectView.GetType().InvokeMember("Execute", "InvokeMethod", $null, $selectView, $null)
        $sequenceRecord = $selectView.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $selectView, $null)
        if ($null -eq $sequenceRecord) { throw "RemoveExistingProducts is missing. Keep RemovePreviousVersions true on the setup project." }

        $updateSql = "UPDATE InstallExecuteSequence SET Sequence=1525 WHERE Action='RemoveExistingProducts'"
        $updateView = $database.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $database, @($updateSql))
        $updateView.GetType().InvokeMember("Execute", "InvokeMethod", $null, $updateView, $null)
        $updateView.GetType().InvokeMember("Close", "InvokeMethod", $null, $updateView, $null)
        $database.GetType().InvokeMember("Commit", "InvokeMethod", $null, $database, $null)
        $oldSequence = $sequenceRecord.GetType().InvokeMember("StringData", "GetProperty", $null, $sequenceRecord, @(1))
        Write-Host "RemoveExistingProducts sequence $oldSequence -> 1525 (new MSI replaces the installed ZOYI Scope)"
    }
    finally {
        foreach ($comObject in @($sequenceRecord, $selectView, $updateView, $database, $installer)) {
            if ($null -ne $comObject) { [void][System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject) }
        }
        [GC]::Collect(); [GC]::WaitForPendingFinalizers() # free the MSI before the version check opens it
    }
}

$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$headerPath = [System.IO.Path]::GetFullPath((Join-Path $scriptDirectory "..\revisionHistory.h"))
if (-not (Test-Path -LiteralPath $headerPath)) { throw "revisionHistory.h was not found: $headerPath" }

$revision = $null
foreach ($line in Get-Content -LiteralPath $headerPath) {
    if ($line -match '^\s*#define\s+APP_REVISION\s+"([^"]+)"') {
        $revision = $Matches[1]
        break
    }
}
if ([string]::IsNullOrWhiteSpace($revision)) { throw "APP_REVISION was not found in $headerPath" }

if ([string]::IsNullOrWhiteSpace($MsiPath)) {
    $releaseMsi = Join-Path $scriptDirectory "Release\ZoyiScopeSetup.msi"
    $debugMsi = Join-Path $scriptDirectory "Debug\ZoyiScopeSetup.msi"
    if (Test-Path -LiteralPath $releaseMsi) { $MsiPath = $releaseMsi }
    elseif (Test-Path -LiteralPath $debugMsi) { $MsiPath = $debugMsi }
    else { throw "ZoyiScopeSetup.msi was not found in Release or Debug." }
}

if (-not (Test-Path -LiteralPath $MsiPath)) { throw "MSI was not found: $MsiPath" }

Move-PreviousProductRemovalEarly -BuiltMsiPath $MsiPath

# The built MSI must carry the ProductVersion that SyncMsiVersion.ps1 derives from APP_REVISION (V1.003 -> 1.0.3).
if ($revision -match '^V(\d+)\.(\d{3})$') {
    $expectedVersion = "{0}.0.{1}" -f [int]$Matches[1], [int]$Matches[2]
    $windowsInstaller = New-Object -ComObject WindowsInstaller.Installer
    $msiDatabase = $windowsInstaller.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $windowsInstaller, @($MsiPath, 0))
    $versionView = $msiDatabase.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $msiDatabase, @("SELECT Value FROM Property WHERE Property='ProductVersion'"))
    $versionView.GetType().InvokeMember("Execute", "InvokeMethod", $null, $versionView, $null)
    $versionRecord = $versionView.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $versionView, $null)
    $builtVersion = $versionRecord.GetType().InvokeMember("StringData", "GetProperty", $null, $versionRecord, @(1))
    $versionView.GetType().InvokeMember("Close", "InvokeMethod", $null, $versionView, $null)
    foreach ($comObject in @($versionRecord, $versionView, $msiDatabase, $windowsInstaller)) { [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($comObject) | Out-Null }
    $versionRecord = $null; $versionView = $null; $msiDatabase = $null; $windowsInstaller = $null
    [System.GC]::Collect(); [System.GC]::WaitForPendingFinalizers() # free the MSI file lock before Move-Item
    if ($builtVersion -ne $expectedVersion) { throw "MSI ProductVersion is $builtVersion but $revision needs $expectedVersion. Compile the app (runs SyncMsiVersion.ps1), then build the MSI again." }
    Write-Host "MSI ProductVersion $builtVersion matches $revision"
}

$outputDirectory = Split-Path -Parent $MsiPath
$baseName = [System.IO.Path]::GetFileNameWithoutExtension($MsiPath)
$destinationPath = Join-Path $outputDirectory ($baseName + "_" + $revision + ".msi")

Get-ChildItem -LiteralPath $outputDirectory -Filter ($baseName + "_V*.msi") -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -ne $MsiPath } |
    Remove-Item -Force

if (Test-Path -LiteralPath $destinationPath) { Remove-Item -LiteralPath $destinationPath -Force }
Move-Item -LiteralPath $MsiPath -Destination $destinationPath -ErrorAction Stop
Write-Host "Renamed installer to $destinationPath"
