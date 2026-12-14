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

// A web paper often has only its title in CGWindowName. Read the address
// area separately so small Latin text survives a dense, multilingual page.
func articleHeader(_ image: CGImage) -> String? {
    let header = VNRecognizeTextRequest()
    header.regionOfInterest = CGRect(x: 0, y: 0.80, width: 1, height: 0.20)
    header.minimumTextHeight = 0.003
    header.recognitionLevel = .accurate
    header.recognitionLanguages = ["en-US"]
    header.usesLanguageCorrection = false
    try? VNImageRequestHandler(cgImage: image).perform([header])
    for result in header.results ?? [] {
        guard let line = result.topCandidates(1).first?.string else { continue }
        let compact = line.lowercased().filter { !$0.isWhitespace }
        if compact.range(of: #"^(?:https?://)?(?:www\.)?arx[i1l]v[.,]org/(?:htm[l1i]|pdf|abs)/\d{4}[.,]\d{4,5}"#,
                         options: .regularExpression) != nil || compact == "arxiv.org" {
            return compact
        }
    }
    return nil
}

func visibleText(_ image: CGImage, app: String) -> String {
    let browser = #"chrome|chromium|safari|firefox|msedge|microsoftedge|brave|thebrowser|whale|opera|vivaldi|browser"#
    if app.lowercased().range(of: browser, options: .regularExpression) != nil,
       let address = articleHeader(image) {
        return address
    }
    let recognition = VNRecognizeTextRequest()
    recognition.usesLanguageCorrection = false
    recognition.minimumTextHeight = 0.005
    recognition.recognitionLevel = .accurate
    recognition.recognitionLanguages = ["ko-KR", "en-US"]
    try? VNImageRequestHandler(cgImage: image).perform([recognition])
    return (recognition.results ?? []).sorted { $0.boundingBox.maxY > $1.boundingBox.maxY }
        .compactMap { $0.topCandidates(1).first?.string }.joined(separator: "\n")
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
    // Preserve small print for on-device OCR. Only the reduced image goes to QEV.
    let scale = min(CGFloat(filter.pointPixelScale), 1920 / max(visible.width, visible.height))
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
    let words = visibleText(image, app: foreground.app)
    let shrink = 1280.0 / Double(max(image.width, image.height))
    if shrink < 1 {
        guard let reduced = CGContext(data: nil, width: max(1, Int(Double(image.width) * shrink)),
            height: max(1, Int(Double(image.height) * shrink)), bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else {
            try output([:])
            return
        }
        reduced.interpolationQuality = .high
        reduced.draw(image, in: CGRect(x: 0, y: 0, width: reduced.width, height: reduced.height))
        guard let resized = reduced.makeImage() else { try output([:]); return }
        image = resized
    }
    let jpeg = NSBitmapImageRep(cgImage: image).representation(
        using: .jpeg, properties: [.compressionFactor: 0.85])
    try output(["image": jpeg?.base64EncodedString() ?? "", "words": String(words.prefix(4000))])
}

do {
    let arguments = CommandLine.arguments
    switch arguments.dropFirst().first {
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
