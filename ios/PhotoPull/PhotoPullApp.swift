import SwiftUI

@main
struct PhotoPullApp: App {
    @StateObject private var server = PhotoServer()

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(server)
                .preferredColorScheme(.dark)
                .tint(Theme.accent)
        }
    }
}

struct ContentView: View {
    @EnvironmentObject var server: PhotoServer
    @Environment(\.scenePhase) private var phase

    private var sending: Bool { server.running && !server.currentFile.isEmpty }

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()

            ScrollView {
                VStack(spacing: 20) {
                    header
                    hero
                    if server.running {
                        stats
                    } else {
                        steps
                        Button { server.start() } label: {
                            Text("Start").frame(maxWidth: .infinity)
                        }
                        .primaryButton()
                    }
                    footer
                }
                .padding(.horizontal, 20)
                .padding(.bottom, 30)
                .frame(maxWidth: 560)
                .frame(maxWidth: .infinity)
            }
            .scrollIndicators(.hidden)
        }
        .onAppear {
            UIApplication.shared.isIdleTimerDisabled = true
            server.applyDemoIfRequested()
        }
        .onChange(of: phase) { _, newPhase in
            guard newPhase == .active else { return }
            UIApplication.shared.isIdleTimerDisabled = true   // iOS can reset this while we're in the background
            server.restartIfNeeded()                         // and close the listening socket
        }
        .animation(.smooth, value: server.running)
        .animation(.smooth, value: sending)
    }

    // MARK: - Header

    private var header: some View {
        HStack(alignment: .center) {
            VStack(alignment: .leading, spacing: 2) {
                Text("PhotoPull").font(.largeTitle.bold())
                Text("Your photos, copied to your PC").font(.subheadline).foregroundStyle(Theme.secondaryText)
            }
            Spacer()
            statusPill
        }
        .padding(.top, 12)
    }

    private var statusPill: some View {
        let (color, label): (Color, String) =
            !server.running ? (Theme.secondaryText, "Off") :
            sending ? (Theme.green, "Sending") : (Theme.accent, "Ready")
        return HStack(spacing: 6) {
            Circle().fill(color).frame(width: 8, height: 8)
            Text(label).font(.footnote.weight(.semibold))
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(Theme.card, in: Capsule())
    }

    // MARK: - Hero

    private var heroIcon: String {
        if !server.running { return "photo.on.rectangle.angled" }
        return sending ? "arrow.up.circle.fill" : "cable.connector"
    }

    private var heroTitle: String {
        if !server.running { return "Ready when you are" }
        return sending ? "Sending to your PC" : "Waiting for your PC"
    }

    private var heroSubtitle: String {
        if !server.running { return server.status }
        if sending { return "Keep this app open until your PC says it's done." }
        return server.status.hasPrefix("Only") ? server.status : "On your PC, open PhotoPull and click Transfer all."
    }

    private var hero: some View {
        ZStack {
            RippleView(active: sending)
                .frame(height: 250)
                .opacity(server.running ? 1 : 0.45)
            VStack(spacing: 10) {
                Image(systemName: heroIcon)
                    .font(.system(size: 42, weight: .medium))
                    .foregroundStyle(sending ? Theme.green : .white)
                    .symbolEffect(.pulse, isActive: sending)
                    .contentTransition(.symbolEffect(.replace))
                Text(heroTitle).font(.title2.bold())
                Text(heroSubtitle)
                    .font(.subheadline)
                    .foregroundStyle(Theme.secondaryText)
                    .multilineTextAlignment(.center)
                    .padding(.horizontal, 24)
            }
        }
    }

    // MARK: - While running

    private var stats: some View {
        VStack(spacing: 12) {
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 12), GridItem(.flexible(), spacing: 12)], spacing: 12) {
                stat("Library", server.libraryCount >= 0 ? server.libraryCount.formatted() : "—", "photo.stack")
                stat("Sent", server.sentFiles.formatted(), "checkmark.circle")
                stat("Data", ByteCountFormatter.string(fromByteCount: server.sentBytes, countStyle: .file), "internaldrive")
                stat("Connection", sending ? "USB · active" : "USB · idle", "cable.connector.horizontal")
            }
            if !server.currentFile.isEmpty {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text(server.currentFile)
                        .font(.footnote.monospaced())
                        .lineLimit(1)
                        .truncationMode(.middle)
                    Spacer(minLength: 0)
                }
                .foregroundStyle(Theme.secondaryText)
                .card(padding: 14)
            }
        }
    }

    private func stat(_ label: String, _ value: String, _ icon: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Label(label, systemImage: icon)
                .font(.caption.weight(.medium))
                .foregroundStyle(Theme.secondaryText)
            Text(value)
                .font(.title3.weight(.semibold))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: 14)
    }

    // MARK: - Before starting

    private var steps: some View {
        VStack(alignment: .leading, spacing: 14) {
            step(1, "Plug your iPhone into your PC with a USB cable. Tap Trust if asked.")
            step(2, "Tap Start below and allow access to all photos.")
            step(3, "On your PC, open PhotoPull and click Transfer all.")
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card()
    }

    private func step(_ n: Int, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Text("\(n)")
                .font(.footnote.weight(.bold))
                .foregroundStyle(.white)
                .frame(width: 24, height: 24)
                .background(Theme.accent, in: Circle())
            Text(text).font(.subheadline)
            Spacer(minLength: 0)
        }
    }

    private var footer: some View {
        Label("Copies only. Nothing is deleted from your iPhone, and nothing goes through iCloud.", systemImage: "lock.shield")
            .font(.footnote)
            .foregroundStyle(Theme.secondaryText)
            .padding(.top, 4)
    }
}
