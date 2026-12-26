import Foundation

/// A warm `agy acp` process running on the owner's own Antigravity cloud login (zero API keys).
/// Speaks Agent Client Protocol (JSON-RPC 2.0 over stdio), supporting native multimodal JPEG vision,
/// dynamic model selection via `session/set_model`, and zero-respawn session rotation via `session/new`.
public final class AntigravitySession: Brain, @unchecked Sendable {
    public static let defaultFastModel = "gemini-4-hydrogen-low"
    public static let defaultStrongModel = "gemini-4-neon-medium"
    public static let installText = "Antigravity CLI (agy) is not installed. Install Antigravity CLI, run 'agy login' in Terminal, then try again."
    public static let signInText = "Install Antigravity CLI and run 'agy login' in Terminal."

    public static let fastModels: [(id: String, label: String)] = [
        ("gemini-4-hydrogen-low", "Gemini 4 Hydrogen (Low)"),
        ("gemini-4-hydrogen-medium", "Gemini 4 Hydrogen (Medium)"),
        ("gemini-helium-low", "Gemini Helium (Low)"),
        ("gemini-4-carbon-low", "Gemini 4 Carbon (Low)"),
    ]

    public static let strongModels: [(id: String, label: String)] = [
        ("gemini-4-neon-medium", "Gemini 4 Neon (Medium)"),
        ("gemini-4-neon-high", "Gemini 4 Neon (High)"),
        ("gemini-4-neon-xhigh", "Gemini 4 Neon (XHigh)"),
        ("gemini-4-carbon-high", "Gemini 4 Carbon (High)"),
        ("gemini-4-carbon-medium", "Gemini 4 Carbon (Medium)"),
        ("claude-opus-5-5-high", "Claude Opus 5.5 (High)"),
        ("claude-sonnet-5-5-high", "Claude Sonnet 5.5 (High)"),
    ]

    public static let droppedEnvVars: Set<String> = [
        "GEMINI_API_KEY",
        "GOOGLE_API_KEY",
        "GOOGLE_GENAI_USE_VERTEXAI",
        "GOOGLE_APPLICATION_CREDENTIALS",
        "VERTEX_PROJECT",
        "OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
    ]

    public let model: String
    private let quick: Bool
    private let folder: URL
    private let system: String
    private let executableOverride: String?
    private let queue = DispatchQueue(label: "jarvis.antigravity")

    private var process: Process?
    private var input: FileHandle?
    private var buffer = Data()
    private var nextId = 1
    private var sessionId: String?
    private var sentSystem = false
    private var pictured = false
    private var initialized = false
    private var activePromptId: Int?
    private var activeReply: AsyncThrowingStream<String, Error>.Continuation?
    private var activeFilter = Reply()
    private var waiting: [(String, Glimpse?, AsyncThrowingStream<String, Error>.Continuation)] = []
    private var pendingHandlers: [Int: ([String: Any]?, String?) -> Void] = [:]

    public init(model: String = defaultFastModel, quick: Bool = true, folder: URL, apps: [String] = [], executable: String? = nil) {
        let trimmed = model.trimmingCharacters(in: .whitespacesAndNewlines)
        self.model = trimmed.isEmpty ? (quick ? Self.defaultFastModel : Self.defaultStrongModel) : trimmed
        self.quick = quick
        self.folder = folder
        self.system = Prompt.instructions(apps: apps)
        self.executableOverride = executable
    }

    public static func candidates(home: String = FileManager.default.homeDirectoryForCurrentUser.path,
                                  pathVar: String? = ProcessInfo.processInfo.environment["PATH"]) -> [String] {
        var list = [
            "\(home)/.local/bin/agy",
            "\(home)/.antigravity/bin/agy",
            "/opt/homebrew/bin/agy",
            "/usr/local/bin/agy",
            "/Applications/Antigravity.app/Contents/Resources/bin/agy",
            "\(home)/.npm-global/bin/agy",
        ]
        if let pathVar {
            for raw in pathVar.split(separator: ":") {
                let dir = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                if !dir.isEmpty { list.append("\(dir)/agy") }
            }
        }
        var seen = Set<String>()
        return list.filter { seen.insert($0).inserted }
    }

    public static func executable() -> String? {
        if let env = ProcessInfo.processInfo.environment["JARVIS_AGY"]?.trimmingCharacters(in: .whitespacesAndNewlines),
           !env.isEmpty, FileManager.default.isExecutableFile(atPath: env) {
            return env
        }
        return candidates().first { FileManager.default.isExecutableFile(atPath: $0) }
    }

    public static func environment(_ path: String, base: [String: String] = ProcessInfo.processInfo.environment) -> [String: String] {
        var env = base.filter { !droppedEnvVars.contains($0.key.uppercased()) }
        let dir = (path as NSString).deletingLastPathComponent
        let realDir = URL(fileURLWithPath: path).resolvingSymlinksInPath().deletingLastPathComponent().path
        let existingPath = env["PATH"] ?? "/usr/bin:/bin"
        env["PATH"] = "\(dir):\(realDir):/opt/homebrew/bin:/usr/local/bin:\(existingPath)"
        return env
    }

    public func warm() {
        queue.async {
            try? self.ensureProcess()
        }
    }

    public func stop() {
        queue.async { self.teardown(CancellationError()) }
    }

    public func forget() {
        queue.async {
            guard self.pictured else { return }
            self.pictured = false
            self.sentSystem = false
            if self.activeReply == nil, self.initialized {
                self.sessionId = nil
                self.openNewSession { _ in }
            }
        }
    }

    public func lines(for turn: String, picture: Glimpse?) -> AsyncThrowingStream<String, Error> {
        AsyncThrowingStream { out in
            queue.async {
                self.waiting.append((turn, picture, out))
                self.drainQueue()
            }
        }
    }

    private func drainQueue() {
        guard activeReply == nil, !waiting.isEmpty else { return }
        let (turn, picture, out) = waiting.removeFirst()
        do {
            try ensureProcess()
        } catch {
            out.finish(throwing: error)
            drainQueue()
            return
        }
        guard initialized else {
            waiting.insert((turn, picture, out), at: 0)
            return
        }
        if let sid = sessionId {
            sendPrompt(sessionId: sid, turn: turn, picture: picture, out: out)
        } else {
            waiting.insert((turn, picture, out), at: 0)
            openNewSession { [weak self] ok in
                guard let self else { return }
                if ok { self.drainQueue() }
                else { self.teardown(BrainError(Self.signInText)) }
            }
        }
    }

    private func ensureProcess() throws {
        if process?.isRunning == true { return }
        guard let exe = executableOverride ?? Self.executable() else {
            throw BrainError(Self.installText)
        }
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let p = Process()
        let inPipe = Pipe(), outPipe = Pipe(), errPipe = Pipe()
        p.executableURL = URL(fileURLWithPath: exe)
        p.arguments = ["acp", "--include-default-customizations=false"]
        p.currentDirectoryURL = folder
        p.environment = Self.environment(exe)
        p.standardInput = inPipe
        p.standardOutput = outPipe
        p.standardError = errPipe

        outPipe.fileHandleForReading.readabilityHandler = { [weak self] h in
            let data = h.availableData
            if data.isEmpty {
                self?.queue.async { self?.teardown(BrainError("Antigravity stopped. Try again.")) }
                return
            }
            self?.queue.async { self?.consume(data) }
        }
        errPipe.fileHandleForReading.readabilityHandler = { _ in }
        p.terminationHandler = { [weak self] _ in
            self?.queue.async { self?.teardown(BrainError("Antigravity stopped. Try again.")) }
        }
        try p.run()
        process = p
        input = inPipe.fileHandleForWriting
        buffer.removeAll()
        initialized = false
        sessionId = nil
        sentSystem = false

        sendRequest("initialize", [
            "protocolVersion": 1,
            "clientCapabilities": [String: Any](),
            "clientInfo": ["name": "JARVIS", "version": "2.0.0"],
        ]) { [weak self] _, error in
            guard let self else { return }
            if let error {
                self.teardown(BrainError(error))
                return
            }
            self.initialized = true
            self.openNewSession { ok in
                if ok { self.drainQueue() }
                else { self.teardown(BrainError(Self.signInText)) }
            }
        }
    }

    private func openNewSession(done: @escaping (Bool) -> Void) {
        sendRequest("session/new", [
            "cwd": folder.path,
            "mcpServers": [[String: Any]](),
        ]) { [weak self] result, error in
            guard let self else { done(false); return }
            if error != nil { done(false); return }
            guard let sid = result?["sessionId"] as? String, !sid.isEmpty else { done(false); return }
            self.sessionId = sid
            self.sentSystem = false
            self.sendRequest("session/set_model", [
                "sessionId": sid,
                "modelId": self.model,
            ]) { _, _ in
                done(true)
            }
        }
    }

    private func sendPrompt(sessionId: String, turn: String, picture: Glimpse?, out: AsyncThrowingStream<String, Error>.Continuation) {
        activeReply = out
        activeFilter = Reply()
        var blocks: [[String: Any]] = []
        if let pic = picture {
            pictured = true
            blocks.append([
                "type": "image",
                "mimeType": "image/jpeg",
                "data": pic.base64,
            ])
        }
        let text = sentSystem ? turn : "\(system)\n\n\(turn)"
        sentSystem = true
        blocks.append(["type": "text", "text": text])

        let reqId = sendRequest("session/prompt", [
            "sessionId": sessionId,
            "prompt": blocks,
        ]) { [weak self] _, error in
            guard let self else { return }
            if let error {
                let msg = error.lowercased().contains("login") || error.lowercased().contains("auth")
                    ? Self.signInText : error
                self.activeReply?.finish(throwing: BrainError(msg))
            } else {
                for line in self.activeFilter.end() { self.activeReply?.yield(line) }
                self.activeReply?.finish()
            }
            self.activeReply = nil
            self.activePromptId = nil
            self.drainQueue()
        }
        activePromptId = reqId
    }

    @discardableResult
    private func sendRequest(_ method: String, _ params: [String: Any], completion: @escaping ([String: Any]?, String?) -> Void) -> Int {
        let id = nextId
        nextId += 1
        pendingHandlers[id] = completion
        writeJSON(["jsonrpc": "2.0", "id": id, "method": method, "params": params])
        return id
    }

    private func writeJSON(_ obj: [String: Any]) {
        guard let input, let data = try? JSONSerialization.data(withJSONObject: obj) else { return }
        var line = data
        line.append(10)
        try? input.write(contentsOf: line)
    }

    private func consume(_ chunk: Data) {
        buffer.append(chunk)
        while let nl = buffer.firstIndex(of: 10) {
            let lineData = buffer[..<nl]
            buffer = buffer[buffer.index(after: nl)...]
            guard !lineData.isEmpty,
                  let obj = try? JSONSerialization.jsonObject(with: lineData) as? [String: Any] else { continue }
            handleMessage(obj)
        }
    }

    private func handleMessage(_ msg: [String: Any]) {
        // Reject any tool/permission request immediately so brain stays strictly read-only.
        if let method = msg["method"] as? String, let reqId = msg["id"] {
            _ = method
            writeJSON([
                "jsonrpc": "2.0",
                "id": reqId,
                "error": ["code": -32601, "message": "Tool execution is disabled in jarvis-brain."],
            ])
            return
        }

        if let id = msg["id"] as? Int, let handler = pendingHandlers.removeValue(forKey: id) {
            if let err = msg["error"] as? [String: Any] {
                handler(nil, (err["message"] as? String) ?? "Antigravity error.")
            } else {
                handler(msg["result"] as? [String: Any], nil)
            }
            return
        }

        if let method = msg["method"] as? String, method == "session/update",
           let params = msg["params"] as? [String: Any],
           let update = params["update"] as? [String: Any],
           let kind = update["sessionUpdate"] as? String,
           kind == "agent_message_chunk",
           let content = update["content"] as? [String: Any],
           let text = content["text"] as? String {
            for line in activeFilter.add(text) {
                activeReply?.yield(line)
            }
        }
    }

    private func teardown(_ error: Error?) {
        let old = process
        process = nil
        input = nil
        initialized = false
        sessionId = nil
        sentSystem = false
        if let p = old, p.isRunning { p.terminate() }

        let handlers = pendingHandlers
        pendingHandlers.removeAll()
        for (_, h) in handlers { h(nil, error?.localizedDescription ?? "Antigravity stopped.") }

        if let reply = activeReply {
            activeReply = nil
            activePromptId = nil
            reply.finish(throwing: error ?? CancellationError())
        }
        let queued = waiting
        waiting.removeAll()
        for (_, _, out) in queued { out.finish(throwing: error ?? CancellationError()) }
    }
}
