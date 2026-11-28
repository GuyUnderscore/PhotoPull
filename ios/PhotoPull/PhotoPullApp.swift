import SwiftUI
import UniformTypeIdentifiers

@main
struct PhotoPullApp: App {
    @StateObject private var server = PhotoServer()
    @StateObject private var drive = DriveCopier()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(server)
                .environmentObject(drive)
                .preferredColorScheme(.dark)
                .tint(Theme.accent)
        }
    }
}

/// Shows the intro on first launch, then the main screen.
struct RootView: View {
    @AppStorage("onboarded") private var onboarded = false

    var body: some View {
        Group {
            if onboarded {
                ContentView().transition(.opacity)
            } else {
                OnboardingView { withAnimation(.smooth) { onboarded = true } }.transition(.opacity)
            }
        }
    }
}

struct ContentView: View {
    @AppStorage("onboarded") private var onboarded = true
    @EnvironmentObject var server: PhotoServer
    @EnvironmentObject var drive: DriveCopier
    @Environment(\.scenePhase) private var phase
    @State private var pickingFolder = false

    private var sending: Bool { server.running && !server.currentFile.isEmpty }
    private var driveMode: Bool { drive.running || drive.finished }
    private var busy: Bool { sending || drive.running }

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()

            ScrollView {
                VStack(spacing: 20) {
                    header
                    hero
                    if driveMode {
                        driveSection
                    } else if server.running {
                        pcSection
                    } else {
                        choices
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
        .fileImporter(isPresented: $pickingFolder, allowedContentTypes: [.folder]) { result in
            if case .success(let url) = result { drive.start(folder: url) }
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
        .animation(.smooth, value: driveMode)
    }

    // MARK: - Header

    private var header: some View {
        HStack(alignment: .center) {
            VStack(alignment: .leading, spacing: 2) {
                Text("PhotoPull").font(.largeTitle.bold())
                Text("Your photos, copied safely").font(.subheadline).foregroundStyle(Theme.secondaryText)
            }
            Spacer()
            statusPill
        }
        .padding(.top, 12)
    }

    private var statusPill: some View {
        let (color, label): (Color, String) =
            drive.running ? (Theme.green, "Copying") :
            sending ? (Theme.green, "Sending") :
            server.running ? (Theme.accent, "Ready") : (Theme.secondaryText, "Idle")
        return HStack(spacing: 6) {
            Circle().fill(color).frame(width: 8, height: 8)
            Text(label).font(.footnote.weight(.semibold))
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(Theme.card, in: Capsule())
    }

    // MARK: - Hero

    private var hero: some View {
        let (icon, title, subtitle) = heroText
        return ZStack {
            RippleView(active: busy)
                .frame(height: 230)
                .opacity(busy || server.running ? 1 : 0.45)
            VStack(spacing: 10) {
                Image(systemName: icon)
                    .font(.system(size: 42, weight: .medium))
                    .foregroundStyle(busy ? Theme.green : .white)
                    .symbolEffect(.pulse, isActive: busy)
                    .contentTransition(.symbolEffect(.replace))
                Text(title).font(.title2.bold())
                Text(subtitle)
                    .font(.subheadline)
                    .foregroundStyle(Theme.secondaryText)
                    .multilineTextAlignment(.center)
                    .padding(.horizontal, 24)
            }
        }
    }

    private var heroText: (String, String, String) {
        if drive.running {
            return ("externaldrive.fill", "Copying to your drive", "Keep PhotoPull open until it's done. Don't unplug the drive.")
        }
        if drive.finished {
            return ("checkmark.circle.fill", "Drive copy finished", drive.message)
        }
        if server.running {
            if sending { return ("arrow.up.circle.fill", "Sending to your PC", "Keep this app open until your PC says it's done.") }
            return ("cable.connector", "Waiting for your PC",
                    server.status.hasPrefix("Only") ? server.status : "On your PC, open PhotoPull and click Transfer all.")
        }
        if !drive.message.isEmpty { return ("exclamationmark.triangle", "Couldn't start", drive.message) }
        if server.status.hasPrefix("Photos access") { return ("exclamationmark.triangle", "Photos access needed", server.status) }
        return ("photo.on.rectangle.angled", "Copy your photos", "Pick where they should go. Your iPhone keeps everything.")
    }

    // MARK: - Choices

    private var choices: some View {
        VStack(spacing: 14) {
            choice(icon: "desktopcomputer", title: "To your PC",
                   detail: "Plug into your Windows PC with a USB cable, then click Transfer all in PhotoPull for Windows.",
                   button: "Start") { server.start() }
            choice(icon: "externaldrive", title: "To a drive",
                   detail: "Plug a USB drive or SSD into this iPhone and pick a folder on it. No PC needed.",
                   button: "Choose drive…") { pickingFolder = true }
        }
    }

    private func choice(icon: String, title: String, detail: String, button: String, action: @escaping () -> Void) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .top, spacing: 14) {
                Image(systemName: icon)
                    .font(.title2)
                    .foregroundStyle(Theme.accent)
                    .frame(width: 32)
                VStack(alignment: .leading, spacing: 4) {
                    Text(title).font(.headline)
                    Text(detail).font(.subheadline).foregroundStyle(Theme.secondaryText)
                }
                Spacer(minLength: 0)
            }
            Button(action: action) { Text(button).frame(maxWidth: .infinity) }
                .primaryButton()
        }
        .card()
    }

    // MARK: - PC mode

    private var pcSection: some View {
        VStack(spacing: 12) {
            LazyVGrid(columns: grid, spacing: 12) {
                stat("Library", server.libraryCount >= 0 ? server.libraryCount.formatted() : "—", "photo.stack")
                stat("Sent", server.sentFiles.formatted(), "checkmark.circle")
                stat("Data", ByteCountFormatter.string(fromByteCount: server.sentBytes, countStyle: .file), "internaldrive")
                stat("Connection", sending ? "USB · active" : "USB · idle", "cable.connector.horizontal")
            }
            if !server.currentFile.isEmpty { nowCard(server.currentFile) }
        }
    }

    // MARK: - Drive mode

    private var driveSection: some View {
        VStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Label(drive.folderName, systemImage: "folder").font(.subheadline.weight(.semibold)).lineLimit(1)
                    Spacer()
                    Text(drive.total > 0 ? "\(Int(100 * Double(drive.done) / Double(drive.total)))%" : "")
                        .font(.subheadline.monospacedDigit())
                        .foregroundStyle(Theme.secondaryText)
                }
                ProgressView(value: Double(drive.done), total: Double(max(drive.total, 1)))
                if drive.running && !drive.message.isEmpty {
                    Text(drive.message).font(.footnote).foregroundStyle(Theme.secondaryText)
                }
            }
            .card()

            LazyVGrid(columns: grid, spacing: 12) {
                stat("Copied", "\(drive.done.formatted()) / \(drive.total.formatted())", "checkmark.circle")
                stat("Data", ByteCountFormatter.string(fromByteCount: drive.bytes, countStyle: .file), "internaldrive")
                stat("Speed", speedText, "speedometer")
                stat("Problems", drive.failed.formatted(), "exclamationmark.triangle")
            }
            if !drive.current.isEmpty { nowCard(drive.current) }

            if drive.running {
                Button { drive.stop() } label: { Text("Stop").frame(maxWidth: .infinity) }
                    .secondaryButton()
            } else {
                Button { drive.finished = false; drive.message = "" } label: { Text("Done").frame(maxWidth: .infinity) }
                    .primaryButton()
            }
        }
    }

    private var speedText: String {
        let secs = drive.elapsed
        guard secs > 1, drive.bytes > 0 else { return "—" }
        return ByteCountFormatter.string(fromByteCount: Int64(Double(drive.bytes) / secs), countStyle: .file) + "/s"
    }

    // MARK: - Pieces

    private var grid: [GridItem] { [GridItem(.flexible(), spacing: 12), GridItem(.flexible(), spacing: 12)] }

    private func stat(_ label: String, _ value: String, _ icon: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Label(label, systemImage: icon)
                .font(.caption.weight(.medium))
                .foregroundStyle(Theme.secondaryText)
            Text(value)
                .font(.title3.weight(.semibold))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.6)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: 14)
    }

    private func nowCard(_ file: String) -> some View {
        HStack(spacing: 10) {
            ProgressView().controlSize(.small)
            Text(file)
                .font(.footnote.monospaced())
                .lineLimit(1)
                .truncationMode(.middle)
            Spacer(minLength: 0)
        }
        .foregroundStyle(Theme.secondaryText)
        .card(padding: 14)
    }

    private var footer: some View {
        VStack(spacing: 14) {
            Label("Copies only. Nothing is deleted from your iPhone, and nothing goes through iCloud.", systemImage: "lock.shield")
                .font(.footnote)
                .foregroundStyle(Theme.secondaryText)
            if !busy {
                Button("Show intro") { withAnimation(.smooth) { onboarded = false } }
                    .font(.footnote.weight(.semibold))
            }
        }
        .padding(.top, 4)
    }
}
