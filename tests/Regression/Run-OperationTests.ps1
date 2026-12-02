$ErrorActionPreference = "Stop"

Set-Location "D:\Dev\Projects\Benji-Builds-Launcher"

$root = (Get-Location).Path

$dll = Join-Path $root `
    "build\Regression\BenjiBuilds.Regression.dll"

Add-Type -Path $dll

$testRoot = Join-Path $root (
    "build\Regression\Operations-" +
    [guid]::NewGuid().ToString("N")
)

New-Item -ItemType Directory `
    -Path $testRoot | Out-Null

$script:passed = 0
$script:failed = 0

function Assert-True {
    param([bool]$Condition, [string]$Message)

    if (-not $Condition) {
        throw $Message
    }

    Write-Host "PASS: $Message" -ForegroundColor Green
}

function Assert-Rejected {
    param(
        [scriptblock]$Action,
        [string]$Expected,
        [string]$Message
    )

    $rejected = $false

    try {
        $null = & $Action
    } catch {

        Write-Host "Rejection: $($_.Exception.Message)"

        if ($_.Exception.ToString().Contains($Expected)) {
            $rejected = $true
        } else {
            throw
        }
    }

    Assert-True $rejected $Message
}

function Invoke-Test {
    param([string]$Name, [scriptblock]$Action)

    $number = $script:passed + $script:failed + 1

    Write-Host "`n=== TEST ${number}: $Name ===" `
        -ForegroundColor Cyan

    try {
        & $Action

        $script:passed++

        Write-Host "TEST PASSED" -ForegroundColor Green

    } catch {

        $script:failed++

        Write-Host "TEST FAILED: $($_.Exception.Message)" `
            -ForegroundColor Red

        Write-Host $_.ScriptStackTrace
    }
}

function New-Scenario {
    param([string]$Name)

    $scenarioRoot = Join-Path $testRoot $Name

    $managed = Join-Path $scenarioRoot "Applications"
    $journal = Join-Path $scenarioRoot "Transactions"
    $package = Join-Path $scenarioRoot "Package"

    foreach ($directory in @($managed, $journal, $package)) {

        New-Item -ItemType Directory `
            -Path $directory -Force | Out-Null
    }

    return [PSCustomObject]@{
        Root = $scenarioRoot
        ManagedRoot = $managed
        JournalRoot = $journal
        PackageRoot = $package
        RegistryPath = Join-Path $scenarioRoot "registry.json"
        ProductId = "operation-test"
    }
}

function New-Operation {
    param(
        $Scenario,
        [string]$Operation = "Uninstall"
    )

    return [BenjiBuilds.Launcher.TransactionJournal]::Create(
        $Scenario.JournalRoot,
        $Scenario.ProductId,
        "Operation Test Application",
        "1.0.0",
        $Operation
    )
}

function Get-Record {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.TransactionJournal]::Load(
        $Scenario.JournalRoot,
        $Id
    )
}

function Advance-Record {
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

function Get-Snapshot {
    param($Scenario)

    $entries = @(
        Get-ChildItem $Scenario.Root -Recurse -Force |
            Sort-Object FullName |
            ForEach-Object {

                if ($_.PSIsContainer) {
                    "DIR|$($_.FullName)"
                } else {

                    $hash = (
                        Get-FileHash $_.FullName -Algorithm SHA256
                    ).Hash

                    "FILE|$($_.FullName)|$hash"
                }
            }
    )

    return ($entries -join "`n")
}

function Inspect-Operation {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.RecoveryEngine]::Inspect(
        $Scenario.ManagedRoot,
        $Scenario.RegistryPath,
        $Scenario.JournalRoot,
        $Id
    )
}

function Recover-Operation {
    param($Scenario, [string]$Id)

    return [BenjiBuilds.Launcher.RecoveryExecutor]::Execute(
        $Scenario.ManagedRoot,
        $Scenario.RegistryPath,
        $Scenario.JournalRoot,
        $Id
    )
}

Write-Host "`n=== OPERATION-AWARE JOURNAL TESTS ===" `
    -ForegroundColor Cyan

Invoke-Test "LEGACY INSTALLATION CREATION API" {

    $s = New-Scenario "01-Legacy"

    $record = [BenjiBuilds.Launcher.TransactionJournal]::Create(
        $s.JournalRoot,
        $s.ProductId,
        "Operation Test Application",
        "1.0.0"
    )

    $loaded = Get-Record $s $record.TransactionId

    Assert-True (
        $loaded.Operation -ceq "Install" -and
        $loaded.Stage -ceq "Prepared"
    ) "Legacy API still creates installation transactions"
}

Invoke-Test "EXPLICIT INSTALLATION OPERATION" {

    $s = New-Scenario "02-ExplicitInstall"

    $record = New-Operation $s "Install"

    Assert-True (
        $record.Operation -ceq "Install"
    ) "Explicit installation operation accepted"

    $record = Advance-Record `
        $s $record.TransactionId "Staging"

    Assert-True (
        $record.Stage -ceq "Staging"
    ) "Installation transition preserved"
}

Invoke-Test "UNINSTALLATION CREATION AND PERSISTENCE" {

    $s = New-Scenario "03-Uninstall"

    $record = New-Operation $s

    $loaded = Get-Record $s $record.TransactionId

    Assert-True (
        $loaded.Operation -ceq "Uninstall" -and
        $loaded.Stage -ceq "Prepared" -and
        $loaded.LastSuccessfulStage -ceq "Prepared" -and
        $loaded.TransactionId -ceq $record.TransactionId
    ) "Uninstallation transaction persisted correctly"

    Assert-True (
        $loaded.CreatedAtUtc.Ticks -eq
        $record.CreatedAtUtc.Ticks
    ) "Creation timestamp preserved"
}

Invoke-Test "UNSUPPORTED OPERATION REJECTION" {

    $s = New-Scenario "04-Unsupported"

    $before = Get-Snapshot $s

    Assert-Rejected {
        New-Operation $s "UnknownOperation"
    } "Unsupported transaction operation" `
      "Unsupported operation rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "No journal created"
}

Invoke-Test "COMPLETE UNINSTALLATION STAGE SEQUENCE" {

    $s = New-Scenario "05-UninstallSequence"

    $record = New-Operation $s
    $id = $record.TransactionId

    foreach ($stage in @(
        "OwnershipVerified",
        "Quarantining",
        "Quarantined",
        "RegistryRemoved",
        "CleanupPending",
        "Completed"
    )) {

        $null = Advance-Record $s $id $stage

        $loaded = Get-Record $s $id

        Assert-True (
            $loaded.Stage -ceq $stage -and
            $loaded.LastSuccessfulStage -ceq $stage -and
            $loaded.Operation -ceq "Uninstall"
        ) "Stage persisted: $stage"
    }

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $s.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "Completed uninstall excluded from pending list"
}

Invoke-Test "INSTALL CANNOT ENTER UNINSTALL STAGE" {

    $s = New-Scenario "06-InstallIsolation"

    $record = New-Operation $s "Install"

    $before = Get-Snapshot $s

    Assert-Rejected {
        Advance-Record `
            $s $record.TransactionId "OwnershipVerified"
    } "Invalid transaction transition" `
      "Cross-operation transition rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Installation journal unchanged"
}

Invoke-Test "UNINSTALL CANNOT ENTER INSTALL STAGE" {

    $s = New-Scenario "07-UninstallIsolation"

    $record = New-Operation $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        Advance-Record $s $record.TransactionId "Staging"
    } "Invalid transaction transition" `
      "Installation stage rejected for uninstall"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Uninstallation journal unchanged"
}

Invoke-Test "UNINSTALL STAGE SKIPPING PROTECTION" {

    $s = New-Scenario "08-SkipStage"

    $record = New-Operation $s

    $before = Get-Snapshot $s

    Assert-Rejected {
        Advance-Record `
            $s $record.TransactionId "RegistryRemoved"
    } "Invalid transaction transition" `
      "Unsafe stage skipping rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Journal unchanged"
}

Invoke-Test "UNINSTALL FAILURE HISTORY" {

    $s = New-Scenario "09-FailureHistory"

    $record = New-Operation $s
    $id = $record.TransactionId

    $null = Advance-Record $s $id "OwnershipVerified"
    $null = Advance-Record $s $id "Quarantining"

    $first = Advance-Record `
        $s $id "RecoveryRequired" "Original removal failure"

    $null = Advance-Record `
        $s $id "RecoveryRequired" "Secondary failure"

    $loaded = Get-Record $s $id

    Assert-True (
        $loaded.Operation -ceq "Uninstall" -and
        $loaded.Stage -ceq "RecoveryRequired" -and
        $loaded.LastSuccessfulStage -ceq "Quarantining" -and
        $loaded.LastError -ceq "Original removal failure" -and
        $loaded.FailedAtUtc.Ticks -eq $first.FailedAtUtc.Ticks
    ) "Original uninstallation failure history preserved"
}

Invoke-Test "INSTALLATION RECOVERY INTENT ISOLATION" {

    $s = New-Scenario "10-IntentIsolation"

    $record = New-Operation $s
    $id = $record.TransactionId

    $null = Advance-Record $s $id "OwnershipVerified"
    $null = Advance-Record $s $id "Quarantining"

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.TransactionJournal]::PrepareRecoveryCommit(
            $s.JournalRoot,
            $id
        )
    } "Recovery commit intent is restricted to installation" `
      "Installation recovery intent rejected"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Uninstallation journal unchanged"
}

Invoke-Test "UNIMPLEMENTED RECOVERY RESOLUTION PROTECTION" {

    $s = New-Scenario "11-ResolutionProtection"

    $record = New-Operation $s

    $before = Get-Snapshot $s

    foreach ($outcome in @(
        "Recovered",
        "RolledBack",
        "Cancelled"
    )) {

        Assert-Rejected {
            [BenjiBuilds.Launcher.TransactionJournal]::ResolveRecovery(
                $s.JournalRoot,
                $record.TransactionId,
                $outcome,
                "Test recovery resolution"
            )
        } "Uninstallation recovery resolution is not implemented" `
          "Unsupported resolution rejected: $outcome"
    }

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Journal remains unresolved and unchanged"
}

Invoke-Test "MIXED PENDING TRANSACTION DETECTION" {

    $s = New-Scenario "12-MixedPending"

    $install = New-Operation $s "Install"
    $uninstall = New-Operation $s "Uninstall"

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $s.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 2) `
        "Both pending transactions detected"

    Assert-True (
        @($pending | Where-Object {
            $_.Operation -ceq "Install"
        }).Count -eq 1
    ) "Installation transaction detected"

    Assert-True (
        @($pending | Where-Object {
            $_.Operation -ceq "Uninstall"
        }).Count -eq 1
    ) "Uninstallation transaction detected"
}

Invoke-Test "RECOVERY INSPECTOR OPERATION GUARD" {

    $s = New-Scenario "13-InspectorGuard"

    $record = New-Operation $s

    $before = Get-Snapshot $s

    $result = Inspect-Operation $s $record.TransactionId

    Assert-True (
        $result.RecommendedAction -ceq "ManualReview" -and
        $result.Reason.Contains(
            "Recovery is not implemented for operation: Uninstall"
        )
    ) "Installation inspector refuses uninstall recovery"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Inspection made no changes"
}

Invoke-Test "RECOVERY EXECUTOR OPERATION GUARD" {

    $s = New-Scenario "14-ExecutorGuard"

    $record = New-Operation $s
    $id = $record.TransactionId

    $null = Advance-Record $s $id "OwnershipVerified"
    $null = Advance-Record $s $id "Quarantining"

    $before = Get-Snapshot $s

    $result = Recover-Operation $s $id

    Assert-True (
        $result.Outcome -ceq "ManualReview" -and
        -not $result.Successful -and
        -not $result.ChangesMade
    ) "Installation executor refuses uninstall recovery"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "No filesystem or journal changes made"
}

Invoke-Test "PENDING UNINSTALL BLOCKS INSTALLATION" {

    $s = New-Scenario "15-InstallBlocked"

    $record = New-Operation $s

    $file = Join-Path $s.PackageRoot "application.txt"

    [IO.File]::WriteAllText(
        $file,
        "Operation test application"
    )

    $manifest = @{
        manifestVersion = 1
        productId = "new-application"
        productName = "New Application"
        version = "1.0.0"
        publisher = "Benji Builds"
        installationType = "standalone"
        entryPoint = "application.txt"
        files = @(
            @{
                path = "application.txt"
                size = (Get-Item $file).Length
                sha256 = (
                    Get-FileHash $file -Algorithm SHA256
                ).Hash
            }
        )
    }

    [IO.File]::WriteAllText(
        (Join-Path $s.PackageRoot "manifest.json"),
        ($manifest | ConvertTo-Json -Depth 10)
    )

    $before = Get-Snapshot $s

    Assert-Rejected {
        [BenjiBuilds.Launcher.InstallationEngine]::InstallTransactional(
            $s.PackageRoot,
            $s.ManagedRoot,
            $s.RegistryPath,
            $s.JournalRoot
        )
    } "Pending transactions require recovery" `
      "Pending uninstall blocks new installation"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Pending transaction and package preserved"
}

Invoke-Test "CROSS-OPERATION JOURNAL TAMPERING" {

    $s = New-Scenario "16-TamperedJournal"

    $record = New-Operation $s
    $id = $record.TransactionId

    $null = Advance-Record $s $id "OwnershipVerified"

    $path = Join-Path $s.JournalRoot "$id.json"

    $document = Get-Content $path -Raw |
        ConvertFrom-Json

    $document.Operation = "Install"

    [IO.File]::WriteAllText(
        $path,
        ($document | ConvertTo-Json -Depth 10)
    )

    $before = Get-Snapshot $s

    $rejected = $false

    try {
        $null = Get-Record $s $id
    } catch {

        Write-Host "Rejection: $($_.Exception.Message)"

        $errorText = $_.Exception.ToString()

        if ($errorText -match "stage") {
            $rejected = $true
        } else {
            throw
        }
    }

    Assert-True $rejected `
        "Incompatible operation and stage rejected"

    $result = Recover-Operation $s $id

    Assert-True (
        $result.Outcome -ceq "ManualReview" -and
        -not $result.ChangesMade
    ) "Tampered journal cannot trigger recovery"

    Assert-True (
        $before -ceq (Get-Snapshot $s)
    ) "Tampered evidence preserved"
}

$total = $script:passed + $script:failed

Write-Host "`n=== FINAL OPERATION TEST SUMMARY ===" `
    -ForegroundColor Cyan

Write-Host "Tests passed: $script:passed/$total"
Write-Host "Tests failed: $script:failed"

Write-Host "`n=== TEST EVIDENCE DIRECTORY ===" `
    -ForegroundColor Cyan

Write-Host $testRoot

if ($script:failed -ne 0 -or $total -ne 16) {

    Write-Host "`nOPERATION VALIDATION FAILED" `
        -ForegroundColor Red

    exit 1
}

Write-Host "`nOPERATION-AWARE JOURNAL VALIDATION SUCCESSFUL" `
    -ForegroundColor Green

exit 0