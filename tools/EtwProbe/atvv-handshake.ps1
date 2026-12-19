param(
    [int]$HoldSeconds = 180,
    [string]$Log = ''
)

# ATVV handshake experiment: connect WinRT GATT, subscribe notify CCCD on
# RX(0003)/CTL(0004), write GET_CAPS then MIC_OPEN to TX(0002), then keep the
# session alive so the remote stays in mic-open state. Responses/audio are
# observed passively via the BthPort ETW capture (no WinRT events needed).
#
# Protocol facts (QL-4/RemoteMapper, MIT): service ab5e0001-5a21-4f05-bc7d-af01f617b664
#   TX  ab5e0002  Write   host->remote: 0A 01 00 00 03 03 (GET_CAPS), 0C 00 (MIC_OPEN), 0D (MIC_CLOSE)
#   RX  ab5e0003  Notify  audio
#   CTL ab5e0004  Notify  control
#
# NOTE: Windows PowerShell 5.1 only resolves WinRT types with the explicit
# ",<assembly>,ContentType=WindowsRuntime" suffix.

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($Log)) { $Log = Join-Path $Root 'logs\atvv-handshake.log' }

function L([string]$Message) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'), $Message
    Add-Content -Path $Log -Value $line -Encoding UTF8
}

$SvcUuid  = [guid]'ab5e0001-5a21-4f05-bc7d-af01f617b664'
$TxUuid   = [guid]'ab5e0002-5a21-4f05-bc7d-af01f617b664'
$RxUuid   = [guid]'ab5e0003-5a21-4f05-bc7d-af01f617b664'
$CtlUuid  = [guid]'ab5e0004-5a21-4f05-bc7d-af01f617b664'
$Address  = [uint64]0xA842A7A0B0A0

try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime

    $T = @{
        Device    = [Windows.Devices.Bluetooth.BluetoothLEDevice,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]
        SvcResult = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattDeviceServicesResult,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]
        CharResult = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicsResult,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]
        CommStatus = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]
        Cccd      = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattClientCharacteristicConfigurationDescriptorValue,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]
        Writer    = [Windows.Storage.Streams.DataWriter,Windows.Storage,ContentType=WindowsRuntime]
    }

    $asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() |
        Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and
                       $_.GetParameters().Count -eq 1 -and
                       $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    if ($null -eq $asTaskGeneric) { throw 'AsTask helper not found' }

    function Await($Op, [Type]$ResultType) {
        $task = $asTaskGeneric.MakeGenericMethod($ResultType).Invoke($null, @($Op))
        if (-not $task.Wait([TimeSpan]::FromSeconds(15))) { throw 'WinRT operation timed out' }
        if ($task.IsFaulted) {
            $e = $task.Exception
            while ($e.InnerException) { $e = $e.InnerException }
            throw $e
        }
        return $task.Result
    }

    function New-Buffer([byte[]]$Bytes) {
        $writer = [System.Activator]::CreateInstance($T.Writer)
        $writer.WriteBytes($Bytes)
        return $writer.DetachBuffer()
    }

    $GattStatus = $T.CommStatus
    $CccdNotify = $T.Cccd::Notify

    L 'connecting to remote...'
    $dev = Await ([Windows.Devices.Bluetooth.BluetoothLEDevice,Windows.Devices.Bluetooth,ContentType=WindowsRuntime]::FromBluetoothAddressAsync($Address)) $T.Device
    L ("device: {0}  connection={1}" -f $dev.Name, $dev.ConnectionStatus)

    $svcResult = Await ($dev.GetGattServicesForUuidAsync($SvcUuid)) $T.SvcResult
    L ("service discovery status: {0}, services={1}" -f $svcResult.Status, $svcResult.Services.Count)
    if ($svcResult.Services.Count -eq 0) { throw 'ATVV service ab5e0001 not found (stale GATT cache? re-pair remote)' }
    $svc = $svcResult.Services[0]

    function Get-Char([guid]$Uuid) {
        $r = Await ($svc.GetCharacteristicsForUuidAsync($Uuid)) $T.CharResult
        if ($r.Characteristics.Count -eq 0) { throw "characteristic $Uuid not found" }
        return $r.Characteristics[0]
    }
    $tx  = Get-Char $TxUuid
    $rx  = Get-Char $RxUuid
    $ctl = Get-Char $CtlUuid
    L ("chars: tx props={0} rx props={1} ctl props={2}" -f $tx.CharacteristicProperties, $rx.CharacteristicProperties, $ctl.CharacteristicProperties)

    $s1 = Await ($rx.WriteClientCharacteristicConfigurationDescriptorAsync($CccdNotify)) $GattStatus
    $s2 = Await ($ctl.WriteClientCharacteristicConfigurationDescriptorAsync($CccdNotify)) $GattStatus
    L ("CCCD notify: rx={0} ctl={1}" -f $s1, $s2)

    $s3 = Await ($tx.WriteValueAsync((New-Buffer ([byte[]](0x0A,0x01,0x00,0x00,0x03,0x03))))) $GattStatus
    L ("GET_CAPS write: {0}" -f $s3)
    Start-Sleep -Milliseconds 700

    $s4 = Await ($tx.WriteValueAsync((New-Buffer ([byte[]](0x0C,0x00))))) $GattStatus
    L ("MIC_OPEN write: {0}" -f $s4)

    if ("$s3" -ne 'Success' -or "$s4" -ne 'Success') { throw "write failed caps=$s3 mic=$s4" }
    L 'HANDSHAKE_READY - mic open, holding session'
    [Console]::Beep(1500, 200); Start-Sleep -Milliseconds 120; [Console]::Beep(1500, 200)

    Start-Sleep -Seconds $HoldSeconds

    try {
        $s5 = Await ($tx.WriteValueAsync((New-Buffer ([byte[]](0x0D))))) $GattStatus
        L ("MIC_CLOSE write: {0}" -f $s5)
    } catch { L ("MIC_CLOSE failed: {0}" -f $_.Exception.Message) }

    L 'done'
    exit 0
} catch {
    L ("ERROR: {0}" -f $_.Exception.Message)
    exit 1
}
