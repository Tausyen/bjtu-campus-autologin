# 交大校园网助手

面向北京交通大学网页认证校园网的小工具：登录电脑后在后台检查认证状态，掉线时自动尝试重新登录。优先把认证请求直接交给 Wi-Fi，减少开关代理 TUN 和反复打开浏览器的操作。

这是个人维护的非官方项目，当前适配 `login.bjtu.edu.cn` 的 Dr.COM 认证接口。其他学校或其他认证方式需要单独适配。

## 平台与验证状态

| 平台 | 形式 | 系统要求 | 验证情况 |
| --- | --- | --- | --- |
| Windows | 托盘程序 `.exe` | Windows 10/11、.NET Framework 4.8 | 已在真实 BJTU Wi-Fi、TUN 开启时查询到已认证状态；离线重连与失败限速通过模拟测试 |
| macOS | 菜单栏应用 `.app` | macOS 13+，Apple Silicon 或 Intel | 已通过 GitHub Actions 通用应用编译与离线测试；校园网登录仍待实测 |

真实掉线后的重新认证、重启后的自动启动仍需更多实机验证。TUN 是否允许直连取决于所用代理的路由规则；本程序不会替你关闭 TUN、修改系统代理或修改证书验证。

## 下载与首次使用

当前为 `0.1.0` 早期版本。仓库中的源码不包含任何人的账号或密码。

从 [Releases](https://github.com/Tausyen/bjtu-campus-autologin/releases) 下载对应系统的 ZIP。Windows 包含 `.exe`，Mac 包含 Apple Silicon / Intel 通用 `.app`。每次发布须先通过两个平台的构建与离线测试。

开发中的构建也可在 **Actions → Build and test → 成功运行 → Artifacts** 下载；Actions 产物需要登录 GitHub 且有保存期限。日常使用优先选择 Releases。

### Windows

1. 解压 `BJTUAutoLogin-Windows.zip`，把 `.exe` 放到准备长期保留的位置，双击运行。
2. 输入自己的八位学号与校园网密码，点击“保存并重试”。
3. 勾选“登录 Windows 后自动启动”。之后会在用户登录 Windows 后运行。
4. 关闭窗口后继续运行；右下角托盘可以打开窗口、暂停、退出或取消自启。

请让 Windows 保存校园 Wi-Fi 配置。仅在无线接口断开时，程序会尝试连接已有的 `web.wlan.bjtu` 或 `phone.wlan.bjtu` 配置，不会切换正在连接的家庭 Wi-Fi 或手机热点。移动 `.exe` 后，应取消旧自启，再从新位置重新设置。

公开版数据保存在 `%LOCALAPPDATA%\BJTUAutoLogin`，不与程序文件混放。

### macOS

1. 解压 `BJTUAutoLogin-macOS.zip`，把 `BJTUAutoLogin.app` 放进“应用程序”文件夹。
2. 运行应用，在窗口中填写自己的学号和密码。以后可从菜单栏“交大网 → 账号与状态…”打开窗口。
3. 在 macOS 的 Wi-Fi 设置中连接并开启校园网络的“自动加入”。Mac 版依赖系统加入 Wi-Fi，负责网页认证与掉线后的重试。
4. 勾选“登录 Mac 后自动启动”；如系统要求确认，在“系统设置 → 通用 → 登录项”中处理。

此开源构建使用临时签名，尚无 Apple Developer ID 签名及公证。macOS 可能阻止首次打开；如无法打开，应先核对源码或自行编译，不需要为了本程序关闭系统安全保护。重新构建的应用也可能需要重新确认钥匙串访问。

Mac 版可以从菜单栏暂停、退出或忘记本机保存的账号密码。状态日志位于 `~/Library/Application Support/BJTUAutoLogin/status.log`。

## 工作方式

- 每 15 秒检查一次校园认证状态；只在确认未认证时提交登录。
- 每次重新读取物理 Wi-Fi 的当前 IPv4，不复用历史登录网址中的 `userip`、MAC 或 NAS 参数。
- 当前识别 Wi-Fi 上的 `10.60.0.0/16` 与 `10.61.0.0/16`。其他校区、网段或有线网络暂不自动处理。
- 请求绕过 HTTP 代理，绑定物理 Wi-Fi 地址或接口。Mac 版在 DNS 连接失败时尝试已知校内认证 IP，同时保留域名与 TLS 验证。
- 登录接口返回成功后，再读取一次真实认证状态。
- 认证失败逐步延时；连续五次尝试失败后等待 30 分钟。识别到账号、密码、余额或验证码等错误也会等待 30 分钟，避免频繁提交。
- 离开识别的校园 Wi-Fi 网段后，不提交凭据。不会注销其他设备、踢人或修改学校账户。

## 凭据与隐私

Windows 使用 DPAPI 当前用户加密；macOS 使用系统钥匙串。密码只在本机保存，并在认证时通过 HTTPS 发送给学校认证服务器。没有遥测或项目方服务器。

日志使用固定状态消息，不记录密码或登录请求 URL。Windows 的手动 `--check` 会生成包含本机 Wi-Fi IP 的诊断文件；分享排错信息前请先脱敏。`.gitignore` 排除了凭据、日志、诊断文件与构建产物。

## 从源码构建

Windows，在 PowerShell 中运行：

```powershell
./windows/build.ps1
$test = Start-Process ./windows/BJTUAutoLogin.exe -ArgumentList '--self-test' -Wait -PassThru
$test.ExitCode
```

退出码 `0` 表示离线自检通过；不会向学校发送测试账号。构建使用 Windows 自带的 .NET Framework C# 编译器。

macOS，安装 Apple Xcode Command Line Tools 后运行：

```bash
bash macos/build.sh
```

脚本先运行不联网的协议与重试测试，再构建 Apple Silicon / Intel 通用 `.app`，输出到 `macos/build/`。运行应用本身不需要 Python、Homebrew 或 Xcode。

## 排错与反馈

如果 Wi-Fi 根本无法加入、没有分配 IP，或者学校服务器、账号缴费存在问题，单靠网页认证程序无法解决。先通过系统 Wi-Fi 菜单和学校网页登录确认基本连接。

如 TUN 开启时始终无法访问认证服务器，可在自己的代理客户端中检查校园域名和校园私网地址是否允许直连。不同代理客户端的配置方式不同，本程序不自动改写其配置。

提交 Issue 时请附系统版本、代理客户端、TUN 是否开启、最新的固定状态提示，以及浏览器手动登录能否成功。不要上传学号、密码、完整登录 URL、凭据文件或未脱敏的网络抓包。

欢迎补充实机测试结果与适配。项目代码采用 MIT 许可证。

## 技术参考

- [BJTU 当前认证页面](https://login.bjtu.edu.cn/a79.htm) 及其 `a41.js`：HTTPS 802 端口的 ePortal 登录与 `drcom/chkstatus` 状态接口。
- [Apple Service Management](https://developer.apple.com/documentation/servicemanagement/smappservice)：macOS 登录项。
- [curl 官方手册](https://curl.se/docs/manpage.html)：物理接口绑定、HTTPS 和从标准输入读取配置。
