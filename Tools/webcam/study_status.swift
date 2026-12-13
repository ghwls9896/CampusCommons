import AppKit
import CoreGraphics

func foregroundScreen() -> NSScreen? {
    guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier,
          let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                   kCGNullWindowID) as? [[String: Any]],
          let window = windows.first(where: {
              guard $0[kCGWindowOwnerPID as String] as? Int32 == pid, $0[kCGWindowLayer as String] as? Int == 0,
                    let bounds = $0[kCGWindowBounds as String] as? NSDictionary,
                    let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { return false }
              return frame.width >= 100 && frame.height >= 80
          }), let bounds = window[kCGWindowBounds as String] as? NSDictionary,
          let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary) else {
        return NSScreen.main
    }
    let screenNumber = NSDeviceDescriptionKey("NSScreenNumber")
    let matches = NSScreen.screens.compactMap { screen -> (NSScreen, CGFloat)? in
        guard let id = screen.deviceDescription[screenNumber] as? NSNumber else { return nil }
        let overlap = CGDisplayBounds(id.uint32Value).intersection(frame)
        return overlap.isEmpty ? nil : (screen, overlap.width * overlap.height)
    }
    return matches.max { $0.1 < $1.1 }?.0 ?? NSScreen.main
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)

let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 186, height: 32),
                    styleMask: [.borderless, .nonactivatingPanel],
                    backing: .buffered, defer: false)
panel.title = "CampusCommons Study Status"
panel.isOpaque = false
panel.backgroundColor = .clear
panel.hasShadow = false
panel.hidesOnDeactivate = false
panel.ignoresMouseEvents = true
panel.isMovable = false
panel.level = .statusBar
panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
if #available(macOS 26.0, *) { panel.collectionBehavior.insert(.canJoinAllApplications) }

let surface = NSView(frame: panel.contentView!.bounds)
surface.wantsLayer = true
surface.layer?.cornerRadius = 9
surface.layer?.backgroundColor = NSColor.black.withAlphaComponent(0.82).cgColor
let label = NSTextField(labelWithString: "모델 준비 중")
label.textColor = .white
label.font = .systemFont(ofSize: 13, weight: .semibold)
label.alignment = .center
label.lineBreakMode = .byTruncatingTail
label.frame = NSRect(x: 8, y: 7, width: surface.bounds.width - 16, height: 19)
surface.addSubview(label)
panel.contentView = surface

func placePanel() {
    guard let frame = foregroundScreen()?.visibleFrame else { return }
    let position = NSPoint(x: frame.maxX - panel.frame.width - 12, y: frame.maxY - panel.frame.height - 10)
    if panel.frame.origin != position { panel.setFrameOrigin(position) }
}

placePanel()
panel.orderFrontRegardless()
let timer = Timer(timeInterval: 0.5, repeats: true) { _ in placePanel() }
RunLoop.main.add(timer, forMode: .common)

// A line contains only the displayed game status. EOF closes this helper even after a game crash.
DispatchQueue.global(qos: .utility).async {
    while let line = readLine() {
        let status = String(line.prefix(96))
        DispatchQueue.main.async {
            label.stringValue = status
            label.textColor = status == "공부중" ? NSColor(srgbRed: 0.67, green: 0.94, blue: 0.75, alpha: 1) : .white
        }
    }
    DispatchQueue.main.async { app.terminate(nil) }
}
app.run()
