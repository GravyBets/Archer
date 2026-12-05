import AVFoundation
import Combine
import Foundation
import Speech
import UIKit

/// Owner-initiated, foreground-only speech-to-text for drafting a message.
/// It never sends messages, records to disk, starts from a server event, or
/// continues when the view disappears. If on-device recognition is unavailable,
/// fail closed instead of sending microphone audio to a cloud recognizer.
@MainActor
final class ArcherLocalDictation: ObservableObject {
    @Published private(set) var isListening = false
    @Published private(set) var isStarting = false
    @Published private(set) var transcript = ""
    @Published private(set) var status = "Microphone is off. Dictation is optional."

    private let audioEngine = AVAudioEngine()
    private let recognizer = SFSpeechRecognizer(locale: Locale(identifier: "en-US"))
    private var activeRequest: SFSpeechAudioBufferRecognitionRequest?
    private var recognitionTask: SFSpeechRecognitionTask?
    private var hasTap = false
    private var currentStartAttempt: UUID?

    // Permission sheets can finish while the application is briefly inactive.
    // Allow only the same owner-initiated attempt to wait for foreground,
    // and bound the wait. Cancellation/backgrounding invalidates the UUID.
    private func awaitForeground(_ attempt: UUID) async -> Bool {
        for _ in 0..<20 {
            guard currentStartAttempt == attempt, !Task.isCancelled,
                  UIApplication.shared.applicationState != .background else { return false }
            if UIApplication.shared.applicationState == .active { return true }
            do { try await Task.sleep(for: .milliseconds(100)) }
            catch { return false }
        }
        return false
    }

    func start() async {
        guard !isListening, !isStarting, activeRequest == nil,
              UIApplication.shared.applicationState == .active else { return }
        // Permission dialogs suspend this async method. Explicit Stop,
        // navigation away, or backgrounding must invalidate the attempt
        // before the recording engine is allowed to start.
        let attempt = UUID()
        currentStartAttempt = attempt
        isStarting = true
        status = "Requesting optional speech and microphone permission…"
        defer {
            if currentStartAttempt == attempt {
                currentStartAttempt = nil
                isStarting = false
                if status.hasPrefix("Requesting") {
                    status = "Microphone off. Tap Dictate again when the app is active."
                }
            }
        }
        guard let recognizer, recognizer.isAvailable,
              recognizer.supportsOnDeviceRecognition else {
            status = "Private on-device recognition isn't available for this language or device. Use the keyboard."
            return
        }

        // Both prompts appear only after the owner explicitly taps Dictate.
        let speechAuthorized = await withCheckedContinuation { continuation in
            SFSpeechRecognizer.requestAuthorization { permission in
                continuation.resume(returning: permission == .authorized)
            }
        }
        guard currentStartAttempt == attempt,
              await awaitForeground(attempt),
              currentStartAttempt == attempt, !Task.isCancelled,
              UIApplication.shared.applicationState == .active else { return }
        guard speechAuthorized else {
            status = "Speech recognition permission is off. Use the keyboard or change iPhone Settings."
            return
        }
        let microphoneAuthorized = await withCheckedContinuation { continuation in
            AVAudioSession.sharedInstance().requestRecordPermission { allowed in
                continuation.resume(returning: allowed)
            }
        }
        guard currentStartAttempt == attempt,
              await awaitForeground(attempt),
              currentStartAttempt == attempt, !Task.isCancelled,
              UIApplication.shared.applicationState == .active else { return }
        guard microphoneAuthorized else {
            status = "Microphone permission is off. Use the keyboard or change iPhone Settings."
            return
        }

        let session = AVAudioSession.sharedInstance()
        do {
            try session.setCategory(.record, mode: .measurement)
            try session.setActive(true)

            let input = audioEngine.inputNode
            let format = input.outputFormat(forBus: 0)
            guard format.sampleRate > 0, format.channelCount > 0 else {
                throw NSError(domain: "ArcherDictation", code: 1)
            }

            let request = SFSpeechAudioBufferRecognitionRequest()
            request.shouldReportPartialResults = true
            request.requiresOnDeviceRecognition = true
            activeRequest = request
            transcript = ""
            input.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
                request.append(buffer)
            }
            hasTap = true
            recognitionTask = recognizer.recognitionTask(with: request) { [weak self] result, error in
                Task { @MainActor [weak self] in
                    guard let self, self.activeRequest === request else { return }
                    if let result {
                        // This is an editable local draft; a separate tap is
                        // always required to send it to Archer.
                        self.transcript = String(result.bestTranscription.formattedString.prefix(3000))
                    }
                    if result?.isFinal == true {
                        self.stop()
                    } else if error != nil {
                        self.stop()
                        self.status = "Dictation stopped. Edit the recognized text before sending."
                    }
                }
            }

            audioEngine.prepare()
            try audioEngine.start()
            isListening = true
            status = "Listening locally. Tap Stop to finish; nothing is sent automatically."
        } catch {
            stop()
            status = "Couldn't start private dictation. The keyboard is still available."
        }
    }

    func stop() {
        let wasStarting = isStarting
        currentStartAttempt = nil
        isStarting = false
        if audioEngine.isRunning { audioEngine.stop() }
        if hasTap {
            audioEngine.inputNode.removeTap(onBus: 0)
            hasTap = false
        }
        activeRequest?.endAudio()
        recognitionTask?.cancel()
        recognitionTask = nil
        activeRequest = nil
        isListening = false
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
        if wasStarting {
            status = "Dictation canceled. Microphone off."
        } else if status.hasPrefix("Listening") {
            status = "Microphone off. Review or edit the draft before tapping Send."
        }
    }
}
