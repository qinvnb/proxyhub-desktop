# ProxyHub Desktop

在 Windows 上用一个本机 HTTP / SOCKS5 入口管理 Phantom、Clash Verge 和 v2rayN。应用只需配置一次代理地址，就可以从托盘切换线路、按域名或进程分流，或在上游不可用时自动切换。完整版还支持将单个程序的新连接送到本机 SOCKS5，无需启用 TUN。

| 深色 · 黑橙 | 浅色 · 白紫 |
| --- | --- |
| [![深色主窗口](docs/dark.png)](docs/dark.png) | [![浅色主窗口](docs/light.png)](docs/light.png) |

截图来自独立测试环境，线路、端口、转发状态和流量为演示数据。默认入口为 `127.0.0.1:7890`，仅监听本机。首次使用时若 7890 忙，会优先选用 17890 至 17909 中的空闲端口。已保存的端口设置不变。

「实时流量」同时显示上传与下载曲线、当前速率和累计流量，曲线最多保留最近 30 次采样。可用线路数和连接数在「上游线路」旁。最小化或收至托盘后暂停读取连接详情。「进程转发」单独显示程序名、端口和匹配状态。

## 主窗口与分流诊断

[设置预览](docs/settings-light.png) · [分流诊断预览](docs/routing.png)

在主窗口或托盘菜单切换浅色和深色，已打开的设置、进程代理和分流诊断窗口会同步更新。切换主题会保存外观偏好，保留未提交的编辑内容。

底部状态栏显示当前选线和诊断入口。打开「分流诊断」后用 Ctrl+F 筛选应用、域名、规则或端口。可暂停刷新查看当前连接，悬停在出口上查看完整线路。按 Esc 先清空筛选，再按一次关闭窗口。暂停刷新只影响此窗口。

## Antigravity 自动选线

让 Antigravity 连接统一入口，在「设置」启用「Antigravity 自动选线」。智能分流时，专用组优先使用 Clash Verge，按服务接口的 TLS 检测结果和本机应用新增的地区拒绝记录切换线路。旧版自定义规则保持原样，升级时按[使用指南](docs/usage.md#antigravity-自动选线)补全域名。

「分流诊断」显示应用、目标、命中规则和当前出口。接口可达仍需实际对话验证。线路切换后，请重试失败的消息。

## 让 Skydive 使用统一入口

打开「进程代理」，勾选「用统一入口管理 Skydive」。普通应用继续连接 `127.0.0.1:7890`，Skydive 使用同一核心的专用回环入口 `127.0.0.2:7890`。端口取当前统一入口的值。三条上游均需配置为 SOCKS5 并支持 UDP。

勾选「随 ProxyHub 启动转发」并点击「保存并关闭」，下次应用启动后将自动请求 Windows 授权。取消授权后本次不再重试。默认不启用，不安装服务。手动停止只影响当前会话，取消勾选并保存可关闭下次自动启动。

## 只让 Skydive 走 Phantom

1. 关闭「用统一入口管理 Skydive」，确认 Phantom 的本机 SOCKS5 端口与统一入口不同。例如统一入口为 `7890`、Phantom 为 `7891`。无需点击「接管系统代理」。
2. 使用带进程代理组件的版本，在「进程转发」旁点击「进程代理」。填写 `Skydive.exe` 和 Phantom 的实际端口（上例为 `7891`），点「测试代理」检查本机 SOCKS5 和 UDP 握手。
3. 点击「启动转发」并确认 Windows 授权，再到 Skydive 点 Retry。退出 ProxyHub 或点击「停止转发」即可结束。每次运行都需要手动开启。

这条规则使用独立的 WinDivert 辅助进程，直达选定的 SOCKS5 端口。它不使用统一入口的负载均衡、直连优先或流量统计。详见[进程代理说明与限制](docs/usage.md#进程代理)。

## 快速开始

1. 准备 Windows 10/11 x64、.NET Framework 4.8 和 PowerShell。程序复用 Clash Verge 安装目录的 `%ProgramFiles%\Clash Verge\verge-mihomo.exe`。仓库不包含代理核心、客户端或订阅。下方的完整版构建还需 C++ 构建工具，详见「开发与测试」。
2. 启动至少一个上游客户端，确认它使用的本机端口与 ProxyHub 入口不同。保留客户端自己的订阅和节点设置。
3. 在项目根目录执行以下命令，为当前 Windows 用户构建便携版。若已在运行，先从托盘「退出并还原」。请选用本人可写、其他普通用户不可写的独立程序目录。

```powershell
$app = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\ProxyHub Desktop'
.\build.ps1 -ProcessProxy -Portable -OutputDirectory $app
& (Join-Path $app 'proxy-hub-desktop.exe')
```

4. 点击左下角「设置」，按照客户端实际监听的端口和协议填写。默认值为 Phantom `7891 / HTTP`、Clash Verge `7892 / SOCKS5`、v2rayN `7903 / SOCKS5`。使用 Skydive 托管时，请确认 Phantom 端口也支持 SOCKS5 并选择该协议。
5. 点击「测试入口」验证转发。可单独为应用指定 `http://127.0.0.1:7890` 或 `socks5h://127.0.0.1:7890`。需要 Windows 系统代理时，再点击「接管系统代理」，并关闭其他客户端的自动接管功能。

**直连优先默认开启。** 智能分流先匹配规则，未匹配的目标会尝试本机 DNS 和直连，目标可能看到本机公网出口 IP。需要始终走代理的域名应先配置规则。切换模式和规则只影响新连接。

## 线路选择

| 模式 | 行为 |
| --- | --- |
| 智能分流 | 按域名后缀或进程名匹配，未匹配时根据直连开关选择出口 |
| 最低延迟 | 按测速结果选线，延迟相近时尽量保持当前出口 |
| 故障转移 | 首选线路不可用时自动切换，恢复后切回 |
| 负载均衡 | 按目标分配连接，尽量让同一站点使用相同出口 |
| 手动锁定 | 固定一条线路，失效时不切换 |

关闭窗口后程序继续在托盘运行。退出时请使用托盘菜单「退出并还原」。系统代理只影响遵循 Windows 代理设置的应用，ProxyHub 不接管 TUN 或系统路由。

参阅[使用指南](docs/usage.md)了解分流规则、客户端路径、流量统计、配置位置和故障处理。

## 开发与测试

不指定输出目录时，`.\build.ps1 -ProcessProxy -Portable` 会在 `dist\portable\` 下生成便携版。如果工作区带有 Windows 低完整性标签，请按「快速开始」部署到独立的用户程序目录，从该目录或指向该目录的快捷方式启动，保留系统安全策略。便携版把偏好、缓存和还原信息保存在程序旁的 `data\`，不与常规版共享。使用 `--process-proxy` 参数可在入口就绪后打开进程代理窗口。自动启动由已保存的选项控制。分发程序时不要包含 `data\`。

`src/dashboard.xaml` 和 `src/dashboard.cs` 实现 WPF 主面板。窗口、托盘和弹窗使用 WinForms，二者共用 `src/theme-palette.cs` 的深浅配色。`assets/` 包含应用图标及生成脚本。`tests/` 包含本地集成测试。基础版使用 .NET Framework 自带的 x64 C# 编译器，无需还原 NuGet 包。只运行 `.\build.ps1` 可构建基础版，保留原有功能和端口测试，不能启动进程代理。

完整版加上 `-ProcessProxy`，另需 Visual Studio 2022 Build Tools 的 C++ x64 工具和 Windows SDK。首次构建从 GitHub 下载固定的 ProxyBridge 4.4.0 源码包和 WinDivert 2.2.2-A，核对 SHA-256 后本地编译。可用 `-PackageDirectory` 指定缓存目录，离线时放入 `ProxyBridge-4.4.0.zip` 和 `WinDivert-2.2.2-A.zip`。分发时保留同一次构建的 EXE 与整个 `relay/` 目录，见[组件来源和许可](docs/relay-notices.md)。

```powershell
.\build.ps1 -Test
.\build.ps1 -ProcessProxy -Test
```

测试需要同一份 Mihomo 核心和空闲的本机端口 25741。窗口测试从 25742 至 25805 中选择 TCP 和 UDP 都可用的端口。测试使用模拟上游、临时注册表项和不可见窗口，覆盖入口转发、线路切换、系统代理还原、进程规则、辅助进程通信、五种调度模式、连续换肤后的整帧像素、高 DPI 下的按钮命中和托盘恢复。没有注册表写权限时会明确提示改用内存模拟。完整版测试会加载原生库并创建未激活的规则，不会启动驱动。

默认构建输出到 `dist/`，测试输出到 `dist/tests/`。需要单独构建时可指定 `-OutputDirectory`。发布源码时请排除整个 `dist/`、个人配置和运行数据。
