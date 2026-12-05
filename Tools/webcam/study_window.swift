import AppKit
import CoreGraphics
import ScreenCaptureKit
import Vision

let lifetime = DispatchSource.makeTimerSource(queue: .global(qos: .utility))
if let parent = ProcessInfo.processInfo.environment["CAMPUS_WINDOW_PARENT"].flatMap(Int32.init) {
    lifetime.schedule(deadline: .now(), repeating: .milliseconds(200))
    lifetime.setEventHandler { if getppid() != parent { _exit(0) } }
    lifetime.activate()
}

struct StudyWindow: Codable, Equatable {
    let id: String
    let pid: Int32
    let app: String
    let name: String
    let title: String
    let frame: CGRect
    let display: CGDirectDisplayID
}

func monitor(containing frame: CGRect) -> CGDirectDisplayID? {
    var count: UInt32 = 0
    guard CGGetDisplaysWithRect(frame, 0, nil, &count) == .success, count > 0 else { return nil }
    var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
    guard CGGetDisplaysWithRect(frame, count, &ids, &count) == .success else { return nil }
    func area(_ id: CGDirectDisplayID) -> CGFloat {
        let rect = CGDisplayBounds(id).intersection(frame)
        return rect.width * rect.height
    }
    return ids.prefix(Int(count)).max { area($0) < area($1) }
}

func activeWindow() -> StudyWindow? {
    guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier,
          let app = NSRunningApplication(processIdentifier: pid),
          app.activationPolicy == .regular, let identifier = app.bundleIdentifier else { return nil }
    let options: CGWindowListOption = [.optionOnScreenOnly, .excludeDesktopElements]
    guard let items = CGWindowListCopyWindowInfo(options, kCGNullWindowID) as? [[String: Any]] else { return nil }
    // Fullscreen players can use a raised window; prefer the front app's normal content.
    let candidates = items.filter { $0[kCGWindowOwnerPID as String] as? Int32 == pid }
    let ordered = candidates.filter { $0[kCGWindowLayer as String] as? Int == 0 } +
                  candidates.filter { ($0[kCGWindowLayer as String] as? Int ?? -1) > 0 }
    for item in ordered {
        guard let id = item[kCGWindowNumber as String] as? UInt32,
              let bounds = item[kCGWindowBounds as String] as? NSDictionary,
              let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary),
              frame.width >= 100, frame.height >= 80, let display = monitor(containing: frame) else { continue }
        return StudyWindow(id: String(id), pid: pid, app: identifier,
                           name: app.localizedName ?? identifier,
                           title: String((item[kCGWindowName as String] as? String ?? "").prefix(300)),
                           frame: frame, display: display)
    }
    return nil
}

func stillActive(_ expected: StudyWindow) -> Bool {
    guard let current = activeWindow() else { return false }
    return current.id == expected.id && current.pid == expected.pid &&
           current.display == expected.display && current.title == expected.title && current.frame == expected.frame
}

func dictionary(_ window: StudyWindow) -> [String: Any] {
    ["id": window.id, "pid": window.pid, "app": window.app, "name": window.name, "title": window.title,
     "display": String(window.display), "geometry": NSStringFromRect(window.frame)]
}

func output(_ value: [String: Any]) throws {
    let data = try JSONSerialization.data(withJSONObject: value)
    FileHandle.standardOutput.write(data)
}

func covers(_ window: StudyWindow) -> [CGRect]? {
    guard let id = UInt32(window.id),
          let list = CGWindowListCopyWindowInfo([.optionOnScreenAboveWindow, .excludeDesktopElements],
                                               id) as? [[String: Any]] else { return nil }
    let overlay = ProcessInfo.processInfo.environment["CAMPUS_STATUS_PID"].flatMap(Int32.init)
    return list.compactMap { item in
        guard item[kCGWindowOwnerPID as String] as? Int32 != overlay,
              (item[kCGWindowAlpha as String] as? Double ?? 1) > 0,
              let bounds = item[kCGWindowBounds as String] as? NSDictionary,
              let rect = CGRect(dictionaryRepresentation: bounds as CFDictionary),
              rect.intersects(window.frame) else { return nil }
        // Dock and Screenshot maintain transparent display-sized surfaces.
        // Their individual visible panels still count as occluders.
        if rect == CGDisplayBounds(window.display),
           let pid = item[kCGWindowOwnerPID as String] as? Int32,
           let owner = NSRunningApplication(processIdentifier: pid)?.bundleIdentifier,
           owner == "com.apple.dock" || owner.hasPrefix("com.apple.screenshot") ||
               owner == "com.apple.screencaptureui" { return nil }
        return rect
    }
}

func capture(_ foreground: StudyWindow) async throws {
    let content = try await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: true)
    guard let display = content.displays.first(where: { $0.displayID == foreground.display }),
          let target = content.windows.first(where: { String($0.windowID) == foreground.id }),
          let before = covers(foreground), stillActive(foreground) else {
        try output([:])
        return
    }
    let monitor = CGDisplayBounds(foreground.display)
    let visible = foreground.frame.intersection(monitor)
    guard !visible.isEmpty else { try output([:]); return }
    let filter = SCContentFilter(display: display, including: [target])
    let config = SCStreamConfiguration()
    config.sourceRect = visible.offsetBy(dx: -monitor.minX, dy: -monitor.minY)
    let scale = min(CGFloat(filter.pointPixelScale), 1280 / max(visible.width, visible.height))
    config.width = max(1, Int(visible.width * scale))
    config.height = max(1, Int(visible.height * scale))
    config.showsCursor = false
    var image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
    guard let after = covers(foreground), stillActive(foreground) else {
        try output([:])
        return
    }
    // Window-only filtering excludes the desktop but can reveal covered content.
    // Mask occlusions in display coordinates before OCR or inference.
    if !before.isEmpty || !after.isEmpty {
        guard let canvas = CGContext(data: nil, width: image.width, height: image.height,
            bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { try output([:]); return }
        canvas.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        let sx = CGFloat(image.width) / visible.width
        let sy = CGFloat(image.height) / visible.height
        canvas.setFillColor(gray: 0, alpha: 1)
        for rect in before + after {
            let cut = rect.intersection(visible)
            if cut.isEmpty { continue }
            canvas.fill(CGRect(x: (cut.minX - visible.minX) * sx, y: (visible.maxY - cut.maxY) * sy,
                               width: cut.width * sx, height: cut.height * sy).integral)
        }
        guard let masked = canvas.makeImage() else { try output([:]); return }
        image = masked
    }
    let recognition = VNRecognizeTextRequest()
    recognition.usesLanguageCorrection = false
    recognition.recognitionLevel = .accurate
    recognition.recognitionLanguages = ["ko-KR", "en-US"]
    try? VNImageRequestHandler(cgImage: image).perform([recognition])
    let words = (recognition.results ?? []).compactMap { $0.topCandidates(1).first?.string }.joined(separator: " ")
    let jpeg = NSBitmapImageRep(cgImage: image).representation(
        using: .jpeg, properties: [.compressionFactor: 0.85])
    try output(["image": jpeg?.base64EncodedString() ?? "", "words": String(words.prefix(4000))])
}

// Return only foreground presence and positive evidence of open eyes.
// Missing landmarks (glasses, side view, bent head) do not imply sleep.
func cameraEvidence() throws {
    let data = FileHandle.standardInput.readDataToEndOfFile()
    guard data.count <= 2 * 1024 * 1024,
          let bitmap = NSBitmapImageRep(data: data), let image = bitmap.cgImage else {
        try output([:])
        return
    }
    let people = VNDetectHumanRectanglesRequest()
    people.upperBodyOnly = true
    let faces = VNDetectFaceLandmarksRequest()
    try VNImageRequestHandler(cgImage: image).perform([people, faces])
    let face = (faces.results ?? []).filter {
        $0.confidence >= 0.55 && $0.boundingBox.height >= 0.15
    }.max { $0.boundingBox.height < $1.boundingBox.height }
    var person = face != nil || (people.results ?? []).contains {
        $0.confidence >= 0.45 && $0.boundingBox.width * $0.boundingBox.height >= 0.07
    }
    if !person {
        let hands = VNDetectHumanHandPoseRequest()
        hands.maximumHandCount = 1
        try? VNImageRequestHandler(cgImage: image).perform([hands])
        if let hand = hands.results?.first, let points = try? hand.recognizedPoints(.all) {
            person = points.values.filter { $0.confidence >= 0.5 }.count >= 6
        }
    }
    func openEye(_ region: VNFaceLandmarkRegion2D?) -> Bool {
        guard let eye = region, let face = face else { return false }
        let points = eye.normalizedPoints.map {
            CGPoint(x: $0.x * face.boundingBox.width * CGFloat(image.width),
                    y: $0.y * face.boundingBox.height * CGFloat(image.height))
        }
        guard let left = points.min(by: { $0.x < $1.x }),
              let right = points.max(by: { $0.x < $1.x }) else { return false }
        let dx = right.x - left.x, dy = right.y - left.y
        guard dx >= 9 else { return false }
        let offsets = points.map { ($0.y - left.y) * dx - ($0.x - left.x) * dy }
        return ((offsets.max() ?? 0) - (offsets.min() ?? 0)) / (dx * dx + dy * dy) >= 0.22
    }
    let awake = openEye(face?.landmarks?.leftEye) && openEye(face?.landmarks?.rightEye)
    try output(["person": person, "eyesOpen": awake])
}

do {
    let arguments = CommandLine.arguments
    switch arguments.dropFirst().first {
    case "camera":
        try cameraEvidence()
    case "permission":
        try output(["permitted": CGPreflightScreenCaptureAccess()])
    case "active":
        let foreground = CGPreflightScreenCaptureAccess() ? activeWindow() : nil
        try output(["window": foreground.map { dictionary($0) as Any } ?? NSNull()])
    case "capture":
        guard arguments.count == 5, CGPreflightScreenCaptureAccess(),
              let window = activeWindow(), window.id == arguments[2], String(window.pid) == arguments[3],
              String(window.display) == arguments[4] else {
            try output([:])
            break
        }
        try await capture(window)
    default:
        try output([:])
    }
} catch {
    // Do not persist images, text, or window titles in diagnostic logs.
    try? output([:])
}
