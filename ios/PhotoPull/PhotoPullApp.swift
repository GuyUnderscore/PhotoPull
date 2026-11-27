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

    var body: some View {
        VStack(spacing: 18) {
            Text("PhotoPull").font(.largeTitle.bold())

            Text(server.status)
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity)

            if server.libraryCount >= 0 {
                Text("\(server.libraryCount) items in your library")
            }

            Text("Sent \(server.sentFiles) files (\(ByteCountFormatter.string(fromByteCount: server.sentBytes, countStyle: .file)))")
                .monospacedDigit()

            if !server.running {
                Button("Start") { server.start() }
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
}
