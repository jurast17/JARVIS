import Foundation
import Testing
@testable import JARVISCore

/// Answers HTTP requests inside the test. Nothing goes to the network.
private final class FakeServer: URLProtocol, @unchecked Sendable {
    nonisolated(unsafe) static var replies: [String: (status: Int, headers: [String: String], body: String)] = [:]
    nonisolated(unsafe) static var seen: [String: URLRequest] = [:]
    static let lock = NSLock()
    override class func canInit(with _: URLRequest) -> Bool { true }
    override class func canonicalRequest(for r: URLRequest) -> URLRequest { r }
    override func startLoading() {
        let host = request.url!.host!
        Self.lock.lock(); Self.seen[host] = request; let reply = Self.replies[host]!; Self.lock.unlock()
        let answer = HTTPURLResponse(url: request.url!, statusCode: reply.status, httpVersion: nil, headerFields: reply.headers)!
        if let to = reply.headers["Location"] { client?.urlProtocol(self, wasRedirectedTo: URLRequest(url: URL(string: to)!), redirectResponse: answer) }
        client?.urlProtocol(self, didReceive: answer, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(reply.body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }
    override func stopLoading() {}

    static func session(_ host: String, _ status: Int = 200, _ headers: [String: String] = [:], _ body: String, key: String? = nil) -> ServerSession {
        lock.lock(); replies[host] = (status, headers, body); lock.unlock()
        let c = URLSessionConfiguration.ephemeral
        c.protocolClasses = [FakeServer.self]
        return ServerSession(URL(string: "https://\(host)/v1")!, model: "m", key: key, local: false, configuration: c)
    }
    static func request(_ host: String) -> URLRequest? { lock.lock(); defer { lock.unlock() }; return seen[host] }
}

private func chunk(_ text: String, _ finish: String? = nil) -> String {
    let row: [String: Any] = ["choices": [["delta": ["content": text], "finish_reason": finish as Any? ?? NSNull()] as [String: Any]]]
    return "data: " + String(decoding: try! JSONSerialization.data(withJSONObject: row), as: UTF8.self) + "\n\n"
}

private func collect(_ brain: Brain, _ turn: String = "hi") async -> (lines: [String], error: String?) {
    var lines: [String] = []
    do { for try await l in brain.lines(for: turn) { lines.append(l) }; return (lines, nil) } catch { return (lines, error.localizedDescription) }
}

@Test func serverRepliesBecomeSteps() async {
    let s = FakeServer.session("good.test", 200, [:], chunk("cli") + chunk("ck 8\nlo") + chunk("ok", "stop") + "data: [DONE]\n\n", key: "k1")
    let r = await collect(s)
    #expect(r.lines == ["click 8", "look"]); #expect(r.error == nil)
    #expect(FakeServer.request("good.test")?.url?.path == "/v1/chat/completions")
    #expect(FakeServer.request("good.test")?.value(forHTTPHeaderField: "Authorization") == "Bearer k1")
}

@Test func brokenServerRepliesNeverRunHalfALine() async {
    var r = await collect(FakeServer.session("cut.test", 200, [:], chunk("click 8\nclick 1")))
    #expect(r.lines == ["click 8"]); #expect(r.error != nil)
    r = await collect(FakeServer.session("long.test", 200, [:], chunk("click 8\nclick 1", "length")))
    #expect(r.lines == ["click 8"]); #expect(r.error != nil)
}

@Test func serverErrorsDoNotShowTheServersWords() async {
    let r = await collect(FakeServer.session("denied.test", 401, [:], "bad key k2", key: "k2"))
    #expect(r.lines.isEmpty); #expect(r.error?.contains("key") == true); #expect(r.error?.contains("k2") == false)
}

@Test func redirectsAreNotFollowed() async {
    let r = await collect(FakeServer.session("moved.test", 307, ["Location": "https://other.test/v1/chat/completions"], "", key: "k3"))
    #expect(r.lines.isEmpty); #expect(r.error != nil); #expect(FakeServer.request("other.test") == nil)
}

@Test func thinkingIsLeftOut() {
    var r = Reply()
    #expect(r.add("<think>I could click 4\nclick 5\n</think>\nclick 8\n") == ["click 8"])
    #expect(r.add("<think>x</think>look") == []); #expect(r.end() == ["look"])
    #expect(r.add("I think</think>\nlook\n") == ["look"])
}

@Test func serverAddressesAreChecked() throws {
    #expect(try ModelChoice(.local, address: "http://localhost:11434/v1").server().port == 11434)
    #expect(try ModelChoice(.api, address: "https://api.openai.com/v1").server().host == "api.openai.com")
    for bad in ["http://api.example.com/v1", "ftp://x.com", "https://me:pw@x.com/v1", "https://x.com/v1?key=1", "", "x.com"] {
        #expect(throws: BrainError.self) { try ModelChoice(.api, address: bad).server() }
    }
    #expect(throws: BrainError.self) { try ModelChoice(.local, address: "https://example.com/v1").server() }
    #expect(ModelChoice(.api, address: "https://a.com/v1").keyName != ModelChoice(.api, address: "https://b.com/v1").keyName)
}

/// A stand-in for the Codex program. No account and no network.
private func fakeCodex(_ mode: String) throws -> (path: String, folder: URL) {
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("codex-\(UUID().uuidString)")
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let path = folder.appendingPathComponent("codex").path
    let script = """
    #!/usr/bin/python3
    import sys, json, os
    mode, args = "\(mode)", sys.argv[1:]
    if args == ["--version"]: print("codex-cli 0.180.0" if mode == "newer" else "codex-cli 0.179.0"); sys.exit()
    if args[-2:] == ["features", "list"]:
        for f in (["shell_tool", "plugins", "brand_new_tool", "unified_exec"] if mode != "old" else ["other"]):
            # Codex 0.179 reports unified_exec as on even when it is switched off.
            stuck = (mode == "stuck" and f == "plugins") or (mode in ("unified", "shell", "newer") and f == "unified_exec") or (mode == "shell" and f == "shell_tool")
            print(f, "stable", "true" if f not in args or stuck else "false")
        sys.exit()
    if "mcp" in args: print(json.dumps([{"name": "notes"}] if mode != "odd" else [{"name": "a.b"}])); sys.exit()
    open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "args"), "w").write(json.dumps([args, sorted(os.environ)]))
    def send(**m): print(json.dumps(m), flush=True)
    def event(name, **p): send(method=name, params=dict(p, threadId="t1"))
    for line in sys.stdin:
        m = json.loads(line); i, name = m.get("id"), m.get("method")
        if name == "initialize": send(id=i, result={})
        elif name == "account/read": send(id=i, result={"account": {"type": "apiKey" if mode == "key" else "chatgpt"}})
        elif name == "thread/start":
            if mode == "slow": import time; time.sleep(0.5)
            send(id=i, result={"thread": {"id": "t1"}, "approvalPolicy": "never", "sandbox": {"type": "dangerFullAccess" if mode == "open" else "readOnly"}})
        elif name == "turn/start":
            open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "asked"), "w").close()
            send(id=i, result={"turn": {"id": "u1"}})
            if mode == "retry": event("error", willRetry=True, error={"message": "reconnecting"})
            if mode == "parts":
                for part in ["see", "see"]:
                    event("item/started", item={"type": "agentMessage"}); event("item/agentMessage/delta", delta=part)
                event("turn/completed", turn={"id": "u1", "status": "completed"}); continue
            event("item/agentMessage/delta", delta="click 8\\nlo")
            if mode == "tool": event("item/started", item={"type": "commandExecution"})
            event("item/agentMessage/delta", delta="ok")
            event("turn/completed", turn={"id": "u1", "status": "failed" if mode == "fail" else "completed", "error": {"message": "limit"}})
    """
    try script.write(toFile: path, atomically: true, encoding: .utf8)
    try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: path)
    return (path, folder)
}

private func ask(_ mode: String) async throws -> (lines: [String], error: String?, args: String) {
    let fake = try fakeCodex(mode)
    defer { try? FileManager.default.removeItem(at: fake.folder) }
    let s = CodexSession(model: "", effort: "low", folder: fake.folder, executable: fake.path)
    let r = await collect(s)
    s.stop()
    return (r.lines, r.error, (try? String(contentsOf: fake.folder.appendingPathComponent("args"), encoding: .utf8)) ?? "")
}

@Test func chatGPTRepliesBecomeSteps() async throws {
    let r = try await ask("good")
    #expect(r.lines == ["click 8", "look"]); #expect(r.error == nil)
    for part in ["\"--disable\", \"shell_tool\"", "\"--disable\", \"brand_new_tool\"", "mcp_servers.notes.enabled=false", "web_search="] { #expect(r.args.contains(part), "\(part)") }
    #expect(!r.args.contains("_API_KEY"))
    // unified_exec only runs commands for the shell tool, so with the shell tool off Codex still starts.
    // Two messages are two lines.
    #expect(try await ask("parts").lines == ["see", "see"])
    let u = try await ask("unified")
    #expect(u.lines == ["click 8", "look"]); #expect(u.error == nil)
}

@Test func chatGPTStopsWhenItShouldNotGoOn() async throws {
    for (mode, word) in [("tool", "tool"), ("fail", "limit")] {
        let r = try await ask(mode)
        #expect(r.lines == ["click 8"]); #expect(r.error?.contains(word) == true, "\(mode)")
    }
    for mode in ["old", "odd", "key", "stuck", "open", "shell", "newer"] {
        let r = try await ask(mode)
        #expect(r.lines.isEmpty); #expect(r.error != nil, "\(mode)")
    }
}

@Test func chatGPTWaitsForItsOwnRetry() async throws {
    let r = try await ask("retry")
    #expect(r.lines == ["click 8", "look"]); #expect(r.error == nil)
}

@Test func cancelledEarlyPlansUseNothing() async throws {
    let fake = try fakeCodex("slow")
    defer { try? FileManager.default.removeItem(at: fake.folder) }
    let s = CodexSession(model: "", effort: "low", folder: fake.folder, executable: fake.path)
    let started = fake.folder.appendingPathComponent("args").path, asked = fake.folder.appendingPathComponent("asked").path
    let plan = Task { await collect(s) }
    for _ in 0..<100 where !FileManager.default.fileExists(atPath: started) { try await Task.sleep(for: .milliseconds(50)) }
    #expect(FileManager.default.fileExists(atPath: started))
    try await Task.sleep(for: .milliseconds(200))
    plan.cancel()
    try await Task.sleep(for: .milliseconds(900))
    #expect(!FileManager.default.fileExists(atPath: asked))
    s.stop()
}

@Test func picturesGoToTheServerOnlyWhenTaken() async throws {
    let s = FakeServer.session("eyes.test", 200, [:], chunk("done", "stop") + "data: [DONE]\n\n")
    for try await _ in s.lines(for: "hi", picture: Glimpse(jpeg: Data([1, 2, 3]), width: 10, height: 10, area: .zero, whole: false)) {}
    let r = try #require(FakeServer.request("eyes.test")), stream = try #require(r.httpBodyStream)
    stream.open(); defer { stream.close() }
    var bytes = [UInt8](repeating: 0, count: 200_000); let n = stream.read(&bytes, maxLength: bytes.count)
    let body = String(decoding: bytes[0..<max(0, n)], as: UTF8.self).replacingOccurrences(of: "\\/", with: "/")
    #expect(body.contains("data:image/jpeg;base64,AQID"))
}

/// Uses the real Claude plan, so it runs only when asked: DIVE_LIVE=/path/to/picture.jpg swift test --filter liveClaudeSees
@Test(.enabled(if: ProcessInfo.processInfo.environment["DIVE_LIVE"] != nil)) func liveClaudeSees() async throws {
    let s = ClaudeSession(model: "claude-sonnet-5-5", quick: true, folder: FileManager.default.temporaryDirectory, apps: ["Notes", "Claude"])
    defer { s.stop() }
    _ = await collect(s, "App: none\nTargets:\n(none)\nRequest: reply done")
    try await liveSees(s, "claude", remembers: true)
}

/// The same requests for every AI: pick a window by place, click by name, ask for a picture only when allowed, point inside one.
private func liveSees(_ s: Brain, _ name: String, remembers: Bool) async throws {
    let jpeg = try Data(contentsOf: URL(fileURLWithPath: ProcessInfo.processInfo.environment["DIVE_LIVE"]!))
    func ask(_ request: String, _ windows: [Place]? = nil, _ pictures: Bool = true, _ g: Glimpse? = nil, _ did: [String] = []) async throws -> [String] {
        let t = Prompt.turn(app: "Canvas", targets: [Target(role: "window button", label: "close"), Target(role: "button", label: "Settings")], request: request, history: did,
                            windows: windows, screens: [CGRect(x: 0, y: 0, width: 1728, height: 1117)], pictures: pictures, picture: g)
        let began = ContinuousClock.now; var out: [String] = []
        for try await l in s.lines(for: t, picture: g) { out.append(l) }
        print("LIVE \(name) \(request) | pictures \(pictures) | \(out) | \(began.duration(to: .now))")
        return out
    }
    let places = [Place(app: "Claude", rect: CGRect(x: 0, y: 600, width: 900, height: 500), pid: 1), Place(app: "Canvas", rect: CGRect(x: 900, y: 600, width: 800, height: 500), pid: 3), Place(app: "Notes", rect: CGRect(x: 0, y: 40, width: 900, height: 540), pid: 2)]
    #expect(try await ask("close the app above Claude", places).first == "window 3", "\(name)")
    #expect(try await ask("click Settings").first?.hasPrefix("click 2") == true, "\(name)")
    #expect(try await ask("click the red box in the drawing").contains("see"), "\(name)")
    #expect(try await ask("click the red box in the drawing", nil, false).allSatisfy { !$0.hasPrefix("see") }, "\(name)")
    let g = Glimpse(jpeg: jpeg, width: 1280, height: 800, area: CGRect(x: 0, y: 0, width: 1280, height: 800), whole: false)
    let last = try await ask("click the red box in the drawing", nil, true, g)
    if case .point(let x, let y, _)? = last.first.flatMap(Step.parse) { #expect((900..<1060).contains(x) && (500..<560).contains(y), "\(name)") } else { Issue.record("\(name) no point: \(last)") }
    guard remembers else { return }
    // Within the request it still knows the picture. After forget() it does not.
    func recall() async throws -> String { try await ask("Say the exact x and y of the red box in the picture you got earlier in this conversation. If you never got a picture, say none.", nil, false).joined(separator: " ") }
    #expect(try await recall().contains("980"))
    s.forget()
    #expect(try await !recall().contains("980"))
}

/// Uses the real ChatGPT plan through Codex, so it runs only when asked: DIVE_LIVE_CHATGPT=1 swift test --filter liveChatGPTModels
@Test(.enabled(if: ProcessInfo.processInfo.environment["DIVE_LIVE_CHATGPT"] != nil)) func liveChatGPTModels() async throws {
    let models = try await CodexSession.models()
    print("LIVE ChatGPT models: \(models)")
    #expect(!models.isEmpty)
    for model in models {
        let s = CodexSession(model: model, effort: "medium", folder: FileManager.default.temporaryDirectory, apps: ["Notes"])
        defer { s.stop() }
        let t = Prompt.turn(app: "Notes", targets: [Target(role: "button", label: "New Note"), Target(role: "button", label: "Settings")], request: "click Settings", history: [],
                            windows: nil, screens: [CGRect(x: 0, y: 0, width: 1728, height: 1117)], pictures: false, picture: nil)
        let began = ContinuousClock.now; var out: [String] = []
        for try await l in s.lines(for: t, picture: nil) { out.append(l) }
        print("LIVE \(model) | \(out) | \(began.duration(to: .now))")
        #expect(out.first?.hasPrefix("click 2") == true)
    }
}

/// ChatGPT gets the same live requests as Claude, on every model the plan offers, quick and strong.
/// The engine sends the picture again each round, so ChatGPT needs no memory of it: DIVE_LIVE=/path/to/picture.jpg DIVE_LIVE_CHATGPT=1 swift test --filter liveChatGPTSees
@Test(.enabled(if: ProcessInfo.processInfo.environment["DIVE_LIVE"] != nil && ProcessInfo.processInfo.environment["DIVE_LIVE_CHATGPT"] != nil)) func liveChatGPTSees() async throws {
    for model in try await CodexSession.models() {
        for effort in ["medium", "high"] {
            let s = CodexSession(model: model, effort: effort, folder: FileManager.default.temporaryDirectory, apps: ["Notes", "Claude"])
            defer { s.stop() }
            try await liveSees(s, "\(model)/\(effort)", remembers: false)
        }
    }
}

/// A fake command that prints the given text, whatever it is asked.
private func fakeTool(_ printed: String) throws -> String {
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("dive-tool-\(UUID().uuidString)")
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let path = folder.appendingPathComponent("tool").path
    try "#!/bin/sh\ncat <<'END'\n\(printed)\nEND\nexit 1\n".write(toFile: path, atomically: true, encoding: .utf8)
    try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: path)
    return path
}

@Test func connectionsAreFound() async throws {
    #expect(Connections.claudeState(nil) == .missing)
    #expect(Connections.claudeState(try fakeTool("{\n  \"loggedIn\": true,\n  \"authMethod\": \"claude.ai\"\n}")) == .ready)
    #expect(Connections.claudeState(try fakeTool("{\"loggedIn\": false}")) == .signedOut)
    // An older Claude Code without auth status works as before.
    #expect(Connections.claudeState(try fakeTool("error: unknown command 'auth'")) == .ready)
    #expect(Connections.codexState(nil) == .missing)
    #expect(Connections.codexState(try fakeTool("Logged in using ChatGPT")) == .ready)
    #expect(Connections.codexState(try fakeTool("Logged in using an API key - sk-proj-***")) == .signedOut)
    #expect(Connections.codexState(try fakeTool("Not logged in")) == .signedOut)
    let none = await Connections.detect(claude: nil, codex: nil, servers: [])
    #expect(none.best == nil && none.state(.local) == .missing && none.state(.api) == nil)
    #expect(Connections(claude: .signedOut, chatgpt: .ready).best == ModelChoice(.chatgpt))
    #expect(Connections(claude: .ready, chatgpt: .ready).best == ModelChoice(.claude))
    #expect(Connections(claude: .missing, chatgpt: .signedOut, local: .init(address: "http://localhost:11434/v1", model: "qwen")).best == nil)
    #expect(Connections.setupScript(.claude)?.contains("claude auth login") == true)
    #expect(Connections.setupScript(.chatgpt)?.contains("codex login") == true)
    #expect(Connections.setupScript(.api) == nil)
}

@Test(.enabled(if: ProcessInfo.processInfo.environment["DIVE_LIVE"] != nil)) func liveConnectionsOnThisMac() async {
    let c = await Connections.detect()
    print("LIVE connections:", c.claude, c.chatgpt, c.local.map(\.address) ?? "no local server", "best:", c.best?.kind.rawValue ?? "none")
    #expect(c.best != nil)
}
