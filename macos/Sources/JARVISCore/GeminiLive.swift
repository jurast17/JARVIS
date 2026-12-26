import Foundation

/// Configuration for a Gemini Live Interactions API (v1beta) streaming session.
public struct LiveSessionConfig: Codable, Equatable, Sendable {
    public var model: String
    public var voice: String
    public var languageCode: String
    public var videoEnabled: Bool
    public var systemInstruction: String
    public var thinkingLevel: String?

    public init(model: String = GeminiLiveProtocol.live1Model,
                voice: String = GeminiLiveProtocol.defaultVoice,
                languageCode: String = "en-US",
                videoEnabled: Bool = true,
                systemInstruction: String = "You are J.A.R.V.I.S., a concise personal desktop assistant.",
                thinkingLevel: String? = nil) {
        self.model = model
        self.voice = voice
        self.languageCode = languageCode
        self.videoEnabled = videoEnabled
        self.systemInstruction = systemInstruction
        self.thinkingLevel = thinkingLevel
    }
}

/// Server-to-client events emitted by the Gemini Live Interactions WebSocket.
public enum LiveServerEvent: Equatable, Sendable {
    case connected
    case requiresReconnection
    case completed
    case statusUpdate(String)
    case audioChunk(Data)
    case transcript(id: String, source: String, text: String, isFinal: Bool)
    case interrupted
    case functionCall(callId: String, name: String, directive: String?)
    case error(code: String, message: String)
    case ignored(String)
}

/// Pure v1beta Gemini Live Interactions wire protocol helpers (zero external dependencies).
public enum GeminiLiveProtocol {
    public static let live1Model = "gemini-live-1"
    public static let duplex1Model = "gemini-live-duplex-1"
    public static let defaultVoice = "Fola"
    public static let presetVoices = ["Fola", "Kore", "Puck", "Charon", "Aoede"]
    public static let baseRestURL = URL(string: "https://generativelanguage.googleapis.com/v1beta/interactions")!
    public static let baseWsURL = URL(string: "wss://generativelanguage.googleapis.com/v1beta/interactions/live")!
    public static let actionToolName = "run_jarvis_action"

    /// Lowercase thinking level per Live Interactions spec; coerces "minimal" -> "medium" on Duplex 1.
    public static func normalizeThinkingLevel(model: String, level: String?) -> String {
        let isDuplex = model.lowercased() == duplex1Model
        let norm = (level ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let allowed: Set<String> = ["minimal", "low", "medium", "high"]
        guard allowed.contains(norm) else { return isDuplex ? "medium" : "low" }
        if isDuplex && norm == "minimal" { return "medium" }
        return norm
    }

    public static func buildCreateInteractionJSON(_ cfg: LiveSessionConfig) -> String {
        let voice = cfg.voice.trimmingCharacters(in: .whitespaces).isEmpty ? defaultVoice : cfg.voice.trimmingCharacters(in: .whitespaces)
        let lang = cfg.languageCode.trimmingCharacters(in: .whitespaces).isEmpty ? "en-US" : cfg.languageCode.trimmingCharacters(in: .whitespaces)
        let model = cfg.model.trimmingCharacters(in: .whitespaces).isEmpty ? live1Model : cfg.model.trimmingCharacters(in: .whitespaces)

        let body: [String: Any] = [
            "model": model,
            "store": false,
            "system_instruction": cfg.systemInstruction,
            "tools": [
                ["type": "google_search"],
                [
                    "type": "function",
                    "name": actionToolName,
                    "description": "Execute a desktop action, open an app, control macOS, or run a shortcut via J.A.R.V.I.S.",
                    "parameters": [
                        "type": "object",
                        "properties": [
                            "directive": [
                                "type": "string",
                                "description": "Concise natural-language command for J.A.R.V.I.S to execute on this Mac.",
                            ],
                        ],
                        "required": ["directive"],
                    ],
                ] as [String: Any],
            ],
            "generation_config": [
                "thinking_level": normalizeThinkingLevel(model: model, level: cfg.thinkingLevel),
                "speech_config": [
                    ["voice": voice, "language": lang],
                ],
            ] as [String: Any],
        ]
        guard let data = try? JSONSerialization.data(withJSONObject: body) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }

    public static func parseServerEvent(_ json: String) -> LiveServerEvent {
        guard let data = json.data(using: .utf8),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return .ignored("invalid_json")
        }
        let type = obj["event_type"] as? String ?? ""
        switch type {
        case "interaction.connected": return .connected
        case "interaction.requires_reconnection": return .requiresReconnection
        case "interaction.completed", "interaction.cancelled": return .completed
        case "interaction.status_update": return .statusUpdate(obj["status"] as? String ?? "")
        case "output.audio.append":
            guard let b64 = (obj["data"] as? String) ?? (obj["delta"] as? String),
                  let pcm = Data(base64Encoded: b64) else { return .ignored(type) }
            return .audioChunk(pcm)
        case "output.transcript.delta", "output.transcript.stop":
            let id = obj["transcript_id"] as? String ?? ""
            let src = obj["source"] as? String ?? "model"
            let text = (obj["text"] as? String) ?? (obj["delta"] as? String) ?? ""
            let isFinal = type == "output.transcript.stop"
                || (obj["transcription_type"] as? String)?.lowercased() == "final"
            return .transcript(id: id, source: src, text: text, isFinal: isFinal)
        case "output.interrupted": return .interrupted
        case "function_call":
            let callId = obj["call_id"] as? String ?? ""
            let name = obj["name"] as? String ?? ""
            var directive: String?
            if let args = obj["arguments"] as? [String: Any] {
                directive = args["directive"] as? String
            } else if let raw = obj["arguments"] as? String,
                      let d = raw.data(using: .utf8),
                      let parsed = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                directive = parsed["directive"] as? String
            }
            return .functionCall(callId: callId, name: name, directive: directive)
        case "error":
            if let err = obj["error"] as? [String: Any] {
                return .error(code: err["code"] as? String ?? "error", message: err["message"] as? String ?? "Live API error.")
            }
            return .error(code: obj["code"] as? String ?? "error", message: obj["message"] as? String ?? "Live API error.")
        default:
            return .ignored(type)
        }
    }
}

/// Monthly spend tracker for optional Gemini Live API sessions. Auto-resets every UTC calendar month.
public final class LiveBudgetStore: @unchecked Sendable {
    public struct Snapshot: Equatable, Sendable {
        public let month: String
        public let audioSeconds: Double
        public let videoSeconds: Double
        public let estimatedUSD: Double
    }

    private struct UsageData: Codable {
        var month: String
        var audioSeconds: Double
        var videoSeconds: Double
        var estimatedUsd: Double
    }

    private let lock = NSLock()
    private let url: URL
    private var data: UsageData

    private init(url: URL, data: UsageData) {
        self.url = url
        self.data = data
    }

    private static func monthKey(_ date: Date) -> String {
        let f = DateFormatter()
        f.calendar = Calendar(identifier: .gregorian)
        f.timeZone = TimeZone(secondsFromGMT: 0)
        f.dateFormat = "yyyy-MM"
        return f.string(from: date)
    }

    public static func estimatedCostPerMinute(model: String, video: Bool) -> Double {
        model.lowercased() == GeminiLiveProtocol.duplex1Model
            ? (video ? 0.105 : 0.090)
            : (video ? 0.038 : 0.023)
    }

    public static func load(url: URL, now: Date = Date()) -> LiveBudgetStore {
        let month = monthKey(now)
        if let raw = try? Data(contentsOf: url),
           let loaded = try? JSONDecoder().decode(UsageData.self, from: raw),
           loaded.month == month {
            return LiveBudgetStore(url: url, data: loaded)
        }
        return LiveBudgetStore(url: url, data: UsageData(month: month, audioSeconds: 0, videoSeconds: 0, estimatedUsd: 0))
    }

    public func snapshot(now: Date = Date()) -> Snapshot {
        lock.lock(); defer { lock.unlock() }
        ensureMonth(now)
        return Snapshot(month: data.month, audioSeconds: data.audioSeconds, videoSeconds: data.videoSeconds, estimatedUSD: data.estimatedUsd)
    }

    public func record(model: String, audioSeconds: Double, videoSeconds: Double, now: Date = Date()) {
        guard audioSeconds > 0 || videoSeconds > 0 else { return }
        lock.lock(); defer { lock.unlock() }
        ensureMonth(now)
        let a = max(0, audioSeconds)
        let v = max(0, videoSeconds)
        data.audioSeconds += a
        data.videoSeconds += v
        if model.lowercased() == GeminiLiveProtocol.duplex1Model {
            data.estimatedUsd += (a / 60.0) * 0.090 + (v / 60.0) * 0.015
        } else {
            data.estimatedUsd += (a / 60.0) * 0.023 + (v / 60.0) * 0.015
        }
        saveLocked()
    }

    public func canStart(capUSD: Double, now: Date = Date()) -> Bool {
        guard capUSD > 0 else { return false }
        return snapshot(now: now).estimatedUSD < capUSD
    }

    public func remainingUSD(capUSD: Double, now: Date = Date()) -> Double {
        max(0, capUSD - snapshot(now: now).estimatedUSD)
    }

    private func ensureMonth(_ now: Date) {
        let m = Self.monthKey(now)
        if data.month != m {
            data = UsageData(month: m, audioSeconds: 0, videoSeconds: 0, estimatedUsd: 0)
            saveLocked()
        }
    }

    private func saveLocked() {
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        if let raw = try? JSONEncoder().encode(data) {
            try? raw.write(to: url, options: .atomic)
        }
    }
}
