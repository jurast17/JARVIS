import Foundation

/// Which AIs this Mac can use now. Found without asking the owner and without using any plan.
public struct Connections: Equatable, Sendable {
    public enum State: Equatable, Sendable { case ready, signedOut, missing }
    public var antigravity: State
    public var claude: State
    public var chatgpt: State
    /// A model server on this Mac that answers, with the address and its first model.
    public var local: Found?
    public struct Found: Equatable, Sendable { public var address: String, model: String }

    public init(antigravity: State = .missing, claude: State, chatgpt: State, local: Found? = nil) {
        self.antigravity = antigravity
        self.claude = claude
        self.chatgpt = chatgpt
        self.local = local
    }

    public func state(_ kind: ModelChoice.Kind) -> State? {
        switch kind {
        case .antigravity: antigravity
        case .claude: claude
        case .chatgpt: chatgpt
        case .local: local == nil ? .missing : .ready
        case .api: nil
        }
    }

    /// First run: Antigravity (zero API keys) wins first, then Claude, then ChatGPT.
    public var best: ModelChoice? {
        if antigravity == .ready { return ModelChoice(.antigravity, model: AntigravitySession.defaultFastModel, strong: AntigravitySession.defaultStrongModel) }
        if claude == .ready { return ModelChoice(.claude) }
        if chatgpt == .ready { return ModelChoice(.chatgpt) }
        return nil
    }

    public static func detect(antigravity: String? = AntigravitySession.executable(),
                              claude: String? = ClaudeSession.executable(),
                              codex: String? = CodexSession.executable(),
                              servers: [String] = ModelChoice.presets.filter { $0.kind == .local }.map(\.address)) async -> Connections {
        async let a = Task.detached { antigravityState(antigravity) }.value
        async let c = Task.detached { claudeState(claude) }.value
        async let g = Task.detached { codexState(codex) }.value
        var local: Found?
        for address in servers {
            guard let url = URL(string: address), let first = try? await ServerSession.models(url, key: nil, timeout: 1).first else { continue }
            local = Found(address: address, model: first); break
        }
        return await Connections(antigravity: a, claude: c, chatgpt: g, local: local)
    }

    static func antigravityState(_ path: String?) -> State {
        guard let path else { return .missing }
        let out = output(path, ["auth", "status"]).lowercased()
        if out.contains("not logged") || out.contains("signed out") || out.contains("\"loggedin\":false") || out.contains("\"loggedin\": false") {
            return .signedOut
        }
        return .ready
    }

    /// `claude auth status` prints JSON with loggedIn. An older Claude Code without it counts as ready, as before.
    static func claudeState(_ path: String?) -> State {
        guard let path else { return .missing }
        let out = output(path, ["auth", "status"])
        if out.contains("\"loggedIn\": true") || out.contains("\"loggedIn\":true") { return .ready }
        return out.contains("loggedIn") ? .signedOut : .ready
    }

    /// Only a ChatGPT login counts. Codex signed in with an API key is not a ChatGPT plan.
    static func codexState(_ path: String?) -> State {
        guard let path else { return .missing }
        return output(path, ["login", "status"]).contains("ChatGPT") ? .ready : .signedOut
    }

    /// What a short command printed, whatever its exit code. It is stopped after 10 seconds.
    static func output(_ path: String, _ arguments: [String]) -> String {
        let p = Process(), out = Pipe()
        p.executableURL = URL(fileURLWithPath: path); p.arguments = arguments
        p.environment = ClaudeSession.environment(path).filter { !$0.key.hasSuffix("API_KEY") }
        p.currentDirectoryURL = FileManager.default.homeDirectoryForCurrentUser
        p.standardInput = FileHandle.nullDevice; p.standardOutput = out; p.standardError = out
        do { try p.run() } catch { return "" }
        DispatchQueue.global().asyncAfter(deadline: .now() + 10) { if p.isRunning { p.terminate() } }
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        return String(decoding: data, as: UTF8.self)
    }

    /// A Terminal script that installs the tool when it is missing, then signs in. The owner sees every command.
    public static func setupScript(_ kind: ModelChoice.Kind) -> String? {
        switch kind {
        case .antigravity:
            return """
            #!/bin/zsh
            echo "J.A.R.V.I.S: setting up Antigravity CLI"
            export PATH="$HOME/.local/bin:$HOME/.antigravity/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"
            if ! command -v agy >/dev/null; then
              echo "Antigravity CLI not found. Opening https://antigravity.google/ ..."
              open "https://antigravity.google/"
              exit 0
            fi
            agy login
            echo; echo "Done. Go back to J.A.R.V.I.S. You can close this window."
            """
        case .claude:
            return """
            #!/bin/zsh
            echo "OsmoDive: setting up Claude Code"
            export PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"
            command -v claude >/dev/null || curl -fsSL https://claude.ai/install.sh | bash
            export PATH="$HOME/.local/bin:$PATH"
            claude auth login
            echo; echo "Done. Go back to OsmoDive. You can close this window."
            """
        case .chatgpt:
            return """
            #!/bin/zsh
            echo "OsmoDive: setting up Codex for your ChatGPT plan"
            export PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"
            if ! command -v codex >/dev/null; then
              if command -v brew >/dev/null; then brew install codex
              elif command -v npm >/dev/null; then npm install -g @openai/codex
              else echo "Install Homebrew from https://brew.sh first, then press Set up again."; exit 1; fi
            fi
            codex login
            echo; echo "Done. Go back to OsmoDive. You can close this window."
            """
        case .local, .api: return nil
        }
    }
}
