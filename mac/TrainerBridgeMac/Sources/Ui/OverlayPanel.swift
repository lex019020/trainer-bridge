import AppKit
import SwiftUI

final class OverlayModel: ObservableObject {
    @Published var snapshot: BridgeSnapshot
    init(snapshot: BridgeSnapshot) { self.snapshot = snapshot }
}

struct OverlayHUDView: View {
    @ObservedObject var model: OverlayModel

    var body: some View {
        let s = model.snapshot
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                // Big Gear or ERG display
                if s.mode == .erg {
                    VStack(alignment: .leading, spacing: 0) {
                        Text("\(s.targetPowerW ?? 0) W")
                            .font(.system(size: 32, weight: .heavy, design: .rounded))
                            .foregroundColor(.white)
                        Text("\(s.ergIntensityPct)%")
                            .font(.system(size: 12, weight: .semibold, design: .monospaced))
                            .foregroundColor(.orange)
                    }
                } else {
                    HStack(alignment: .firstTextBaseline, spacing: 2) {
                        Text("\(s.gear)")
                            .font(.system(size: 38, weight: .heavy, design: .rounded))
                            .foregroundColor(.white)
                        Text("/\(s.gearCount)")
                            .font(.system(size: 14, weight: .semibold, design: .rounded))
                            .foregroundColor(.white.opacity(0.55))
                    }
                }

                Spacer(minLength: 6)

                VStack(alignment: .trailing, spacing: 3) {
                    Text(s.menuControlMode ? "MENU" : s.mode.rawValue)
                        .font(.system(size: 11, weight: .bold, design: .rounded))
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(modeColor(s).opacity(0.85))
                        .foregroundColor(.white)
                        .cornerRadius(5)

                    Text("\(s.powerW) W · \(s.cadenceRpm) rpm")
                        .font(.system(size: 12, weight: .semibold, design: .monospaced))
                        .foregroundColor(.white.opacity(0.9))

                    if s.mode == .sim {
                        Text(String(format: "%.1f%% · %.1f km/h", s.gradePercent, s.speedKmh))
                            .font(.system(size: 10, weight: .medium, design: .monospaced))
                            .foregroundColor(.white.opacity(0.65))
                    }
                }
            }

            if s.holdProgress > 0.12 {
                VStack(alignment: .leading, spacing: 2) {
                    ProgressView(value: s.holdProgress)
                        .tint(.pink)
                    Text(s.holdLabel)
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundColor(.pink)
                }
            } else if !s.lastAction.isEmpty {
                Text(s.lastAction)
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(.cyan)
                    .lineLimit(1)
            }

            // Compact link dots: Trainer, Right Click, Left Click, DirCon, OBC
            HStack(spacing: 8) {
                dot("D500", stateColor(s.trainerState))
                dot(batLabel("R", s.rightBattery), stateColor(s.rightClickState))
                dot(batLabel("L", s.leftBattery), stateColor(s.leftClickState))
                dot("MW", s.dirConClients > 0 ? .green : .red)
                dot("OBC", s.obcClients > 0 ? .green : .orange)
            }
            .font(.system(size: 10, weight: .semibold, design: .monospaced))
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .frame(width: 245)
        .background(Color.black.opacity(0.76))
        .overlay(
            RoundedRectangle(cornerRadius: 12)
                .stroke(Color.white.opacity(0.18), lineWidth: 1)
        )
        .cornerRadius(12)
    }

    private func dot(_ label: String, _ color: Color) -> some View {
        HStack(spacing: 3) {
            Circle()
                .fill(color)
                .frame(width: 7, height: 7)
            Text(label)
                .foregroundColor(.white.opacity(0.85))
        }
    }

    private func batLabel(_ prefix: String, _ pct: Int?) -> String {
        if let pct { return "\(prefix)\(pct)%" }
        return prefix
    }

    private func stateColor(_ state: LinkState) -> Color {
        switch state {
        case .connected: return .green
        case .reconnecting: return .yellow
        case .disconnected: return .red
        }
    }

    private func modeColor(_ s: BridgeSnapshot) -> Color {
        if s.menuControlMode { return .purple }
        switch s.mode {
        case .sim: return .blue
        case .flat: return .teal
        case .erg: return .orange
        case .sprint: return .red
        }
    }
}

public final class OverlayPanel: NSPanel {
    private let model: OverlayModel

    public var isLocked: Bool = true {
        didSet {
            ignoresMouseEvents = isLocked
            isMovableByWindowBackground = !isLocked
        }
    }

    public init(initial: BridgeSnapshot, origin: CGPoint?) {
        self.model = OverlayModel(snapshot: initial)
        let rect = NSRect(x: origin?.x ?? 24, y: origin?.y ?? 48, width: 245, height: 108)
        super.init(
            contentRect: rect,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .statusBar
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        ignoresMouseEvents = true
        isMovableByWindowBackground = false
        hidesOnDeactivate = false

        let host = NSHostingView(rootView: OverlayHUDView(model: model))
        host.frame = NSRect(origin: .zero, size: rect.size)
        host.autoresizingMask = [.width, .height]
        contentView = host
    }

    public func update(_ snap: BridgeSnapshot) {
        model.snapshot = snap
    }
}
