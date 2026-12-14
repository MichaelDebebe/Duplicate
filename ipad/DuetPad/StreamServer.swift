import Foundation
import Network
import UIKit

/// Listens on TCP port 47800. Over USB the Windows host reaches this port through
/// Apple's usbmux service, so no Wi-Fi or network setup is needed.
final class StreamServer: ObservableObject {
    static let port: NWEndpoint.Port = 47800

    @Published var status = "Startar..."
    @Published var isStreaming = false

    weak var videoView: VideoView?

    private let queue = DispatchQueue(label: "duetpad.network")
    private var listener: NWListener?
    private var connection: NWConnection?
    private let decoder = H264Decoder()
    private var receivingVideo = false // only touched on `queue`

    func start() {
        decoder.onSampleBuffer = { [weak self] sample in
            DispatchQueue.main.async { self?.videoView?.enqueue(sample) }
        }
        startListener()
    }

    private func startListener() {
        do {
            let params = NWParameters.tcp
            params.allowLocalEndpointReuse = true
            if let tcp = params.defaultProtocolStack.transportProtocol as? NWProtocolTCP.Options {
                tcp.noDelay = true
            }
            let listener = try NWListener(using: params, on: Self.port)
            listener.newConnectionHandler = { [weak self] conn in self?.accept(conn) }
            listener.stateUpdateHandler = { [weak self] state in
                switch state {
                case .ready: self?.setStatus("Väntar på datorn...", streaming: false)
                case .failed(let error):
                    self?.setStatus("Lyssnaren misslyckades: \(error)", streaming: false)
                    self?.listener?.cancel()
                    self?.queue.asyncAfter(deadline: .now() + 1) { self?.startListener() }
                default: break
                }
            }
            listener.start(queue: queue)
            self.listener = listener
        } catch {
            setStatus("Kunde inte lyssna: \(error)", streaming: false)
        }
    }

    private func accept(_ conn: NWConnection) {
        connection?.cancel() // only one computer at a time; newest wins
        connection = conn
        receivingVideo = false
        decoder.reset()
        conn.stateUpdateHandler = { [weak self, weak conn] state in
            guard let self, let conn, conn === self.connection else { return }
            switch state {
            case .ready:
                self.setStatus("Ansluten", streaming: false)
                self.sendHello()
                self.receiveHeader(on: conn)
            case .failed, .cancelled:
                self.connectionLost(conn)
            default: break
            }
        }
        conn.start(queue: queue)
    }

    private func connectionLost(_ conn: NWConnection) {
        guard conn === connection else { return }
        connection = nil
        setStatus("Väntar på datorn...", streaming: false)
        DispatchQueue.main.async { self.videoView?.clear() }
    }

    private func receiveHeader(on conn: NWConnection) {
        conn.receive(minimumIncompleteLength: 5, maximumLength: 5) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            guard let data, data.count == 5, error == nil else {
                if isComplete || error != nil { conn.cancel(); self.connectionLost(conn) }
                else { self.receiveHeader(on: conn) }
                return
            }
            let type = data[data.startIndex]
            let length = Int(data.readBE32(at: 1))
            if length == 0 {
                self.handle(type: type, payload: Data())
                self.receiveHeader(on: conn)
                return
            }
            conn.receive(minimumIncompleteLength: length, maximumLength: length) { payload, _, _, error in
                guard let payload, payload.count == length, error == nil else {
                    conn.cancel(); self.connectionLost(conn); return
                }
                self.handle(type: type, payload: payload)
                self.receiveHeader(on: conn)
            }
        }
    }

    private func handle(type: UInt8, payload: Data) {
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
        queue.async {
            self.connection?.send(content: data, completion: .contentProcessed { _ in })
        }
    }

    private func setStatus(_ text: String, streaming: Bool) {
        DispatchQueue.main.async {
            self.status = text
            self.isStreaming = streaming
        }
    }
}
