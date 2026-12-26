// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "JARVIS",
    platforms: [.macOS(.v13)],
    targets: [
        .target(name: "JARVISCore"),
        .executableTarget(name: "JARVIS", dependencies: ["JARVISCore"]),
        .testTarget(name: "JARVISCoreTests", dependencies: ["JARVISCore"]),
    ],
    swiftLanguageModes: [.v5]
)
