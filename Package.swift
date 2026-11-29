// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "Atlas",
    platforms: [.macOS(.v14)],
    dependencies: [
        // On-device Parakeet speech-to-text on the Apple Neural Engine.
        // `traits: []` = ASR/VAD only (drops TTS + diarization + text-normalization binary).
        .package(url: "https://github.com/FluidInference/FluidAudio.git", from: "0.18.4", traits: []),
    ],
    targets: [
        .executableTarget(
            name: "Atlas",
            dependencies: [
                .product(name: "FluidAudio", package: "FluidAudio"),
            ],
            path: "Sources/Atlas",
            swiftSettings: [.swiftLanguageMode(.v5)]
        ),
    ]
)
