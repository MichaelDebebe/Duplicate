import SwiftUI

@main
struct DuetPadApp: App {
    var body: some Scene {
        WindowGroup {
            ContentView()
        }
    }
}

struct ContentView: View {
    @StateObject private var server = StreamServer()

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            VideoViewRepresentable(server: server)
                .ignoresSafeArea()
            if !server.isStreaming {
                VStack(spacing: 12) {
                    Image(systemName: "display.2").font(.system(size: 64))
                    Text("DuetPad").font(.largeTitle.bold())
                    Text(server.status).font(.title3)
                    Text("Koppla in iPaden med USB-kabel och starta DuetHost på datorn.")
                        .font(.body).foregroundColor(.gray)
                }
                .foregroundColor(.white)
                .multilineTextAlignment(.center)
                .padding()
                .allowsHitTesting(false)
            }
        }
        .statusBarHidden(true)
        .persistentSystemOverlays(.hidden)
        .onAppear {
            UIApplication.shared.isIdleTimerDisabled = true // screen must not lock while used as a monitor
            server.start()
        }
    }
}

struct VideoViewRepresentable: UIViewRepresentable {
    let server: StreamServer

    func makeUIView(context: Context) -> VideoView {
        let view = VideoView()
        server.videoView = view
        view.onTouch = { [weak server] phase, id, point in server?.sendTouch(phase: phase, id: id, point: point) }
        return view
    }

    func updateUIView(_ uiView: VideoView, context: Context) {}
}
