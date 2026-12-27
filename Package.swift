// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "Atlas",
    platforms: [.macOS(.v14)],
    products: [
        // The full app (build.sh) and the dictation-only app (build-dictate.sh).
        .executable(name: "Atlas", targets: ["Atlas"]),
        .executable(name: "AtlasDictate", targets: ["AtlasDictate"]),
    ],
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
        // Atlas Dictate: only the on-device dictation (no Claude, no notch).
        .executableTarget(
            name: "AtlasDictate",
            dependencies: [
                .product(name: "FluidAudio", package: "FluidAudio"),
            ],
            path: "Sources/AtlasDictate",
            swiftSettings: [.swiftLanguageMode(.v5)]
        ),
    ]
)
