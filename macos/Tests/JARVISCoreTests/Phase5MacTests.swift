import Foundation
import Testing
@testable import JARVISCore

@Test func antigravityCandidatesAndDroppedEnvVars() {
    let list = AntigravitySession.candidates(home: "/Users/demo", pathVar: "/custom/bin:/usr/bin")
    #expect(list.contains("/Users/demo/.local/bin/agy"))
    #expect(list.contains("/opt/homebrew/bin/agy"))
    #expect(list.contains("/custom/bin/agy"))
    #expect(AntigravitySession.droppedEnvVars.contains("GEMINI_API_KEY"))
    #expect(AntigravitySession.droppedEnvVars.contains("OPENAI_API_KEY"))
    #expect(AntigravitySession.droppedEnvVars.contains("ANTHROPIC_API_KEY"))

    let env = AntigravitySession.environment("/opt/homebrew/bin/agy", base: [
        "GEMINI_API_KEY": "secret",
        "OPENAI_API_KEY": "secret2",
        "HOME": "/Users/demo",
    ])
    #expect(env["GEMINI_API_KEY"] == nil)
    #expect(env["OPENAI_API_KEY"] == nil)
    #expect(env["HOME"] == "/Users/demo")
    #expect(env["PATH"]?.contains("/opt/homebrew/bin") == true)
}

@Test func antigravityModelChoiceRoundTripAndBrains() throws {
    let choice = ModelChoice(.antigravity, model: "gemini-4-hydrogen-low", strong: "gemini-4-neon-medium")
    let data = try JSONEncoder().encode(choice)
    let decoded = try JSONDecoder().decode(ModelChoice.self, from: data)
    #expect(decoded == choice)
    #expect(decoded.earlyPlans == 3)

    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("jarvis-mac-agy-\(UUID().uuidString)")
    defer { try? FileManager.default.removeItem(at: folder) }
    let brains = try choice.brains(folder: folder, apps: ["Finder"], key: nil)
    #expect(brains.fast is AntigravitySession)
    #expect(brains.strong is AntigravitySession)
    #expect(brains.fast === brains.spare)
}

@Test func openTalkJarvisWakeWordsEnAndUa() {
    #expect(OpenTalk.calls("Hey Jarvis"))
    #expect(OpenTalk.calls("Jarvis."))
    #expect(OpenTalk.calls("Привіт Джарвіс"))
    #expect(OpenTalk.direct("Hey Jarvis, open Safari") == "open Safari")
    #expect(OpenTalk.direct("Джарвіс, відкрий Сафарі") == "відкрий Сафарі")
    #expect(OpenTalk.kind("стоп") == .stop)
    #expect(OpenTalk.kind("jarvis stop listening") == .off)
}

@Test func geminiLiveV1BetaPayloadAndWireParsing() throws {
    let cfg = LiveSessionConfig(model: GeminiLiveProtocol.live1Model, voice: "Fola", languageCode: "uk-UA", videoEnabled: true, systemInstruction: "Hi", thinkingLevel: "LOW")
    let json = GeminiLiveProtocol.buildCreateInteractionJSON(cfg)
    let obj = try #require(try JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any])
    #expect(obj["store"] as? Bool == false)
    let gen = try #require(obj["generation_config"] as? [String: Any])
    #expect(gen["thinking_level"] as? String == "low")
    let speech = try #require(gen["speech_config"] as? [[String: Any]])
    #expect(speech.count == 1)
    #expect(speech[0]["voice"] as? String == "Fola")
    #expect(speech[0]["language"] as? String == "uk-UA")

    #expect(GeminiLiveProtocol.normalizeThinkingLevel(model: GeminiLiveProtocol.duplex1Model, level: "minimal") == "medium")

    #expect(GeminiLiveProtocol.parseServerEvent(#"{"event_type":"interaction.connected"}"#) == .connected)
    #expect(GeminiLiveProtocol.parseServerEvent(#"{"event_type":"output.interrupted"}"#) == .interrupted)
    #expect(GeminiLiveProtocol.parseServerEvent(#"{"event_type":"output.audio.append","data":"AQIDBA=="}"#) == .audioChunk(Data([1, 2, 3, 4])))
    #expect(GeminiLiveProtocol.parseServerEvent(#"{"event_type":"function_call","call_id":"c1","name":"run_jarvis_action","arguments":{"directive":"open notes"}}"#) == .functionCall(callId: "c1", name: "run_jarvis_action", directive: "open notes"))
}

@Test func liveBudgetStoreTracksCapAndMonthlyReset() {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent("jarvis-mac-budget-\(UUID().uuidString)")
    defer { try? FileManager.default.removeItem(at: dir) }
    let url = dir.appendingPathComponent("live-usage.json")
    var cal = Calendar(identifier: .gregorian)
    cal.timeZone = TimeZone(secondsFromGMT: 0)!
    let dec = cal.date(from: DateComponents(year: 2026, month: 12, day: 26, hour: 12))!
    let jan = cal.date(from: DateComponents(year: 2027, month: 1, day: 1, hour: 1))!

    let store = LiveBudgetStore.load(url: url, now: dec)
    #expect(store.canStart(capUSD: 0.20, now: dec))
    store.record(model: GeminiLiveProtocol.duplex1Model, audioSeconds: 60, videoSeconds: 60, now: dec)
    #expect(abs(store.snapshot(now: dec).estimatedUSD - 0.105) < 0.001)
    store.record(model: GeminiLiveProtocol.duplex1Model, audioSeconds: 60, videoSeconds: 60, now: dec)
    #expect(!store.canStart(capUSD: 0.20, now: dec))
    #expect(store.canStart(capUSD: 0.20, now: jan))
    #expect(store.snapshot(now: jan).estimatedUSD == 0)
}

@Test func memoryStorePersistsFactsAndInstructions() {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent("jarvis-mac-mem-\(UUID().uuidString)")
    defer { try? FileManager.default.removeItem(at: dir) }
    let store = MemoryStore.load(folder: dir)
    store.addFact("Prefer Safari for reading")
    store.saveCustomInstructions("Keep answers concise.")

    let reloaded = MemoryStore.load(folder: dir)
    #expect(reloaded.facts.count == 1)
    #expect(reloaded.customInstructions == "Keep answers concise.")
    #expect(reloaded.promptBlock()?.contains("Safari") == true)
    #expect(reloaded.removeMatching("safari") == 1)
    #expect(reloaded.facts.isEmpty)
}
