param(
    [Parameter(Position = 0)]
    [ValidateSet('install', 'uninstall', 'status', 'start', 'stop')]
    [string]$Action = 'install',

    [int]$DelaySeconds = 0,

    [switch]$Elevated
)

# 与 xiaomi-remote 的 UTF-8 输出保持一致（否则提权窗口/transcript 按 GBK 解码会出现乱码）
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

# 小米蓝牙语音遥控器按键重映射 —— 开机/登录静默自启动管理脚本。
# 用法（普通 PowerShell 即可，需要管理员的动作会自动请求 UAC 提权）：
#   powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 install
#   powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 status
#   powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 start|stop|uninstall
#   （可选 -DelaySeconds 5 让登录后延迟数秒再启动）
#
# 本文件必须保存为 UTF-8 with BOM，否则 Windows PowerShell 5.1 会把中文当 ANSI 解析。

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$Root = Split-Path -Parent $ScriptDir
$DistDir = Join-Path $Root 'dist'
$LogDir = Join-Path $Root 'logs'
$ConfigPath = Join-Path $Root 'config\config.json'
$BootExe = Join-Path $DistDir 'xiaomi-remote-boot.exe'
$CliExe = Join-Path $DistDir 'xiaomi-remote.exe'
$AppLog = Join-Path $LogDir 'autostart.log'
$SetupLog = Join-Path $LogDir 'autostart-setup.log'
$TaskName = 'XiaomiRemote'

function Test-IsAdmin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-TranscriptTail {
    param([int]$Tail = 60)
    if (-not (Test-Path -LiteralPath $SetupLog)) { return }
    $bytes = [System.IO.File]::ReadAllBytes($SetupLog)
    $isUtf16 = ($bytes.Length -ge 2 -and (($bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) -or ($bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF)))
    if ($isUtf16) {
        Get-Content -LiteralPath $SetupLog -Encoding Unicode -Tail $Tail | ForEach-Object { Write-Host $_ }
    } else {
        Get-Content -LiteralPath $SetupLog -Encoding UTF8 -Tail $Tail | ForEach-Object { Write-Host $_ }
    }
}

# 非管理员执行需要权限的动作：自动 UAC 提权，等子进程结束后把本次输出（transcript 尾部）打印出来。
# install / uninstall 需要管理员（注册或删除计划任务、restore 恢复驱动）；
# status / start / stop 普通权限即可（stop 通过命名事件通知，start 由任务作者启动任务）。
$NeedsAdmin = $Action -in @('install', 'uninstall')
if (-not $Elevated -and $NeedsAdmin -and -not (Test-IsAdmin)) {
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $argLine = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Action $Action -Elevated"
    if ($DelaySeconds -gt 0) { $argLine += " -DelaySeconds $DelaySeconds" }
    Write-Host "此操作需要管理员权限，正在请求 UAC 提权（请在弹窗中点击“是”）..."
    try {
        $proc = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argLine -Wait -PassThru
    } catch {
        Write-Host "提权被取消或失败: $($_.Exception.Message)"
        exit 1
    }
    Get-TranscriptTail -Tail 80
    if ($proc -and $null -ne $proc.ExitCode) { exit $proc.ExitCode }
    exit 0
}

$script:TranscriptStarted = $false
if ($Elevated -or $Action -ne 'status') {
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    try {
        Start-Transcript -Path $SetupLog -Append | Out-Null
        $script:TranscriptStarted = $true
    } catch {
        # 无法开启 transcript 不影响主流程
    }
}

$script:ResultCode = 0

function Show-Status {
    Write-Host "================ 小米语音遥控器自动启动状态 ================"
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        $info = Get-ScheduledTaskInfo -TaskName $TaskName -ErrorAction SilentlyContinue
        $resultHex = ''
        if ($info -and $null -ne $info.LastTaskResult) { $resultHex = '0x{0:X}' -f $info.LastTaskResult }
        Write-Host "计划任务: $TaskName  已安装"
        Write-Host "  当前状态: $($task.State)  上次运行: $($info.LastRunTime)  上次结果: $resultHex"
        Write-Host "  运行账户: $($task.Principal.UserId)  登录方式: $($task.Principal.LogonType)  运行级别: $($task.Principal.RunLevel)"
        if ($task.Triggers -and $task.Triggers.Count -gt 0) {
            $trig = $task.Triggers[0]
            Write-Host "  触发器: $($trig.CimClass.CimClassName)  延迟: $($trig.Delay)  用户: $($trig.UserId)"
        }
        if ($task.Actions -and $task.Actions.Count -gt 0) {
            Write-Host "  动作程序: $($task.Actions[0].Execute)"
            Write-Host "  动作参数: $($task.Actions[0].Arguments)"
        }
    } else {
        Write-Host "计划任务: $TaskName  未安装（运行 autostart.ps1 install 安装）"
    }

    $procs = @(Get-Process -Name 'xiaomi-remote-boot', 'xiaomi-remote' -ErrorAction SilentlyContinue)
    if ($procs.Count -gt 0) {
        foreach ($p in $procs) {
            $started = ''
            try { $started = $p.StartTime.ToString('yyyy-MM-dd HH:mm:ss') } catch { }
            Write-Host "进程: $($p.ProcessName)  PID=$($p.Id)  会话=$($p.SessionId)  启动=$started"
        }
    } else {
        Write-Host "进程: 未运行"
    }

    if (Test-Path -LiteralPath $CliExe) {
        Write-Host "---------------- xiaomi-remote status ----------------"
        $lines = @(& $CliExe status --config $ConfigPath 2>&1)
        foreach ($line in $lines) {
            if ($line -is [System.Management.Automation.ErrorRecord]) { Write-Host $line.ToString() }
            else { Write-Host ([string]$line) }
        }
    } else {
        Write-Host "找不到 $CliExe"
    }

    if (Test-Path -LiteralPath $AppLog) {
        Write-Host "---------------- 后台日志 $AppLog（最近 15 行）----------------"
        $tail = @(Get-Content -LiteralPath $AppLog -Encoding UTF8 -Tail 15)
        foreach ($line in $tail) { Write-Host $line }
    }
    Write-Host "==========================================================="
}

function Stop-Remote {
    if (-not (Test-Path -LiteralPath $CliExe)) {
        Write-Host "找不到 $CliExe，无法发送停止信号。"
        return
    }
    $running = @(Get-Process -Name 'xiaomi-remote', 'xiaomi-remote-boot' -ErrorAction SilentlyContinue)
    if ($running.Count -eq 0) {
        Write-Host "没有正在运行的 xiaomi-remote / xiaomi-remote-boot 进程。"
        return
    }
    Write-Host "正在通知后台的 xiaomi-remote 优雅退出（释放按键并恢复原生键盘驱动）..."
    $stopOut = @(& $CliExe stop 2>&1)
    $stopCode = $LASTEXITCODE
    foreach ($line in $stopOut) {
        if ($line -is [System.Management.Automation.ErrorRecord]) { Write-Host $line.ToString() }
        else { Write-Host ([string]$line) }
    }
    if ($stopCode -ne 0) {
        Write-Host "stop 命令返回 $stopCode（可能 run 仍在等待设备或尚未监听停止信号）。"
    }

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $procs = @(Get-Process -Name 'xiaomi-remote', 'xiaomi-remote-boot' -ErrorAction SilentlyContinue)
        if ($procs.Count -eq 0) { break }
        Start-Sleep -Milliseconds 300
    }
    $left = @(Get-Process -Name 'xiaomi-remote', 'xiaomi-remote-boot' -ErrorAction SilentlyContinue)
    if ($left.Count -eq 0) {
        Write-Host "后台进程已退出。"
    } else {
        foreach ($p in $left) { Write-Host "进程仍未退出: $($p.ProcessName) PID=$($p.Id)" }
    }
}

function Invoke-Install {
    foreach ($p in @($BootExe, $CliExe, $ConfigPath)) {
        if (-not (Test-Path -LiteralPath $p)) {
            Write-Host "缺少文件，无法安装: $p"
            $script:ResultCode = 1
            return
        }
    }

    # 先优雅停止已在运行的实例（旧计划任务或手动启动），否则新实例会因单实例互斥直接退出。
    Stop-Remote

    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $taskArgs = "--config `"$ConfigPath`" --log-file `"$AppLog`" --wait-device -1"
    $taskAction = New-ScheduledTaskAction -Execute $BootExe -Argument $taskArgs -WorkingDirectory $DistDir
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    if ($DelaySeconds -gt 0) {
        $trigger.Delay = "PT$($DelaySeconds)S"
    }
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet `
        -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries `
        -StartWhenAvailable `
        -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -RestartCount 3 `
        -RestartInterval (New-TimeSpan -Minutes 1)

    Register-ScheduledTask -TaskName $TaskName -Action $taskAction -Trigger $trigger -Principal $principal -Settings $settings `
        -Description '小米蓝牙语音遥控器按键重映射（无窗口静默后台运行）' -Force | Out-Null
    Write-Host "已注册计划任务 $TaskName（登录时自动启动，延迟 $DelaySeconds 秒）。"

    Start-ScheduledTask -TaskName $TaskName
    Write-Host "已触发计划任务，等待后台程序启动并监听遥控器..."
    Start-Sleep -Seconds 5

    $procs = @(Get-Process -Name 'xiaomi-remote-boot', 'xiaomi-remote' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        Write-Host "警告: 5 秒后仍未看到 xiaomi-remote 进程，请查看下方日志或 $SetupLog。"
        $script:ResultCode = 1
    }
    Show-Status
}

function Invoke-Start {
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if (-not $task) {
        Write-Host "计划任务 $TaskName 尚未安装，请先运行 install。"
        $script:ResultCode = 1
        return
    }
    Write-Host "正在启动计划任务 $TaskName..."
    Start-ScheduledTask -TaskName $TaskName
    Start-Sleep -Seconds 5
    Show-Status
}

function Invoke-Stop {
    Stop-Remote
    Show-Status
}

function Invoke-Uninstall {
    Stop-Remote

    # 若仍有残留进程（例如卡在非正常状态），强制结束，避免卸载后继续占用设备。
    $left = @(Get-Process -Name 'xiaomi-remote', 'xiaomi-remote-boot' -ErrorAction SilentlyContinue)
    foreach ($p in $left) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
            Write-Host "已强制结束残留进程: $($p.ProcessName) PID=$($p.Id)"
        } catch {
            Write-Host "结束进程失败: $($p.ProcessName) PID=$($p.Id): $($_.Exception.Message)"
        }
    }

    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "已卸载计划任务 $TaskName。"
    } else {
        Write-Host "计划任务 $TaskName 不存在，无需卸载。"
    }

    if (Test-Path -LiteralPath $CliExe) {
        Write-Host "正在确保遥控器恢复原生键盘驱动（restore）..."
        $restoreOut = @(& $CliExe restore --config $ConfigPath 2>&1)
        $restoreCode = $LASTEXITCODE
        foreach ($line in $restoreOut) {
            if ($line -is [System.Management.Automation.ErrorRecord]) { Write-Host $line.ToString() }
            else { Write-Host ([string]$line) }
        }
        Write-Host "restore 退出码: $restoreCode"
        if ($restoreCode -ne 0) {
            Write-Host "提示: 若遥控器当时未连接或已是原生键盘驱动，restore 可能返回非 0；重新连接遥控器后再运行一次 restore 即可。"
        }
    }
    Show-Status
}

try {
    switch ($Action) {
        'status'    { Show-Status }
        'install'   { Invoke-Install }
        'start'     { Invoke-Start }
        'stop'      { Invoke-Stop }
        'uninstall' { Invoke-Uninstall }
    }
} catch {
    Write-Host "错误: $($_.Exception.Message)"
    $script:ResultCode = 1
} finally {
    if ($script:TranscriptStarted) {
        try { Stop-Transcript | Out-Null } catch { }
    }
}

exit $script:ResultCode
