import Foundation

enum PortalError: Error { case response, transport, credentials }

struct Credentials: Codable {
    let account: String
    let password: String
}

struct CampusLink {
    let interface: String
    let address: String
}

enum Portal {
    static let host = "login.bjtu.edu.cn"
    // Verified against the school's portal; DNS remains the first choice.
    static let fallbackAddresses = ["10.10.42.3", "10.10.43.3"]
    static let safeCharacters = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")

    static func isCampusAddress(_ address: String) -> Bool {
        let parts = address.split(separator: ".")
        guard parts.count == 4, parts.allSatisfy({ Int($0).map { (0...255).contains($0) } ?? false }) else { return false }
        return parts[0] == "10" && (parts[1] == "60" || parts[1] == "61")
    }

    static func parse(_ text: String) throws -> [String: Any] {
        guard let a = text.firstIndex(of: "{"), let b = text.lastIndex(of: "}"), a <= b,
              let data = String(text[a...b]).data(using: .utf8),
              let value = try JSONSerialization.jsonObject(with: data) as? [String: Any] else { throw PortalError.response }
        return value
    }

    static func succeeded(_ data: [String: Any]) -> Bool {
        let result = String(describing: data["result"] ?? "")
        return result == "1" || result == "ok"
    }

    static func query(_ data: [String: String]) -> String {
        data.sorted { $0.key < $1.key }.map {
            $0.key.addingPercentEncoding(withAllowedCharacters: safeCharacters)! + "=" +
            $0.value.addingPercentEncoding(withAllowedCharacters: safeCharacters)!
        }.joined(separator: "&")
    }

    static func configQuote(_ text: String) -> String {
        text.replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
            .replacingOccurrences(of: "\r", with: "\\r")
            .replacingOccurrences(of: "\n", with: "\\n")
    }

    // Password-bearing URLs go through stdin, never process arguments or files.
    // No -k, no redirects, no HTTP fallback, no global proxy changes.
    static func request(_ link: CampusLink, port: Int, path: String, pinned: String?) throws -> [String: Any] {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/curl")
        var args = ["--disable", "--silent", "--fail", "--noproxy", "*", "--interface", link.interface,
                    "--connect-timeout", "4", "--max-time", "8", "--max-filesize", "1048576",
                    "--proto", "=https", "--config", "-"]
        if let address = pinned { args += ["--resolve", "\(host):\(port):\(address)"] }
        process.arguments = args
        let input = Pipe(), output = Pipe()
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        let url = "https://\(host):\(port)\(path)"
        try process.run()
        input.fileHandleForWriting.write(Data(("url = \"" + configQuote(url) + "\"\n").utf8))
        try? input.fileHandleForWriting.close()
        let bytes = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0, bytes.count <= 1048576,
              let text = String(data: bytes, encoding: .utf8) ?? String(data: bytes, encoding: .init(rawValue: 0x80000632))
        else { throw PortalError.transport }
        return try parse(text)
    }

    // Select one verified server, then use that SAME server for login and recheck.
    static func status(_ link: CampusLink) throws -> (data: [String: Any], pinned: String?) {
        let choices: [String?] = [nil] + fallbackAddresses.map { Optional($0) }
        for server in choices {
            if let result = try? request(link, port: 443, path: "/drcom/chkstatus?callback=dr1002", pinned: server),
               ["0", "1"].contains(String(describing: result["result"] ?? "")) {
                let reported = result["ss6"] as? String
                let selected = server ?? reported.flatMap { fallbackAddresses.contains($0) ? $0 : nil }
                return (result, selected)
            }
        }
        throw PortalError.transport
    }

    static func login(_ link: CampusLink, credentials: Credentials, pinned: String?) throws -> [String: Any] {
        let params = ["callback": "dr1003", "login_method": "1", "user_account": credentials.account,
                      "user_password": credentials.password, "wlan_user_ip": link.address,
                      "wlan_user_ipv6": "", "wlan_user_mac": "000000000000", "wlan_ac_ip": "",
                      "wlan_ac_name": "", "jsVersion": "4.2.1", "terminal_type": "1", "lang": "zh-cn"]
        return try request(link, port: 802, path: "/eportal/portal/login?" + query(params), pinned: pinned)
    }
}

struct RetryPolicy {
    var failures = 0
    var nextAttempt = Date.distantPast

    mutating func begin(now: Date = Date()) {
        failures += 1
        nextAttempt = now.addingTimeInterval(failures >= 5 ? 1800 : min(300, 30 * pow(2, Double(failures - 1))))
    }
    mutating func rejected(_ result: [String: Any], now: Date = Date()) {
        let message = String(describing: result["msg"] ?? "") + String(describing: result["ret_code"] ?? "")
        if message.range(of: "password|密码|账号|账户|欠费|余额|验证码|captcha|强度", options: .regularExpression) != nil {
            nextAttempt = now.addingTimeInterval(1800)
        }
    }
    mutating func reset() { failures = 0; nextAttempt = .distantPast }
}
