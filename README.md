<p align="center">
  <img src="assets/app-icon-preview.png" width="128" alt="XiaomiRemote 图标">
</p>

<h1 align="center">XiaomiRemote</h1>

<p align="center"><b>小米蓝牙语音遥控器 · Windows 按键重映射</b></p>

<p align="center">
  只对你指定的那台遥控器生效 —— 12 键完全可配置 · 开机静默接管 · 配置热加载 · WPF 控制台<br>
  不改动物理键盘，不使用全局键盘钩子
</p>

<p align="center">
  <a href="https://github.com/ashtondebug/xiaomi-remote/releases">下载即用</a> ·
  <a href="#下载与安装">快速开始</a> ·
  <a href="#gui-控制台">GUI 控制台</a> ·
  <a href="#默认按键映射">默认映射</a> ·
  <a href="https://github.com/ashtondebug/xiaomi-remote/issues">反馈</a>
</p>

<p align="center">
  <a href="https://github.com/ashtondebug/xiaomi-remote/releases/latest"><img src="https://img.shields.io/github/v/release/ashtondebug/xiaomi-remote?style=flat-square&label=release" alt="最新发行版"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6?style=flat-square" alt="平台">
  <img src="https://img.shields.io/badge/runtime-.NET%209%20%E5%86%85%E7%BD%AE-512BD4?style=flat-square" alt="运行时内置">
  <img src="https://img.shields.io/badge/tests-72%20passed-4C1AED?style=flat-square" alt="测试">
</p>

<p align="center">
  <img src="src/XiaomiRemote.Gui/Assets/remote-front.png" width="96" alt="小米蓝牙语音遥控器">
  <br>
  <sub><b>适用于的遥控器</b>：小米蓝牙语音遥控器（普通款 · 型号 ARN9 · 12 键无 TV 键）</sub>
  <br>
  <sub>型号依据：12 键布局 + 黑色普通款外观与社区型号对照（RC003 = 2 Pro 13 键银灰款）；可核对遥控器背面标签</sub>
</p>

> **目标设备**：Windows 中显示为“小米蓝牙语音遥控器”（重连后为 `MI RC`）的 BLE HOGP 遥控器 · VID `2717` / PID `32B8` · 蓝牙地址 `A842A7A0B0A0`

<details>
<summary>目录</summary>

- [功能特性](#功能特性)
- [下载与安装](#下载与安装)
- [默认按键映射](#默认按键映射)
- [GUI 控制台](#gui-控制台)
- [命令说明](#命令说明)
- [开机自启动](#开机自启动静默后台运行)
- [从源码构建与开发](#从源码构建与开发)
- [配置与手势语义](#配置文件与手势语义)
- [工作原理与安全边界](#工作原理与安全边界)
- [已知限制](#已知限制)
- [证据与真机测试](#抓包证据与真机测试记录)
- [后续计划](#后续计划)

</details>

## 功能特性

| 功能 | 说明 |
| --- | --- |
| **只作用于指定遥控器** | 按蓝牙地址 + VID/PID 精确定位单个设备实例；不改物理键盘、不用全局钩子拦截其他输入 |
| **驱动级屏蔽原生按键** | 用 SetupAPI 把遥控器键盘子设备单独改绑到通用 `input.inf`（免重启，退出自动恢复 `keyboard.inf`） |
| **12 键完全可配置** | 点按 / 长按 / 双击 / 阈值，GUI 内直接在物理键盘上录制任意组合键（含 `Esc`） |
| **快速双击触发独立动作** | 某键配置 `double` 后，快速连按两下遥控器按键即触发双击组合键；单击在双击窗口（默认 350ms）超时后补发，长按仍可用且优先 |
| **长按 = 按住映射键 + 系统同速连发** | 未配长按的键镜像遥控器按键状态，按系统重复速率自动连发（读取 `KeyboardDelay`/`KeyboardSpeed`），与长按物理键盘手感一致 |
| **语音键手势** | 短按（松手触发）`LeftCtrl+LeftWin+Tab`；按住 ≥400ms 按住 `RightAlt` —— 微信输入法语音实测可用 |
| **配置热加载** | GUI 保存或 `xiaomi-remote reload` 后立即生效，无需重启后台 |
| **开机静默自启** | 计划任务 + 无窗口启动器，登录即接管，无窗口、无弹窗、无 UAC |
| **WPF 控制台** | 电量/型号等 GATT 读取、点照片键位改映射、实时按键高亮、单键启停、关闭可选托盘 |
| **安全恢复** | 正常退出 / 关闭窗口 / 注销 / 关机均自动释放按键并恢复原生驱动，`restore` 兜底 |
| **下载即用** | 自包含单文件 exe，免安装 .NET，Windows 10/11 x64 |

## 下载与安装

前往 **[GitHub Releases](https://github.com/ashtondebug/xiaomi-remote/releases)** 下载：

| 下载 | 说明 |
| --- | --- |
| **`XiaomiRemote-v1.0.0-win-x64.zip`（推荐）** | 完整工具包：三个自包含单文件 exe + `config/` + 自启与 ETW 脚本 + `使用说明.txt`。**内置 .NET 运行时，无需安装任何依赖** |
| 单个 `xiaomi-remote-gui.exe` | 也能独立运行：自动在 `%APPDATA%\XiaomiRemote\config.json` 创建配置，启停后台不依赖命令行进程；完整功能（开机自启、ETW 启用）仍建议用整个压缩包 |

### 首次使用（4 步）

1. **配对**：蓝牙设置中添加遥控器（同时长按 **主页 + 菜单** 3 秒进入配对状态）
2. **启用抓键通道（仅一次）**：管理员 PowerShell 运行 `tools\EtwProbe\bth-etw.ps1 enable`，然后**完整重启电脑**
3. **运行** `dist\xiaomi-remote-gui.exe`：查看电量与状态、点击照片键位改映射（保存即热生效）
4. **（可选）开机自启**：管理员 PowerShell 运行 `tools\autostart.ps1 install`（弹 UAC 点“是”；卸载用 `uninstall`）

本地重新打包：

```powershell
powershell -File tools\publish-release.ps1 -Version v1.0.0   # → release\XiaomiRemote-v1.0.0-win-x64.zip
```

## 默认按键映射

12 个按键的 HID usage 已用本机 ETW 抓包实测确认（`logs/bth-etw-step2.parsed.jsonl` 覆盖 11 键，`logs/bth-etw-step3.parsed.jsonl` 补充音量减 `0x81`）。报告均为连接 `conn=0x0200`、ATT 特征 `0x002E`、8 字节 `[mod, 0, usage…]`：

| 配置键名 | 中文名 | HID usage | 默认映射（tap） | 默认长按（hold） |
| --- | --- | --- | --- | --- |
| `voice` | 语音 | `0x3E` | `LeftCtrl+LeftWin+Tab`（松手触发） | `RightAlt` @ 400ms |
| `up` | 方向上 | `0x52` | `Up` | — |
| `down` | 方向下 | `0x51` | `Down` | — |
| `left` | 方向左 | `0x50` | `Left` | — |
| `right` | 方向右 | `0x4F` | `Right` | — |
| `ok` | 确定 | `0x28` | `Enter` | — |
| `home` | 主页 | `0x4A` | `LeftCtrl+V`（粘贴） | — |
| `back` | 返回 | `0xF1` | `Backspace` | — |
| `menu` | 菜单 | `0x65` | `Space` | — |
| `volume_up` | 音量加 | `0x80` | `VolumeUp` | — |
| `volume_down` | 音量减 | `0x81` | `VolumeDown` | — |
| `power` | 电源 | `0x66` | `Esc` | — |

抓包中的无关数据已在路由层过滤：`conn=0x0201` 的鼠标报告 `attr=0x0018`（6 字节）、`conn=0x0200` 的 `attr=0x001D` 通知、ATVV 语音音频通知（`0x003C/0x0040/0x0044/0x0048`）等；`KeyReportTracker.TryDecodeUsages` 还要求报告为 8 字节且第 2 字节（保留字节）为 0。

> 改映射最简单的方式是 GUI：点照片上的键 → 录制 → 保存即热生效；也可直接编辑 `config/config.json` 后执行 `xiaomi-remote reload`。

## GUI 控制台

运行 `dist\xiaomi-remote-gui.exe`（**普通权限**即可，与后台接管共存）：

![GUI 控制台主窗口](docs/screenshots/gui-main.png)

| 区域 | 能力 |
| --- | --- |
| **遥控器信息** | WinRT GATT 读取：名称、型号/固件/厂商（设备信息服务 `180A`）、蓝牙地址、连接状态、**电量**（电池服务 `180F` / 特征 `2A19`，进度条） |
| **运行状态** | 每 5 秒刷新：后台进程、计划任务、设备驱动（通用 HID / 原生键盘）、BthPort ETW 注册表 |
| **启停按钮** | 单按钮切换：绿「启动后台」（`schtasks /run`，免管理员），启动后变为红「停止后台」（命名事件优雅退出并恢复驱动），颜色随后台真实状态同步 |
| **照片热区** | 遥控器照片上 12 个可点热区：**悬停**橙色高亮 + 实时映射提示，**点击**打开编辑面板 |
| **映射编辑面板** | 右侧滑出（半透明遮罩 + 滑动动画；点遮罩、按 Esc 或点关闭按钮均可关闭）：点按组合键**录制器**、**启用长按**开关、长按录制器、**阈值滑条**（0–5000ms）、**启用双击**开关、双击录制器、**双击窗口滑条**（100–2000ms）；保存前 `ConfigCompiler` 全量校验，原子写回，**热加载立即生效** |
| **实时按键高亮** | 按遥控器真键，照片对应热区绿色闪亮 700ms（后台经命名管道推送，与映射无关），用于验证键位对应 |
| **关闭与托盘** | 点关闭按钮弹出「返回托盘 / 退出程序」并可**记住我的选择**（存 `%APPDATA%\XiaomiRemote\gui.json`，托盘右键可重置）；托盘**双击**开窗；隐藏期间按键接管、状态刷新、高亮均继续 |

> 遥控器休眠时 GATT 读取会超时，按任意键唤醒后点“刷新”；型号/固件读不到显示“—”。部分固件的“型号”字段返回字面量 `ModelNumber`（固件把标签名当值返回的缺陷），真实型号以上方“适用于的遥控器”标注为准。

## 命令说明

| 命令 | 管理员 | 说明 |
| --- | --- | --- |
| `run` | 需要 | 定位并改绑设备（可选）→ 启动 ETW 实时监听与按键管线 → Ctrl+C / 关闭窗口 / `stop` 后恢复驱动 |
| `stop` | 否 | 通过命名事件 `XiaomiRemote.Run.Stop` 通知正在运行的 `run` 优雅退出并恢复驱动；无实例时返回 1 |
| `reload` | 否 | 通过命名事件 `XiaomiRemote.Run.ReloadConfig` 通知正在运行的 `run` 重新读取配置文件并**热加载按键映射**（保存即生效，无需重启；设备/报告配置需重启） |
| `status` | 否 | 显示配置校验、管理员权限、ETW 注册表、ETW 会话、匹配设备及当前驱动 |
| `devices` | 否 | 列出匹配 `hardwareIdContains` / `bluetoothAddress` 的在场 HID 设备及驱动分类 |
| `rebind` | 需要 | 把匹配到的唯一遥控器键盘子设备改绑为 `input.inf`（通用 HID） |
| `restore` | 需要 | 把匹配到的唯一遥控器键盘子设备恢复为 `keyboard.inf`（原生键盘） |
| `validate-config` | 否 | 校验配置并打印最终映射表 |
| `init-config` | 否 | 写入默认配置文件（默认 `./config/config.json`，已存在时需 `--force`） |
| `help` | 否 | 显示帮助 |

选项：

| 选项 | 说明 |
| --- | --- |
| `--config <路径>` | 指定配置文件；未指定时依次搜索 `./config.json`、`./config/config.json`、程序目录 `config.json`、程序目录 `config/config.json`、`%APPDATA%\XiaomiRemote\config.json` |
| `--log-file <路径>` | 仅 `run`：把带时间戳的日志同步追加写入该文件（便于留档/排查；不依赖 shell 重定向） |
| `--instance <子串>` | 仅 `rebind` / `restore`：在已匹配设备中按实例 ID 子串再筛选，确保只操作一个设备 |
| `--no-rebind` | `run`：不改绑设备，原生按键仍会生效（适合先验证 ETW 读键） |
| `--dry-run` | `run`：不注入按键，只打印映射动作 |
| `--no-restore` | `run`：退出时不恢复原生驱动（设备保持通用 HID，需手动 `restore`） |
| `--wait-device <秒>` | `run`：启动时若未找到匹配的遥控器则等待其连接后再继续；`-1` 无限等待（可被 `stop` 中断），`0` 不等待（默认），`1..86400` 为超时秒数 |
| `--verbose` | `run` / `devices`：输出调试日志（`run` 等同 `options.logLevel=debug`） |
| `--force` | `init-config`：覆盖已存在的配置文件 |
| `-h`, `--help` | 显示帮助 |

退出码：`0` 成功；`1` 运行错误；`2` 用法错误；`3` 配置错误；`4` 需要管理员权限。

## 开机自启动（静默后台运行）

使用 Windows 计划任务 + 无窗口启动器 `dist\xiaomi-remote-boot.exe`（`WinExe`，GUI 子系统，不创建可见窗口），登录后后台运行，**不弹出任何控制台窗口**。管理脚本为 `tools\autostart.ps1`（UTF-8 with BOM，普通 PowerShell 即可执行；需要权限的动作会自动弹出 UAC 请求提权，确认后自动完成）：

```powershell
# 安装并立即启动（已安装则覆盖更新）
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 install
# 可选：登录后延迟 N 秒再启动
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 install -DelaySeconds 5

# 查看状态（不需要管理员：计划任务、进程、xiaomi-remote status、后台日志尾部）
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 status

# 启动 / 优雅停止（释放按键并恢复原生键盘驱动）
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 start
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 stop

# 卸载计划任务，并确保恢复原生键盘驱动
powershell -ExecutionPolicy Bypass -File tools\autostart.ps1 uninstall
```

也可以直接运行 `dist\xiaomi-remote.exe stop` 让后台实例优雅退出（退出码 0 表示已发送停止信号，1 表示没有运行中的实例）。`stop` / `start` / `status` 不需要管理员权限；`install` / `uninstall` 会自动请求 UAC 提权。

不用脚本也可以用 `schtasks` 直接启动已注册的任务（无需管理员）：

```powershell
schtasks /run /tn XiaomiRemote    # 启动后台实例
schtasks /query /tn XiaomiRemote  # 查看状态
```

**计划任务 `XiaomiRemote` 配置**

| 项目 | 值 |
| --- | --- |
| 触发器 | `AtLogOn`，当前用户，可选 `Delay`（`-DelaySeconds`） |
| 主体 | 当前用户、`LogonType=Interactive`（必须在交互桌面会话中才能 `SendInput` 注入）、`RunLevel=Highest`（登录时自动获得管理员令牌，无 UAC 弹窗） |
| 动作 | `dist\xiaomi-remote-boot.exe --config "<root>\config\config.json" --log-file "<root>\logs\autostart.log" --wait-device -1`，工作目录 `dist` |
| 设置 | 不限运行时长（`ExecutionTimeLimit=0`）、`MultipleInstances=IgnoreNew`、电池供电时允许启动且不停止、`StartWhenAvailable`、失败后每 1 分钟重试最多 3 次 |

**静默机制与日志**

- `xiaomi-remote-boot.exe` 是 `WinExe`，无控制台；它以 `Process.Start` + `UseShellExecute=false` + `CreateNoWindow=true` + `WindowStyle=Hidden` 启动同目录的 `xiaomi-remote.exe`（自动补 `run` 子命令并转发全部参数），持续排空子进程的 stdout/stderr（防止重定向管道写满阻塞），并等待其退出。已确认两个进程的 `MainWindowHandle` 均为 0。
- 后台运行日志写入 `logs\autostart.log`（带时间戳追加 UTF-8；`run --log-file` 直接写文件）。启动器自身异常写入 `dist\logs\boot-error.log`。
- 管理脚本提权后的操作记录在 `logs\autostart-setup.log`。

**登录时遥控器尚未连接**

计划任务传入 `--wait-device -1`：若改绑路径下暂时找不到匹配的遥控器 HID 设备，`run` 每秒轮询一次并打印等待提示，遥控器随后连接/唤醒（设备节点出现）时自动继续改绑并开始监听；等待期间收到 `xiaomi-remote stop` 也会立即退出（退出码 0）。若登录时设备已是通用 HID（例如上次异常终止未恢复），则会跳过改绑直接监听；若为原生键盘则正常改绑后监听。

**后台运行时的停止与恢复**

- `run` 创建手动重置命名事件 `XiaomiRemote.Run.Stop`，主循环用 `WaitHandle.WaitAny` 同时等待 Ctrl+C 与该事件，收到停止信号后停止 ETW、释放按键并恢复 `keyboard.inf`。
- 日常想让遥控器恢复原生键盘：运行 `autostart.ps1 stop`（或 `dist\xiaomi-remote.exe stop`）；恢复后计划任务仍保留，下次登录或 `autostart.ps1 start` 会重新启动。`uninstall` 会停止、删除计划任务并执行 `restore`。

## 从源码构建与开发

### 环境要求

- Windows 11 x64（本机验证环境：Windows 11 26H2 build 26300，Secure Boot 开启）
- .NET 9 SDK
- 管理员权限（`run` / `rebind` / `restore` 及实时 ETW 会话）
- **BthPort ETW 注册表三项已配置且已完整重启系统**：

| 注册表值 | 位置 | 值 |
| --- | --- | --- |
| `EtwLogSensitiveData` | `HKLM\SYSTEM\CurrentControlSet\Services\BthPort\Parameters` | `1` |
| `MaxEtwBytes` | 同上 | `1024` |
| `EtwDropLargeEvents` | 同上 | `0` |

启用 / 查看 / 恢复（脚本会备份到 `logs/etw-registry-backup.json`）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\EtwProbe\bth-etw.ps1 status
powershell -ExecutionPolicy Bypass -File tools\EtwProbe\bth-etw.ps1 enable    # 之后需完整重启系统
powershell -ExecutionPolicy Bypass -File tools\EtwProbe\bth-etw.ps1 restore
```

> 若未启用这三项（或未重启），ETW 中的 ATT 通知会被系统脱敏，只剩 3 字节头；软件会检测到并拒绝工作，不会按错误数据触发按键。

### 构建、测试与发布

```powershell
dotnet build XiaomiRemote.sln          # 构建（0 警告）
dotnet test XiaomiRemote.sln           # 单元测试（72 项）

# 发布三个 exe 到 dist\
dotnet publish src\XiaomiRemote.Cli  -c Release -o dist
dotnet publish src\XiaomiRemote.Boot -c Release -o dist
dotnet publish src\XiaomiRemote.Gui  -c Release -o dist
```

### 快速开始（源码运行）

在仓库根目录执行（前 4 条不需要管理员，`run` 需要管理员终端）：

```powershell
# 1. 生成默认配置 config/config.json（已存在则加 --force 覆盖）
dotnet run --project src\XiaomiRemote.Cli -- init-config --config config\config.json

# 2. 校验配置并查看最终映射
dotnet run --project src\XiaomiRemote.Cli -- validate-config --config config\config.json

# 3. 查看管理员权限、ETW 注册表状态、匹配设备及当前驱动
dotnet run --project src\XiaomiRemote.Cli -- status --config config\config.json

# 4. 列出匹配的在场 HID 设备
dotnet run --project src\XiaomiRemote.Cli -- devices --config config\config.json --verbose

# 5. （管理员终端）正式运行
dotnet run --project src\XiaomiRemote.Cli -- run --config config\config.json
```

可用 `Start-Process` 从当前非管理员 shell 启动管理员终端：

```powershell
Start-Process powershell -Verb RunAs -ArgumentList '-NoExit','-Command','cd ''D:\Dev\小米语音遥控器''; .\dist\xiaomi-remote.exe run --config config\config.json'
```

### 建议的真机验证顺序

1. **先验证 ETW 读键（不改绑、不注入、需管理员）**：保持遥控器原生键盘驱动，运行

   ```powershell
   xiaomi-remote run --config config\config.json --no-rebind --dry-run --verbose
   ```

   依次按 12 个键，日志应显示 `报告 conn=... attr=0x002E value=...` 与对应的 `按下:` / `释放:` / `点按:` / `长按:` / `双击:` 日志（未配置长按的按键按下即按住映射键、松手释放；语音键短按在松手时触发 `LeftCtrl+LeftWin+Tab`，按住 ≥400ms 进入 `RightAlt`；配置了 `double` 的按键双击时打印 `双击:`）。此时原生按键也会生效，属于预期。
   > 首次使用注册表配置后，请确认是在完整重启系统之后运行的。

2. **验证改绑/恢复**（管理员）：

   ```powershell
   xiaomi-remote rebind --config config\config.json
   xiaomi-remote status  --config config\config.json   # 应显示 通用 HID (input.inf)
   # 此时按遥控器不应有任何系统按键反应
   xiaomi-remote restore --config config\config.json   # 应恢复为 原生键盘 (keyboard.inf / kbdhid)
   ```

3. **正式运行**（管理员）：`xiaomi-remote run --config config\config.json`
   - 用记事本/浏览器逐键验证映射；
   - 语音键在微信输入法下：短按（松手触发）→ `LeftCtrl+LeftWin+Tab`；按住 ≥400ms → 按住 `RightAlt` 直到松手；
   - Ctrl+C 退出后确认 `status` 显示已恢复原生键盘驱动。

### 目录结构

```
XiaomiRemote.sln
config/config.json                 默认配置文件（init-config 生成）
assets/app.ico                     应用图标（黑色遥控器 + 橙色电源键；tools/make-icon.ps1 生成，三个 exe 统一使用）
docs/screenshots/                  README 用的软件截图
src/XiaomiRemote.Core/             核心库（net9.0-windows）
  Config/                          JSON 配置模型、加载与编译校验
  Input/                           遥控器按键目录、PC 键目录、键盘报告解码、手势状态机、SendInput 注入
  Etw/                             BthPort ETW 实时会话、HCI/ATT 解析、连接绑定路由、注册表状态检查
  Interop/                         SetupAPI DiInstallDevice 改绑/恢复、设备定位与驱动分类
  Runtime/                         队列 + 工作线程的按键管线
  Diagnostics/                     日志接口
src/XiaomiRemote.Cli/              命令行程序 xiaomi-remote
src/XiaomiRemote.Boot/             无窗口启动器 xiaomi-remote-boot（WinExe，供计划任务自启调用）
src/XiaomiRemote.Gui/              WPF 控制台 xiaomi-remote-gui（信息页/映射编辑/图片热区/实时高亮/托盘）
tests/XiaomiRemote.Tests/          xUnit 测试（手势、报告解码、路由、配置、结构体布局）
tools/autostart.ps1                开机自启动管理脚本（install/status/start/stop/uninstall，UTF-8 with BOM）
tools/make-icon.ps1                应用图标生成脚本（重绘后运行即可，再重新发布三个 exe）
tools/publish-release.ps1          发行包构建（自包含单文件三 exe + 配置/脚本/文档 → release\*.zip）
tools/EtwProbe/                    早期抓包脚本：bth-etw.ps1（注册表 enable/restore/capture）、parse_etw.py
tools/RemoteProbe/                 早期特征探测工具
logs/                              12 键抓包证据、汇总、ETW 注册表备份、真机与自启日志
```

## 配置文件与手势语义

### 配置格式（`config/config.json`）

JSON 支持 `//` 或 `/* */` 注释、尾随逗号；字段名不区分大小写。

```jsonc
{
  "version": 1,
  "device": {
    "name": "小米蓝牙语音遥控器",
    "bluetoothAddress": "A842A7A0B0A0",       // 12 位十六进制，可带 :/-/空格；留空表示不按地址过滤
    "hardwareIdContains": "VID&012717_PID&32B8", // 改绑时实例 ID 必须包含的型号串；rebindOnStart=true 时必须含 VID& 与 PID&
    "reportAttribute": "0x002E"               // 键盘报告特征 ATT 属性句柄（十六进制）
  },
  "bindings": {
    "voice": {
      "tap": ["LeftCtrl", "LeftWin", "Tab"],
      "hold": ["RightAlt"],
      "holdThresholdMs": 400
    },
    "power": { "tap": ["Esc"], "hold": null, "holdThresholdMs": 400 },
    "up": { "tap": ["Up"], "hold": null, "holdThresholdMs": 400, "double": ["Space"], "doubleThresholdMs": 350 }
    // … 其余按键
  },
  "options": {
    "rebindOnStart": true,        // 启动时改绑为 input.inf 消除原生按键
    "restoreOnExit": true,        // 正常退出时恢复原生 keyboard.inf
    "tapHoldMs": 25,              // 一次组合键每个键从按下到放开的保持时间（0..1000）
    "etwDeliveryGraceMs": 150,    // 长按到期后再等这么久才真正按下 hold 键（0..1000）
    "logLevel": "info"            // info | debug
  }
}
```

### 手势语义

每个按键由 `bindings.<键名>` 配置：

- `tap`：组合键列表，按顺序依次按下、再逆序放开；空数组 `[]` 表示无动作。`bindings` 中未出现的按键也无动作。
- `hold`：可选长按组合键列表；`null` 或 `[]` 视为未配置长按。按住达到阈值时依次按下，松手时逆序放开并保持按住状态直到松手。
- `holdThresholdMs`：长按阈值（毫秒，0..60000），仅配置了 `hold` 时生效。
- `double`：可选双击组合键列表；`null` 或 `[]` 视为未启用双击。
- `doubleThresholdMs`：双击窗口（毫秒，1..60000，默认 350），仅配置了 `double` 时生效——第一击松手后等待第二击的时长。
- **没有配置 `hold`**：镜像遥控器按键状态——按下时按住 `tap` 键，松手时释放。因此**长按遥控器键 = 长按键盘上的映射键**；快速点按只产生一次按键。按住期间的**自动连发由本软件自行实现**（Windows 不会对 `SendInput` 注入的按键做自动重复），连发节奏读取系统设置 `HKCU\Control Panel\Keyboard`（`KeyboardDelay`/`KeyboardSpeed`，与真实长按物理键盘一致），例如长按方向左连续移动光标、长按返回连续退格。
- **配置了 `hold`**：
  - 以 **ETW 事件时间戳**判定按住时长：松手事件时间 − 按下事件时间 `< holdThresholdMs` → 松手时执行 `tap`；
  - `≥ holdThresholdMs` 且松手事件先被处理 → 补发一次 `hold`（按下 → 等 `tapHoldMs` → 放开）；
  - 按住期间，实际发出 `hold` 按键要等到 `按下事件时间 + holdThresholdMs + etwDeliveryGraceMs`（本机墙钟）。`etwDeliveryGraceMs` 用于覆盖 BthPort ETW 约 100ms 的投递延迟：在阈值前松手的报告能在 hold 真正按下之前到达，从而仍按点按处理；
  - 若长按已开始，松手时立即释放 `hold` 键。
- **配置了 `double`**（快速双击）：
  - 该键进入**离散点击模式**：按下不再镜像按住、不再连发（双击判定需要区分两次独立点击）；
  - 第一击松手后进入等待窗口，窗口（`doubleThresholdMs`）内出现第二击 → 执行 `double` 组合键；
  - 窗口超时未出现第二击 → 补发被延迟的单击（`tap`）；窗口过期后再按下视为新序列的第一击；
  - **双击与长按可同时配置**：第二击按住超过 `holdThresholdMs` 仍触发长按，长按优先于双击；双击键的单击会延迟到窗口超时后才发出，窗口内第二击则改判双击；
  - 断连、退出时等待中的双击会被取消（延迟单击不补发）。
- 断连、重连、ETW 事件丢失、程序退出时会释放所有已按下/按住的模拟键。

`tap`/`hold`/`double` 中的键名见 `KeyCatalog`（不区分大小写，忽略空格、`-`、`_`）：`A`–`Z`、`0`–`9`、`F1`–`F24`、`Left/Right/Up/Down`、`Enter`、`Esc`、`Tab`、`Space`、`Backspace`、`Delete`、`Insert`、`Home`、`End`、`PageUp`、`PageDown`、`Ctrl`/`LeftCtrl`/`RightCtrl`、`Shift`/`LeftShift`/`RightShift`、`Alt`/`LeftAlt`/`RightAlt`、`Win`/`LeftWin`/`RightWin`、`Apps`、`VolumeUp`、`VolumeDown`、`VolumeMute`、`MediaNextTrack`、`MediaPrevTrack`、`MediaPlayPause`、`MediaStop`、`CapsLock`、`NumPad0`–`NumPad9`、`PrintScreen`、`Pause`、`NumLock`、`ScrollLock`、`Multiply`、`Add`、`Subtract`、`Decimal`、`Divide` 等。别名：`Ctrl`=`LeftCtrl`、`Shift`=`LeftShift`、`Alt`=`LeftAlt`、`Win`=`LeftWin`、`RAlt`=`RightAlt` 等。

## 工作原理与安全边界

采用与参考项目 SayAll 相同的 D2 方案：

1. **屏蔽原生按键**：启动时用 SetupAPI `DiInstallDevice` 把遥控器的“键盘子设备”（`HID\...` 实例）单独改绑到系统自带的通用 HID 驱动 `input.inf`（HID-compliant device）。改绑只针对这一个设备实例，同型号或物理键盘不受影响，且无需重启。
2. **读取按键**：通过 BthPort ETW（Event 402 / HCIRAW）实时读取遥控器与电脑之间的 HCI ACL 数据，解析 ATT Notification 中键盘报告特征 `0x002E` 的 8 字节报告（`[修饰键, 0, usage×6]`），转换成按键按下/抬起边沿。
3. **映射与注入**：`MappingEngine` 按配置执行点按/长按状态机，通过 `SendInput` 注入目标按键；`--dry-run` 只打印动作不注入。
4. **退出恢复**：Ctrl+C 正常退出时释放所有按住的模拟键，并把设备改绑回原生键盘驱动 `keyboard.inf` / `kbdhid`。恢复操作是幂等的，可随时用 `restore` 命令手动执行。

> 改绑后 ETW 报告仍然会到达；遥控器所有按键（包括音量、电源等未映射键）都由本软件接管，需要什么动作就在配置里写什么。

**设计细节**

- **只作用于一台设备**：`DeviceLocator.FindKeyboards` 只枚举在场、实例 ID 以 `HID\` 开头并同时包含 `hardwareIdContains` 与 `bluetoothAddress` 的设备；匹配结果必须恰好 1 个，否则 `run` / `rebind` / `restore` 报错退出（可用 `--instance` 进一步收窄）。
- **改绑只针对具体实例**：通过 `SetupDiBuildDriverInfoList(SPDIT_CLASSDRIVER)` 找到 `input.inf`（描述 `HID-compliant device`）或 `keyboard.inf`（描述 `HID Keyboard Device`），再对该实例调用 `DiInstallDevice`；不使用 `UpdateDriverForPlugAndPlayDevices`，不会波及同型号设备。
- **驱动分类**：读取 `Enum\<id>` 的 `Driver`/`Service` 与 `Control\Class\<driverKey>` 的 `InfPath`/`DriverDesc`；`input.inf` → 通用 HID，`keyboard.inf` 或 `kbdhid` → 原生键盘，否则为未知。
- **单实例**：`run` 使用命名互斥量 `XiaomiRemote.Run.SingleInstance`；异常终止残留的互斥量会被识别并接管。
- **ETW 会话**：会话名 `XiaomiRemoteBthEtw`，provider `{8a1f9517-3a8c-4a9e-a018-4f17a200f277}`、EventID 402、keyword `0x8000000000000000`；64KB 缓冲、4–16 个、FlushTimer=1s、实时模式，运行期间每 100ms 主动 Flush；回调只做事件解析与入队，业务逻辑与注入在独立工作线程执行。
- **事件丢失**：每 250ms 轮询 `EventsLost` / `RealTimeBuffersLost`，发现增长时释放所有按键、标记下一份报告重建键态基线（已在释放前按住的键不再补发 UP，基线报告中新出现的按键照常触发 DOWN）。
- **ETW UserData 布局**：`[3 字节保留, kind(1B), len(LE32), packet…]`；`kind=2` 为 HCI 事件（LE Connection Complete / Disconnection Complete），`kind=3` 为 ACL 数据。
- **连接绑定**：优先根据 LE Connection Complete 中与目标蓝牙地址一致的连接确定 `conn`；若未捕获到连接事件，则用“8 字节且保留字节为 0 的 `0x002E` 报告”首次出现来绑定；同一时刻只绑定一个连接，重连/断开/脱敏截断都会解绑并释放全部按键。

## 已知限制

- `run` / `rebind` / `restore` 必须以管理员身份运行；`run` 还要求 BthPort ETW 注册表三项已配置并完整重启过。
- 管理员窗口下 `SendInput` 受 UIPI 限制，不能向更高完整性级别的窗口注入按键；普通（中完整性）应用与桌面不受影响。
- 语音键默认短按为 `LeftCtrl+LeftWin+Tab`、长按为按住 `RightAlt`，均已在本机微信输入法下实测可用。
- `run` 启动时（`--wait-device 0`，默认）必须能唯一匹配到一个在场设备；遥控器未连接或休眠时会提示找不到设备。自启动使用 `--wait-device -1` 等待设备出现。
- 开机自启动仅在用户登录桌面会话后触发（`AtLogOn`），未登录/锁屏前不会运行；`run` 需在交互式会话中才能向普通窗口注入 `SendInput`，因此不使用 Session 0 服务或 S4U 登录方式。登录后需保持 BthPort ETW 注册表三项启用，否则后台 `run` 会报错退出（计划任务会重试 3 次）。
- 若 `run` 被强制结束（任务管理器结束进程/崩溃/断电），任何处理器都来不及执行，设备会停留在通用 HID 态导致遥控器按键暂时无反应；重新连接遥控器后运行 `xiaomi-remote restore`（或重启系统）即可恢复原生键盘驱动。正常 Ctrl+C、直接关闭控制台窗口（X）、注销/关机均会自动恢复（关闭窗口方式已实测，见 `logs/run-real2.log`）。
- 只处理 `conn` 键盘报告特征 `0x002E`；不同固件批次若特征句柄不同，可用 `validate-config` / 日志中的 `attr=` 确认后修改 `device.reportAttribute`。
- BthPort ETW 注册表三项会记录蓝牙敏感数据，验证完成后如不再需要可用 `tools/EtwProbe/bth-etw.ps1 restore` 还原（还原后需完整重启系统，且旧抓包脚本与本程序的 ETW 读取将失效）。

## 抓包证据与真机测试记录

- `logs/etw-registry-backup.json`：启用 BthPort ETW 注册表前的原值备份（原值均为空）。
- `logs/bth-etw-step2.*`：12 键中 11 键的抓包与解析汇总（`attr=0x002E` / `conn=0x0200`）；同时记录了需过滤的鼠标与通知数据。
- `logs/bth-etw-step3.*`：补充确认音量减 `0x81` 与音量加 `0x80`。
- `logs/probe-step1.*`、`tools/RemoteProbe/`：早期特征探测。
- `logs/autostart.log`：计划任务后台运行的 `xiaomi-remote run` 日志（改绑、停止、恢复、按键动作等）。
- `logs/autostart-setup.log`：`tools\autostart.ps1` 提权操作记录（PowerShell transcript，UTF-16）。
- 历史抓包由 `tools/EtwProbe/bth-etw.ps1` + `parse_etw.py` 产生，新的命令行程序使用自带的实时 ETW 会话（无需落盘 ETL）。

### 已验证的真机测试记录

| 日志 | 模式 | 验证内容与结果 |
| --- | --- | --- |
| `logs/dryrun-verify.log` | `run --no-rebind --dry-run --verbose` | 不改绑、不注入。12 键（含语音短按、长按）全部识别并打印正确动作；`attr=0x0018` 鼠标通知被忽略。本次还发现并修复了 `EVENT_TRACE_PROPERTIES` 少 `AgeLimit` 字段导致的 `EventsLost` 误报（当时语音短按仍为旧的 `Ctrl+Shift+Tab`）。 |
| `logs/rebind-dryrun.log` | `run --dry-run --log-file ...` | 真实改绑：`kbdhid` → `C:\Windows\INF\input.inf`（1.2s，needReboot=False），改绑后 ETW 仍正常读到按键并打印正确动作；Ctrl+C 后约 0.64s 恢复 `C:\Windows\INF\keyboard.inf`，退出汇总正常；事后 `status` 显示已回到 `keyboard.inf / kbdhid`。 |
| `logs/run-real.log` | `run`（真实改绑 + SendInput 注入） | 在记事本与微信输入法中实测注入可用，包括语音键按住 `RightAlt` 4s/9s 后释放。本次通过关闭窗口结束进程时没有触发恢复，设备停留在 `input.inf`（随后已恢复），据此新增了原生控制台控制处理器。当时语音短按仍为旧的 `Ctrl+Shift+Tab`。 |
| `logs/run-real2.log` | `run`（新默认映射 + 关闭窗口测试） | `restore` 恢复原生后重新 `run`：改绑 `input.inf / HID-compliant device`（0.92s）；语音键短按成功注入 `LeftCtrl+LeftWin+Tab`（多次，按住 2–40ms），其余按键正常；**直接点窗口 X 关闭**触发 `控制台窗口正在关闭...` 并在 0.34s 内恢复 `keyboard.inf / HID Keyboard Device`；事后 `status` 确认原生键盘驱动已恢复、ETW 会话已停止。 |

> `run --dry-run` 只验证改绑、读键、手势和恢复；实际注入效果（包括微信输入法对模拟右 Alt 的反应）需用不带 `--dry-run` 的正式运行验证。

> 说明：以上日志中的驱动描述在修复前误显示为 `H`（`SP_DRVINFO_DATA_V2_W` 的 `fixed char` 字段触发了 P/Invoke 字符集转换）；已改用 `fixed ushort` 使其保持 blittable，并优先从 `SP_DRVINFO_DETAIL_DATA_W.DrvDescription` 读取描述。

## 后续计划

- **麦克风（ATVV）**：方案已定（GATT 握手 → 标准 IMA 流解码 → VB-CABLE 虚拟声卡 → 微信输入法），待执行 Phase 1-3。
- **GUI 可选增强**：热区拖拽微调、GUI 内一键安装自启。
- **已完成**：命令行 + JSON 配置、开机登录静默自启动（计划任务 + `xiaomi-remote-boot.exe`）、`stop`/`reload` 优雅控制、驱动自动恢复、按键镜像长按与系统同速连发、按键快速双击（`double` + 双击窗口）、WPF 控制台（信息页/热加载/映射编辑器/图片热区/实时高亮）、关闭托盘与“记住选择”、自包含单文件发行版。
