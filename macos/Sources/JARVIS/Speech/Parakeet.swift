import AVFoundation
import Foundation

/// NVIDIA Parakeet v2, kept warm in a local helper process. It decides the final
/// text of a request. Any failure returns nil and Apple's result is used instead.
@MainActor final class Parakeet {
    private static let home = FileManager.default.homeDirectoryForCurrentUser.path
    /// Made by Support/setup-speech, which the app runs from its window.
    private static let python = home + "/Library/Application Support/JARVIS/speech/bin/python"
    private static let snapshots = home + "/.cache/huggingface/hub/models--mlx-community--parakeet-tdt-0.6b-v2/snapshots"
    static let longest = 45.0   // seconds of audio
    private static var model: String? {
        let found = (try? FileManager.default.contentsOfDirectory(atPath: snapshots)) ?? []
        return found.first { $0 == "8ae155301e23d820d82aa60d24817c900e69e487" } ?? found.first { !$0.hasPrefix(".") }
    }
    static var installed: Bool { FileManager.default.isExecutableFile(atPath: python) && model != nil }

    private(set) var ready = false
    private let script: String?
    private var process: Process?
    private var pipe: FileHandle?
    private var starts = 0
    private var launched = Date()
    private var number: UInt32 = 0
    private var waiting: (id: UInt32, reply: CheckedContinuation<String?, Never>)?
    private var resampler = Mono16()
    private var samples: [Float] = []
    private var usable = false
    private let writer = DispatchQueue(label: "dive.parakeet")

    init(script: String? = Bundle.main.path(forResource: "parakeet", ofType: "py")) { self.script = script; launch() }

    private func launch() {
        guard process == nil, starts < 3, let script, FileManager.default.isExecutableFile(atPath: Self.python),
              let model = Self.model else { return }
        starts += 1
        let p = Process(), stdin = Pipe(), stdout = Pipe()
        p.executableURL = URL(fileURLWithPath: Self.python)
        p.arguments = ["-I", script, Self.snapshots + "/" + model]
        p.environment = ["HOME": Self.home, "PATH": "/opt/homebrew/bin:/usr/bin:/bin", "HF_HUB_OFFLINE": "1"]
        p.standardInput = stdin; p.standardOutput = stdout; p.standardError = FileHandle.nullDevice
        _ = fcntl(stdin.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        let lines = Lines()
        stdout.fileHandleForReading.readabilityHandler = { [weak self, weak p] handle in
            let data = handle.availableData
            let rows = lines.add(data)
            if data.isEmpty { handle.readabilityHandler = nil }
            let ended = data.isEmpty
            DispatchQueue.main.async { MainActor.assumeIsolated {
                guard let self, let p, p === self.process else { return }
                rows.forEach(self.read)
                if ended { self.ended() }
            } }
        }
        do { try p.run() } catch { return }
        launched = Date()
        process = p; pipe = stdin.fileHandleForWriting
    }

    /// After a fresh install: start the helper without reopening the app.
    func restart() { guard process == nil else { return }; starts = 0; launch() }

    private func read(_ row: [String: Any]) {
        if row["ready"] != nil { ready = true; Usage.speech("parakeet", loadMs: Date().timeIntervalSince(launched) * 1000); return }
        guard let id = row["id"] as? Int, let waiting, Int(waiting.id) == id else { return }
        self.waiting = nil
        waiting.reply.resume(returning: row["text"] as? String)
    }

    private func ended() {
        process = nil; pipe = nil; ready = false
        giveUp()
        DispatchQueue.main.asyncAfter(deadline: .now() + 2) { [weak self] in MainActor.assumeIsolated { self?.launch() } }
    }

    private func send(_ audio: [Float]) -> UInt32? {
        guard ready, let pipe else { return nil }
        number &+= 1
        var data = Data()
        withUnsafeBytes(of: number.littleEndian) { data.append(contentsOf: $0) }
        withUnsafeBytes(of: UInt32(audio.count).littleEndian) { data.append(contentsOf: $0) }
        audio.withUnsafeBytes { data.append(contentsOf: $0) }
        writer.async { try? pipe.write(contentsOf: data) }
        return number
    }

    /// Key down. One second of silence wakes the GPU while the owner is still talking.
    func begin() {
        giveUp()
        samples.removeAll(keepingCapacity: true); resampler = Mono16()
        usable = ready
        wake()
    }

    /// The GPU sleeps between requests, and a cold first read can take over a second.
    func wake() { _ = send([Float](repeating: 0, count: 16000)) }

    func append(_ buffer: AVAudioPCMBuffer) {
        guard usable else { return }
        guard Double(samples.count) < Self.longest * 16000, let more = resampler.convert(buffer) else { usable = false; return }
        samples += more
    }

    /// The words so far, while the owner is still talking. The final read does not wait for this one.
    func peek() async -> String? {
        guard usable, samples.count > 8000, samples.count < 15 * 16000, waiting == nil else { return nil }
        return await hear(samples)
    }

    /// Key up. Nil means Parakeet was not ready, failed or was too slow.
    func finish() async -> String? {
        guard usable else { return nil }
        usable = false
        defer { samples.removeAll(keepingCapacity: true) }
        return await hear(samples)
    }

    /// Nil means Parakeet was not ready, failed or was too slow.
    func hear(_ samples: [Float]) async -> String? {
        guard samples.count > 3200 else { return nil }
        giveUp()
        let limit = min(2200, 1200 + samples.count / 80)   // 0.2 s more for each second of speech
        guard let id = send(samples + [Float](repeating: 0, count: 4800)) else { return nil }
        return await withCheckedContinuation { reply in
            waiting = (id, reply)
            DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(limit)) { [weak self] in
                MainActor.assumeIsolated { if self?.waiting?.id == id { self?.giveUp() } }
            }
        }
    }

    func giveUp() { let w = waiting; waiting = nil; w?.reply.resume(returning: nil) }

    func stop() {
        giveUp()
        let old = process
        process = nil; pipe = nil; ready = false; starts = 99
        if old?.isRunning == true { old?.terminate() }
    }
}

/// Splits the helper's output into JSON lines. Used by one read handler only.
private final class Lines: @unchecked Sendable {
    private var buffer = Data()
    func add(_ data: Data) -> [[String: Any]] {
        buffer.append(data)
        var rows: [[String: Any]] = []
        while let end = buffer.firstIndex(of: 10) {
            if let row = try? JSONSerialization.jsonObject(with: Data(buffer[buffer.startIndex..<end])) as? [String: Any] { rows.append(row) }
            buffer = Data(buffer[buffer.index(after: end)...])
        }
        return rows
    }
}
