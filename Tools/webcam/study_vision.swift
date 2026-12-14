import Foundation
import AppKit
import Vision

// This function accepts an existing JPEG, and never opens the camera.
// Bit mask shared only with desktop_capture.py. Zero means no reliable signal.
@_cdecl("study_camera_evidence")
public func cameraEvidence(_ bytes: UnsafePointer<UInt8>, _ count: Int32,
                           _ center: UnsafeMutablePointer<Float>) -> Int32 {
    var centers = [Float](repeating: 0, count: 4)
    let mask = cameraHands(bytes, count, &centers)
    center[0] = centers[0]
    center[1] = centers[1]
    return mask & 31
}

@_cdecl("study_camera_hands")
public func cameraHands(_ bytes: UnsafePointer<UInt8>, _ count: Int32,
                        _ center: UnsafeMutablePointer<Float>) -> Int32 {
    guard count > 0 && count <= 2 * 1024 * 1024 else { return 0 }
    return autoreleasepool {
        (try? measure(Data(bytes: bytes, count: Int(count)), center)) ?? 0
    }
}

private func measure(_ data: Data, _ center: UnsafeMutablePointer<Float>) throws -> Int32 {
    guard let bitmap = NSBitmapImageRep(data: data), let image = bitmap.cgImage,
          image.width * image.height <= 1638400 else { return 0 }
    let people = VNDetectHumanRectanglesRequest()
    people.upperBodyOnly = true
    let faces = VNDetectFaceLandmarksRequest()
    try VNImageRequestHandler(cgImage: image).perform([people, faces])
    let face = (faces.results ?? []).filter {
        $0.confidence >= 0.55 && $0.boundingBox.height >= 0.15
    }.max { $0.boundingBox.height < $1.boundingBox.height }
    let body = face != nil || (people.results ?? []).contains {
        $0.confidence >= 0.45 && $0.boundingBox.width * $0.boundingBox.height >= 0.07
    }
    let hands = VNDetectHumanHandPoseRequest()
    hands.maximumHandCount = 2
    try VNImageRequestHandler(cgImage: image).perform([hands])
    var count = 0
    for observation in hands.results ?? [] {
        guard let points = try? observation.recognizedPoints(.all) else { continue }
        let good = points.values.filter { $0.confidence >= 0.35 }
        guard good.count >= 5 else { continue }
        center[count * 2] = Float(good.map { $0.x }.reduce(0, +) / CGFloat(good.count))
        center[count * 2 + 1] = Float(1 - good.map { $0.y }.reduce(0, +) / CGFloat(good.count))
        count += 1
        if count == 2 { break }
    }
    let hand = count > 0
    // A hidden face alone is not an empty chair. Recheck a bent or partly
    // occluded person using an independent foreground mask.
    var empty = false
    if !body && !hand {
        let mask = VNGeneratePersonSegmentationRequest()
        mask.qualityLevel = .balanced
        mask.outputPixelFormat = kCVPixelFormatType_OneComponent8
        try VNImageRequestHandler(cgImage: image).perform([mask])
        if let pixels = mask.results?.first?.pixelBuffer,
           CVPixelBufferLockBaseAddress(pixels, .readOnly) == kCVReturnSuccess {
            defer { CVPixelBufferUnlockBaseAddress(pixels, .readOnly) }
            if let bytes = CVPixelBufferGetBaseAddress(pixels)?.assumingMemoryBound(to: UInt8.self) {
                let w = CVPixelBufferGetWidth(pixels), h = CVPixelBufferGetHeight(pixels)
                let stride = CVPixelBufferGetBytesPerRow(pixels)
                var foreground = 0
                for y in 0..<h {
                    for x in 0..<w where bytes[y * stride + x] >= 100 { foreground += 1 }
                }
                // A chair or pet can produce a small mask. Check for a body
                // pose before accepting such a scene as empty.
                let area = w * h
                if area > 0 && foreground * 100 < area {
                    empty = true
                } else if area > 0 && foreground * 5 < area {
                    let pose = VNDetectHumanBodyPoseRequest()
                    try VNImageRequestHandler(cgImage: image).perform([pose])
                    empty = !(pose.results ?? []).contains { person in
                        guard let points = try? person.recognizedPoints(.all) else { return true }
                        return points.values.filter { $0.confidence >= 0.4 }.count >= 4
                    }
                }
            }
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
    var flags: Int32 = 1
    if body || hand { flags |= 2 }
    if hand { flags |= 4 }
    if awake { flags |= 8 }
    if empty { flags |= 16 }
    if count == 2 { flags |= 32 }
    return flags
}
