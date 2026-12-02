$ErrorActionPreference = "Stop"

Set-Location "D:\Dev\Projects\Benji-Builds-Launcher"

$root = (Get-Location).Path

$worker = Join-Path $root `
    "build\CrashRecovery\CrashWorker.exe"

$dll = Join-Path $root `
    "build\CrashRecovery\BenjiBuilds.StagedRecovery.dll"

$testRoot = Join-Path $root (
    "build\CrashRecovery\Run-" +
    [guid]::NewGuid().ToString("N")
)

$passed = 0
$success = $false

foreach ($required in @($worker, $dll)) {
    if (-not (Test-Path $required -PathType Leaf)) {
        throw "Required component missing: $required"
    }
}

$existing = @(
    [AppDomain]::CurrentDomain.GetAssemblies() |
        Where-Object { $_.FullName -match "BenjiBuilds" }
)

if ($existing.Count -ne 0) {
    throw "Controller requires a fresh PowerShell process."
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

function New-CrashScenario {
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

    "Benji Builds process crash test" |
        Set-Content (
            Join-Path $packageRoot "application.txt"
        )

    "Persistent application configuration" |
        Set-Content (
            Join-Path $dataDirectory "settings.txt"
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

    @{
        manifestVersion = 1
        productId = "crash-test"
        productName = "Crash Test Application"
        version = "1.0.0"
        publisher = "Benji Builds"
        installationType = "standalone"
        entryPoint = "application.txt"
        files = $inventory
    } |
        ConvertTo-Json -Depth 10 |
        Set-Content (
            Join-Path $packageRoot "manifest.json"
        ) -Encoding UTF8

    return [PSCustomObject]@{
        Root = $scenarioRoot
        PackageRoot = $packageRoot
        ManagedRoot = $managedRoot
        JournalRoot = $journalRoot
        RegistryPath = $registryPath
        FinalPath = Join-Path $managedRoot "crash-test"
        SignalPath = Join-Path $scenarioRoot "checkpoint.ready"
        TransactionPath = Join-Path $scenarioRoot "transaction.id"
    }
}

function Get-StateSnapshot {
    param($Scenario)

    $entries = @(
        foreach ($directory in @(
            $Scenario.ManagedRoot,
            $Scenario.JournalRoot
        )) {
            Get-ChildItem $directory -Recurse -Force |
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
        }

        if (Test-Path $Scenario.RegistryPath) {
            $hash = (
                Get-FileHash $Scenario.RegistryPath `
                    -Algorithm SHA256
            ).Hash

            "REGISTRY|$hash"
        }
    )

    return ($entries -join "`n")
}

function Start-InstallAndTerminate {
    param(
        $Scenario,
        [string]$Checkpoint
    )

    $stdout = Join-Path $Scenario.Root "install.stdout.txt"
    $stderr = Join-Path $Scenario.Root "install.stderr.txt"

    $arguments = 'install "{0}" {1}' -f `
        $Scenario.Root, $Checkpoint

    $process = Start-Process `
        -FilePath $worker `
        -ArgumentList $arguments `
        -RedirectStandardOutput $stdout `
        -RedirectStandardError $stderr `
        -PassThru `
        -WindowStyle Hidden

    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $signal = $null

        while ($timer.Elapsed.TotalSeconds -lt 30) {

            $process.Refresh()

            if ($process.HasExited) {
                throw (
                    "Installation worker exited prematurely: " +
                    (Get-Content $stderr -Raw)
                )
            }

            if (Test-Path $Scenario.SignalPath) {
                try {
                    $lines = @(
                        Get-Content $Scenario.SignalPath
                    )

                    if (
                        $lines.Count -eq 3 -and
                        $lines[0] -ceq $Checkpoint -and
                        $lines[2] -eq [string]$process.Id
                    ) {
                        $signal = $lines
                        break
                    }
                } catch {
                    # Signal may still be getting written.
                }
            }

            Start-Sleep -Milliseconds 50
        }

        if ($null -eq $signal) {
            throw "Timed out waiting for checkpoint: $Checkpoint"
        }

        $id = $signal[1]
        $parsed = [guid]::Empty

        if (-not [guid]::TryParseExact(
            $id, "N", [ref]$parsed
        )) {
            throw "Invalid transaction ID in checkpoint signal."
        }

        $persistedId = (
            Get-Content $Scenario.TransactionPath -Raw
        ).Trim()

        Assert-True ($persistedId -ceq $id) `
            "Persisted transaction ID verified"

        Assert-True (-not $process.HasExited) `
            "Installation worker is still running"

        Write-Host "Worker PID: $($process.Id)"
        Write-Host "Checkpoint: $Checkpoint"

        # Terminate only the exact process created above.

        $process.Kill()

        if (-not $process.WaitForExit(10000)) {
            throw "Installation worker did not terminate."
        }

        Assert-True $process.HasExited `
            "Installation worker forcibly terminated"

        return $id

    } finally {

        if (-not $process.HasExited) {
            $process.Kill()
            $null = $process.WaitForExit(10000)
        }

        $process.Dispose()
    }
}

function Invoke-IndependentRecovery {
    param(
        $Scenario,
        [string]$TransactionId
    )

    $runId = [guid]::NewGuid().ToString("N")

    $stdout = Join-Path $Scenario.Root `
        "recovery-$runId.stdout.txt"

    $stderr = Join-Path $Scenario.Root `
        "recovery-$runId.stderr.txt"

    $arguments = 'recover "{0}" {1}' -f `
        $Scenario.Root, $TransactionId

    $timer = [Diagnostics.Stopwatch]::StartNew()

    $process = Start-Process `
        -FilePath $worker `
        -ArgumentList $arguments `
        -RedirectStandardOutput $stdout `
        -RedirectStandardError $stderr `
        -PassThru `
        -WindowStyle Hidden

    try {
        Write-Host "Recovery worker PID: $($process.Id)"

        # Retain the native process handle so Windows
        # PowerShell can retrieve the actual exit code.

        $retainedHandle = $process.Handle

        if ($retainedHandle -eq [IntPtr]::Zero) {
            throw "Recovery process handle unavailable."
        }

        if (-not $process.WaitForExit(30000)) {
            throw "Independent recovery worker timed out."
        }

        $timer.Stop()

        $process.WaitForExit()
        $process.Refresh()

        if (-not $process.HasExited) {
            throw "Recovery process has not exited."
        }

        $exitCode = $process.ExitCode

        if ($null -eq $exitCode) {
            throw "Recovery process exit code unavailable."
        }

        $exitCode = [int]$exitCode

        $output = Get-Content $stdout -Raw

        Write-Host $output

        if ((Get-Item $stderr).Length -gt 0) {
            Write-Host (Get-Content $stderr -Raw) `
                -ForegroundColor Yellow
        }

        Write-Host "Recovery exit code: $exitCode"
        Write-Host "Process duration: $($timer.ElapsedMilliseconds) ms"

        $match = [regex]::Match(
            $output,
            '(?m)^Outcome: ([^\r\n]+)'
        )

        if (-not $match.Success) {
            throw "Recovery worker did not report an outcome."
        }

        return [PSCustomObject]@{
            Outcome = $match.Groups[1].Value.Trim()
            ExitCode = $exitCode
            Output = $output
        }

    } finally {

        if (-not $process.HasExited) {
            $process.Kill()
            $null = $process.WaitForExit(10000)
        }

        $process.Dispose()
    }
}

function Assert-Installed {
    param(
        $Scenario,
        [string]$TransactionId,
        [string]$ExpectedStage
    )

    $record = [BenjiBuilds.Launcher.TransactionJournal]::Load(
        $Scenario.JournalRoot,
        $TransactionId
    )

    Assert-True ($record.Stage -ceq $ExpectedStage) `
        "Correct terminal journal stage"

    $stagingPath = Join-Path $Scenario.ManagedRoot `
        ".staging-$TransactionId"

    Assert-True (-not (Test-Path $stagingPath)) `
        "No staging directory remains"

    Assert-True (
        Test-Path $Scenario.FinalPath -PathType Container
    ) "Final application directory exists"

    $manifest = [BenjiBuilds.Launcher.TransactionMetadata]::Load(
        $Scenario.JournalRoot,
        $TransactionId
    )

    $null = [BenjiBuilds.Launcher.PackageManager]::ValidatePackage(
        $Scenario.FinalPath,
        $manifest
    )

    Write-Host "PASS: All application hashes verified" `
        -ForegroundColor Green

    $null = [BenjiBuilds.Launcher.InstallationOwnership]::Validate(
        $Scenario.FinalPath,
        $record
    )

    Write-Host "PASS: Installation ownership verified" `
        -ForegroundColor Green

    $registered = @(
        [BenjiBuilds.Launcher.InstallationRegistry]::GetAll(
            $Scenario.RegistryPath,
            $Scenario.ManagedRoot
        )
    )

    Assert-True ($registered.Count -eq 1) `
        "Exactly one registered application"

    $entry = $registered[0]

    Assert-True (
        $entry.ProductId -ceq "crash-test" -and
        $entry.ProductName -ceq "Crash Test Application" -and
        $entry.Version -ceq "1.0.0" -and
        $entry.InstallPath -eq $Scenario.FinalPath -and
        $entry.FilesInstalled -eq 2 -and
        $entry.EntryPoint -eq (
            Join-Path $Scenario.FinalPath "application.txt"
        )
    ) "Registry information verified"

    $pending = @(
        [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
            $Scenario.JournalRoot
        )
    )

    Assert-True ($pending.Count -eq 0) `
        "No pending transaction remains"
}

$cases = @(
    @{ Checkpoint = "Prepared";        Outcome = "Cancelled";    Stage = "Cancelled"; ExitCode = 0 }
    @{ Checkpoint = "PartialCopy";     Outcome = "ManualReview"; Stage = "Staging";   ExitCode = 2 }
    @{ Checkpoint = "StagingComplete"; Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "Verified";        Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "RecoveryIntent";  Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "Committing";      Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "DirectoryMoved";  Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "RegistryWritten"; Outcome = "Recovered";    Stage = "Recovered"; ExitCode = 0 }
    @{ Checkpoint = "Completed";       Outcome = "NoAction";     Stage = "Completed"; ExitCode = 0 }
)

try {

    Write-Host "`n=== ACTUAL PROCESS TERMINATION TESTS ===" `
        -ForegroundColor Cyan

    foreach ($case in $cases) {

        $number = $passed + 1

        Write-Host (
            "`n=== TEST $number`: " +
            $case.Checkpoint.ToUpperInvariant() +
            " ==="
        ) -ForegroundColor Cyan

        $scenario = New-CrashScenario (
            "{0:D2}-{1}" -f $number, $case.Checkpoint
        )

        $id = Start-InstallAndTerminate `
            $scenario $case.Checkpoint

        $before = Get-StateSnapshot $scenario

        $original = [BenjiBuilds.Launcher.TransactionJournal]::Load(
            $scenario.JournalRoot,
            $id
        )

        Write-Host "Persisted stage: $($original.Stage)"

        $result = Invoke-IndependentRecovery $scenario $id

        Assert-True (
            $result.Outcome -ceq $case.Outcome
        ) "Expected recovery outcome received"

        Assert-True (
            $result.ExitCode -eq $case.ExitCode
        ) "Expected recovery exit code received"

        $record = [BenjiBuilds.Launcher.TransactionJournal]::Load(
            $scenario.JournalRoot,
            $id
        )

        Assert-True (
            $record.Stage -ceq $case.Stage
        ) "Expected journal stage verified"

        if ($case.Outcome -eq "Cancelled") {

            Assert-True (
                -not (Test-Path $scenario.FinalPath)
            ) "No application directory created"

            Assert-True (
                -not (Test-Path $scenario.RegistryPath)
            ) "No registry created"

            $pending = @(
                [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
                    $scenario.JournalRoot
                )
            )

            Assert-True ($pending.Count -eq 0) `
                "Cancelled transaction no longer pending"

        } elseif ($case.Outcome -eq "ManualReview") {

            Assert-True (
                $before -ceq (Get-StateSnapshot $scenario)
            ) "Unsafe recovery left persisted state unchanged"

            $pending = @(
                [BenjiBuilds.Launcher.TransactionJournal]::GetPending(
                    $scenario.JournalRoot
                )
            )

            Assert-True ($pending.Count -eq 1) `
                "Incomplete transaction retained for review"

        } else {

            Assert-Installed $scenario $id $case.Stage

            if ($case.Checkpoint -eq "RecoveryIntent") {

                Assert-True $record.RecoveryCommitPrepared `
                    "Recovery intent survived process termination"

                Assert-True (
                    $record.RecoveryCommitPreparedAtUtc.Ticks -eq
                    $original.RecoveryCommitPreparedAtUtc.Ticks
                ) "Original recovery timestamp preserved"
            }

            if ($case.Outcome -eq "NoAction") {

                Assert-True (
                    $before -ceq (Get-StateSnapshot $scenario)
                ) "Completed installation left unchanged"
            }
        }

        if ($case.Outcome -ne "ManualReview") {

            $beforeRepeat = Get-StateSnapshot $scenario

            $repeat = Invoke-IndependentRecovery $scenario $id

            Assert-True (
                $repeat.Outcome -eq "NoAction" -and
                $repeat.ExitCode -eq 0
            ) "Repeated independent recovery returned NoAction"

            Assert-True (
                $beforeRepeat -ceq (Get-StateSnapshot $scenario)
            ) "Repeated recovery made no changes"
        }

        $passed++
    }

    Write-Host "`n=== FINAL TEST SUMMARY ===" `
        -ForegroundColor Cyan

    Write-Host "Tests passed: $passed/$($cases.Count)" `
        -ForegroundColor Green

    Write-Host "`nPROCESS CRASH RECOVERY VALIDATION SUCCESSFUL" `
        -ForegroundColor Green

    $success = $true

} catch {

    Write-Host "`nPROCESS CRASH RECOVERY TEST FAILED" `
        -ForegroundColor Red

    Write-Host $_.Exception.ToString()

    Write-Host $_.InvocationInfo.PositionMessage

    Write-Host $_.ScriptStackTrace

    Write-Host "Tests passed before failure: $passed/$($cases.Count)"

} finally {

    Write-Host "`n=== TEST EVIDENCE DIRECTORY ===" `
        -ForegroundColor Cyan

    Write-Host $testRoot

    Write-Host "Test files and process logs retained."
}

if (-not $success) {
    exit 1
}

exit 0