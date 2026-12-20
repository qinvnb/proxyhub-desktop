# 进程代理组件

ProxyHub 使用 [ProxyBridge 4.4.0 Windows 的核心代码](https://github.com/InterceptSuite/ProxyBridge/tree/3e611b87a0aee2fcee79966b5c498d7b7c83fcc0/Windows/src)，遵循随附的 MIT 许可，见 `LICENSE-ProxyBridge.txt`。构建脚本移除了自动添加防火墙规则和清空系统 DNS 缓存的行为。没有打包 ProxyBridge 的安装程序、桌面界面或后台服务。

独立的 WinDivert.dll 和 WinDivert64.sys 来自 [WinDivert 2.2.2-A](https://github.com/basil00/WinDivert/releases/tag/v2.2.2)，使用上游提供的未修改 x64 文件。[对应源代码](https://github.com/basil00/WinDivert/tree/v2.2.2)及随附的 `LICENSE-WinDivert.txt` 提供许可和重建信息。若更换库，请用更新的包校验值重新构建，以同步应用内的文件校验清单。
