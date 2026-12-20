# 构建和测试

[返回项目首页](../readme.md)

在 Windows 10/11 x64 上用 PowerShell 运行仓库根目录的 `build.ps1`。脚本调用 .NET Framework 4.8 自带的 x64 C# 编译器，无需还原 NuGet 包。运行程序和集成测试都需要 `%ProgramFiles%\Clash Verge\verge-mihomo.exe`。

## 选哪个版本

| 命令 | 默认输出目录 | 配置和缓存 |
| --- | --- | --- |
| `.\build.ps1` | `dist\` | `%LOCALAPPDATA%\ProxyHub\` |
| `.\build.ps1 -Portable` | `dist\portable\` | 程序旁的 `data\` |
| `.\build.ps1 -ProcessProxy -Portable` | `dist\portable\` | 程序旁的 `data\` |

`-Portable` 决定配置保存在哪里。`-ProcessProxy` 加入单进程转发组件，两项可以独立使用。普通 HTTP / SOCKS5 代理、智能分流和 Antigravity 自动选线都能在基础版中使用。

## 编译带进程代理的便携版

安装 Visual Studio 2022 Build Tools，选中 MSVC x64 C++ 工具和 Windows SDK。更新前先从托盘菜单选择「退出并还原」。如果开发目录有 Windows 低完整性标签，建议像下面这样把程序放到当前用户的程序目录里。

```powershell
$app = Join-Path $env:LOCALAPPDATA 'Programs\ProxyHub Desktop'
.\build.ps1 -ProcessProxy -Portable -OutputDirectory $app
& "$app\proxy-hub-desktop.exe" --process-proxy
```

`--process-proxy` 会在入口就绪后打开「进程代理」窗口。是否自动启动转发取决于上次保存的设置。

首次构建会从 GitHub 下载下面两个压缩包，校验 SHA-256 后编译。默认缓存目录是 `dist\packages\`。离线构建时，把两个文件放在同一目录，用 `-PackageDirectory` 指向该目录。

- `ProxyBridge-4.4.0.zip`
- `WinDivert-2.2.2-A.zip`

分发时，保留同一次构建的 `proxy-hub-desktop.exe` 和整个 `relay\` 目录，排除个人的 `data\` 和 `clients.local.json`。依赖版本及许可证见[进程代理组件](relay-notices.md)。

## 运行测试

```powershell
.\build.ps1 -Test
.\build.ps1 -ProcessProxy -Test
```

测试使用本机模拟上游、临时注册表项和隐藏窗口。运行前请留出端口 `25741`。窗口测试还会在 `25742` 到 `25805` 之间选择一个 TCP 和 UDP 都空闲的端口。

注册表不可写时，测试会提示改用内存模拟。进程代理测试会加载原生库并创建未激活的规则，测试期间不会启动 WinDivert 驱动。
