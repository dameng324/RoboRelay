[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Executable).Path
$tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $tempBase ('RoboRelay-schedule-' + [guid]::NewGuid().ToString('N'))
$dataRoot = Join-Path $root 'profile'
$jobFolder = Join-Path $dataRoot 'jobs'
$srcDir = Join-Path $root 'source'
$dstDir = Join-Path $root 'dest'
$missedDir = Join-Path $root 'missed'
$child = $null

function Start-Client {
    Start-Process -FilePath $binary -ArgumentList @('--data-dir', ('"' + $dataRoot + '"')) -WindowStyle Hidden -PassThru
}
function Stop-Client {
    param($Process)
    if ($Process -and !$Process.HasExited) {
        [void]$Process.CloseMainWindow()
        if (!$Process.WaitForExit(6000)) { $Process.Kill(); $Process.WaitForExit() }
    }
}

function Wait-Slot {
    param([datetime]$due, [int]$limit, [int]$expectedExit)
    $key = 'daily-' + $due.ToString('yyyyMMdd-HHmm')
    $summary = Join-Path $dataRoot "history\$id\$key.json"
    $run = $null
    Write-Host "Waiting for real in-process daily trigger at $($due.ToString('HH:mm'))"
    $deadline = $due.AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 400
        if ($child.HasExited) { throw "Native client exited early: $($child.ExitCode)" }
        if (Test-Path -LiteralPath $summary) { $run = Get-Content -Raw -LiteralPath $summary | ConvertFrom-Json }
    } until ($run.Ended -or (Get-Date) -gt $deadline)
    if (!$run.Ended -or $run.ExitCode -ne $expectedExit -or $run.MaxRunMinutes -ne $limit -or $run.Mode -ne '每日' -or !(Test-Path -LiteralPath (Join-Path $dstDir 'fixture.txt'))) {
        $detail = if ($run) { $run | ConvertTo-Json -Compress } else { 'no execution record' }
        throw "Native daily execution failed: $detail. Window: $($child.MainWindowTitle)"
    }
}

try {
    [void][IO.Directory]::CreateDirectory($jobFolder)
    [void][IO.Directory]::CreateDirectory($srcDir)
    [IO.File]::WriteAllText((Join-Path $srcDir 'fixture.txt'), 'RoboRelay daily test')
    $now = Get-Date
    $due = $now.AddMinutes(1)
    if ($now.Second -gt 45) { $due = $due.AddMinutes(1) }
    $second = $due.AddMinutes(1)
    $job = [ordered]@{
        Id = [guid]::NewGuid(); Name = 'Daily fixture'; Source = $srcDir
        Destination = $dstDir; Daily = $true; MaxRunMinutes = 20
        Slots = @(
            @{ Time = $due.ToString('HH:mm:00'); MaxRunMinutes = 1 }
            @{ Time = $second.ToString('HH:mm:00'); MaxRunMinutes = 4 }
        )
    }
    $id = $job.Id.ToString('N')
    $job | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $jobFolder "$id.json") -Encoding utf8
    $job.Id = [guid]::NewGuid()
    $job.Name = 'Missed fixture'
    $job.Remove('Slots')
    $job.Time = $now.AddMinutes(-2).ToString('HH:mm:00')
    $job.Destination = $missedDir
    $job | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $jobFolder ($job.Id.ToString('N') + '.json')) -Encoding utf8

    $child = Start-Client
    Wait-Slot $due 1 1
    if (Test-Path -LiteralPath $missedDir) { throw 'Missed job was replayed' }
    Stop-Client $child
    $child = Start-Client
    Wait-Slot $second 4 0
    $records = @(Get-ChildItem -LiteralPath (Join-Path $dataRoot 'history') -Filter '*.json' -Recurse)
    if ($child.HasExited -or $records.Count -ne 2 -or (Test-Path -LiteralPath $missedDir)) { throw 'Restart replayed a job or failed' }
    Write-Host 'PASS installed native GUI ran both slots with separate limits across a restart and skipped the missed task'
}
finally {
    Stop-Client $child
    $fullRoot = [IO.Path]::GetFullPath($root)
    if ((Split-Path $fullRoot -Parent) -eq $tempBase.TrimEnd('\') -and
        (Split-Path $fullRoot -Leaf) -match '^RoboRelay-schedule-[a-f0-9]{32}$' -and (Test-Path -LiteralPath $fullRoot)) {
        Remove-Item -LiteralPath $fullRoot -Recurse -Force
    }
}
