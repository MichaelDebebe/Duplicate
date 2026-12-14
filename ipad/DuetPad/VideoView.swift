import AVFoundation
import UIKit

/// Shows the decoded video and reports touches as coordinates in the video (0...1).
final class VideoView: UIView {
    override class var layerClass: AnyClass { AVSampleBufferDisplayLayer.self }
    private var displayLayer: AVSampleBufferDisplayLayer { layer as! AVSampleBufferDisplayLayer }

    var videoSize: CGSize = .zero
    var onTouch: ((TouchPhase, UInt8, CGPoint) -> Void)?
    private var touchIDs: [ObjectIdentifier: UInt8] = [:]

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .black
        isMultipleTouchEnabled = true
        displayLayer.videoGravity = .resizeAspect
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    func enqueue(_ sample: CMSampleBuffer) {
        if displayLayer.status == .failed { displayLayer.flush() }
        displayLayer.enqueue(sample)
    }

    func clear() {
        displayLayer.flushAndRemoveImage()
    }

    /// The rectangle the picture actually occupies (letterboxed inside the view).
    private var videoRect: CGRect {
        guard videoSize.width > 0, videoSize.height > 0 else { return bounds }
        return AVMakeRect(aspectRatio: videoSize, insideRect: bounds)
    }

    private func report(_ touches: Set<UITouch>, _ phase: TouchPhase) {
        let rect = videoRect
        for touch in touches {
            let key = ObjectIdentifier(touch)
            let id: UInt8
            if phase == .down {
                let used = Set(touchIDs.values)
                guard let free = (0..<10).map(UInt8.init).first(where: { !used.contains($0) }) else { continue }
                touchIDs[key] = free
                id = free
            } else {
                guard let existing = touchIDs[key] else { continue }
                id = existing
            }
            let p = touch.location(in: self)
            let normalized = CGPoint(x: (p.x - rect.minX) / rect.width, y: (p.y - rect.minY) / rect.height)
            onTouch?(phase, id, normalized)
            if phase == .up || phase == .cancel { touchIDs[key] = nil }
        }
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) { report(touches, .down) }
    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) { report(touches, .move) }
    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) { report(touches, .up) }
    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) { report(touches, .cancel) }
}
