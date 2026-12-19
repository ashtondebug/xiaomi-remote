param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('status', 'enable', 'restore', 'capture')]
    [string]$Action,

    [int]$Seconds = 60,
    [string]$Out = "",
    [string]$Log = ""
)

$ErrorActionPreference = 'Stop'

$ProviderGuid = '{8a1f9517-3a8c-4a9e-a018-4f17a200f277}'
$KeywordHciRaw = '0x8000000000000000'
$SessionName = 'XiaomiRemoteBthEtw'
$ParamsKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\BthPort\Parameters'
$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$LogDir = Join-Path $Root 'logs'
$BackupFile = Join-Path $LogDir 'etw-registry-backup.json'

New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
if ([string]::IsNullOrWhiteSpace($Log)) {
    $Log = Join-Path $LogDir ("etw-{0}.log" -f $Action)
}

function Write-Log([string]$Message) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'), $Message
    Add-Content -Path $Log -Value $line -Encoding UTF8
    Write-Host $line
}

function Test-Admin {
    $principal = New-Object Security.Principal.WindowsPrincipal(
        [Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-BthPortValues {
    $values = [ordered]@{}
    $obj = Get-ItemProperty -Path $ParamsKey -ErrorAction Stop
    foreach ($name in 'EtwLogSensitiveData', 'MaxEtwBytes', 'EtwDropLargeEvents') {
        if ($obj.PSObject.Properties.Name -contains $name) {
            $values[$name] = [UInt32]$obj.$name
        } else {
            $values[$name] = $null
        }
    }
    return $values
}

function Test-Configured($values) {
    return ($values['EtwLogSensitiveData'] -eq 1 -and
        $null -ne $values['MaxEtwBytes'] -and [UInt32]$values['MaxEtwBytes'] -ge 1024 -and
        $null -ne $values['EtwDropLargeEvents'] -and [UInt32]$values['EtwDropLargeEvents'] -eq 0)
}

function Show-Status {
    $v = Get-BthPortValues
    foreach ($name in $v.Keys) {
        $val = if ($null -eq $v[$name]) { '<missing>' } else { $v[$name] }
        Write-Log ("{0} = {1}" -f $name, $val)
    }
    Write-Log ("configured = {0}" -f (Test-Configured $v))
    if (Test-Path $BackupFile) { Write-Log ("backup = {0}" -f $BackupFile) }
    else { Write-Log "backup = <none>" }
}

function Invoke-Enable {
    if (-not (Test-Admin)) { Write-Log 'ERROR: enable requires administrator'; exit 5 }
    $before = Get-BthPortValues
    if (-not (Test-Path $BackupFile)) {
        $backup = [ordered]@{
            createdLocal = (Get-Date).ToString('o')
            previous     = $before
            written      = [ordered]@{ EtwLogSensitiveData = 1; MaxEtwBytes = 1024; EtwDropLargeEvents = 0 }
        }
        $backup | ConvertTo-Json -Depth 4 | Set-Content -Path $BackupFile -Encoding UTF8
        Write-Log ("backup saved: {0}" -f $BackupFile)
    } else {
        Write-Log ("backup already exists, keeping it: {0}" -f $BackupFile)
    }
    New-ItemProperty -Path $ParamsKey -Name 'EtwLogSensitiveData' -PropertyType DWord -Value 1 -Force | Out-Null
    New-ItemProperty -Path $ParamsKey -Name 'MaxEtwBytes' -PropertyType DWord -Value 1024 -Force | Out-Null
    New-ItemProperty -Path $ParamsKey -Name 'EtwDropLargeEvents' -PropertyType DWord -Value 0 -Force | Out-Null
    Write-Log 'wrote: EtwLogSensitiveData=1 MaxEtwBytes=1024 EtwDropLargeEvents=0'
    Show-Status
}

function Invoke-Restore {
    if (-not (Test-Admin)) { Write-Log 'ERROR: restore requires administrator'; exit 5 }
    if (-not (Test-Path $BackupFile)) { Write-Log ("ERROR: backup not found: {0}" -f $BackupFile); exit 6 }
    $backup = Get-Content -Path $BackupFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $current = Get-BthPortValues
    foreach ($name in 'EtwLogSensitiveData', 'MaxEtwBytes', 'EtwDropLargeEvents') {
        $written = $backup.written.$name
        if ($null -ne $written -and [UInt32]$current[$name] -ne [UInt32]$written) {
            Write-Log ("ERROR: current {0}={1} differs from written value {2}; refusing" -f $name, $current[$name], $written)
            exit 7
        }
    }
    foreach ($name in 'EtwLogSensitiveData', 'MaxEtwBytes', 'EtwDropLargeEvents') {
        $value = $backup.previous.$name
        if ($null -eq $value) {
            Remove-ItemProperty -Path $ParamsKey -Name $name -ErrorAction SilentlyContinue
            Write-Log ("removed {0}" -f $name)
        } else {
            New-ItemProperty -Path $ParamsKey -Name $name -PropertyType DWord -Value ([UInt32]$value) -Force | Out-Null
            Write-Log ("restored {0} = {1}" -f $name, $value)
        }
    }
    Write-Log 'restored previous BthPort ETW registry values (reboot to unload).'
}

function Invoke-Capture([int]$Sec) {
    if (-not (Test-Admin)) { Write-Log 'ERROR: capture requires administrator'; exit 5 }
    $values = Get-BthPortValues
    $configured = Test-Configured $values
    if (-not $configured) {
        Write-Log 'WARNING: BthPort ETW registry is not configured yet; payload may be redacted.'
    }
    if ([string]::IsNullOrWhiteSpace($Out)) {
        $Out = Join-Path $LogDir ("bth-etw-{0}.etl" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    }
    $outDir = Split-Path -Parent $Out
    if (-not [string]::IsNullOrWhiteSpace($outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
    Remove-Item -Path $Out -ErrorAction SilentlyContinue

    # Stop a leftover session with our own name only.
    $q = & logman query $SessionName -ets 2>$null
    if ($LASTEXITCODE -eq 0) { & logman stop $SessionName -ets 2>$null | Out-Null }

    Write-Log ("provider={0} keyword={1} configured={2}" -f $ProviderGuid, $KeywordHciRaw, $configured)
    Write-Log ("etl={0}" -f $Out)

    & logman start $SessionName -p $ProviderGuid $KeywordHciRaw 0xFF -o $Out -ets *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Log ("ERROR: logman start failed, exit={0}" -f $LASTEXITCODE)
        exit 8
    }
    Write-Log ("CAPTURE_STARTED seconds={0} at {1}" -f $Sec, (Get-Date -Format 'HH:mm:ss.fff'))
    [Console]::WriteLine(">>> CAPTURING NOW for {0}s - press remote keys now <<<" -f $Sec)
    try {
        [Console]::Beep(1200, 250)
        Start-Sleep -Seconds $Sec
        [Console]::Beep(700, 400)
    } finally {
        & logman stop $SessionName -ets *> $null
    }
    $info = Get-Item -Path $Out -ErrorAction SilentlyContinue
    if ($null -eq $info) {
        Write-Log 'ERROR: ETL file was not created'
        exit 9
    }
    Write-Log ("CAPTURE_STOPPED bytes={0}" -f $info.Length)
}

switch ($Action) {
    'status' { Show-Status }
    'enable' { Invoke-Enable }
    'restore' { Invoke-Restore }
    'capture' { Invoke-Capture -Sec $Seconds }
}
exit 0
