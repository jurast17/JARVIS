import Foundation

/// One persistent fact remembered across restarts.
public struct MemoryFact: Codable, Equatable, Identifiable, Sendable {
    public let id: String
    public let text: String
    public let addedAt: Date

    public init(id: String = UUID().uuidString, text: String, addedAt: Date = Date()) {
        self.id = id
        self.text = text
        self.addedAt = addedAt
    }
}

/// Persistent facts and custom user instructions stored locally in Application Support/JARVIS.
public final class MemoryStore: @unchecked Sendable {
    public static let maxFacts = 60
    public static let maxInstructionChars = 2000

    private let lock = NSLock()
    private let factsURL: URL
    private let instructionsURL: URL
    private var storedFacts: [MemoryFact]
    private var storedInstructions: String

    private init(folder: URL, facts: [MemoryFact], instructions: String) {
        factsURL = folder.appendingPathComponent("memory.json")
        instructionsURL = folder.appendingPathComponent("instructions.txt")
        storedFacts = facts
        storedInstructions = instructions
    }

    public static func load(folder: URL) -> MemoryStore {
        let fURL = folder.appendingPathComponent("memory.json")
        let iURL = folder.appendingPathComponent("instructions.txt")
        let facts = (try? Data(contentsOf: fURL))
            .flatMap { try? JSONDecoder().decode([MemoryFact].self, from: $0) } ?? []
        let instr = (try? String(contentsOf: iURL, encoding: .utf8)) ?? ""
        return MemoryStore(folder: folder, facts: Array(facts.suffix(maxFacts)), instructions: String(instr.prefix(maxInstructionChars)))
    }

    public var facts: [MemoryFact] {
        lock.lock(); defer { lock.unlock() }
        return storedFacts
    }

    public var customInstructions: String {
        lock.lock(); defer { lock.unlock() }
        return storedInstructions
    }

    public func addFact(_ text: String) {
        let clean = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty else { return }
        lock.lock(); defer { lock.unlock() }
        storedFacts.removeAll { $0.text.caseInsensitiveCompare(clean) == .orderedSame }
        storedFacts.append(MemoryFact(text: String(clean.prefix(240))))
        if storedFacts.count > Self.maxFacts {
            storedFacts = Array(storedFacts.suffix(Self.maxFacts))
        }
        saveFactsLocked()
    }

    @discardableResult
    public func removeMatching(_ query: String) -> Int {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !q.isEmpty else { return 0 }
        lock.lock(); defer { lock.unlock() }
        let before = storedFacts.count
        storedFacts.removeAll { $0.text.lowercased().contains(q) }
        let removed = before - storedFacts.count
        if removed > 0 { saveFactsLocked() }
        return removed
    }

    public func saveCustomInstructions(_ text: String) {
        let clean = String(text.trimmingCharacters(in: .whitespacesAndNewlines).prefix(Self.maxInstructionChars))
        lock.lock(); defer { lock.unlock() }
        storedInstructions = clean
        try? FileManager.default.createDirectory(at: instructionsURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? clean.write(to: instructionsURL, atomically: true, encoding: .utf8)
    }

    public func clear() {
        lock.lock(); defer { lock.unlock() }
        storedFacts.removeAll()
        saveFactsLocked()
    }

    public func promptBlock() -> String? {
        lock.lock(); defer { lock.unlock() }
        var lines: [String] = []
        if !storedInstructions.isEmpty {
            lines.append("Owner instructions:\n\(storedInstructions)")
        }
        if !storedFacts.isEmpty {
            lines.append("Remembered facts:\n" + storedFacts.map { "- \($0.text)" }.joined(separator: "\n"))
        }
        return lines.isEmpty ? nil : lines.joined(separator: "\n\n")
    }

    private func saveFactsLocked() {
        try? FileManager.default.createDirectory(at: factsURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        if let raw = try? JSONEncoder().encode(storedFacts) {
            try? raw.write(to: factsURL, options: .atomic)
        }
    }
}
