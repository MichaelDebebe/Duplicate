import Darwin
import Foundation
import UIKit

/// Listens on TCP port 47800 with a plain BSD socket. Over USB the Windows host reaches
/// this port through Apple's usbmux service; such connections arrive on the device's
/// loopback interface, which plain sockets accept reliably (the same approach as peertalk).
final class StreamServer: ObservableObject {
    static let port: UInt16 = 47800

    @Published var status = "Startar..."
    @Published var isStreaming = false

    weak var videoView: VideoView?

    private let decoder = H264Decoder()
    private let sendQueue = DispatchQueue(label: "duetpad.send")
    private let lock = NSLock()
    private var clientFD: Int32 = -1 // guarded by lock
    private var started = false

    func start() {
        guard !started else { return }
        started = true
        decoder.onSampleBuffer = { [weak self] sample in
            DispatchQueue.main.async { self?.videoView?.enqueue(sample) }
        }
        signal(SIGPIPE, SIG_IGN) // a vanished peer must not kill the app
        let thread = Thread { [weak self] in self?.acceptLoop() }
        thread.name = "duetpad.accept"
        thread.start()
    }

    // MARK: - Listening

    private func makeListener() -> Int32? {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return nil }
        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = Self.port.bigEndian
        addr.sin_addr.s_addr = INADDR_ANY // loopback (USB) and Wi-Fi (--ip)
        let bound = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bound == 0, listen(fd, 4) == 0 else {
            let err = String(cString: strerror(errno))
            close(fd)
            setStatus("Kunde inte lyssna på port \(Self.port): \(err)", streaming: false)
            return nil
        }
        return fd
    }

    private func acceptLoop() {
        while true {
            guard let listener = makeListener() else { sleep(2); continue }
            setStatus("Väntar på datorn...", streaming: false)
            while true {
                let fd = accept(listener, nil, nil)
                if fd < 0 {
                    if errno == EINTR || errno == ECONNABORTED { continue }
                    break // listener broke (e.g. after background); recreate it
                }
                var one: Int32 = 1
                setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &one, socklen_t(MemoryLayout<Int32>.size))
                setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
                // Only one computer at a time; newest wins.
                lock.lock()
                let old = clientFD
                clientFD = fd
                lock.unlock()
                if old >= 0 { shutdown(old, SHUT_RDWR) }
                let reader = Thread { [weak self] in self?.session(fd) }
                reader.name = "duetpad.session"
                reader.start()
            }
            close(listener)
        }
    }

    // MARK: - One connection

    private func session(_ fd: Int32) {
        decoder.reset()
        setStatus("Ansluten", streaming: false)
        sendHello()
        var receivingVideo = false
        while true {
            guard let header = readExactly(fd, 5) else { break }
            let type = header[0]
            let length = Int(header.readBE32(at: 1))
            guard length <= 16 * 1024 * 1024 else { break }
            guard let payload = length == 0 ? Data() : readExactly(fd, length) else { break }
            switch MessageType(rawValue: type) {
            case .videoConfig where payload.count >= 8:
                let size = CGSize(width: Int(payload.readBE32(at: 0)), height: Int(payload.readBE32(at: 4)))
                DispatchQueue.main.async { self.videoView?.videoSize = size }
            case .videoFrame:
                decoder.decode(accessUnit: payload)
                if !receivingVideo {
                    receivingVideo = true
                    setStatus("Visar skärm", streaming: true)
                }
            default:
                break
            }
        }
        lock.lock()
        let wasCurrent = clientFD == fd
        if wasCurrent { clientFD = -1 }
        lock.unlock()
        close(fd)
        if wasCurrent {
            setStatus("Väntar på datorn...", streaming: false)
            DispatchQueue.main.async { self.videoView?.clear() }
        }
    }

    private func readExactly(_ fd: Int32, _ count: Int) -> Data? {
        var data = Data(count: count)
        var got = 0
        let ok = data.withUnsafeMutableBytes { buf -> Bool in
            guard let base = buf.baseAddress else { return false }
            while got < count {
                let n = recv(fd, base + got, count - got, 0)
                if n > 0 { got += n }
                else if n < 0 && errno == EINTR { continue }
                else { return false }
            }
            return true
        }
        return ok ? data : nil
    }

    // MARK: - Sending

    private func sendHello() {
        DispatchQueue.main.async {
            let bounds = self.videoView?.bounds ?? UIScreen.main.bounds
            let scale = UIScreen.main.nativeScale
            var p = Data()
            p.appendBE(UInt32(bounds.width * scale))
            p.appendBE(UInt32(bounds.height * scale))
            self.send(makeMessage(.hello, p))
        }
    }

    func sendTouch(phase: TouchPhase, id: UInt8, point: CGPoint) {
        var p = Data([phase.rawValue, id])
        p.appendBE(Float(point.x).bitPattern)
        p.appendBE(Float(point.y).bitPattern)
        send(makeMessage(.touch, p))
    }

    private func send(_ data: Data) {
        sendQueue.async {
            self.lock.lock()
            let fd = self.clientFD
            self.lock.unlock()
            guard fd >= 0 else { return }
            data.withUnsafeBytes { buf in
                guard let base = buf.baseAddress else { return }
                var sent = 0
                while sent < data.count {
                    let n = Darwin.send(fd, base + sent, data.count - sent, 0)
                    if n > 0 { sent += n }
                    else if n < 0 && errno == EINTR { continue }
                    else { return }
                }
            }
        }
    }

    private func setStatus(_ text: String, streaming: Bool) {
        DispatchQueue.main.async {
            self.status = text
            self.isStreaming = streaming
        }
    }
}
