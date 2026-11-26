## v0.1.0 早期测试版

- Windows 托盘程序：DPAPI 本机加密、登录后自启、物理 Wi-Fi 状态检测、掉线认证和重试限速。
- macOS 菜单栏程序：系统钥匙串、登录项、物理 Wi-Fi 认证通道、Apple Silicon / Intel 通用应用。
- 两个平台的自动编译与离线测试通过后，才发布本次构建。
- 所有用户首次运行时填写自己的校园网账号；发布文件不包含作者的账号或凭据。

Windows 用户下载 `BJTUAutoLogin-Windows.zip`，解压后运行 `.exe`。

Mac 用户下载 `BJTUAutoLogin-macOS.zip`，将 `.app` 放入“应用程序”再运行；需要 macOS 13 或更新版本。此构建暂未经过 Apple Developer ID 签名及公证，系统可能阻止首次打开。不要为运行它关闭系统安全保护。

Windows 已在 BJTU Wi-Fi、TUN 开启时实测认证状态查询。macOS 构建与离线测试通过不代表已经在真实校园网上验证；欢迎反馈首次登录、自然掉线重连和重启自启的测试结果。依赖 TUN 客户端的直连路由设置，不保证解决 Wi-Fi 无法加入、DHCP 或学校服务器故障。

安装、自启、暂停和凭据说明见仓库 README。反馈时请勿提交学号、密码、凭据文件或完整认证请求 URL。
