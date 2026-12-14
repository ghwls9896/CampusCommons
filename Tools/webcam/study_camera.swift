import AVFoundation
import CoreImage
import Foundation
import ImageIO

// The game owns this session. Camera callbacks continue when another app is frontmost.
private final class StudyCamera: NSObject, AVCaptureVideoDataOutputSampleBufferDelegate {
    private let session = AVCaptureSession()
    private let frames = DispatchQueue(label: "CampusCommons.camera.frames", qos: .userInitiated)
    private let context = CIContext(options: [.cacheIntermediates: false])
    private let color = CGColorSpace(name: CGColorSpace.sRGB)!
    private let lock = NSLock()
    private var latest: Data?
    private var captured: Double = 0
    private var generation: Int64 = 0
    private var nextSample: Double = 0

    func start() -> Bool {
        guard AVCaptureDevice.authorizationStatus(for: .video) == .authorized,
              let device = AVCaptureDevice.default(for: .video),
              let input = try? AVCaptureDeviceInput(device: device),
              session.canAddInput(input) else { return false }
        if session.canSetSessionPreset(.hd1280x720) { session.sessionPreset = .hd1280x720 }
        session.addInput(input)
        let output = AVCaptureVideoDataOutput()
        output.alwaysDiscardsLateVideoFrames = true
        output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA]
        guard session.canAddOutput(output) else { return false }
        session.addOutput(output)
        output.setSampleBufferDelegate(self, queue: frames)
        session.startRunning()
        return session.isRunning
    }

    func captureOutput(_ output: AVCaptureOutput, didOutput sample: CMSampleBuffer, from connection: AVCaptureConnection) {
        let now = ProcessInfo.processInfo.systemUptime
        guard now >= nextSample, let pixels = CMSampleBufferGetImageBuffer(sample) else { return }
        nextSample = now + 0.12
        let image = CIImage(cvPixelBuffer: pixels)
        // Preserve small objects in both hands for local crops, even on a wide webcam.
        let scale = min(1, 960 / max(image.extent.width, image.extent.height))
        let scaled = image.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
        guard let jpeg = context.jpegRepresentation(of: scaled, colorSpace: color,
                options: [kCGImageDestinationLossyCompressionQuality as CIImageRepresentationOption: 0.85]) else { return }
        lock.lock()
        generation += 1
        latest = jpeg
        captured = now
        lock.unlock()
    }

    func read(_ last: UnsafeMutablePointer<Int64>, _ age: UnsafeMutablePointer<Double>,
              _ bytes: UnsafeMutablePointer<UInt8>, _ capacity: Int) -> Int32 {
        lock.lock()
        defer { lock.unlock() }
        guard generation != last.pointee, let jpeg = latest, jpeg.count <= capacity else { return 0 }
        last.pointee = generation
        age.pointee = ProcessInfo.processInfo.systemUptime - captured
        jpeg.copyBytes(to: bytes, count: jpeg.count)
        return Int32(jpeg.count)
    }

    func stop() {
        session.stopRunning()
        frames.sync { }
    }
}

@_cdecl("study_camera_open")
public func cameraOpen() -> UnsafeMutableRawPointer? {
    let camera = StudyCamera()
    return camera.start() ? Unmanaged.passRetained(camera).toOpaque() : nil
}

@_cdecl("study_camera_read")
public func cameraRead(_ handle: UnsafeMutableRawPointer, _ sequence: UnsafeMutablePointer<Int64>,
                       _ age: UnsafeMutablePointer<Double>, _ bytes: UnsafeMutablePointer<UInt8>,
                       _ capacity: Int32) -> Int32 {
    Unmanaged<StudyCamera>.fromOpaque(handle).takeUnretainedValue().read(sequence, age, bytes, Int(capacity))
}

@_cdecl("study_camera_close")
public func cameraClose(_ handle: UnsafeMutableRawPointer) {
    Unmanaged<StudyCamera>.fromOpaque(handle).takeRetainedValue().stop()
}
