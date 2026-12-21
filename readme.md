# ProxyHub Desktop

ProxyHub 是个 Windows 托盘程序，让多个代理客户端共用一个本地 HTTP / SOCKS5 入口。默认地址是 `127.0.0.1:7890`。

比如，Codex 优先走 Phantom，Claude 优先走 v2rayN，GitHub 自动选延迟低的线路。这几条规则已经写在默认配置里。以后换线路，不用挨个改应用的代理地址。订阅和节点照旧在各自的客户端里管理。

| 深色 | 浅色 |
| --- | --- |
| [![深色主题](docs/dark.png)](docs/dark.png) | [![浅色主题](docs/light.png)](docs/light.png) |

## 快速开始

需要 Windows 10/11 x64、.NET Framework 4.8 和 Clash Verge。ProxyHub 会单独启动一份 `%ProgramFiles%\Clash Verge\verge-mihomo.exe`，即使只用 Phantom 或 v2rayN 也需要这个文件。

在仓库根目录打开 PowerShell，编译并启动便携版。要给 Skydive 单独转发流量，请用[带进程代理的构建命令](docs/build.md#编译带进程代理的便携版)。更新前先从托盘菜单选「退出并还原」。

```powershell
$app = Join-Path $env:LOCALAPPDATA 'Programs\ProxyHub Desktop'
.\build.ps1 -Portable -OutputDirectory $app
& "$app\proxy-hub-desktop.exe"
```

1. 启动你要用的代理客户端。在 ProxyHub 左下角的[设置](docs/settings-light.png)里填它实际监听的端口和协议。比如 v2rayN 在 `7893` 上监听，就把预设的 `7903` 改成 `7893`。
2. 点「测试入口」，让 ProxyHub 实际转发一次请求。想比较各条线路的延迟，点「上游测速」。
3. 把应用的代理地址设为「本机入口」显示的地址。首次启动时如果 `7890` 已被占用，ProxyHub 会尝试其他端口。只给个别应用配代理时，不用点「接管系统代理」。

想知道某个应用实际走了哪条线，打开[分流诊断](docs/routing.png)，按 `Ctrl+F` 搜进程名或域名。短连接很快就会从列表里消失，可以点「暂停刷新」留住当前记录。

## 让 GitHub 优先走 Clash Verge

选中「智能分流」，在「设置」里把原来的 `github.com Fast` 改成下面这行。

```text
github.com Clash
```

点「应用设置」后，新连接就会优先走 Clash Verge。规则从上往下匹配，所以要改原来那行。直接加在末尾，先命中的仍然是 `github.com Fast`。

Clash Verge 不可用时，这条规则允许回退到其他线路。想临时固定出口，可以点线路右侧的锁。注意「手动锁定」会影响所有通过 ProxyHub 走代理的应用，线路断了也不会自动切换。

**智能分流默认开启「直连优先」。** 没命中规则的普通连接会先用本机 DNS 解析并尝试直连，目标站点可能看到你的公网 IP。需要始终走代理的域名，记得单独写规则。

## 单独给应用选线路

- [Skydive](docs/usage.md#进程代理) 可以直接指定一个 SOCKS5 端口，也可以勾选「用统一入口管理 Skydive」，让它跟随分流规则。后者要求三条线路都使用 SOCKS5 并支持 UDP。无需开启 TUN，启动转发时 Windows 会请求管理员授权。
- [Antigravity 自动选线](docs/usage.md#antigravity-自动选线)默认关闭。在「设置」里开启后，ProxyHub 会在智能分流模式下检查服务接口，并从本机日志识别地区限制。换线后，已经失败的消息需要手动重发。

[上游端口和协议](docs/usage.md#上游与检测) · [五种分流模式](docs/usage.md#模式) · [还原系统代理和排错](docs/usage.md#还原和故障处理) · [构建和测试](docs/build.md)
