import AVFoundation
import Foundation

/// The one microphone stream for the whole app.
///
/// - Converts the mic to 16 kHz mono once (what Parakeet and Silero want), with a single
///   persistent AVAudioConverter, so there's no per-recording resampling cost.
/// - The mic is open only while a recording is in progress.
final class AudioRecorder {
    static let sampleRate: Double = 16_000

    struct Capture {
        let samples: [Float]
        let sampleRate: Double
    }

    /// RMS level 0...1 while capturing. Main thread.
    var onLevel: ((Float) -> Void)?

    private let engine = AVAudioEngine()
    private let queue = DispatchQueue(label: "atlas.dictate.mic", qos: .userInteractive)
    private var converter: AVAudioConverter?
    private let outputFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000,
                                             channels: 1, interleaved: false)!
    private(set) var isStreamRunning = false

    // Accessed only on `queue`.
    private var isCapturingOnQueue = false
    private var captured: [Float] = []
    private var preRoll: [Float] = []
    private let preRollSamples = Int(16_000 * 0.3)

    private var isCapturing = false

    // MARK: Push-to-talk

    func start() throws {
        try startStream()
        isCapturing = true
        queue.sync {
            captured = preRoll
            isCapturingOnQueue = true
        }
    }

    func stop() -> Capture {
        isCapturing = false
        let samples: [Float] = queue.sync {
            isCapturingOnQueue = false
            let result = captured
            captured = []
            return result
        }
        stopStream() // the mic is only open while you hold the key
        return Capture(samples: samples, sampleRate: Self.sampleRate)
    }

    // MARK: Stream

    private func startStream() throws {
        guard !isStreamRunning else { return }
        let input = engine.inputNode
        let inputFormat = input.outputFormat(forBus: 0)
        guard inputFormat.sampleRate > 0, inputFormat.channelCount > 0,
              let converter = AVAudioConverter(from: inputFormat, to: outputFormat) else {
            throw RecorderError.noInputDevice
        }
        converter.downmix = true
        self.converter = converter

        input.removeTap(onBus: 0)
        input.installTap(onBus: 0, bufferSize: 1024, format: inputFormat) { [weak self] buffer, _ in
            guard let self, let samples = self.convert(buffer) else { return }
            self.queue.async { self.consume(samples) }
        }
        engine.prepare()
        try engine.start()
        isStreamRunning = true
    }

    private func stopStream() {
        guard isStreamRunning else { return }
        engine.inputNode.removeTap(onBus: 0)
        engine.stop()
        isStreamRunning = false
        queue.async { self.preRoll = [] }
    }

    /// Runs on the audio render thread: convert to 16 kHz mono with the persistent converter.
    private func convert(_ buffer: AVAudioPCMBuffer) -> [Float]? {
        guard let converter else { return nil }
        let ratio = outputFormat.sampleRate / buffer.format.sampleRate
        let capacity = AVAudioFrameCount(Double(buffer.frameLength) * ratio) + 64
        guard let output = AVAudioPCMBuffer(pcmFormat: outputFormat, frameCapacity: capacity) else { return nil }
        var handedOver = false
        var error: NSError?
        converter.convert(to: output, error: &error) { _, status in
            if handedOver {
                status.pointee = .noDataNow
                return nil
            }
            handedOver = true
            status.pointee = .haveData
            return buffer
        }
        guard error == nil, let channel = output.floatChannelData?[0], output.frameLength > 0 else { return nil }
        return Array(UnsafeBufferPointer(start: channel, count: Int(output.frameLength)))
    }

    /// Runs on `queue`.
    private func consume(_ samples: [Float]) {
        preRoll.append(contentsOf: samples)
        if preRoll.count > preRollSamples { preRoll.removeFirst(preRoll.count - preRollSamples) }

        if isCapturingOnQueue {
            captured.append(contentsOf: samples)
            var sumOfSquares: Float = 0
            for value in samples { sumOfSquares += value * value }
            let level = min(1, sqrt(sumOfSquares / Float(max(1, samples.count))) * 12)
            DispatchQueue.main.async { [weak self] in self?.onLevel?(level) }
        }
    }
}

enum RecorderError: LocalizedError {
    case noInputDevice
    var errorDescription: String? { "No microphone found." }
}
