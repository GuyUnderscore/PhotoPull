import SwiftUI

@main
struct PhotoPullApp: App {
    @StateObject private var server = PhotoServer()

    var body: some Scene {
        WindowGroup {
            ContentView().environmentObject(server)
        }
    }
}

struct ContentView: View {
    @EnvironmentObject var server: PhotoServer
    @Environment(\.scenePhase) private var phase

    private var sending: Bool { server.running && !server.currentFile.isEmpty }

    private var icon: String {
        if !server.running { return "pause.circle" }
        return sending ? "arrow.up.circle.fill" : "cable.connector"
    }

    private var tint: Color {
        if !server.running { return .secondary }
        return sending ? .green : .blue
    }

    var body: some View {
        VStack(spacing: 20) {
            Text("PhotoPull").font(.largeTitle.bold())

            Image(systemName: icon)
                .font(.system(size: 72))
                .foregroundStyle(tint)
                .symbolEffect(.pulse, isActive: sending)
                .frame(height: 100)

            Text(sending ? "Sending to your PC…" : server.status)
                .font(.headline)
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity)

            VStack(spacing: 8) {
                if server.libraryCount >= 0 {
                    row("Library", "\(server.libraryCount) items")
                }
                row("Sent", "\(server.sentFiles) files")
                row("Data", ByteCountFormatter.string(fromByteCount: server.sentBytes, countStyle: .file))
                if !server.currentFile.isEmpty {
                    row("Now", server.currentFile)
                }
            }
            .padding()
            .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 14))

            if !server.running {
                Button {
                    server.start()
                } label: {
                    Text("Start").font(.title3.bold()).frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
            }

            Spacer()

            Text("Keep this app open with the screen on while your PC copies. Plug in the cable and tap Trust if asked.")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .padding(24)
        .onAppear { UIApplication.shared.isIdleTimerDisabled = true }
        .onChange(of: phase) { _, newPhase in
            // iOS can close the listening socket while the app is in the background; reopen it on return.
            if newPhase == .active { server.restartIfNeeded() }
        }
    }

    private func row(_ label: String, _ value: String) -> some View {
        HStack {
            Text(label).foregroundStyle(.secondary)
            Spacer()
            Text(value).monospacedDigit().lineLimit(1).truncationMode(.middle)
        }
    }
}
