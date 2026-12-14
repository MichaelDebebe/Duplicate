import Foundation

/// Same wire format as the Windows host (host/Protocol.cs):
/// [u8 type][u32 big-endian payload length][payload]
enum MessageType: UInt8 {
    case videoConfig = 0x01 // u32 width, u32 height
    case videoFrame = 0x02  // H.264 access unit, Annex-B
    case hello = 0x10       // u32 width px, u32 height px
    case touch = 0x11       // u8 phase, u8 id, f32 x, f32 y (normalized, big-endian)
}

enum TouchPhase: UInt8 {
    case down = 0, move = 1, up = 2, cancel = 3
}

extension Data {
    mutating func appendBE(_ v: UInt32) {
        var be = v.bigEndian
        Swift.withUnsafeBytes(of: &be) { append(contentsOf: $0) }
    }

    func readBE32(at offset: Int) -> UInt32 {
        var v: UInt32 = 0
        for i in 0..<4 { v = (v << 8) | UInt32(self[startIndex + offset + i]) }
        return v
    }
}

func makeMessage(_ type: MessageType, _ payload: Data) -> Data {
    var d = Data([type.rawValue])
    d.appendBE(UInt32(payload.count))
    d.append(payload)
    return d
}
