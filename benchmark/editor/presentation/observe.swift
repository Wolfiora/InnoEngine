import AppKit
import ScreenCaptureKit

// WindowServer displayTime is in Mach ticks. Timestamp HID posting on that same clock.
let clockScale: Double = {
    var base = mach_timebase_info_data_t()
    mach_timebase_info(&base)
    return Double(base.numer) / Double(base.denom)
}()

func nanoseconds(_ ticks: UInt64) -> UInt64 {
    UInt64(Double(ticks) * clockScale)
}

final class Observer: NSObject, SCStreamOutput, SCRecordingOutputDelegate {
    let x: Int
    let y: Int
    var finished = false
    var recordingError: Error?

    init(x: Int, y: Int) {
        self.x = x
        self.y = y
    }

    func recordingOutputDidFinishRecording(_ output: SCRecordingOutput) {
        DispatchQueue.main.async { self.finished = true }
    }

    func recordingOutput(_ output: SCRecordingOutput, didFailWithError error: Error) {
        DispatchQueue.main.async { self.recordingError = error }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sample: CMSampleBuffer, of type: SCStreamOutputType) {
        guard let metadata = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: false)
                as? [[SCStreamFrameInfo: Any]],
              let frame = metadata.first,
              frame[.status] as? Int == SCFrameStatus.complete.rawValue,
              let displayed = frame[.displayTime] as? UInt64,
              let buffer = sample.imageBuffer,
              CVPixelBufferLockBaseAddress(buffer, .readOnly) == kCVReturnSuccess else { return }
        defer { CVPixelBufferUnlockBaseAddress(buffer, .readOnly) }
        guard x < CVPixelBufferGetWidth(buffer), y < CVPixelBufferGetHeight(buffer),
              let base = CVPixelBufferGetBaseAddress(buffer) else { return }
        let pixel = base.advanced(by: y * CVPixelBufferGetBytesPerRow(buffer) + x * 4)
            .assumingMemoryBound(to: UInt8.self)
        print("frame,\(nanoseconds(displayed)),\(pixel[2]),\(pixel[1]),\(pixel[0])")
    }
}

@main
struct Measurement {
    @MainActor
    static func main() async throws {
        let args = CommandLine.arguments
        guard (6...7).contains(args.count), let pid = Int32(args[1]),
              let x = Int(args[2]), let y = Int(args[3]), let presses = Int(args[4]), presses > 0 else {
            fatalError("observe PID X Y PRESSES movie.mp4 [scratch/Assets/DisplayProbe.cs]")
        }
        let content = try await SCShareableContent.current
        guard let display = content.displays.first(where: { $0.displayID == CGMainDisplayID() }),
              let screen = NSScreen.screens.first, screen.backingScaleFactor == 1,
              screen.maximumFramesPerSecond == 60, CGPreflightPostEventAccess(),
              (0..<display.width).contains(x), (0..<display.height).contains(y),
              let app = NSRunningApplication(processIdentifier: pid) else {
            fatalError("Requires a live target, keyboard access and a 1x 60 Hz main display")
        }
        let observer = Observer(x: x, y: y)
        let config = SCStreamConfiguration()
        config.width = display.width
        config.height = display.height
        config.showsCursor = false
        config.minimumFrameInterval = CMTime(value: 1, timescale: 60)
        config.pixelFormat = kCVPixelFormatType_32BGRA
        let filter = SCContentFilter(display: display, excludingWindows: [])
        let stream = SCStream(filter: filter, configuration: config, delegate: nil)
        try stream.addStreamOutput(observer, type: .screen, sampleHandlerQueue: .main)
        let movie = SCRecordingOutputConfiguration()
        movie.outputURL = URL(fileURLWithPath: args[5])
        let output = SCRecordingOutput(configuration: movie, delegate: observer)
        try stream.addRecordingOutput(output)
        app.activate()
        try await Task.sleep(for: .milliseconds(400))
        guard app.isActive else { fatalError("Focus the target application before sampling") }
        for event in [CGEventType.leftMouseDown, .leftMouseUp] {
            CGEvent(mouseEventSource: nil, mouseType: event, mouseCursorPosition: CGPoint(x: x, y: y),
                    mouseButton: .left)?.post(tap: .cghidEventTap)
        }
        try await stream.startCapture()
        try await Task.sleep(for: .seconds(1))
        for edge in 0..<(presses * 2) {
            let down = edge.isMultiple(of: 2)
            guard !down || app.isActive,
                  let event = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: down) else {
                fatalError("Lost keyboard target")
            }
            let posted = nanoseconds(mach_absolute_time())
            event.post(tap: .cghidEventTap)
            print("key,\(posted),\(down ? 1 : 0)")
            // Vary phase relative to the refresh interval without depending on observed latency.
            try await Task.sleep(for: .milliseconds(301 + (edge * 17) % 41))
        }
        if args.count == 7 {
            let source = URL(fileURLWithPath: args[6])
            let text = try String(contentsOf: source, encoding: .utf8)
            guard source.lastPathComponent == "DisplayProbe.cs", text.contains("float revision = 0f;") else {
                fatalError("Use the initial scratch DisplayProbe.cs")
            }
            let edited = text.replacingOccurrences(of: "float revision = 0f;", with: "float revision = 1f;")
            print("edit,\(nanoseconds(mach_absolute_time()))")
            try edited.write(to: source, atomically: true, encoding: .utf8)
            try await Task.sleep(for: .seconds(8))
        }
        try await stream.stopCapture()
        for _ in 0..<100 {
            if let error = observer.recordingError { throw error }
            if observer.finished { return }
            try await Task.sleep(for: .milliseconds(100))
        }
        fatalError("Recording did not finish")
    }
}
