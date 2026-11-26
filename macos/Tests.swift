import Foundation

@main struct Tests {
    static func main() throws {
        precondition(Portal.isCampusAddress("10.60.1.20"))
        precondition(Portal.isCampusAddress("10.61.1.20"))
        for ip in ["172.18.0.1", "192.168.1.1", "10.60.0.999", "10.60.0", "10.62.1.1"] {
            precondition(!Portal.isCampusAddress(ip))
        }
        let online = try Portal.parse("dr1002({\"result\":1});")
        let offline = try Portal.parse("{\"result\":0}")
        precondition(Portal.succeeded(online))
        precondition(!Portal.succeeded(offline))
        precondition(Portal.query(["password": "a@b&+?#"]) == "password=a%40b%26%2B%3F%23")
        precondition(Portal.configQuote("a\"b\\c\nd") == "a\\\"b\\\\c\\nd")
        var retry = RetryPolicy()
        let now = Date(timeIntervalSince1970: 1000)
        retry.begin(now: now)
        precondition(retry.nextAttempt == now.addingTimeInterval(30))
        retry.begin(now: now)
        precondition(retry.nextAttempt == now.addingTimeInterval(60))
        retry.rejected(["msg": "password error"], now: now)
        precondition(retry.nextAttempt == now.addingTimeInterval(1800))
        retry.reset()
        for _ in 0..<5 { retry.begin(now: now) }
        precondition(retry.nextAttempt == now.addingTimeInterval(1800))
        retry.reset()
        precondition(retry.failures == 0 && retry.nextAttempt == .distantPast)
        print("Portal parsing, address selection, escaping and retry tests passed")
    }
}
