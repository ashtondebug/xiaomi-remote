param([string]$Version = 'v1.0.0')

# 构建发行包：三个“自包含单文件”exe（免安装 .NET 运行时）+ 配置模板 + 自启/ETW 脚本 + 文档
# 输出：release\XiaomiRemote-<版本>-win-x64.zip
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$stageName = "XiaomiRemote-$Version"
$stage = Join-Path $root "release\$stageName"
$distOut = Join-Path $stage 'dist'
Remove-Item -Recurse -Force (Join-Path $root 'release') -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $distOut | Out-Null

$pubArgs = @('-c', 'Release', '-r', 'win-x64', '--self-contained',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none', '-v', 'q', '-nologo')
foreach ($proj in 'XiaomiRemote.Cli', 'XiaomiRemote.Boot', 'XiaomiRemote.Gui') {
    Write-Host "publish $proj (self-contained single-file) ..."
    & dotnet publish (Join-Path $root "src\$proj") @pubArgs -o $distOut
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $proj 失败" }
}

# 保持仓库相对布局：autostart.ps1 / bth-etw.ps1 按 <根>\dist、<根>\config、<根>\logs 定位
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'config'), (Join-Path $stage 'tools\EtwProbe') | Out-Null
Copy-Item (Join-Path $root 'config\config.json') (Join-Path $stage 'config\config.json')
Copy-Item (Join-Path $root 'tools\autostart.ps1') (Join-Path $stage 'tools\autostart.ps1')
Copy-Item (Join-Path $root 'tools\EtwProbe\bth-etw.ps1') (Join-Path $stage 'tools\EtwProbe\bth-etw.ps1')
Copy-Item (Join-Path $root 'README.md') (Join-Path $stage 'README.md')

$guide = @"
小米蓝牙语音遥控器 Windows 工具包 $Version
============================================

环境：Windows 10/11 x64（免安装 .NET，运行时已内置在 exe 中）

首次使用
--------
1. 蓝牙设置中配对遥控器（同时长按 主页键+菜单键 3 秒进入配对状态）。
2. 管理员 PowerShell 运行： tools\EtwProbe\bth-etw.ps1 enable
   然后重启电脑（启用 BthPort ETW 抓键，仅需一次）。
3. 运行 dist\xiaomi-remote-gui.exe —— 查看电量与运行状态、点击照片上的键位
   修改映射（点按/长按/阈值，保存即热生效，无需重启）。
4.（可选，开机自启）管理员 PowerShell 运行： tools\autostart.ps1 install
   （弹出 UAC 点“是”）；卸载用 tools\autostart.ps1 uninstall 。

日常使用
--------
- 登录后自动后台接管按键（无窗口、无弹窗）。
- GUI 可一键启停后台；关闭窗口时可选择“退出”或“返回托盘”，并记住选择。
- 后台日志： logs\autostart.log ；完整文档见 README.md 。

仅下载单个 exe 也可运行（配置自动写入 %APPDATA%\XiaomiRemote\config.json），
但完整的开机自启与 ETW 启用需要上面的脚本，建议使用整个压缩包。
"@
Set-Content -Path (Join-Path $stage '使用说明.txt') -Value $guide -Encoding UTF8

$zip = Join-Path $root "release\$stageName-win-x64.zip"
Compress-Archive -Path (Join-Path $root "release\$stageName") -DestinationPath $zip -Force

Write-Host ""
Write-Host "产物："
Get-ChildItem $distOut -Filter *.exe | ForEach-Object { Write-Host ("  {0,-24} {1,10:N1} MB" -f $_.Name, ($_.Length / 1MB)) }
Write-Host ("  zip: {0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
