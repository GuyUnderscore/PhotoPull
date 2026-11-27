import SwiftUI

/// WebCast's dark look: black background, iOS system blue, Liquid Glass cards and buttons on iOS 26+,
/// flat rounded cards before that.
enum Theme {
    static let accent = Color(red: 0.04, green: 0.52, blue: 1.0)
    static let text = Color.white
    static let secondaryText = Color.white.opacity(0.62)
    static let card = Color(red: 0.11, green: 0.11, blue: 0.12)
    static let cornerRadius: CGFloat = 14
    static let green = Color(red: 0.2, green: 0.84, blue: 0.4)
    static let amber = Color(red: 1.0, green: 0.7, blue: 0.2)

    static var hasGlass: Bool {
        if #available(iOS 26.0, *) { return true }
        return false
    }
}

extension View {
    /// Card surface: Liquid Glass on iOS 26+, a rounded rectangle before that.
    @ViewBuilder func card(padding: CGFloat = 16) -> some View {
        let shape = RoundedRectangle(cornerRadius: Theme.cornerRadius, style: .continuous)
        let padded = self.padding(padding)
        #if compiler(>=6.2)
        if #available(iOS 26.0, *) {
            padded.glassEffect(.regular, in: shape)
        } else {
            padded.background(Theme.card, in: shape)
        }
        #else
        padded.background(Theme.card, in: shape)
        #endif
    }

    /// Big call-to-action button.
    @ViewBuilder func primaryButton() -> some View {
        #if compiler(>=6.2)
        if #available(iOS 26.0, *) {
            self.buttonStyle(.glassProminent).tint(Theme.accent).controlSize(.large)
        } else {
            self.buttonStyle(FlatButtonStyle(prominent: true))
        }
        #else
        self.buttonStyle(FlatButtonStyle(prominent: true))
        #endif
    }

    /// Secondary button.
    @ViewBuilder func secondaryButton() -> some View {
        #if compiler(>=6.2)
        if #available(iOS 26.0, *) {
            self.buttonStyle(.glass).controlSize(.large)
        } else {
            self.buttonStyle(FlatButtonStyle(prominent: false))
        }
        #else
        self.buttonStyle(FlatButtonStyle(prominent: false))
        #endif
    }
}

struct FlatButtonStyle: ButtonStyle {
    let prominent: Bool

    func makeBody(configuration: Configuration) -> some View {
        let shape = RoundedRectangle(cornerRadius: 16, style: .continuous)
        configuration.label
            .font(.body.weight(.semibold))
            .padding(.horizontal, 22)
            .padding(.vertical, 12)
            .foregroundStyle(.white)
            .background(prominent ? Theme.accent : Theme.card, in: shape)
            .opacity(configuration.isPressed ? 0.75 : 1)
            .scaleEffect(configuration.isPressed ? 0.97 : 1)
            .animation(.easeOut(duration: 0.12), value: configuration.isPressed)
    }
}

/// WebCast's waiting animation: a shimmering particle cloud with soft ripples. Faster while sending.
struct RippleView: View {
    var active: Bool
    @State private var start = Date()

    private static let dots: [(ox: Double, oy: Double, size: Double, tw: Double, ph: Double)] = {
        var seed: UInt64 = 5
        func rnd() -> Double {
            seed = seed &* 6364136223846793005 &+ 1442695040888963407
            return Double(seed >> 11) / Double(1 << 53)
        }
        return (0..<160).map { _ in
            let r = rnd().squareRoot(), a = rnd() * .pi * 2
            return (r * cos(a), r * sin(a), 0.7 + pow(rnd(), 2) * 1.8, 2 + rnd() * 4, rnd() * .pi * 2)
        }
    }()

    var body: some View {
        TimelineView(.animation) { timeline in
            let t = timeline.date.timeIntervalSince(start) * (active ? 2.2 : 1)
            Canvas { gc, size in
                let c = CGPoint(x: size.width / 2, y: size.height / 2)
                let R = min(size.width, size.height) * 0.3
                let cool = Color(red: 0.71, green: 0.80, blue: 1.0)
                let warm = active ? Theme.green : Color(red: 1.0, green: 0.84, blue: 0.69)
                gc.blendMode = .plusLighter
                for i in 0..<3 {
                    let x = (t / 2.6 + Double(i) / 3).truncatingRemainder(dividingBy: 1)
                    let r = R * (0.9 + x * 0.9)
                    gc.stroke(Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: r * 2, height: r * 2)),
                              with: .color(Color.white.opacity(0.25 * (1 - x))), lineWidth: 1)
                }
                gc.fill(Path(ellipseIn: CGRect(x: c.x - R * 1.6, y: c.y - R * 1.6, width: R * 3.2, height: R * 3.2)),
                        with: .radialGradient(Gradient(colors: [warm.opacity(0.18), warm.opacity(0)]), center: c, startRadius: 0, endRadius: R * 1.6))
                for d in Self.dots {
                    let p = CGPoint(x: c.x + d.ox * R * 0.8 + 3 * sin(t * 1.3 + d.ph), y: c.y + d.oy * R * 0.8 + 3 * cos(t * 1.1 + d.ph))
                    let a = 0.55 + 0.45 * sin(t * d.tw + d.ph)
                    gc.fill(Path(ellipseIn: CGRect(x: p.x - d.size, y: p.y - d.size, width: d.size * 2, height: d.size * 2)),
                            with: .color((Int(d.ph * 10) % 3 == 0 ? cool : warm).opacity(a)))
                }
            }
        }
    }
}
