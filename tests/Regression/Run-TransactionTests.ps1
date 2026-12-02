$ErrorActionPreference = "Stop"

Set-Location "D:\Dev\Projects\Benji-Builds-Launcher"

$root = (Get-Location).Path

$dll = Join-Path $root `
    "build\Regression\BenjiBuilds.Regression.dll"

$testRoot = Join-Path $root (
    "build\Regression\Transactions-" +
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



function New-Transaction {
    param($Scenario)

    return [BenjiBuilds.Launcher.TransactionJournal]::Create(
        $Scenario.JournalRoot,
        $Scenario.ProductId,
        "Regression Test Application",
        "1.0.0"
    )
}

function Get-Transaction {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.TransactionJournal]::Load(
        $Scenario.JournalRoot,
        $Id
    )
}

function Advance-Transaction {
    param(
        $Scenario,
        [string]$Id,
        [string]$Stage,
        [string]$ErrorMessage = $null
    )

    return [BenjiBuilds.Launcher.TransactionJournal]::Advance(
        $Scenario.JournalRoot,
        $Id,
        $Stage,
        $ErrorMessage
    )
}

function New-StagedTransaction {
    param(
        $Scenario,
        [string]$Stage = "Verified"
    )

    $lock = New-Object `
        BenjiBuilds.Launcher.TransactionLock(
            $Scenario.ManagedRoot
        )

    try {
        $manifest = [BenjiBuilds.Launcher.PackageManager]::LoadManifest(
            $Scenario.PackageRoot
        )

        $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
            $Scenario.PackageRoot,
            $manifest
        )

        $transaction = New-Transaction $Scenario
        $id = $transaction.TransactionId

        $null = [BenjiBuilds.Launcher.TransactionMetadata]::Save(
            $Scenario.JournalRoot,
            $id,
            $manifest
        )

        $transaction = Advance-Transaction `
            $Scenario $id "Staging"

        $staging = Join-Path $Scenario.ManagedRoot `
            ".staging-$id"

        New-Item -ItemType Directory `
            -Path $staging | Out-Null

        $null = [BenjiBuilds.Launcher.InstallationOwnership]::Create(
            $staging,
            $transaction
        )

        foreach ($file in $manifest.files) {

            $source = Join-Path `
                $Scenario.PackageRoot $file.path

            $destination = Join-Path `
                $staging $file.path

            New-Item -ItemType Directory `
                -Path (Split-Path $destination -Parent) `
                -Force | Out-Null

            [IO.File]::Copy(
                $source,
                $destination,
                $false
            )
        }

        if ($Stage -in @("Verified", "Committing")) {

            $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
                $staging,
                $manifest
            )

            $transaction = Advance-Transaction `
                $Scenario $id "Verified"
        }

        if ($Stage -eq "Committing") {

            $transaction = Advance-Transaction `
                $Scenario $id "Committing"
        }

        return [PSCustomObject]@{
            Id = $id
            StagingPath = $staging
            Manifest = $manifest
            Transaction = $transaction
        }

    } finally {
        $lock.Dispose()
    }
}

function Inspect-Recovery {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.RecoveryEngine]::Inspect(
        $Scenario.ManagedRoot,
        $Scenario.RegistryPath,
        $Scenario.JournalRoot,
        $Id
    )
}

function Invoke-Recovery {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.RecoveryExecutor]::Execute(
        $Scenario.ManagedRoot,
        $Scenario.RegistryPath,
        $Scenario.JournalRoot,
        $Id
    )
}

function Assert-RecoveryRejected {
    param($Scenario, [string]$Id)

    $before = Get-Snapshot $Scenario

    $result = Invoke-Recovery $Scenario $Id

    Write-Host "Recovery message: $($result.Message)"

    Assert-True (
        $result.Outcome -ceq "ManualReview" -and
        -not $result.Successful -and
        -not $result.ChangesMade
    ) "Unsafe recovery rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $Scenario)
    ) "Persisted state unchanged"
}

function Assert-Recovered {
    param($Scenario, [string]$Id)

    $result = Invoke-Recovery $Scenario $Id

    Assert-True (
        $result.Successful -and
        $result.ChangesMade -and
        $result.Outcome -ceq "Recovered"
    ) "Automatic recovery successful"

    $record = Get-Transaction $Scenario $Id

    Assert-True (
        $record.Stage -ceq "Recovered"
    ) "Journal finalized"

    Assert-True (
        Test-Path $Scenario.FinalPath -PathType Container
    ) "Final application directory exists"

    Assert-True (
        -not (Test-Path (
            Join-Path $Scenario.ManagedRoot ".staging-$Id"
        ))
    ) "Staging directory removed"

    $manifest = [BenjiBuilds.Launcher.TransactionMetadata]::Load(
        $Scenario.JournalRoot,
        $Id
    )

    $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
        $Scenario.FinalPath,
        $manifest
    )

    $null = [BenjiBuilds.Launcher.InstallationOwnership]::Validate(
        $Scenario.FinalPath,
        $record
    )

    Write-Host "PASS: File hashes and ownership verified" `
        -ForegroundColor Green

    $entries = @(
        [BenjiBuilds.Launcher.InstallationRegistry]::GetAll(
            $Scenario.RegistryPath,
            $Scenario.ManagedRoot
        )
    )

    Assert-True ($entries.Count -eq 1) `
        "Exactly one registered installation"

    Assert-True (
        $entries[0].ProductId -ceq $Scenario.ProductId -and
        $entries[0].Version -ceq "1.0.0" -and
        $entries[0].InstallPath -eq $Scenario.FinalPath -and
        $entries[0].FilesInstalled -eq 2
    ) "Recovered registry information verified"

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $Scenario.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "No pending transaction remains"
}

Write-Host "`n=== TRANSACTION AND RECOVERY REGRESSION ===" `
    -ForegroundColor Cyan

Invoke-Test "TRANSACTION LOCK ACQUISITION" {

    $s = New-Scenario "01-Lock"

    $lock = New-Object `
        BenjiBuilds.Launcher.TransactionLock(
            $s.ManagedRoot
        )

    try {
        Assert-True (-not $lock.WasAbandoned) `
            "Transaction lock acquired normally"
    } finally {
        $lock.Dispose()
    }

    $second = New-Object `
        BenjiBuilds.Launcher.TransactionLock(
            $s.ManagedRoot
        )

    try {
        Write-Host "PASS: Transaction lock reacquired" `
            -ForegroundColor Green
    } finally {
        $second.Dispose()
    }
}

Invoke-Test "JOURNAL CREATION AND PERSISTENCE" {

    $s = New-Scenario "02-Journal"

    $transaction = New-Transaction $s

    $loaded = Get-Transaction `
        $s $transaction.TransactionId

    Assert-True (
        $loaded.Stage -ceq "Prepared" -and
        $loaded.ProductId -ceq $s.ProductId -and
        $loaded.TransactionId -ceq $transaction.TransactionId
    ) "Persisted journal information verified"

    Assert-True (
        $loaded.CreatedAtUtc.Ticks -eq
        $transaction.CreatedAtUtc.Ticks
    ) "Creation timestamp preserved"
}

Invoke-Test "INVALID JOURNAL TRANSITION" {

    $s = New-Scenario "03-InvalidTransition"

    $transaction = New-Transaction $s
    $id = $transaction.TransactionId

    $before = Get-Snapshot $s

    Assert-Rejected {
        Advance-Transaction $s $id "Completed"
    } "Invalid stage transition rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Journal remains unchanged"
}

Invoke-Test "COMPLETE JOURNAL TRANSITION SEQUENCE" {

    $s = New-Scenario "04-Transitions"

    $transaction = New-Transaction $s
    $id = $transaction.TransactionId

    foreach ($stage in @(
        "Staging",
        "Verified",
        "Committing",
        "FilesCommitted",
        "Registered",
        "Completed"
    )) {

        $record = Advance-Transaction $s $id $stage

        Assert-True (
            $record.Stage -ceq $stage
        ) "Stage persisted: $stage"
    }

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $s.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "Completed journal excluded from pending list"
}

Invoke-Test "FAILURE HISTORY PRESERVATION" {

    $s = New-Scenario "05-FailureHistory"

    $staged = New-StagedTransaction $s

    $first = Advance-Transaction `
        $s $staged.Id "RecoveryRequired" "Original failure"

    $second = Advance-Transaction `
        $s $staged.Id "RecoveryRequired" "Secondary failure"

    Assert-True (
        $second.LastSuccessfulStage -ceq "Verified" -and
        $second.LastError -ceq "Original failure" -and
        $second.FailedAtUtc.Ticks -eq $first.FailedAtUtc.Ticks
    ) "Original failure history preserved"
}

Invoke-Test "METADATA PERSISTENCE" {

    $s = New-Scenario "06-Metadata"

    $staged = New-StagedTransaction $s

    $manifest = [BenjiBuilds.Launcher.TransactionMetadata]::Load(
        $s.JournalRoot,
        $staged.Id
    )

    Assert-True (
        $manifest.productId -ceq $s.ProductId -and
        $manifest.files.Count -eq 2 -and
        $manifest.version -ceq "1.0.0"
    ) "Persisted manifest verified"
}

Invoke-Test "CORRUPTED TRANSACTION METADATA" {

    $s = New-Scenario "07-CorruptedMetadata"

    $staged = New-StagedTransaction $s

    $path = Join-Path $s.JournalRoot `
        "$($staged.Id).metadata"

    $metadata = Get-Content $path -Raw |
        ConvertFrom-Json

    $metadata.ManifestHash = "0" * 64

    $metadata |
        ConvertTo-Json -Depth 10 |
        Set-Content $path -Encoding UTF8

    Assert-Rejected {
        [BenjiBuilds.Launcher.TransactionMetadata]::Load(
            $s.JournalRoot,
            $staged.Id
        )
    } "Corrupted metadata rejected"

    Assert-RecoveryRejected $s $staged.Id
}

Invoke-Test "OWNERSHIP MARKER VALIDATION" {

    $s = New-Scenario "08-Ownership"

    $staged = New-StagedTransaction $s

    $record = Get-Transaction $s $staged.Id

    $null = [BenjiBuilds.Launcher.InstallationOwnership]::Validate(
        $staged.StagingPath,
        $record
    )

    Write-Host "PASS: Correct ownership accepted" `
        -ForegroundColor Green

    $record.TransactionId = [guid]::NewGuid().ToString("N")

    Assert-Rejected {
        [BenjiBuilds.Launcher.InstallationOwnership]::Validate(
            $staged.StagingPath,
            $record
        )
    } "Incorrect transaction ownership rejected"
}

Invoke-Test "RESERVED OWNERSHIP MARKER PATH" {

    $s = New-Scenario "09-ReservedMarker"

    $manifest = [BenjiBuilds.Launcher.PackageManager]::LoadManifest(
        $s.PackageRoot
    )

    $manifest.files[0].path = ".benjibuilds-installation.json"

    Assert-Rejected {
        [BenjiBuilds.Launcher.InstallationOwnership]::ValidatePackageInventory(
            $manifest
        )
    } "Package cannot supply its own ownership marker"
}

Invoke-Test "RECOVERY INTENT PERSISTENCE" {

    $s = New-Scenario "10-RecoveryIntent"

    $staged = New-StagedTransaction $s

    $lock = New-Object `
        BenjiBuilds.Launcher.TransactionLock(
            $s.ManagedRoot
        )

    try {
        $inspection = Inspect-Recovery $s $staged.Id

        Assert-True (
            $inspection.RecommendedAction -ceq "ResumeInstallation" -and
            $inspection.MetadataVerified -and
            $inspection.OwnershipVerified -and
            $inspection.FilesVerified
        ) "Staged application verified before intent"

        $first = [BenjiBuilds.Launcher.TransactionJournal]::PrepareRecoveryCommit(
            $s.JournalRoot,
            $staged.Id
        )

        $second = [BenjiBuilds.Launcher.TransactionJournal]::PrepareRecoveryCommit(
            $s.JournalRoot,
            $staged.Id
        )

        Assert-True (
            $second.RecoveryCommitPrepared -and
            $null -ne $second.RecoveryCommitPreparedAtUtc -and
            $second.RecoveryCommitPreparedAtUtc.Ticks -eq
            $first.RecoveryCommitPreparedAtUtc.Ticks
        ) "Recovery intent is persistent and idempotent"

    } finally {
        $lock.Dispose()
    }
}

Invoke-Test "INVALID RECOVERY INTENT" {

    $s = New-Scenario "11-InvalidIntent"

    $transaction = New-Transaction $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.TransactionJournal]::PrepareRecoveryCommit(
            $s.JournalRoot,
            $transaction.TransactionId
        )
    } "Recovery intent rejected for Prepared stage"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Journal unchanged"
}

Invoke-Test "READ-ONLY RECOVERY INSPECTION" {

    $s = New-Scenario "12-Inspection"

    $staged = New-StagedTransaction $s

    $before = Get-Snapshot $s

    $inspection = Inspect-Recovery $s $staged.Id

    Assert-True (
        $inspection.RecommendedAction -ceq "ResumeInstallation" -and
        $inspection.MetadataVerified -and
        $inspection.OwnershipVerified -and
        $inspection.FilesVerified
    ) "Correct recovery recommendation"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Inspection made no changes"
}

Invoke-Test "PREPARED TRANSACTION CANCELLATION" {

    $s = New-Scenario "13-Cancellation"

    $transaction = New-Transaction $s

    $result = Invoke-Recovery `
        $s $transaction.TransactionId

    Assert-True (
        $result.Successful -and
        $result.Outcome -ceq "Cancelled"
    ) "Unstarted installation safely cancelled"

    $record = Get-Transaction `
        $s $transaction.TransactionId

    Assert-True (
        $record.Stage -ceq "Cancelled"
    ) "Cancellation persisted"
}

Invoke-Test "COMPLETE STAGING RECOVERY" {

    $s = New-Scenario "14-StagingRecovery"

    $staged = New-StagedTransaction $s "Staging"

    Assert-Recovered $s $staged.Id
}

Invoke-Test "VERIFIED STAGING RECOVERY" {

    $s = New-Scenario "15-VerifiedRecovery"

    $staged = New-StagedTransaction $s "Verified"

    Assert-Recovered $s $staged.Id
}

Invoke-Test "COMMITTING STAGE RECOVERY" {

    $s = New-Scenario "16-CommittingRecovery"

    $staged = New-StagedTransaction $s "Committing"

    Assert-Recovered $s $staged.Id
}

Invoke-Test "RECOVERY WITHOUT ORIGINAL PACKAGE" {

    $s = New-Scenario "17-MissingPackage"

    $staged = New-StagedTransaction $s

    Remove-Item $s.PackageRoot -Recurse -Force

    Assert-Recovered $s $staged.Id
}

Invoke-Test "CORRUPTED STAGING PROTECTION" {

    $s = New-Scenario "18-CorruptedStaging"

    $staged = New-StagedTransaction $s

    $path = Join-Path $staged.StagingPath `
        "application.txt"

    $bytes = [IO.File]::ReadAllBytes($path)
    $bytes[0] = $bytes[0] -bxor 1

    [IO.File]::WriteAllBytes($path, $bytes)

    Assert-RecoveryRejected $s $staged.Id
}

Invoke-Test "MISSING OWNERSHIP PROTECTION" {

    $s = New-Scenario "19-MissingOwnership"

    $staged = New-StagedTransaction $s

    Remove-Item (
        Join-Path $staged.StagingPath `
            ".benjibuilds-installation.json"
    ) -Force

    Assert-RecoveryRejected $s $staged.Id
}

Invoke-Test "UNEXPECTED FILE PROTECTION" {

    $s = New-Scenario "20-UnexpectedFile"

    $staged = New-StagedTransaction $s

    [IO.File]::WriteAllText(
        (Join-Path $staged.StagingPath "unexpected.txt"),
        "Unexpected content"
    )

    Assert-RecoveryRejected $s $staged.Id
}

Invoke-Test "DESTINATION CONFLICT PROTECTION" {

    $s = New-Scenario "21-DestinationConflict"

    $staged = New-StagedTransaction $s

    New-Item -ItemType Directory `
        -Path $s.FinalPath | Out-Null

    [IO.File]::WriteAllText(
        (Join-Path $s.FinalPath "unrelated.txt"),
        "Unrelated user data"
    )

    Assert-RecoveryRejected $s $staged.Id
}

Invoke-Test "REPEATED RECOVERY" {

    $s = New-Scenario "22-RepeatedRecovery"

    $staged = New-StagedTransaction $s

    Assert-Recovered $s $staged.Id

    $before = Get-Snapshot $s

    $result = Invoke-Recovery $s $staged.Id

    Assert-True (
        $result.Successful -and
        -not $result.ChangesMade -and
        $result.Outcome -ceq "NoAction"
    ) "Repeated recovery correctly returned NoAction"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Repeated recovery made no changes"
}

Invoke-Test "PENDING TRANSACTION BLOCKS INSTALLATION" {

    $s = New-Scenario "23-PendingTransaction"

    $transaction = New-Transaction $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        Install-Application $s
    } "New installation blocked while recovery is pending"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Pending transaction preserved"
}

Invoke-Test "RECOVERED FAILURE HISTORY" {

    $s = New-Scenario "24-RecoveredHistory"

    $staged = New-StagedTransaction $s

    $original = Advance-Transaction `
        $s $staged.Id "RecoveryRequired" "Original failure"

    Assert-Recovered $s $staged.Id

    $record = Get-Transaction $s $staged.Id

    Assert-True (
        $record.LastSuccessfulStage -ceq "Verified" -and
        $record.LastError -ceq "Original failure" -and
        $record.FailedAtUtc.Ticks -eq $original.FailedAtUtc.Ticks -and
        -not [string]::IsNullOrWhiteSpace($record.RecoveryDetails)
    ) "Original failure history survived recovery"
}

$total = $script:passed + $script:failed

Write-Host "`n=== FINAL REGRESSION SUMMARY ===" `
    -ForegroundColor Cyan

Write-Host "Tests passed: $script:passed/$total"
Write-Host "Tests failed: $script:failed"

Write-Host "`n=== TEST EVIDENCE DIRECTORY ===" `
    -ForegroundColor Cyan

Write-Host $testRoot

if ($script:failed -ne 0 -or $total -ne 24) {

    Write-Host "`nTRANSACTION REGRESSION FAILED" `
        -ForegroundColor Red

    exit 1
}

Write-Host "`nTRANSACTION REGRESSION VALIDATION SUCCESSFUL" `
    -ForegroundColor Green

exit 0