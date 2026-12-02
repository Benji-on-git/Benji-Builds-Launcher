$ErrorActionPreference = "Stop"

Set-Location "D:\Dev\Projects\Benji-Builds-Launcher"

$root = (Get-Location).Path

$dll = Join-Path $root `
    "build\Regression\BenjiBuilds.Regression.dll"

$testRoot = Join-Path $root (
    "build\Regression\Lifecycle-" +
    [guid]::NewGuid().ToString("N")
)

$script:passed = 0
$script:failed = 0

if (-not (Test-Path $dll -PathType Leaf)) {
    throw "Regression assembly missing."
}

$existing = @(
    [AppDomain]::CurrentDomain.GetAssemblies() |
        Where-Object { $_.FullName -match "BenjiBuilds" }
)

if ($existing.Count -ne 0) {
    throw "A fresh PowerShell process is required."
}

Add-Type -Path $dll

New-Item -ItemType Directory `
    -Path $testRoot | Out-Null

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )

    if (-not $Condition) {
        throw $Message
    }

    Write-Host "PASS: $Message" -ForegroundColor Green
}

function Assert-Rejected {
    param(
        [scriptblock]$Operation,
        [string]$Message
    )

    $rejected = $false

    try {
        $null = & $Operation
    } catch {
        $rejected = $true

        Write-Host "Rejection: $($_.Exception.Message)"
    }

    Assert-True $rejected $Message
}

function Invoke-Test {
    param(
        [string]$Name,
        [scriptblock]$Operation
    )

    $number = $script:passed + $script:failed + 1

    Write-Host "`n=== TEST $number`: $Name ===" `
        -ForegroundColor Cyan

    try {
        & $Operation

        $script:passed++

        Write-Host "TEST PASSED" -ForegroundColor Green

    } catch {
        $script:failed++

        Write-Host "TEST FAILED" -ForegroundColor Red
        Write-Host $_.Exception.ToString()
        Write-Host $_.ScriptStackTrace
    }
}

function New-Scenario {
    param([string]$Name)

    $scenarioRoot = Join-Path $testRoot $Name
    $packageRoot = Join-Path $scenarioRoot "Package"
    $managedRoot = Join-Path $scenarioRoot "Applications"
    $journalRoot = Join-Path $scenarioRoot "Transactions"
    $registryPath = Join-Path $scenarioRoot "registry.json"

    foreach ($directory in @(
        $packageRoot,
        $managedRoot,
        $journalRoot
    )) {
        New-Item -ItemType Directory `
            -Path $directory -Force | Out-Null
    }

    $dataDirectory = Join-Path $packageRoot "data"

    New-Item -ItemType Directory `
        -Path $dataDirectory | Out-Null

    [IO.File]::WriteAllText(
        (Join-Path $packageRoot "application.txt"),
        "Benji Builds regression application"
    )

    [IO.File]::WriteAllText(
        (Join-Path $dataDirectory "settings.txt"),
        "Persistent regression settings"
    )

    $inventory = @(
        foreach ($relative in @(
            "application.txt",
            "data\settings.txt"
        )) {
            $file = Join-Path $packageRoot $relative

            @{
                path = $relative
                size = (Get-Item $file).Length
                sha256 = (
                    Get-FileHash $file -Algorithm SHA256
                ).Hash
            }
        }
    )

    $manifest = @{
        manifestVersion = 1
        productId = "regression-test"
        productName = "Regression Test Application"
        version = "1.0.0"
        publisher = "Benji Builds"
        installationType = "standalone"
        entryPoint = "application.txt"
        files = $inventory
    }

    $manifestPath = Join-Path $packageRoot "manifest.json"

    $manifest |
        ConvertTo-Json -Depth 10 |
        Set-Content $manifestPath -Encoding UTF8

    return [PSCustomObject]@{
        Root = $scenarioRoot
        PackageRoot = $packageRoot
        ManagedRoot = $managedRoot
        JournalRoot = $journalRoot
        RegistryPath = $registryPath
        ManifestPath = $manifestPath
        Manifest = $manifest
        ProductId = "regression-test"
        FinalPath = Join-Path $managedRoot "regression-test"
    }
}

function Save-Manifest {
    param($Scenario)

    $Scenario.Manifest |
        ConvertTo-Json -Depth 10 |
        Set-Content $Scenario.ManifestPath -Encoding UTF8
}

function Validate-Package {
    param($Scenario)

    $manifest = [BenjiBuilds.Launcher.PackageManager]::LoadManifest(
        $Scenario.PackageRoot
    )

    $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
        $Scenario.PackageRoot,
        $manifest
    )
}

function Install-Application {
    param($Scenario)

    return [BenjiBuilds.Launcher.InstallationEngine]::InstallTransactional(
        $Scenario.PackageRoot,
        $Scenario.ManagedRoot,
        $Scenario.RegistryPath,
        $Scenario.JournalRoot
    )
}

function Get-Snapshot {
    param($Scenario)

    $entries = @(
        Get-ChildItem $Scenario.Root -Recurse -Force |
            Sort-Object FullName |
            ForEach-Object {
                if ($_.PSIsContainer) {
                    "DIRECTORY|$($_.FullName)"
                } else {
                    $hash = (
                        Get-FileHash $_.FullName `
                            -Algorithm SHA256
                    ).Hash

                    "FILE|$($_.FullName)|$hash"
                }
            }
    )

    return ($entries -join "`n")
}

Write-Host "`n=== LIFECYCLE REGRESSION SUITE ===" `
    -ForegroundColor Cyan

# --------------------------------------------------
# PACKAGE VALIDATION
# --------------------------------------------------

Invoke-Test "VALID PACKAGE" {

    $s = New-Scenario "01-ValidPackage"

    Validate-Package $s

    Write-Host "PASS: Valid package accepted" `
        -ForegroundColor Green
}

Invoke-Test "CORRUPTED FILE" {

    $s = New-Scenario "02-CorruptedFile"

    $path = Join-Path $s.PackageRoot "application.txt"

    $bytes = [IO.File]::ReadAllBytes($path)
    $bytes[0] = $bytes[0] -bxor 1

    [IO.File]::WriteAllBytes($path, $bytes)

    Assert-Rejected {
        Validate-Package $s
    } "Same-size corrupted file rejected"
}

Invoke-Test "MISSING FILE" {

    $s = New-Scenario "03-MissingFile"

    Remove-Item (
        Join-Path $s.PackageRoot "application.txt"
    )

    Assert-Rejected {
        Validate-Package $s
    } "Missing package file rejected"
}

Invoke-Test "INCORRECT SHA256" {

    $s = New-Scenario "04-IncorrectHash"

    $s.Manifest.files[0].sha256 = "0" * 64

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Incorrect SHA256 rejected"
}

Invoke-Test "PATH TRAVERSAL" {

    $s = New-Scenario "05-PathTraversal"

    $s.Manifest.files[0].path = "..\outside.txt"

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Path traversal rejected"
}

Invoke-Test "ABSOLUTE FILE PATH" {

    $s = New-Scenario "06-AbsolutePath"

    $s.Manifest.files[0].path = Join-Path `
        $s.Root "outside.txt"

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Absolute package path rejected"
}

Invoke-Test "DUPLICATE INVENTORY ENTRY" {

    $s = New-Scenario "07-DuplicateInventory"

    $s.Manifest.files = @(
        $s.Manifest.files
    ) + @(
        $s.Manifest.files[0]
    )

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Duplicate inventory entry rejected"
}

Invoke-Test "UNSUPPORTED MANIFEST VERSION" {

    $s = New-Scenario "08-ManifestVersion"

    $s.Manifest.manifestVersion = 999

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Unsupported manifest version rejected"
}

Invoke-Test "UNVERIFIED ENTRY POINT" {

    $s = New-Scenario "09-EntryPoint"

    $s.Manifest.entryPoint = "unverified.exe"

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Unverified entry point rejected"
}

Invoke-Test "INVALID PRODUCT IDENTIFIER" {

    $s = New-Scenario "10-ProductId"

    $s.Manifest.productId = "..\outside"

    Save-Manifest $s

    Assert-Rejected {
        Validate-Package $s
    } "Invalid product identifier rejected"
}

# --------------------------------------------------
# INSTALLATION AND REGISTRY
# --------------------------------------------------

Invoke-Test "TRANSACTIONAL INSTALLATION" {

    $s = New-Scenario "11-Installation"

    $result = Install-Application $s

    Assert-True (
        $result.ProductId -ceq $s.ProductId
    ) "Correct product identifier"

    Assert-True (
        $result.Version -ceq "1.0.0"
    ) "Correct installed version"

    Assert-True (
        $result.FilesInstalled -eq 2
    ) "Correct installed file count"

    Assert-True (
        Test-Path $s.FinalPath -PathType Container
    ) "Final application directory exists"

    $manifest = [BenjiBuilds.Launcher.PackageManager]::LoadManifest(
        $s.PackageRoot
    )

    $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
        $s.FinalPath,
        $manifest
    )

    Write-Host "PASS: Installed file hashes verified" `
        -ForegroundColor Green

    $records = @(
        [BenjiBuilds.Launcher.InstallationRegistry]::GetAll(
            $s.RegistryPath,
            $s.ManagedRoot
        )
    )

    Assert-True ($records.Count -eq 1) `
        "Exactly one registered installation"

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $s.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "No pending transaction remains"

    $journals = @(
        Get-ChildItem $s.JournalRoot -Filter "*.json"
    )

    Assert-True ($journals.Count -eq 1) `
        "Exactly one transaction journal"

    $id = $journals[0].BaseName

    $transaction = [BenjiBuilds.Launcher.TransactionJournal]::Load(
        $s.JournalRoot,
        $id
    )

    Assert-True (
        $transaction.Stage -ceq "Completed"
    ) "Transaction completed"

    $null = [BenjiBuilds.Launcher.InstallationOwnership]::Validate(
        $s.FinalPath,
        $transaction
    )

    Write-Host "PASS: Ownership marker verified" `
        -ForegroundColor Green
}

Invoke-Test "DUPLICATE INSTALLATION" {

    $s = New-Scenario "12-DuplicateInstallation"

    $null = Install-Application $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        Install-Application $s
    } "Duplicate installation rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Existing installation remains unchanged"
}

Invoke-Test "CORRUPTED PACKAGE INSTALLATION" {

    $s = New-Scenario "13-CorruptedInstallation"

    [IO.File]::WriteAllText(
        (Join-Path $s.PackageRoot "application.txt"),
        "Corrupted application"
    )

    $before = Get-Snapshot $s

    Assert-Rejected {
        Install-Application $s
    } "Corrupted installation rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "No installation changes made"
}

Invoke-Test "EXISTING DESTINATION PROTECTION" {

    $s = New-Scenario "14-ExistingDestination"

    New-Item -ItemType Directory `
        -Path $s.FinalPath | Out-Null

    [IO.File]::WriteAllText(
        (Join-Path $s.FinalPath "unrelated.txt"),
        "Existing user data"
    )

    $before = Get-Snapshot $s

    Assert-Rejected {
        Install-Application $s
    } "Existing destination rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Existing user data preserved"
}

Invoke-Test "REGISTRY PERSISTENCE" {

    $s = New-Scenario "15-RegistryPersistence"

    $null = Install-Application $s

    $record = [BenjiBuilds.Launcher.InstallationRegistry]::Find(
        $s.RegistryPath,
        $s.ManagedRoot,
        $s.ProductId
    )

    Assert-True ($null -ne $record) `
        "Installation record found"

    Assert-True (
        $record.ProductId -ceq $s.ProductId -and
        $record.ProductName -ceq "Regression Test Application" -and
        $record.Version -ceq "1.0.0" -and
        $record.InstallPath -eq $s.FinalPath -and
        $record.FilesInstalled -eq 2 -and
        $record.EntryPoint -eq (
            Join-Path $s.FinalPath "application.txt"
        )
    ) "Persisted registry information verified"
}

Invoke-Test "DUPLICATE REGISTRY ENTRY" {

    $s = New-Scenario "16-DuplicateRegistry"

    $result = Install-Application $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.InstallationRegistry]::Register(
            $s.RegistryPath,
            $s.ManagedRoot,
            $result
        )
    } "Duplicate registry entry rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Registry remains unchanged"
}

Invoke-Test "REGISTRY PATH PROTECTION" {

    $s = New-Scenario "17-RegistryPath"

    $result = Install-Application $s

    $outside = Join-Path $s.Root "Outside"

    New-Item -ItemType Directory `
        -Path $outside | Out-Null

    $result.InstallPath = $outside

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.InstallationRegistry]::Register(
            $s.RegistryPath,
            $s.ManagedRoot,
            $result
        )
    } "Unmanaged installation path rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "No registry or filesystem changes made"
}

# --------------------------------------------------
# BASIC UNINSTALLATION
# --------------------------------------------------

Invoke-Test "STANDARD UNINSTALLATION" {

    $s = New-Scenario "18-Uninstallation"

    $null = Install-Application $s

    $result = [BenjiBuilds.Launcher.UninstallationEngine]::Uninstall(
        $s.RegistryPath,
        $s.ManagedRoot,
        $s.ProductId
    )

    Assert-True $result.RegistryRemoved `
        "Registry entry removed"

    Assert-True (
        -not (Test-Path $s.FinalPath)
    ) "Application directory removed"

    $records = @(
        [BenjiBuilds.Launcher.InstallationRegistry]::GetAll(
            $s.RegistryPath,
            $s.ManagedRoot
        )
    )

    Assert-True ($records.Count -eq 0) `
        "Registry contains no installations"

    Assert-True (
        Test-Path $s.PackageRoot -PathType Container
    ) "Original package preserved"
}

Invoke-Test "UNRELATED DIRECTORY PROTECTION" {

    $s = New-Scenario "19-UnrelatedDirectory"

    $null = Install-Application $s

    $unrelated = Join-Path $s.ManagedRoot "unrelated"

    New-Item -ItemType Directory `
        -Path $unrelated | Out-Null

    $file = Join-Path $unrelated "user-data.txt"

    [IO.File]::WriteAllText(
        $file,
        "Unrelated persistent user data"
    )

    $before = (
        Get-FileHash $file -Algorithm SHA256
    ).Hash

    $null = [BenjiBuilds.Launcher.UninstallationEngine]::Uninstall(
        $s.RegistryPath,
        $s.ManagedRoot,
        $s.ProductId
    )

    Assert-True (
        Test-Path $file -PathType Leaf
    ) "Unrelated file preserved"

    Assert-True (
        $before -ceq (
            Get-FileHash $file -Algorithm SHA256
        ).Hash
    ) "Unrelated file hash unchanged"
}

Invoke-Test "UNKNOWN PRODUCT UNINSTALLATION" {

    $s = New-Scenario "20-UnknownProduct"

    $null = Install-Application $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.UninstallationEngine]::Uninstall(
            $s.RegistryPath,
            $s.ManagedRoot,
            "unknown-product"
        )
    } "Unknown product rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Existing installation preserved"
}

Invoke-Test "LAUNCHER SELF-REMOVAL PROTECTION" {

    $s = New-Scenario "21-SelfRemoval"

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.UninstallationEngine]::Uninstall(
            $s.RegistryPath,
            $s.ManagedRoot,
            "benji-builds-launcher"
        )
    } "Launcher self-removal rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Filesystem remains unchanged"
}

Invoke-Test "REINSTALL AFTER UNINSTALLATION" {

    $s = New-Scenario "22-Reinstallation"

    $null = Install-Application $s

    $null = [BenjiBuilds.Launcher.UninstallationEngine]::Uninstall(
        $s.RegistryPath,
        $s.ManagedRoot,
        $s.ProductId
    )

    $result = Install-Application $s

    Assert-True (
        $result.ProductId -ceq $s.ProductId
    ) "Application successfully reinstalled"

    $records = @(
        [BenjiBuilds.Launcher.InstallationRegistry]::GetAll(
            $s.RegistryPath,
            $s.ManagedRoot
        )
    )

    Assert-True ($records.Count -eq 1) `
        "Exactly one registry entry after reinstallation"

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $s.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "No pending transaction after reinstallation"
}

# --------------------------------------------------
# FINAL RESULTS
# --------------------------------------------------

$total = $script:passed + $script:failed

Write-Host "`n=== FINAL REGRESSION SUMMARY ===" `
    -ForegroundColor Cyan

Write-Host "Tests passed: $script:passed/$total"
Write-Host "Tests failed: $script:failed"

Write-Host "`n=== TEST EVIDENCE DIRECTORY ===" `
    -ForegroundColor Cyan

Write-Host $testRoot

if ($script:failed -ne 0 -or $total -ne 22) {

    Write-Host "`nLIFECYCLE REGRESSION FAILED" `
        -ForegroundColor Red

    exit 1
}

Write-Host "`nLIFECYCLE REGRESSION VALIDATION SUCCESSFUL" `
    -ForegroundColor Green

exit 0