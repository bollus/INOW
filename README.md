<p align="center">
  <img src="Brand.png" width="84" height="84" alt="">
</p>

<h1 align="center">INOW</h1>

<p align="center">
  <strong>iPhone Notifications on Windows</strong><br>
  在 Windows 桌面接收 iPhone 通知，手机端无需安装 App。
</p>

<p align="center">
  <strong><a href="https://github.com/bollus/INOW/releases/latest/download/INOW-Windows-x64.zip">下载 Windows x64 版</a></strong> ·
  <a href="https://inow-green.vercel.app/">产品演示</a> ·
  <a href="https://github.com/bollus/INOW/releases">版本记录</a> ·
  <a href="#快速上手">快速上手</a> ·
  <a href="#从源码构建">从源码构建</a> ·
  <a href="docs/guide.md">使用指南</a> ·
  <a href="docs/guide.md#连接排查">连接排查</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="site/assets/dark.png">
    <img src="history-preview.png" width="920" alt="INOW 通知中心，左侧按应用筛选，中间显示堆叠通知，右侧查看消息和复制验证码">
  </picture>
</p>

INOW 通过低功耗蓝牙连接 iPhone，使用 Apple Notification Center Service（ANCS）接收手机允许共享的通知。新消息以独立悬浮卡片出现，不抢键盘焦点。关闭主窗口后，INOW 会留在系统托盘继续接收。

| 想做什么 | 在哪里操作 |
| --- | --- |
| 快速看一眼消息 | 卡片默认在右上角停留 8 秒。鼠标移入可暂停倒计时，点击图钉可固定。 |
| 把同一会话的消息放在一起 | 默认按发送者堆叠 5 分钟内的通知。点击展开，点「收起」叠回去。也可按应用堆叠或关闭折叠。 |
| 复制验证码或查看链接 | 点击验证码即可复制。点链接先看域名和完整地址，确认后再交给浏览器打开。 |
| 查找旧通知 | 在通知中心按应用筛选，按 `Ctrl+F` 搜索。可只看最近一小时，也可批量删除选中的本地记录。 |
| 控制微信预览 | 默认仅显示发送者。可改为「仅提示」或「发送者和内容」。切换只影响新收到的通知。 |

## 快速上手

电脑需运行 **Windows 10（2004 或更高版本）或 Windows 11 的 x64 版本**，并支持低功耗蓝牙。请让 iPhone 保持在电脑的蓝牙范围内。

下载 [INOW-Windows-x64.zip](https://github.com/bollus/INOW/releases/latest/download/INOW-Windows-x64.zip)，完整解压到固定目录，双击 `INOW.exe`。压缩包已包含 .NET 运行时。升级时，先右键托盘图标选择「退出 INOW」，再解压到原目录。

**从 v1.1.0 起，后续升级可直接在应用内完成。** 打开「设置 → 软件更新」或右键托盘选择「检查更新」。发现新版后，点击「更新并重启」。[查看自动检查与更新说明](docs/guide.md#软件更新)

<details>
<summary>如何校验下载的文件？</summary>

从[同一版本的发布页](https://github.com/bollus/INOW/releases/latest)下载 `INOW-Windows-x64.zip.sha256`，与压缩包放在同一个文件夹。在该目录中打开 PowerShell，运行以下命令。结果为 `True` 表示文件与该版本发布的校验值一致。

```powershell
$expected = (Get-Content .\INOW-Windows-x64.zip.sha256 -Raw).Split(' ')[0]
(Get-FileHash .\INOW-Windows-x64.zip -Algorithm SHA256).Hash -eq $expected
```

</details>

> [!IMPORTANT]
> 默认开启自动保存，通知以**明文 JSON** 格式保存在当前 Windows 用户的本地目录中，可能包含私信、验证码和密钥。只想看悬浮提醒时，可在连接前关闭左下角的「自动保存」。已有记录会保留。

1. **配对手机。** 在 Windows 蓝牙设置中添加 iPhone，核对两端显示的配对码。
2. **选择设备。** 右键单击系统托盘里的蓝色气泡，点「选择已配对的 iPhone」，选中自己的手机。
3. **允许共享。** 在 iPhone 上打开「设置 → 蓝牙」，点电脑名称旁的 ⓘ，开启「共享系统通知」。如果出现授权提示，选择允许。
4. **测试一条新通知。** 等 INOW 显示「iPhone 在线」或「已订阅」后，让 iPhone 收到一条新消息，先把它留在手机通知中心。连接前已有的消息不会自动补弹。

想先看看效果？右键托盘图标，选择「预览三条悬浮通知」。预览不写入历史。首次打开通知中心时还可以选择是否随 Windows 登录自动启动。

<details>
<summary>查看悬浮通知和设置截图</summary>

![桌面上独立显示的三条悬浮通知](preview.png)

![通知中心的外观、停留时间与微信预览设置](settings-preview.png)

</details>

## 常见问题

**其他应用正常，为什么收不到微信？**

先确认新消息出现在 iPhone 的系统通知中心。如果微信的「显示预览」设为「永不」，可尝试只把微信改为「解锁时」，再发一条新消息测试。想在电脑上隐藏消息内容，可以保留 INOW 的「仅发送者」模式。

**手机离开电脑后，回来要重新配对吗？**

通常不用。INOW 会自动重连。如果长时间没有恢复，右键托盘图标，选择「蓝牙与连接 → 修复通知订阅并检测」。要保存断开期间仍留在手机上且允许共享的通知，选择「补存手机现有通知」。

**通知会保存多久？**

INOW 不会按条数或时间自动清理文件。「设置 → 通知整理 → 列表」只调整可见范围。要释放空间，请在通知中心选择并删除记录。删除仅影响本机，手机上的通知会保留。

[查看完整使用指南](docs/guide.md) · [微信隐私与快捷操作](docs/guide.md#微信隐私与快捷操作) · [本地文件与导出](docs/guide.md#本地文件与导出)

## 从源码构建

克隆仓库或通过 **Code → Download ZIP** 获取源码。在 Windows 上安装 **.NET 8 SDK**，在仓库根目录打开 PowerShell。以下命令生成包含运行时的 Windows x64 版本，首次构建需要还原 NuGet 依赖。

```powershell
dotnet publish .\INOW.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -o .\dist
```

构建完成后双击 `dist\INOW.exe`。分享给他人时，请把 `dist` 中的程序和许可文件一起打包。若程序正在从该目录运行，请先从托盘退出，再重新构建。

<details>
<summary>运行自检</summary>

在同一个 PowerShell 窗口运行以下命令。输出保存在 `obj\` 中。`check` 和 `check-history` 使用模拟通知。`smoke` 会短暂显示测试卡片，并枚举已配对的蓝牙设备。

```powershell
foreach ($name in 'check', 'check-history', 'smoke') {
    $ext = if ($name -eq 'smoke') { 'txt' } else { 'png' }
    $p = Start-Process -FilePath .\dist\INOW.exe -WindowStyle Hidden -Wait -PassThru `
        -ArgumentList "--$name", "obj\$name.$ext"
    if ($p.ExitCode -ne 0) { throw "$name failed ($($p.ExitCode))" }
    Write-Host "$name passed"
}
```

</details>

### 自动发布

[Windows release](https://github.com/bollus/INOW/actions/workflows/release.yml) 在收到 `v主版本.次版本.修订号` 格式的标签时构建 Windows x64 程序。工作流会解压成品并运行 `--check`，校验通过后才发布 GitHub Release、压缩包和 SHA-256 校验文件。

日常推送到 `main` 不会发布。维护者可在 Actions 页面选择 **Run workflow** 试构建，成功后从该次运行的 **Artifacts** 下载测试包。准备正式发布时，在待发布的提交上创建并推送新标签。例如发布 `v1.0.1` 时运行以下命令。

```powershell
git tag -a v1.0.1 -m "INOW v1.0.1"
git push origin v1.0.1
```

也可以在本机使用 PowerShell 7 运行 `./scripts/release.ps1 -Tag v1.0.1`，在 `obj/release/v1.0.1/` 生成同格式的文件。这个脚本只打包和测试，不创建标签或上传文件。

### 项目结构

| 文件 | 用途 |
| --- | --- |
| [Ancs.cs](Ancs.cs) · [PhoneBattery.cs](PhoneBattery.cs) | 通知订阅、属性读取和电量显示 |
| [Popup.xaml](Popup.xaml) · [HistoryWindow.xaml](HistoryWindow.xaml) | WPF 悬浮卡片和通知中心 |
| [NotificationGroups.cs](NotificationGroups.cs) · [StackMotion.cs](StackMotion.cs) | 通知分组、展开与收起 |
| [Capture.cs](Capture.cs) · [HistoryEntry.cs](HistoryEntry.cs) | 本地保存、历史读取与应用名称匹配 |
| [UpdateFeed.cs](UpdateFeed.cs) · [SoftwareUpdates.cs](SoftwareUpdates.cs) | GitHub Release 检查、下载、校验和进程交接 |
| [site/](site/) | 静态宣传页。部署目录为 `site/`，下载按钮直接指向最新 GitHub Release。 |

项目已包含编译好的 `Lens.ps`。修改 [Lens.hlsl](Lens.hlsl) 后，先运行 `.\CompileLens.ps1` 再构建。

### 第三方资源

彩色表情使用 Fluent Emoji 和 Twemoji，详见[表情资源许可](Emoji-LICENSE.txt)。窗口动画使用 Vortice.DirectComposition，详见[合成组件许可](Composition-LICENSE.txt)。

[Apple ANCS 规范](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/Specification/Specification.html) · [Windows GATT 客户端](https://learn.microsoft.com/windows/uwp/devices-sensors/gatt-client)
