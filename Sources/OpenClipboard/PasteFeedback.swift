import AppKit

enum CaptureTone: String, CaseIterable {
    case basso = "Basso"
    case blow = "Blow"
    case bottle = "Bottle"
    case frog = "Frog"
    case funk = "Funk"
    case glass = "Glass"
    case hero = "Hero"
    case morse = "Morse"
    case ping = "Ping"
    case pop = "Pop"
    case purr = "Purr"
    case sosumi = "Sosumi"
    case submarine = "Submarine"
    case tink = "Tink"
}

@MainActor
enum PasteFeedback {
    private static var currentTone: CaptureTone?
    private static var captureSound: NSSound?

    static func playCaptureSound(_ tone: CaptureTone) {
        if currentTone != tone {
            captureSound?.stop()
            captureSound = NSSound(named: NSSound.Name(tone.rawValue))
            currentTone = tone
        }
        guard let captureSound, !captureSound.isPlaying else { return }
        captureSound.play()
    }
}
