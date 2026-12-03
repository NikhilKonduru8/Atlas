import Accelerate
import FluidAudio
import Foundation

/// On-device speech-to-text with NVIDIA Parakeet (CoreML, Apple Neural Engine) via FluidAudio.
/// Loaded once at launch and kept warm so the first dictation doesn't pay the load cost.
@MainActor
final class Transcriber {
    private var manager: AsrManager?
    private(set) var modelName = ""

    var isReadySync: Bool { manager != nil }

    /// Downloads (first run only), compiles for the Neural Engine, and warms up the model.
    /// Returns the load time in seconds.
    func load() async throws -> Double {
        let start = Date()
        let models: AsrModels
        do {
            // Parakeet Ultra: FluidAudio's recommended default (v3 contract, better English accuracy).
            models = try await AsrModels.downloadAndLoad(version: .ultra)
            modelName = "Parakeet Ultra"
        } catch {
            models = try await AsrModels.downloadAndLoad(version: .v3)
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
            // Bring quiet or far-away speech up to a steady level before Parakeet hears it.
            VolumeLeveler.level(&resampled)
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

/// Evens out how loud your voice is in a clip: quiet or distant speech gets boosted,
/// loud speech is left alone. Runs once per dictation on the finished clip.
enum VolumeLeveler {
    /// Speech level we aim for (RMS ≈ -20 dBFS), which Parakeet handles well.
    static let targetSpeechRMS: Float = 0.1
    /// Never boost more than ~+20 dB, so a near-silent room doesn't turn into loud hiss.
    static let maxGain: Float = 10
    /// Below this the clip is basically silence; boosting would only amplify noise.
    static let silenceRMS: Float = 0.002

    static func level(_ samples: inout [Float]) {
        let frame = 320 // 20 ms at 16 kHz
        guard samples.count >= frame else { return }

        // Remove any DC offset (some mics sit slightly above or below zero).
        var mean: Float = 0
        vDSP_meanv(samples, 1, &mean, vDSP_Length(samples.count))
        if mean != 0 {
            var negMean = -mean
            vDSP_vsadd(samples, 1, &negMean, &samples, 1, vDSP_Length(samples.count))
        }

        // Loudness of each 20 ms frame; the loud frames are your speech, the rest is pauses.
        var frameRMS: [Float] = []
        frameRMS.reserveCapacity(samples.count / frame)
        samples.withUnsafeBufferPointer { buffer in
            var start = 0
            while start + frame <= buffer.count {
                var rms: Float = 0
                vDSP_rmsqv(buffer.baseAddress! + start, 1, &rms, vDSP_Length(frame))
                frameRMS.append(rms)
                start += frame
            }
        }
        frameRMS.sort()
        let speechRMS = frameRMS[min(frameRMS.count - 1, Int(Float(frameRMS.count) * 0.9))]
        guard speechRMS > silenceRMS else { return }

        // Only boost. Loud speech is already fine, and turning it down gains nothing.
        var gain = min(maxGain, targetSpeechRMS / speechRMS)
        guard gain > 1.05 else { return }

        // Keep the loudest real peaks (ignoring the odd click) under full scale.
        var magnitudes = [Float](repeating: 0, count: samples.count)
        vDSP_vabs(samples, 1, &magnitudes, 1, vDSP_Length(samples.count))
        magnitudes.sort()
        let peak = magnitudes[min(magnitudes.count - 1, Int(Float(magnitudes.count) * 0.999))]
        if peak > 0 { gain = min(gain, 0.9 / peak) }
        guard gain > 1.05 else { return }

        vDSP_vsmul(samples, 1, &gain, &samples, 1, vDSP_Length(samples.count))
        // Soft-limit the rare sample that still goes past ±0.9 instead of hard clipping it.
        for index in samples.indices where abs(samples[index]) > 0.9 {
            let x = samples[index]
            samples[index] = (x > 0 ? 1 : -1) * (0.9 + 0.1 * tanh((abs(x) - 0.9) / 0.1))
        }
    }
}
