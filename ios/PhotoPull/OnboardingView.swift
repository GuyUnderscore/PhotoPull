import Photos
import SwiftUI

/// First-launch intro (same layout as WebCast's): swipeable pages, Back / Next, and a last page that asks for Photos access.
struct OnboardingView: View {
    var onFinish: () -> Void

    @State private var page = UserDefaults.standard.integer(forKey: "onboardingPage")   // launch arg for screenshots
    private let lastPage = 3

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()

            VStack(spacing: 0) {
                TabView(selection: $page) {
                    IntroPage(symbol: "photo.stack",
                              title: "Meet PhotoPull",
                              text: "Copy every photo and video off this iPhone in full quality. Straight from the phone, never through iCloud.",
                              ripple: true)
                        .tag(0)
                    IntroPage(symbol: "desktopcomputer",
                              title: "To your PC",
                              text: "Plug into a Windows PC with a USB cable and open PhotoPull for Windows. It's fast, and it picks up where it left off.")
                        .tag(1)
                    IntroPage(symbol: "externaldrive",
                              title: "Or to a drive",
                              text: "No PC? Plug a USB drive or SSD into this iPhone and copy everything straight onto it.")
                        .tag(2)
                    IntroPage(symbol: "lock.shield",
                              title: "Your photos stay put",
                              text: "PhotoPull only copies. Nothing is deleted from your iPhone. Allow access to all photos so everything can be copied.")
                        .tag(3)
                }
                .tabViewStyle(.page(indexDisplayMode: .never))
                .animation(.snappy, value: page)

                HStack(spacing: 8) {
                    ForEach(0...lastPage, id: \.self) { i in
                        Capsule()
                            .fill(i == page ? Theme.accent : Theme.secondaryText.opacity(0.35))
                            .frame(width: i == page ? 22 : 8, height: 8)
                    }
                }
                .animation(.snappy, value: page)
                .padding(.bottom, 20)

                HStack(spacing: 12) {
                    if page > 0 {
                        Button { page -= 1 } label: { Text("Back").frame(maxWidth: 110) }
                            .secondaryButton()
                    }
                    Button {
                        if page < lastPage { page += 1 } else { allowAndFinish() }
                    } label: {
                        Text(page < lastPage ? "Next" : "Allow Photos").frame(maxWidth: .infinity)
                    }
                    .primaryButton()
                }
                .padding(.horizontal, 28)
                .padding(.bottom, 28)
            }
            .frame(maxWidth: 560)
        }
    }

    private func allowAndFinish() {
        PHPhotoLibrary.requestAuthorization(for: .readWrite) { _ in
            DispatchQueue.main.async { onFinish() }
        }
    }
}

private struct IntroPage: View {
    let symbol: String
    let title: String
    let text: String
    var ripple = false

    var body: some View {
        VStack(spacing: 22) {
            Spacer()
            ZStack {
                if ripple {
                    RippleView(active: false).frame(width: 300, height: 300)
                }
                Image(systemName: symbol)
                    .font(.system(size: 60, weight: .regular))
                    .foregroundStyle(Theme.accent)
                    .frame(width: 130, height: 130)
                    .card(padding: 0)
            }
            .frame(height: 220)
            Text(title)
                .font(.largeTitle.weight(.bold))
                .multilineTextAlignment(.center)
            Text(text)
                .font(.body)
                .foregroundStyle(Theme.secondaryText)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 12)
            Spacer()
            Spacer()
        }
        .padding(.horizontal, 28)
    }
}
