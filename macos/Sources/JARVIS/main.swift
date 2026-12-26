import AVFoundation
import AppKit
import Combine
import Speech
import JARVISCore
import SwiftUI

struct Pill: View {
    @ObservedObject var engine: Engine
    private let cyan = Color(red: 0, green: 0.90, blue: 1.0)
    var body: some View {
        HStack(spacing: 10) {
            Circle()
                .fill(engine.question != nil ? Color.orange : engine.listening || engine.handsFree ? Color.red : cyan)
                .frame(width: 8, height: 8)
                .shadow(color: cyan.opacity(0.8), radius: 5)
            Text("J.A.R.V.I.S")
                .font(.system(size: 11, weight: .bold, design: .monospaced))
                .foregroundStyle(cyan)
            VStack(alignment: .leading, spacing: 4) {
                Text(engine.status).lineLimit(engine.question == nil ? 2 : nil).fixedSize(horizontal: false, vertical: true)
                ForEach(engine.rows) { row in
                    Text(row.text).font(.system(size: 12)).foregroundStyle(.secondary).lineLimit(1)
                }
            }.frame(maxWidth: 420, alignment: .leading)
            if engine.question != nil {
                Button("No") { engine.reply(false) }
                Button("Yes") { engine.reply(true) }.buttonStyle(.borderedProminent)
            }
        }
        .font(.system(size: 13, weight: .medium))
        .padding(.horizontal, 16).padding(.vertical, 11)
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 16))
        .overlay(
            RoundedRectangle(cornerRadius: 16)
                .strokeBorder(cyan.opacity(0.55), lineWidth: 1)
        )
        .environment(\.colorScheme, .dark)
        .fixedSize()
    }
}

/// Offers Parakeet speech on Apple silicon until it is installed. Apple's speech recognition keeps working meanwhile.
struct SpeechSetupView: View {
    @ObservedObject var engine: Engine
    @ObservedObject var setup: SpeechSetup
    var body: some View {
        if !SpeechSetup.supported {
            Text(SpeechSetup.intel).foregroundStyle(.secondary).font(.subheadline).frame(maxWidth: .infinity, alignment: .leading)
        } else if setup.state == .done {
            Label(engine.parakeet.ready ? "Parakeet speech is on." : "Parakeet speech is installed. If it does not start, reopen OsmoDive.", systemImage: "checkmark.circle").foregroundStyle(.secondary)
        } else if setup.needed {
            VStack(alignment: .leading, spacing: 8) {
                switch setup.state {
                case .running(let step):
                    HStack(spacing: 8) { ProgressView().controlSize(.small); Text(step).font(.subheadline) }
                    Text("Keep OsmoDive open. Holding right Option still works with Apple speech meanwhile.").foregroundStyle(.secondary).font(.subheadline)
                case .failed(let why):
                    Text("Speech setup failed: \(why)").foregroundStyle(.orange).font(.subheadline)
                    Button("Try again") { engine.setUpSpeech() }
                default:
                    Text("Parakeet understands you far better than Apple's speech recognition. It runs on this Mac.").foregroundStyle(.secondary).font(.subheadline)
                    Button("Set up Parakeet speech (recommended, about 2.5 GB)") { engine.setUpSpeech() }.buttonStyle(.borderedProminent)
                }
            }.frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

struct Home: View {
    @ObservedObject var engine: Engine
    @State private var trusted = AXIsProcessTrusted()
    @State private var sees = Look.allowed
    @State private var hears = Home.hearing()
    private let newEnough: Bool = { if #available(macOS 14, *) { true } else { false } }()
    /// Microphone and Speech Recognition. Nil when both are allowed or not asked yet.
    static func hearing() -> (note: String, pane: String)? {
        let mic = AVCaptureDevice.authorizationStatus(for: .audio), speech = SFSpeechRecognizer.authorizationStatus()
        if mic == .denied || mic == .restricted { return ("The microphone is off for OsmoDive.", "Privacy_Microphone") }
        if speech == .denied || speech == .restricted { return ("Speech Recognition is off for OsmoDive.", "Privacy_SpeechRecognition") }
        return nil
    }
    private let tick = Timer.publish(every: 1, on: .main, in: .common).autoconnect()
    private let tips = [("Open", "“open Notes”, “go to youtube”"), ("Search", "“search Wikipedia for Saturn”"), ("Click", "“click Save”"), ("Move", "“scroll down”, “next tab”"), ("Together", "Keep talking: up to three requests run at once")]
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                UpdateBanner()
                HStack(spacing: 10) {
                    Circle().fill(Color(red: 0, green: 0.90, blue: 1.0)).frame(width: 10, height: 10)
                    Text("J.A.R.V.I.S").font(.system(size: 22, weight: .bold, design: .monospaced))
                    Spacer()
                    Text("Hold right Option").font(.caption).foregroundStyle(.secondary)
                }
                UsageNotice()
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 8) {
                    ForEach(tips, id: \.0) { tip in GridRow { Text(tip.0).foregroundStyle(.secondary); Text(tip.1) } }
                }
                SpeechSetupView(engine: engine, setup: engine.speechSetup)
                if let hears {
                    HStack {
                        Text(hears.note).foregroundStyle(.orange).frame(maxWidth: .infinity, alignment: .leading)
                        Button("Open Settings") { NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?\(hears.pane)")!) }
                    }
                }
                Toggle(isOn: $engine.voiceReplies) {
                    VStack(alignment: .leading, spacing: 2) { Text("Voice replies").font(.headline); Text("Speak completed answers aloud using macOS speech synthesis.").foregroundStyle(.secondary).font(.subheadline) }.frame(maxWidth: .infinity, alignment: .leading)
                }.toggleStyle(.switch)
                Toggle(isOn: Binding(get: { engine.handsFree }, set: { engine.setHandsFree($0) })) {
                    VStack(alignment: .leading, spacing: 2) { Text("Hands-free").font(.headline); Text(Parakeet.installed ? "Just talk. Double-tap right Option to switch. Say “stop listening” to end." : "Needs the speech model first. Set it up above.").foregroundStyle(.secondary).font(.subheadline) }.frame(maxWidth: .infinity, alignment: .leading)
                }.toggleStyle(.switch).disabled(!Parakeet.installed && !engine.handsFree)
                Toggle(isOn: $engine.nameOnly) {
                    VStack(alignment: .leading, spacing: 2) { Text("Only listen after “Jarvis”").font(.headline); Text("Hands-free ignores all talk that does not start with its name. “Stop” always works.").foregroundStyle(.secondary).font(.subheadline) }.frame(maxWidth: .infinity, alignment: .leading)
                }.toggleStyle(.switch)
                HStack {
                    Toggle(isOn: Binding(get: { engine.eyes }, set: { engine.setEyes($0) })) {
                        VStack(alignment: .leading, spacing: 2) { Text("Eye tracking (experimental)").font(.headline); Text("Say “open this” and look at it. Uses the camera while J.A.R.V.I.S listens. Camera pictures stay on this Mac.").foregroundStyle(.secondary).font(.subheadline) }.frame(maxWidth: .infinity, alignment: .leading)
                    }.toggleStyle(.switch)
                    if engine.eyes { Button("Set up again") { engine.calibrate() } }
                }
                if engine.eyes { Toggle("Show a ring where I look", isOn: $engine.showEyes) }
                Toggle(isOn: Binding(get: { engine.pictures }, set: { engine.setPictures($0) })) {
                    VStack(alignment: .leading, spacing: 2) { Text("Look at pictures").font(.headline); Text(newEnough ? "Only when a request needs it, your AI gets one picture of the window or screen." : "Needs macOS 14 or later.").foregroundStyle(.secondary).font(.subheadline) }.frame(maxWidth: .infinity, alignment: .leading)
                }.toggleStyle(.switch).disabled(!newEnough && !engine.pictures)
                if engine.pictures, !sees {
                    HStack {
                        Text("Allow J.A.R.V.I.S in System Settings, then reopen it.").foregroundStyle(.orange).frame(maxWidth: .infinity, alignment: .leading)
                        Button("Open Settings") { NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")!) }
                    }
                }
                ModelPicker(engine: engine)
                VStack(alignment: .leading, spacing: 6) {
                    Text("Custom instructions").font(.headline)
                    TextEditor(text: Binding(
                        get: { engine.customInstructions },
                        set: { engine.saveCustomInstructions($0) }
                    ))
                    .font(.system(size: 12, design: .monospaced))
                    .frame(height: 68)
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.secondary.opacity(0.35), lineWidth: 1))
                }
                UpdateToggle()
                Picker("Mode", selection: $engine.asks) {
                    Text("Never ask").tag(false)
                    Text("Ask before risky steps").tag(true)
                }.pickerStyle(.segmented).labelsHidden()
                Text("Click or press any key to stop it.").foregroundStyle(.secondary)
                UsageToggle()
                HStack {
                    if trusted { Label("Ready", systemImage: "checkmark.circle") } else {
                        Button("Turn on Accessibility") { openAccessibilitySettings() }.buttonStyle(.borderedProminent)
                    }
                    Spacer()
                    Button("Quit J.A.R.V.I.S") { NSApp.terminate(nil) }
                }
            }
            .padding(24)
        }
        .frame(width: 460, height: 640)
        .preferredColorScheme(.dark)
        .onReceive(tick) { _ in trusted = AXIsProcessTrusted(); hears = Home.hearing(); if engine.pictures { sees = Look.allowed } }
    }
}

@MainActor func openAccessibilitySettings() {
    NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")!)
}

@MainActor final class AppDelegate: NSObject, NSApplicationDelegate {
    private var engine: Engine!
    private var panel: NSPanel!
    private var item: NSStatusItem!
    private let modes = [NSMenuItem(title: "Never ask", action: #selector(setMode), keyEquivalent: ""), NSMenuItem(title: "Ask before risky steps", action: #selector(setMode), keyEquivalent: "")]
    private var watch: [Any] = []
    private var bag = Set<AnyCancellable>()
    private var holding = false
    private var pressedAt = 0.0, tappedAt = 0.0
    private let hands = NSMenuItem(title: "Hands-free", action: #selector(toggleHands), keyEquivalent: "")
    private let name = NSMenuItem(title: "Only listen after \"OsmoDive\"", action: #selector(toggleName), keyEquivalent: "")
    private var home: NSWindow!

    func applicationDidFinishLaunching(_: Notification) {
        engine = Engine()
        Usage.start(engine)
        let host = NSHostingController(rootView: Pill(engine: engine))
        host.sizingOptions = .preferredContentSize
        panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.contentViewController = host
        panel.level = .statusBar
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        engine.objectWillChange.receive(on: RunLoop.main).sink { [weak self] in self?.place() }.store(in: &bag)

        home = NSWindow(contentViewController: NSHostingController(rootView: Home(engine: engine)))
        home.title = "J.A.R.V.I.S // Control Interface"
        home.styleMask = [.titled, .closable, .miniaturizable]
        home.isReleasedWhenClosed = false
        home.center()
        let bar = NSMenu(), appItem = NSMenuItem(), appMenu = NSMenu()
        appMenu.addItem(withTitle: "Close Window", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        appMenu.addItem(withTitle: "Quit OsmoDive", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        bar.addItem(appItem)
        // Without this menu, paste does not work in the key and address fields.
        let editItem = NSMenuItem(), edit = NSMenu(title: "Edit")
        for (name, action, key) in [("Cut", #selector(NSText.cut(_:)), "x"), ("Copy", #selector(NSText.copy(_:)), "c"), ("Paste", #selector(NSText.paste(_:)), "v"), ("Select All", #selector(NSText.selectAll(_:)), "a")] {
            edit.addItem(withTitle: name, action: action, keyEquivalent: key)
        }
        editItem.submenu = edit
        bar.addItem(editItem)
        NSApp.mainMenu = bar

        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "cursorarrow.rays", accessibilityDescription: "J.A.R.V.I.S")
        let menu = NSMenu()
        menu.addItem(withTitle: "Hold right Option and speak", action: nil, keyEquivalent: "")
        menu.addItem(withTitle: "Any click or key press stops it", action: nil, keyEquivalent: "")
        menu.addItem(.separator())
        hands.target = self; menu.addItem(hands)
        name.target = self; menu.addItem(name)
        engine.$nameOnly.sink { [name] on in name.state = on ? .on : .off }.store(in: &bag)
        engine.$handsFree.sink { [weak self] on in
            self?.hands.state = on ? .on : .off
            self?.item.button?.image = NSImage(systemSymbolName: on ? "mic.fill" : "cursorarrow.rays", accessibilityDescription: "J.A.R.V.I.S")
        }.store(in: &bag)
        menu.addItem(.separator())
        for (n, m) in modes.enumerated() { m.target = self; m.tag = n; menu.addItem(m) }
        engine.$asks.sink { [modes] on in modes[0].state = on ? .off : .on; modes[1].state = on ? .on : .off }.store(in: &bag)
        menu.addItem(.separator())
        menu.addItem(withTitle: "Show J.A.R.V.I.S", action: #selector(showHome), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Accessibility Settings…", action: #selector(settings), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Quit J.A.R.V.I.S", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        item.menu = menu
        if !testing { Updater.shared.attach(menu); Updater.shared.start() }

        // Shows Apple's own prompt. Only the owner can turn the switch on.
        let trusted = AXIsProcessTrustedWithOptions([kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary)
        monitor()
        if !trusted { waitForTrust() }
        if !testing { showHome() }
        if CommandLine.arguments.contains(where: { $0.hasPrefix("--inspect") }) { Task { await Inspect.run() } }
        if CommandLine.arguments.contains(where: { $0.hasPrefix("--bench") }) { Task { await Bench.run(engine) } }
    }

    private func waitForTrust() {
        Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] timer in
            guard AXIsProcessTrusted() else { return }
            timer.invalidate()
            MainActor.assumeIsolated { self?.monitor() }
        }
    }

    private func monitor() {
        watch.forEach(NSEvent.removeMonitor)
        let mask: NSEvent.EventTypeMask = [.flagsChanged, .keyDown, .leftMouseDown, .rightMouseDown, .otherMouseDown]
        let handler: (NSEvent) -> Void = { [weak self] e in MainActor.assumeIsolated { self?.saw(e) } }
        watch = [NSEvent.addGlobalMonitorForEvents(matching: mask, handler: handler) as Any,
                 NSEvent.addLocalMonitorForEvents(matching: .flagsChanged) { e in handler(e); return e } as Any]
    }

    private func saw(_ e: NSEvent) {
        if Input.isOurs(e) { return }
        if e.type == .flagsChanged {
            guard e.keyCode == 61 else { return }   // right Option
            let down = e.modifierFlags.contains(.option)
            let now = e.timestamp
            if down, !holding {
                // Two quick taps switch hands-free.
                if now - tappedAt < 0.4 { tappedAt = 0; return toggleHands() }
                holding = true; pressedAt = now; engine.keyDown()
            } else if !down, holding {
                holding = false
                if now - pressedAt < 0.25 { tappedAt = now }
                engine.keyUp()
            }
            return
        }
        // The owner touched the Mac: they are in charge.
        if testing {
            // Which kind of event and which program sent it. Never which key.
            let from = e.cgEvent?.getIntegerValueField(.eventSourceUnixProcessID) ?? -1
            engine.touchedBy.append("type \(e.type.rawValue) from \(from == 0 ? "hardware" : NSRunningApplication(processIdentifier: pid_t(from))?.bundleIdentifier ?? "pid \(from)"), front \(NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "none")")
        }
        // Keys typed by another program, such as dictation, are not the owner taking over.
        if e.cgEvent.map({ $0.getIntegerValueField(.eventSourceUnixProcessID) != 0 }) == true { return }
        if engine.eyes, e.type == .leftMouseDown, let place = e.cgEvent?.location { engine.gaze.clicked(place) }
        engine.touched(escape: e.type == .keyDown && e.keyCode == 53)
    }

    private func place() {
        panel.ignoresMouseEvents = engine.question == nil
        guard engine.visible else { return panel.orderOut(nil) }
        panel.layoutIfNeeded()
        let area = (NSScreen.main ?? NSScreen.screens[0]).visibleFrame
        panel.setFrameOrigin(NSPoint(x: area.midX - panel.frame.width / 2, y: area.minY + 28))
        panel.orderFrontRegardless()
    }

    @objc private func toggleHands() { engine.setHandsFree(!engine.handsFree) }
    @objc private func toggleName() { engine.nameOnly.toggle() }
    @objc private func setMode(_ m: NSMenuItem) { engine.asks = m.tag == 1 }
    @objc private func settings() { openAccessibilitySettings() }
    @objc private func showHome() { bringForward(); home.makeKeyAndOrderFront(nil) }
    /// The Dock icon, Spotlight or Launchpad, while Dive is already open.
    func applicationShouldHandleReopen(_: NSApplication, hasVisibleWindows _: Bool) -> Bool { showHome(); return false }
    func applicationWillTerminate(_: Notification) { engine.shutdown(); Usage.finish() }
}

/// Reads Brave's control list and clicks nothing. Saves roles and timings, and
/// names only for text fields, so tab and page titles stay out of the file.
@MainActor enum Inspect {
    static func run() async {
        let target = CommandLine.arguments.contains("--inspect-spotify") ? "com.spotify.client" : "com.brave.Browser"
        var out: [String: Any] = ["trusted": AXIsProcessTrusted()]
        if let app = NSRunningApplication.runningApplications(withBundleIdentifier: target).first {
            let screen = Screen(), front = Front(pid: app.processIdentifier, name: "App", bundle: target)
            let back = NSWorkspace.shared.frontmostApplication
            let pid = app.processIdentifier
            func shape(_ name: String) async {
                guard let shot = await screen.scan(front) else { out[name] = "no window"; return }
                out[name] = ["items": shot.items.count, "ms": Int(shot.ms), "fields": shot.targets.filter(\.isField).map { "\($0.role): \($0.label)" }]
            }
            _ = await screen.probe(pid, flag: "AXEnhancedUserInterface", on: false)
            if let url = app.bundleURL { _ = try? await NSWorkspace.shared.openApplication(at: url, configuration: .init()) }
            try? await sleepMS(2000)
            out["0_before"] = await screen.probe(pid, flag: nil); await shape("0_scan")
            out["1_enhanced"] = await screen.probe(pid, flag: "AXEnhancedUserInterface")
            if target == "com.spotify.client" { out["1_manual"] = await screen.probe(pid, flag: "AXManualAccessibility") }
            for n in 1...6 { try? await sleepMS(400); await shape("2_after_\(n * 400)ms") }
            out["3_later"] = await screen.probe(pid, flag: nil)
            for (name, ms) in [("app_300ms", 300), ("again_300ms", 300), ("long_5s", 5000)] {
                guard let shot = await screen.scan(front, budget: .milliseconds(ms)) else { out[name] = "no window"; continue }
                var roles: [String: Int] = [:]
                shot.targets.forEach { roles[$0.role, default: 0] += 1 }
                out[name] = ["ms": Int(shot.ms), "complete": shot.complete, "items": shot.items.count, "roles": roles,
                             "fields": shot.targets.enumerated().filter { $0.element.isField }.map { "\($0.offset + 1) \($0.element.role): \($0.element.label)" }]
            }
            if let url = back?.bundleURL { _ = try? await NSWorkspace.shared.openApplication(at: url, configuration: .init()) }
        } else { out["app"] = "not running" }
        let file = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Dive/inspect.json")
        try? JSONSerialization.data(withJSONObject: out, options: [.prettyPrinted, .sortedKeys]).write(to: file)
        NSApp.terminate(nil)
    }
}

/// A fixed check on Calculator. It takes no outside input, so no other
/// program can use it to drive the Mac.
@MainActor enum Bench {
    /// Seconds since a real key, click or mouse move. Dive's own events do not count.
    private static func idle() -> Double {
        [CGEventType.keyDown, .leftMouseDown, .mouseMoved].map { CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: $0) }.min() ?? 0
    }

    static func run(_ engine: Engine) async {
        // Drawing the window needs no Accessibility, so it does not wait for it.
        if !CommandLine.arguments.contains("--bench-window") { for _ in 0..<600 where !AXIsProcessTrusted() { try? await sleepMS(500) } }
        if CommandLine.arguments.contains("--bench-window") {
            // Draws the window to a file without showing it.
            let v = NSHostingView(rootView: Home(engine: engine).background(Color(nsColor: .windowBackgroundColor)))
            v.frame.size = v.fittingSize; v.layoutSubtreeIfNeeded()
            // Give the AI check a moment, so the picture shows what it found.
            try? await sleepMS(3000); v.frame.size = v.fittingSize; v.layoutSubtreeIfNeeded()
            if let r = v.bitmapImageRepForCachingDisplay(in: v.bounds) { v.cacheDisplay(in: v.bounds, to: r); try? r.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: "/tmp/osmodive-window.png")) }
            return save([["mode": "window"]])
        }
        if CommandLine.arguments.contains("--bench-ears") { return save(await ears(engine)) }
        try? await sleepMS(5000)
        // Wait for a quiet moment, so the test does not fight the owner.
        for _ in 0..<1000 where idle() < 20 { try? await sleepMS(500) }
        guard idle() >= 20 else { NSApp.terminate(nil); return }
        var rows: [[String: Any]] = []
        if CommandLine.arguments.contains("--bench-hands") { rows = await hands(engine); return save(rows) }
        if CommandLine.arguments.contains("--bench-live") { rows = await live(engine); return save(rows) }
        if CommandLine.arguments.contains("--bench-outline") {
            engine.fence = ["com.apple.findmy"]; engine.asks = false
            let screen = Screen()
            engine.handle("open Find My", from: .now)
            for _ in 0..<400 where engine.running { try? await sleepMS(25) }
            guard let pid = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.findmy").first?.processIdentifier else { return save(rows) }
            let find = Front(pid: pid, name: "Find My", bundle: "com.apple.findmy")
            for _ in 0..<12 {
                rows.append(["mode": "front \(NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "none")", "words": await screen.words(pid).count, "controls": await screen.scan(find)?.items.count ?? -1, "touches": engine.touches, "idle": Int(idle())])
                try? await sleepMS(400)
            }
            rows.append(["mode": "first", "tree": await screen.outline(pid)])
            if Front.current()?.pid == pid {
                engine.handle("click Devices", from: .now)
                for _ in 0..<800 where engine.running { try? await sleepMS(25) }
                try? await sleepMS(2500)
                rows.append(["mode": "devices", "lane": engine.lastTiming["lane"] ?? "", "words": await screen.words(pid).count, "tree": await screen.outline(pid)])
            }
            return save(rows)
        }
        if CommandLine.arguments.contains("--bench-scroll") {
            // Notification Center first: only its structure is saved, and nothing in it goes to the AI.
            let nc = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.notificationcenterui").first?.processIdentifier ?? 0, screen = Screen()
            let nf = Front(pid: nc, name: "Notification Center", bundle: "com.apple.notificationcenterui")
            for round in 1...2 {
                let before = await screen.parts(nc)
                engine.handle("open my notifications", from: .now)
                for _ in 0..<300 where engine.running { try? await sleepMS(25) }
                var roles: [String: Int] = [:]
                await screen.scan(nf)?.targets.forEach { roles[$0.role, default: 0] += 1 }
                rows.append(["mode": "notifications \(round)", "parts_before": before, "parts": await screen.parts(nc), "status": engine.status, "ms": engine.lastTiming["total_ms"] ?? -1, "lines": await screen.words(nc).count, "roles": roles])
            }
            _ = await screen.pressClock(); try? await sleepMS(900)
            rows.append(["mode": "closed again", "parts": await screen.parts(nc)])
            if CommandLine.arguments.contains("--notes-only") { return save(rows) }
            for text in ["open the Wikipedia article about Saturn", "scroll to the bottom", "scroll to the top", "keep scrolling", "scroll through this article until you find out who discovered Titan, and tell me"] {
                guard await calm() else { rows.append(["mode": "gave up, Mac in use"]); break }
                let base = engine.touches, from = ContinuousClock.now
                var places: [Int?] = []
                func place() async { if let f = Front.current() { places.append(await screen.layout(f.pid)) } }
                await place()
                engine.handle(text, from: .now)
                if text == "keep scrolling" { for _ in 0..<4 { try? await sleepMS(1000); await place() }; engine.touched(escape: true) }
                for _ in 0..<2400 where engine.running { try? await sleepMS(25) }
                await place()
                rows.append(["mode": text, "status": engine.status, "plan": engine.planned, "rounds": engine.lastTiming["rounds"] ?? 0, "steps": engine.lastTiming["steps"] ?? 0, "failed": engine.lastTiming["failed"] ?? false,
                             "seconds": from.duration(to: .now).ms / 1000, "different_places": "\(Set(places).count) of \(places.count)", "page": await engine.testPageTitle(), "owner_touched": engine.touches - base])
                try? await sleepMS(800)
            }
            return save(rows)
        }
        if CommandLine.arguments.contains("--bench-find") { rows = await find(engine); return save(rows) }
        if CommandLine.arguments.contains("--bench-together") { rows = await together(engine); return save(rows) }
        if CommandLine.arguments.contains("--bench-places") { rows = await places(engine); return save(rows) }
        if CommandLine.arguments.contains("--bench-modes") { rows = await modes(engine); return save(rows) }
        let web = CommandLine.arguments.contains("--bench-web"), music = CommandLine.arguments.contains("--bench-spotify")
        let script = music ? ["search Coldplay on Spotify", "open Spotify and search for Daft Punk", "open Calculator", "open Spotify, search for Radiohead and open the artist page", "open Calculator", "open Spotify and show me my Liked Songs", "in Spotify type Coldplay in the search box"]
                   : web ? ["open Brave Browser", "search Wikipedia for Saturn", "scroll down", "look for the planet Jupiter over on Wikipedia", "open Brave Browser", "open the talk page for this article"]
                   : ["open Calculator", "click 7", "click 8", "click 9", "scroll down", "press escape",
                      "clear it then work out 12 times 3", "clear it then work out 45 plus 6", "clear it then work out 100 divided by 4"]
        for phrase in script {
            engine.handle(phrase, from: .now)
            for _ in 0..<600 where engine.running { try? await sleepMS(25) }
            var row = engine.lastTiming
            row["title"] = web ? await engine.testPageTitle() : nil
            row["front"] = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "none"
            row["owner_idle_s"] = Int(idle())
            row["unread"] = engine.unread
            row["microphone_allowed"] = AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
            row["plan"] = engine.planned
            row["phrase"] = phrase; row["status"] = engine.status
            try? await sleepMS(250)
            row["display"] = await engine.calculatorDisplay()
            if music, let front = Front.current(), front.bundle == "com.spotify.client", let shot = await Screen().scan(front) {
                var roles: [String: Int] = [:]
                shot.targets.forEach { roles[$0.role, default: 0] += 1 }
                row["roles"] = roles; row["items"] = shot.items.count; row["complete"] = shot.complete
                row["hits"] = shot.targets.enumerated().filter { $0.element.label.range(of: "coldplay|daft punk|radiohead|liked songs", options: [.regularExpression, .caseInsensitive]) != nil }.prefix(12).map { "\($0.offset + 1) \($0.element.role) \($0.element.label.prefix(60))" }
                row["window"] = await Screen().title(front.pid)
            }
            rows.append(row)
            try? await sleepMS(700)
        }
        save(rows)
    }

    private static let giveUp = ContinuousClock.now + .seconds(560)
    /// Waits until the owner has left the Mac alone for 20 seconds.
    private static func calm() async -> Bool {
        while idle() < 20 { if ContinuousClock.now > giveUp { return false }; try? await sleepMS(250) }
        return true
    }

    private static func speak(_ text: String, to file: URL?) async {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/say")
        p.arguments = (file.map { ["-o", $0.path, "--data-format=LEF32@16000"] } ?? []) + [text]
        await withCheckedContinuation { done in p.terminationHandler = { _ in done.resume() }; do { try p.run() } catch { p.terminationHandler = nil; done.resume() } }
    }

    /// Opens the real microphone while this Mac speaks, to see if it hears itself.
    private static func ears(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        for _ in 0..<200 where !engine.parakeet.ready { try? await sleepMS(100) }
        for echo in [false, true] {
            let mic = OpenMic(engine.parakeet)
            var missed = 0, heard = false, count = 0, problem = ""
            mic.onWords = { t, _ in count += 1; if t.lowercased().contains("elephant") { heard = true } }
            mic.onMissed = { missed += 1 }
            do { try await mic.start(cancelEcho: echo) } catch { problem = error.localizedDescription }
            try? await sleepMS(2000)
            await speak("The purple elephant is dancing.", to: nil)
            try? await sleepMS(1800)
            rows.append(["mode": "real microphone, echo cancelling \(echo)", "format": mic.format, "echo_on": mic.echoCancelled, "blocks": mic.blocks, "peak": Double(mic.peak), "floor": Double(mic.floor), "begun": mic.begun, "reads": mic.reads, "missed": missed,
                         "heard_this_mac_speak": heard, "phrases": count, "problem": problem, "owner_idle_s": Int(idle())])
            mic.stop(); try? await sleepMS(800)
        }
        return rows
    }

    /// Fixed spoken phrases go through the same path as the microphone. Then the real microphone is
    /// opened while this Mac speaks, to see if it hears itself. Only yes or no and counts are saved.
    private static func hands(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("dive-say.wav")
        engine.fence = ["com.apple.calculator"]
        var left = false, first = true, base = 0
        func play(_ text: String, gap: Double) async {
            // The owner is back, or another app is in front: do nothing more.
            if !first, engine.touches > base || Front.current()?.bundle != "com.apple.calculator" { left = true }
            first = false
            if left { return }
            await speak(text, to: file)
            guard let audio = try? AVAudioFile(forReading: file) else { return }
            var quiet = gap
            while true {
                guard let b = AVAudioPCMBuffer(pcmFormat: audio.processingFormat, frameCapacity: 512) else { return }
                if audio.framePosition < audio.length { try? audio.read(into: b, frameCount: 512) } else {
                    if quiet <= 0 { break }
                    quiet -= 0.032; b.frameLength = 512
                    for i in 0..<512 { b.floatChannelData![0][i] = Float.random(in: -0.0005...0.0005) }
                }
                if let block = SpeechBlock(b, time: ProcessInfo.processInfo.systemUptime) { engine.mic.feed(block) }
                try? await sleepMS(30)
            }
        }
        func wait() async { for _ in 0..<800 where engine.running { try? await sleepMS(25) } }
        func row(_ name: String) async {
            rows.append(["mode": left ? "SKIPPED, owner back: \(name)" : name, "status": engine.status, "display": await engine.calculatorDisplay(), "steps": engine.lastTiming["steps"] ?? -1,
                         "first_action_ms": engine.lastTiming["first_action_ms"] ?? -1, "total_ms": engine.lastTiming["total_ms"] ?? -1,
                         "pause_ms": engine.lastTiming["speech_ms"] ?? -1, "reads": engine.mic.reads, "plan": engine.planned, "touches": engine.touches, "hands_free": engine.handsFree, "stopped": engine.lastTiming["stopped_by_owner"] ?? false, "early_plan_used": engine.lastTiming["early_plan_used"] ?? false, "live_open_ms": engine.lastTiming["live_open_ms"] ?? 0, "owner_idle_s": Int(idle())])
        }
        engine.setHandsFree(true, microphone: false)
        for _ in 0..<250 where engine.status.hasPrefix("Starting") { try? await sleepMS(100) }
        func part(_ name: String, _ body: () async -> Void) async {
            for attempt in 1...4 {
                guard await calm() else { rows.append(["mode": "gave up, Mac in use: \(name)"]); return }
                left = false; first = true; base = engine.touches
                await play(engine.nameOnly ? "Osmo Dive, open Calculator." : "Open Calculator.", gap: 1.6); await wait(); try? await sleepMS(600)
                await body(); await wait(); try? await sleepMS(400)
                if !left, engine.touches == base { return await row(name) }
                if attempt == 4 { await row("interrupted: \(name)") }
                engine.stop()
            }
        }
        await part("pause in the middle, expect 36") { await play("Clear it and [[slnc 600]] work out twelve times three.", gap: 1.6) }
        await part("second spoken during first, expect 14") {
            await play("Clear it and work out six times seven.", gap: 1)
            await play("Then clear it and work out nine plus five.", gap: 1.6); await wait(); try? await sleepMS(300)
        }
        await part("chatter, expect no steps") { await play("Yeah, I told him the meeting moved to Thursday and he was fine with it.", gap: 2) }
        await part("stop during work") {
            await play("Clear it and work out one plus two plus three plus four plus five plus six plus seven plus eight plus nine plus one plus two plus three plus four plus five plus six plus seven plus eight plus nine.", gap: 1.0)
            await play("Stop.", gap: 1.2)
        }
        engine.nameOnly = true
        await part("name only: no name, expect no steps") { await play("Clear it and work out two times two.", gap: 2) }
        await part("name only: with name, expect 27") { await play("Osmo Dive, clear it and work out three times nine.", gap: 1.6) }
        await part("name only: name, then the request, expect 33") { await play("Osmo Dive.", gap: 1.5); await play("Clear it and work out three times eleven.", gap: 1.6) }
        await part("name only: stop needs no name") {
            await play("Osmo Dive, clear it and work out one plus two plus three plus four plus five plus six plus seven plus eight plus nine plus one plus two plus three plus four plus five plus six plus seven.", gap: 1.0)
            await play("Stop.", gap: 1.2)
        }
        engine.nameOnly = false
        await part("stop listening") { await play("Stop listening.", gap: 2) }
        try? await sleepMS(500)
        rows += await ears(engine)
        try? FileManager.default.removeItem(at: file)
        return rows
    }

    /// Long spoken requests through the microphone path. Times are counted from the first word.
    private static func live(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("dive-live.wav")
        engine.fence = ["com.apple.calculator", "com.spotify.client"]; engine.asks = false
        engine.setHandsFree(true, microphone: false)
        for _ in 0..<250 where engine.status.hasPrefix("Starting") { try? await sleepMS(100) }
        for text in ["Open Spotify and search for Russian songs.", "Open Calculator and work out twelve times seven.", "Open Spotify and show me my liked songs.", "Clear it and work out ninety plus six.", "Open Spotify and play a Russian song."] {
          for attempt in 1...4 {
            guard await calm() else { return rows + [["mode": "gave up, Mac in use"]] }
            let touched = engine.touches
            // This one may press Play, as the owner asked. It is paused again below.
            engine.playing = text.contains("play a")
            if text.hasPrefix("Clear") { engine.handle("open Calculator", from: .now); for _ in 0..<200 where engine.running { try? await sleepMS(25) }; try? await sleepMS(500) }
            await speak(text, to: file)
            guard let audio = try? AVAudioFile(forReading: file) else { return rows }
            let length = Int(Double(audio.length) / audio.processingFormat.sampleRate * 1000), reads = engine.mic.reads.count
            engine.fronts = []
            let start = ContinuousClock.now, before = engine.released
            var n = 0
            // Real time, however late each sleep ends.
            while n < 400, n * 512 < Int(audio.length) + 16000 * 2, let b = AVAudioPCMBuffer(pcmFormat: audio.processingFormat, frameCapacity: 512) {
                if audio.framePosition < audio.length { try? audio.read(into: b, frameCount: 512) } else {
                    b.frameLength = 512
                    for i in 0..<512 { b.floatChannelData![0][i] = Float.random(in: -0.0005...0.0005) }
                }
                if let block = SpeechBlock(b, time: ProcessInfo.processInfo.systemUptime) { engine.mic.feed(block) }
                n += 1
                let wait = Double(n) * 32 - start.duration(to: .now).ms
                if wait > 1 { try? await sleepMS(Int(wait)) }
            }
            for _ in 0..<800 where engine.running { try? await sleepMS(25) }
            try? await sleepMS(400)
            let t = engine.lastTiming, spoke = engine.released > before ? Int(start.duration(to: engine.released).ms) : -1
            var row: [String: Any] = ["mode": text, "audio_ms": length, "last_word_ms": spoke, "display": await engine.calculatorDisplay(), "plan": engine.planned, "new_reads": engine.mic.reads.count - reads,
                                      "front": NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "none", "touches": engine.touches - touched]
            if engine.touches != touched, attempt < 4 { continue }
            for k in ["live_open_ms", "first_action_ms", "brain_first_ms", "total_ms", "early_plans", "early_plan_used", "lane", "steps", "rounds", "failed", "why"] { row[k] = t[k] }
            if engine.playing {
                try? await sleepMS(3000)
                var pause = false
                if let front = Front.current(), front.bundle == "com.spotify.client", let shot = await Screen().scan(front) { pause = shot.targets.contains { $0.label == "Pause" } }
                row["is_playing"] = pause
                if pause { engine.handle("click pause", from: .now); for _ in 0..<400 where engine.running { try? await sleepMS(25) }; row["paused_after"] = engine.lastTiming["failed"] as? Bool == false }
            }
            rows.append(row)
            break
          }
        }
        engine.setHandsFree(false)
        try? FileManager.default.removeItem(at: file)
        return rows
    }

    /// Questions about the owner's things. The answer itself is never saved, only whether its words were on screen.
    private static func find(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        engine.fence = ["com.apple.findmy", "com.apple.iCal"]
        engine.asks = false
        for (phrase, word) in [("where is my airports", "airpods"), ("what is the next thing on my calendar", "")] {
            if engine.touches > 0 { rows.append(["mode": "SKIPPED, owner back"]); break }
            engine.fronts = ["start \(NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "none")"]
            engine.handle(phrase, from: .now)
            for _ in 0..<1600 where engine.running { try? await sleepMS(25) }
            let seen = engine.seenText.joined(separator: " ").searchKey, said = engine.status.searchKey.split(separator: " ").filter { $0.count > 3 }
            rows.append(["mode": phrase, "verbs": engine.planned.map { $0.hasPrefix("open") ? $0 : String($0.split(separator: " ").first ?? "") }, "failed": engine.lastTiming["failed"] ?? true, "why": engine.lastTiming["why"] ?? "",
                         "steps": engine.lastTiming["steps"] ?? -1, "total_ms": engine.lastTiming["total_ms"] ?? -1, "rounds": engine.lastTiming["rounds"] ?? -1, "lines_read": engine.seenText.count,
                         "answer_words": said.count, "answer_words_on_screen": said.filter { seen.contains($0) }.count, "reclaimed": engine.reclaimed, "fronts": engine.fronts, "names_it": engine.status.lowercased().contains(word), "touches": engine.touches])
            try? await sleepMS(500)
        }
        return rows
    }

    /// Calculator only. "Press return" counts as risky, so it asks in one mode and runs in the other.
    private static func modes(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        func wait() async { for _ in 0..<800 where engine.running { try? await sleepMS(25) } }
        func say(_ t: String) async { engine.handle(t, from: .now); await wait(); try? await sleepMS(400) }
        for name in ["never ask", "ask, touch, click Yes", "ask, Escape", "never ask, several steps"] {
            engine.asks = name.hasPrefix("ask")
            await say("open Calculator"); await say("press escape")
            if name.hasSuffix("steps") { await say("clear it, work out 6 times 7, then press return, then clear it and work out 9 plus 5") }
            else {
                for key in ["click 8", "click Add", "click 4"] { await say(key) }
                engine.handle("press return", from: .now)
                for _ in 0..<40 where engine.question == nil && engine.running { try? await sleepMS(25) }
            }
            var row: [String: Any] = ["mode": name, "question": engine.question ?? "none"]
            if engine.question != nil {
                engine.touched(escape: false)
                row["open_after_touch"] = engine.question != nil
                if name.hasSuffix("Escape") { engine.touched(escape: true) } else if let f = NSApp.windows.first(where: { $0 is NSPanel && $0.isVisible })?.frame {
                    try? await sleepMS(300)
                    try? Input.click(CGPoint(x: f.maxX - 40, y: (NSScreen.screens.first?.frame.maxY ?? 0) - f.midY))
                    try? await sleepMS(200)
                    engine.touched(escape: false)
                    row["open_after_yes"] = engine.question != nil
                    if engine.question != nil { engine.reply(false) }
                }
            }
            await wait(); try? await sleepMS(400)
            row["status"] = engine.status; row["display"] = await engine.calculatorDisplay(); row["plan"] = engine.planned
            row["failed"] = engine.lastTiming["failed"]; row["steps"] = engine.lastTiming["steps"]; row["owner_idle_s"] = Int(idle())
            rows.append(row)
        }
        return rows
    }

    /// Two harmless apps, one above the other: go to a window by its place, look at one picture when that is allowed, then close by place.
    private static func places(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        let screen = Screen(), low = "com.apple.calculator", high = "com.apple.Dictionary"
        engine.fence = [low, high]; engine.asks = false
        func pid(_ b: String) -> pid_t? { NSRunningApplication.runningApplications(withBundleIdentifier: b).first?.processIdentifier }
        func say(_ t: String) async {
            engine.handle(t, from: .now)
            for _ in 0..<1600 where engine.running { try? await sleepMS(25) }
            try? await sleepMS(700)
            rows.append(["mode": t, "front": NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "", "plan": engine.planned, "status": engine.status, "dictionary_open": pid(high) != nil, "last": engine.lastTiming, "owner_idle_s": Int(idle())])
        }
        await say("open Dictionary"); await say("open Calculator")
        guard let a = pid(low), let b = pid(high), let lower = await screen.focused(a), let upper = await screen.focused(b) else { return rows }
        await screen.move(upper, to: CGPoint(x: 60, y: 40)); try? await sleepMS(200)
        let end = await screen.place(upper)?.maxY ?? 500
        await screen.move(lower, to: CGPoint(x: 60, y: min(end + 10, CGDisplayBounds(CGMainDisplayID()).maxY - 420))); try? await sleepMS(400)
        rows.append(["mode": "windows", "list": Look.windows().filter { $0.pid == a || $0.pid == b }.map { "\($0.app) \(Int($0.rect.minX)) \(Int($0.rect.minY)) \(Int($0.rect.width))x\(Int($0.rect.height))" }, "pictures_allowed": Look.allowed])
        await say("go to the window above Calculator"); await say("go to the window below Dictionary")
        await say("what colour is the equals button")
        if Look.allowed { engine.setPictures(true); await say("what colour is the equals button, look at it") }
        await say("close the app above Calculator")
        return rows
    }

    /// Three requests in three harmless apps, first one after another, then all at once, then a follow-up.
    private static func together(_ engine: Engine) async -> [[String: Any]] {
        var rows: [[String: Any]] = []
        engine.fence = ["com.apple.calculator", "com.apple.Dictionary", "com.apple.FontBook"]
        engine.asks = false
        try? await sleepMS(6000)
        let calculator = ["open Calculator, clear it and work out 12 times 3", "open Calculator, clear it and work out 45 plus 6"]
        let words = ["serendipity", "gratitude", "harmony"].map { "open Dictionary and look up \($0)" }, fonts = ["Helvetica", "Georgia", "Courier"].map { "open Font Book and search for \($0)" }
        func fields(_ bundle: String) async -> [String] {
            guard let pid = NSRunningApplication.runningApplications(withBundleIdentifier: bundle).first?.processIdentifier else { return [] }
            let screen = Screen()
            return bundle.hasSuffix("calculator") ? await screen.texts(pid) : Array(await screen.words(pid).prefix(4)) + ["fields:"] + (await screen.typed(pid))
        }
        func run(_ name: String, _ texts: [String], gap: Int?) async {
            guard await calm() else { rows.append(["mode": "gave up, Mac in use"]); return }
            let from = ContinuousClock.now, base = engine.touches
            var most = 0, ends: [String] = []
            for t in texts {
                engine.handle(t, from: .now)
                if let gap { try? await sleepMS(gap) } else { for _ in 0..<2400 where engine.running { try? await sleepMS(25) }; ends.append(engine.status) }
            }
            for _ in 0..<3600 where engine.running { most = max(most, engine.rows.count); try? await sleepMS(25) }
            var row: [String: Any] = ["mode": name, "seconds": from.duration(to: .now).ms / 1000, "most_at_once": most, "ends": ends + [engine.status], "touches": engine.touches - base, "last": engine.lastTiming, "keys": engine.seenKeys, "front": NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? ""]
            engine.seenKeys = []
            for b in engine.fence { row[b] = await fields(b) }
            rows.append(row)
            try? await sleepMS(800)
        }
        await run("one by one", [calculator[0], words[0], fonts[0]], gap: nil)
        await run("one by one again", [words[1], fonts[1]], gap: nil)
        await run("together", [calculator[1], words[2], fonts[2]], gap: 700)
        await run("go back", ["Go back to the word I looked up and tell me which word it is", "What was the result of the sum you did before?"], gap: nil)
        await run("interrupt with no, expect 72", ["open Calculator, clear it and work out 6 times 7", "no, work out 8 times 9 instead"], gap: 1500)
        await run("change it, expect patience", ["open Dictionary and look up courage", "make it patience"], gap: 1200)
        await run("separate wish, expect 40 and Menlo", ["open Calculator, clear it and work out 8 times 5", "open Font Book and search for Menlo"], gap: 1200)
        await run("stop, then say what was wrong, expect 30", ["open Calculator, clear it and work out 5 times 5", "stop", "I meant 5 times 6"], gap: 1500)
        await run("same app and follow-up", ["open Calculator, clear it and work out 6 times 7", "then clear it and work out 9 plus 5"], gap: 400)
        return rows
    }

    private static func save(_ rows: [[String: Any]]) {
        let file = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Dive/bench.json")
        try? JSONSerialization.data(withJSONObject: rows, options: [.prettyPrinted, .sortedKeys]).write(to: file)
        NSApp.terminate(nil)
    }
}

let testing = CommandLine.arguments.contains { $0.hasPrefix("--bench") || $0.hasPrefix("--inspect") }
let app = NSApplication.shared
let delegate = MainActor.assumeIsolated { AppDelegate() }
app.delegate = delegate
app.setActivationPolicy(testing ? .accessory : .regular)
app.run()
