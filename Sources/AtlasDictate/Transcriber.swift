import FluidAudio
import Foundation

/// On-device speech-to-text with NVIDIA Parakeet (CoreML, Apple Neural Engine) via FluidAudio.
/// Loaded once at launch and kept warm so the first dictation doesn't pay the load cost.
/// Uses FluidAudio's default model cache, so the model is shared with the full Atlas app.
@MainActor
final class Transcriber {
    private var manager: AsrManager?
    private(set) var modelName = ""

    var isReadySync: Bool { manager != nil }

    /// Downloads (first run only), compiles for the Neural Engine, and warms up the model.
    /// `onProgress` reports download / compile progress on the main actor (first run only).
    /// Returns the load time in seconds.
    func load(onProgress: (@Sendable @MainActor (DownloadProgress) -> Void)? = nil) async throws -> Double {
        let start = Date()
        var progressHandler: (@Sendable (DownloadProgress) -> Void)?
        if let onProgress {
            progressHandler = { progress in
                Task { @MainActor in onProgress(progress) }
            }
        }
        let models: AsrModels
        do {
            // Parakeet Ultra: FluidAudio's recommended default (v3 contract, better English accuracy).
            models = try await AsrModels.downloadAndLoad(version: .ultra, progressHandler: progressHandler)
            modelName = "Parakeet Ultra"
        } catch {
            models = try await AsrModels.downloadAndLoad(version: .v3, progressHandler: progressHandler)
            modelName = "Parakeet TDT v3"
        }
        let loaded = AsrManager(config: .default)
        try await loaded.loadModels(models)

        // Warm-up pass: the first inference on the ANE is noticeably slower than later ones.
        var state = TdtDecoderState.make(decoderLayers: await loaded.decoderLayerCount)
        _ = try await loaded.transcribe([Float](repeating: 0, count: 16_000), decoderState: &state)

        manager = loaded
        return Date().timeIntervalSince(start)
    }

    /// Transcribes mono Float32 samples captured at `sampleRate`.
    func transcribe(_ samples: [Float], sampleRate: Double) async throws -> String {
        guard let manager else { throw TranscriberError.notReady }

        // Parakeet expects 16 kHz mono Float32. Resample off the main thread.
        let samples16k: [Float] = try await Task.detached(priority: .userInitiated) {
            var resampled = sampleRate == 16_000
                ? samples
                : try AudioConverter().resample(samples, from: sampleRate)
            // Very short clips decode poorly; pad with silence up to one second.
            if resampled.count < 16_000 {
                resampled.append(contentsOf: [Float](repeating: 0, count: 16_000 - resampled.count))
            }
            return resampled
        }.value

        var state = TdtDecoderState.make(decoderLayers: await manager.decoderLayerCount)
        // English only: stops the multilingual model from drifting into other alphabets
        // (e.g. "Супербейс" instead of "Supabase").
        let result = try await manager.transcribe(samples16k, decoderState: &state, language: .english)
        return result.text.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

enum TranscriberError: LocalizedError {
    case notReady
    var errorDescription: String? { "The speech model isn't loaded yet." }
}
