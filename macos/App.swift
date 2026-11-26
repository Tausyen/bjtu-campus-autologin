import AppKit
import Foundation
import Security
import ServiceManagement
import SystemConfiguration
import Darwin

enum Keychain {
    static let service = "io.github.bjtu-campus-autologin"
    static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: service, kSecAttrAccount as String: "campus-login"]
    }
    static func load() throws -> Credentials {
        var q = query
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        q[kSecUseAuthenticationUI as String] = kSecUseAuthenticationUIFail
        var result: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &result) == errSecSuccess,
              let data = result as? Data else { throw PortalError.credentials }
        return try JSONDecoder().decode(Credentials.self, from: data)
    }
    static func save(_ credentials: Credentials) throws {
        let bytes = try JSONEncoder().encode(credentials)
        let values = [kSecValueData as String: bytes]
        var result = SecItemUpdate(query as CFDictionary, values as CFDictionary)
        if result == errSecItemNotFound {
            var q = query
            q[kSecValueData as String] = bytes
            q[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            result = SecItemAdd(q as CFDictionary, nil)
        }
        guard result == errSecSuccess else { throw PortalError.credentials }
    }
    static func remove() throws {
        let result = SecItemDelete(query as CFDictionary)
        guard result == errSecSuccess || result == errSecItemNotFound else { throw PortalError.credentials }
    }
}

enum Network {
    static func link() -> CampusLink? {
        guard let interfaces = SCNetworkInterfaceCopyAll() as? [SCNetworkInterface] else { return nil }
        let wifi = Set(interfaces.compactMap { iface -> String? in
            guard (SCNetworkInterfaceGetInterfaceType(iface) as String?) == (kSCNetworkInterfaceTypeIEEE80211 as String) else { return nil }
            return SCNetworkInterfaceGetBSDName(iface) as String?
        })
        var first: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&first) == 0, let start = first else { return nil }
        defer { freeifaddrs(first) }
        var cursor: UnsafeMutablePointer<ifaddrs>? = start
        while let item = cursor {
            defer { cursor = item.pointee.ifa_next }
            let iface = item.pointee
            guard let addr = iface.ifa_addr, Int32(addr.pointee.sa_family) == AF_INET else { continue }
            let name = String(cString: iface.ifa_name)
            guard wifi.contains(name), (iface.ifa_flags & UInt32(IFF_UP)) != 0 else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            guard getnameinfo(addr, socklen_t(addr.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 else { continue }
            let ip = String(cString: host)
            if Portal.isCampusAddress(ip) { return CampusLink(interface: name, address: ip) }
        }
        return nil
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    var item: NSStatusItem!
    var panel: NSWindow!
    var stateLabel = NSTextField(wrappingLabelWithString: "等待校园 Wi-Fi")
    var account = NSTextField()
    var password = NSSecureTextField()
    var startup = NSButton(checkboxWithTitle: "登录 Mac 后自动启动", target: nil, action: nil)
    var pauseItem: NSMenuItem!
    var stateItem: NSMenuItem!
    var timer: Timer?
    var busy = false
    var paused = false
    var retry = RetryPolicy()
    var resetRetry = false
    let queue = DispatchQueue(label: "campus.network")
    let root = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("BJTUAutoLogin")
    var lastState = ""

    func applicationDidFinishLaunching(_ notification: Notification) {
        // The bundle identifier is stable; only one menu-bar instance per user.
        let identifier = Bundle.main.bundleIdentifier ?? "io.github.bjtu-campus-autologin"
        if NSRunningApplication.runningApplications(withBundleIdentifier: identifier).contains(where: { $0.processIdentifier != getpid() }) {
            NSApp.terminate(nil); return
        }
        NSApp.setActivationPolicy(.accessory)
        buildWindow()
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.button?.title = "交大网"
        item.button?.toolTip = "交大校园网助手"
        let menu = NSMenu()
        stateItem = NSMenuItem(title: "等待校园 Wi-Fi", action: nil, keyEquivalent: "")
        menu.addItem(stateItem)
        menu.addItem(NSMenuItem.separator())
        menu.addItem(withTitle: "账号与状态…", action: #selector(showWindow), keyEquivalent: ",").target = self
        pauseItem = menu.addItem(withTitle: "暂停自动重连", action: #selector(togglePause), keyEquivalent: "")
        pauseItem.target = self
        menu.addItem(withTitle: "忘记本机账号密码…", action: #selector(forget), keyEquivalent: "").target = self
        menu.addItem(withTitle: "退出", action: #selector(quit), keyEquivalent: "q").target = self
        item.menu = menu
        // Credential presence is remembered without reading Keychain in a background loop.
        if !UserDefaults.standard.bool(forKey: "configured") { showWindow() }
        timer = Timer.scheduledTimer(withTimeInterval: 15, repeats: true) { [weak self] _ in self?.tick() }
        tick()
    }

    func buildWindow() {
        panel = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 520, height: 345), styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
        panel.title = "交大校园网助手"
        panel.isReleasedWhenClosed = false
        panel.delegate = self
        let view = panel.contentView!
        let title = NSTextField(labelWithString: "交大校园网助手")
        title.font = .boldSystemFont(ofSize: 23)
        title.frame = NSRect(x: 24, y: 285, width: 470, height: 35)
        view.addSubview(title)
        stateLabel.frame = NSRect(x: 24, y: 224, width: 470, height: 48)
        view.addSubview(stateLabel)
        let a = NSTextField(labelWithString: "学号"), p = NSTextField(labelWithString: "密码")
        a.frame = NSRect(x: 24, y: 185, width: 60, height: 24)
        p.frame = NSRect(x: 24, y: 145, width: 60, height: 24)
        view.addSubview(a); view.addSubview(p)
        account.frame = NSRect(x: 88, y: 183, width: 255, height: 26)
        account.placeholderString = "输入校园网账号"
        password.frame = NSRect(x: 88, y: 143, width: 255, height: 26)
        password.placeholderString = "密码将保存在系统钥匙串"
        view.addSubview(account); view.addSubview(password)
        let save = NSButton(title: "保存并重试", target: self, action: #selector(save))
        save.frame = NSRect(x: 358, y: 157, width: 140, height: 36)
        view.addSubview(save)
        startup.frame = NSRect(x: 24, y: 100, width: 460, height: 26)
        startup.target = self; startup.action = #selector(changeStartup)
        startup.state = SMAppService.mainApp.status == .enabled ? .on : .off
        view.addSubview(startup)
        let help = NSTextField(wrappingLabelWithString: "每 15 秒检查；优先直接通过 Wi-Fi 认证。\n请在系统中开启校园 Wi-Fi 自动加入。关闭窗口后继续在菜单栏运行。")
        help.textColor = .secondaryLabelColor
        help.frame = NSRect(x: 24, y: 22, width: 470, height: 65)
        view.addSubview(help)
        panel.center()
    }

    @objc func showWindow() { panel.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true) }
    @objc func save() {
        let name = account.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard name.range(of: "^[0-9]{8}$", options: .regularExpression) != nil, !password.stringValue.isEmpty else {
            alert("请填写八位学号和校园网密码"); return
        }
        do {
            try Keychain.save(Credentials(account: name, password: password.stringValue))
            password.stringValue = ""
            UserDefaults.standard.set(true, forKey: "configured")
            resetRetry = true; paused = false; pauseItem.title = "暂停自动重连"
            publish("已保存到本机钥匙串，正在检查校园网")
            tick()
        } catch { alert("钥匙串保存失败。请先解锁登录钥匙串，再重试。") }
    }
    @objc func changeStartup() {
        do {
            if startup.state == .on { try SMAppService.mainApp.register() }
            else { try SMAppService.mainApp.unregister() }
            startup.state = SMAppService.mainApp.status == .enabled ? .on : .off
            if SMAppService.mainApp.status == .requiresApproval {
                alert("请在系统设置 → 通用 → 登录项中允许此应用，然后重新勾选。")
            }
        } catch { startup.state = .off; alert("自动启动设置未完成。请先把应用放进“应用程序”文件夹，再重试。") }
    }
    @objc func togglePause() {
        paused.toggle(); pauseItem.title = paused ? "恢复自动重连" : "暂停自动重连"
        if paused { publish("自动重连已暂停") } else { tick() }
    }
    @objc func forget() {
        let prompt = NSAlert()
        prompt.messageText = "忘记本机保存的校园网账号密码？"
        prompt.addButton(withTitle: "忘记"); prompt.addButton(withTitle: "取消")
        guard prompt.runModal() == .alertFirstButtonReturn else { return }
        do { try Keychain.remove(); UserDefaults.standard.set(false, forKey: "configured"); publish("已忘记本机凭据"); showWindow() }
        catch { alert("钥匙串操作未完成，请稍后重试。") }
    }
    @objc func quit() { timer?.invalidate(); NSApp.terminate(nil) }
    func alert(_ message: String) { let a = NSAlert(); a.messageText = message; a.runModal() }

    func publish(_ message: String) {
        stateLabel.stringValue = message
        stateItem?.title = message
        guard message != lastState else { return }
        lastState = message
        // Fixed messages only: no response bodies, URLs, IPs, usernames or passwords.
        try? FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let file = root.appendingPathComponent("status.log")
        let text = ISO8601DateFormatter().string(from: Date()) + " " + message + "\n"
        if let data = try? Data(contentsOf: file), data.count < 262144 {
            try? (data + Data(text.utf8)).write(to: file, options: .atomic)
        } else { try? Data(text.utf8).write(to: file, options: .atomic) }
    }

    func tick() {
        guard !paused, !busy else { return }
        guard let link = Network.link() else { publish("等待校园 Wi-Fi；校外不提交账号密码"); return }
        if resetRetry { retry.reset(); resetRetry = false }
        busy = true
        // retry is copied into a serial worker and returned on the main thread.
        var policy = retry
        let configured = UserDefaults.standard.bool(forKey: "configured")
        queue.async { [weak self] in
            var message = "暂时无法直连认证服务器；稍后检查"
            do {
                let status = try Portal.status(link)
                if Portal.succeeded(status.data) {
                    policy.reset(); message = "校园网已登录"
                } else if !configured {
                    message = "请先填写账号密码并保存"
                } else if Date() < policy.nextAttempt {
                    message = "等待重试；可在账号窗口重新保存密码"
                } else {
                    let credentials = try Keychain.load()
                    policy.begin()
                    let result = try Portal.login(link, credentials: credentials, pinned: status.pinned)
                    // Do not trust the login response alone.
                    let check = try Portal.request(link, port: 443, path: "/drcom/chkstatus?callback=dr1002", pinned: status.pinned)
                    if Portal.succeeded(check) { policy.reset(); message = "校园网已登录" }
                    else {
                        policy.rejected(result)
                        message = policy.nextAttempt.timeIntervalSinceNow > 600 ? "认证未通过，暂停重试 30 分钟；请检查账号、密码或缴费" : "认证暂未成功，将延时重试"
                    }
                }
            } catch PortalError.credentials {
                policy.nextAttempt = Date().addingTimeInterval(1800)
                message = "无法读取钥匙串；请解锁钥匙串并重新保存账号密码"
            } catch { /* Keep fixed message; transport failures retain the attempt cooldown. */ }
            DispatchQueue.main.async {
                guard let app = self else { return }
                app.retry = policy; app.busy = false
                if !app.paused { app.publish(message) }
            }
        }
    }
}

@main struct Main {
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}
