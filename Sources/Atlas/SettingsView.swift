import SwiftUI

// MARK: - Theme (pure black, white type, hairline borders — no grey fills)

enum Theme {
    static let background = Color.black
    static let hairline = Color.white.opacity(0.10)
    static let text = Color.white
    static let secondary = Color.white.opacity(0.56)
    static let tertiary = Color.white.opacity(0.34)
    static let good = Color(red: 0.30, green: 0.85, blue: 0.50)
}

// MARK: - Settings

struct SettingsView: View {
    @ObservedObject var controller: AppController
    @State private var apiKeyDraft = ""
    @State private var hasSavedKey = Keychain.loadAPIKey() != nil
    @State private var justSaved = false
    @AppStorage("effort") private var effort = "medium"
    @AppStorage("model") private var model = ClaudeAgent.defaultModel

    var body: some View {
        ScrollView(showsIndicators: false) {
            VStack(alignment: .leading, spacing: 18) {
                header
                    .padding(.top, 34) // room for the transparent title bar

                Card(title: "Shortcuts") {
                    ShortcutRow(title: "Dictate", detail: "hold") { Keycap("right ⌘") }
                    Divider().overlay(Theme.hairline)
                    ShortcutRow(title: "Hands-free dictation", detail: "double-tap, tap to finish") {
                        Keycap("right ⌘"); Keycap("right ⌘")
                    }
                    Divider().overlay(Theme.hairline)
                    ShortcutRow(title: "Ask Claude or have it do anything", detail: "hold both") {
                        Keycap("right ⌘"); Text("+").foregroundStyle(Theme.tertiary); Keycap("right ⌥")
                    }
                    Divider().overlay(Theme.hairline)
                    ShortcutRow(title: "Stop", detail: nil) { Keycap("esc") }
                }


                Card(title: "Claude") {
                    VStack(alignment: .leading, spacing: 8) {
                        FieldLabel("API key")
                        HStack(spacing: 10) {
                            SecureField("", text: $apiKeyDraft,
                                        prompt: Text(hasSavedKey ? "Saved in Keychain · paste to replace" : "sk-ant-…")
                                            .foregroundColor(Theme.tertiary))
                                .modifier(BlackField())
                            PillButton(title: justSaved ? "Saved" : "Save", primary: true) {
                                let trimmed = apiKeyDraft.trimmingCharacters(in: .whitespacesAndNewlines)
                                guard !trimmed.isEmpty else { return }
                                hasSavedKey = Keychain.saveAPIKey(trimmed)
                                apiKeyDraft = ""
                                justSaved = true
                                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { justSaved = false }
                            }
                            .disabled(apiKeyDraft.isEmpty)
                            .opacity(apiKeyDraft.isEmpty && !justSaved ? 0.4 : 1)
                        }
                        if hasSavedKey {
                            StatusText(ok: true, text: "Key saved")
                        }
                    }

                    VStack(alignment: .leading, spacing: 8) {
                        FieldLabel("Model")
                        SegmentedPills(
                            options: [("claude-haiku-5-5", "Haiku 5.5"),
                                      ("claude-sonnet-5-5", "Sonnet 5.5"),
                                      ("claude-opus-5-5", "Opus 5.5")],
                            selection: $model
                        )
                        Text(modelHint)
                            .font(.system(size: 11))
                            .foregroundStyle(Theme.tertiary)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    VStack(alignment: .leading, spacing: 8) {
                        FieldLabel("Effort")
                        SegmentedPills(
                            options: [("low", "Fast"), ("medium", "Balanced"), ("high", "Careful")],
                            selection: $effort
                        )
                    }
                }

                Card(title: "Permissions") {
                    PermissionRow(title: "Microphone", reason: "Hear you while you hold the key",
                                  granted: controller.permissions.microphone, anchor: "Privacy_Microphone")
                    Divider().overlay(Theme.hairline)
                    PermissionRow(title: "Accessibility", reason: "Paste text, click and type for you",
                                  granted: controller.permissions.accessibility, anchor: "Privacy_Accessibility")
                    Divider().overlay(Theme.hairline)
                    PermissionRow(title: "Input Monitoring", reason: "Notice the right ⌘ / ⌥ shortcuts",
                                  granted: controller.permissions.inputMonitoring, anchor: "Privacy_ListenEvent")
                    Divider().overlay(Theme.hairline)
                    PermissionRow(title: "Screen Recording", reason: "See your screen when you ask",
                                  granted: controller.permissions.screenRecording, anchor: "Privacy_ScreenCapture")
                }

                HStack {
                    Text("Speech never leaves your Mac. Only “ask” requests go to Claude.")
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.tertiary)
                    Spacer()
                    Button("Refresh") { controller.refreshPermissions() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(Theme.secondary)
                }
                .padding(.horizontal, 4)
                .padding(.bottom, 22)
            }
            .padding(.horizontal, 22)
        }
        .frame(width: 500, height: 700)
        .background(Theme.background)
        .preferredColorScheme(.dark)
        .onAppear { controller.refreshPermissions() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            controller.refreshPermissions()
        }
    }

    private var modelHint: String {
        switch model {
        case "claude-haiku-5-5":
            return "Cheapest by far ($0.10 / $0.50 per M tokens). Great for questions and pointing; less reliable on long multi-step tasks."
        case "claude-opus-5-5":
            return "Most capable ($4 / $20 per M tokens). Worth it for long, tricky tasks."
        default:
            return "Recommended. Half Opus's price ($2 / $10 per M tokens) and strong at controlling apps."
        }
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 14) {
            AtlasMark(size: 40)
            VStack(alignment: .leading, spacing: 3) {
                Text("Atlas")
                    .font(.system(size: 24, weight: .semibold, design: .rounded))
                    .foregroundStyle(Theme.text)
                Text("Talk to your Mac. Speech runs on-device.")
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.secondary)
            }
            Spacer()
            ModelBadge(status: controller.speechModelStatus)
        }
    }
}

// MARK: - Components

/// The Atlas mark: a white ring with a glowing core — the notch "eye".
struct AtlasMark: View {
    let size: CGFloat

    var body: some View {
        ZStack {
            Circle()
                .stroke(Color.white.opacity(0.9), lineWidth: size * 0.06)
            Circle()
                .fill(Color.white)
                .frame(width: size * 0.32, height: size * 0.32)
                .shadow(color: .white.opacity(0.8), radius: size * 0.18)
        }
        .frame(width: size, height: size)
    }
}

struct Card<Content: View>: View {
    let title: String
    @ViewBuilder let content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(title.uppercased())
                .font(.system(size: 10.5, weight: .semibold))
                .tracking(1.4)
                .foregroundStyle(Theme.tertiary)
            content
        }
        .padding(18)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 16, style: .continuous).fill(Theme.background))
        .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous).stroke(Theme.hairline, lineWidth: 1))
    }
}

struct ShortcutRow<Keys: View>: View {
    let title: String
    let detail: String?
    @ViewBuilder let keys: Keys

    var body: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                if let detail {
                    Text(detail).font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                }
            }
            Spacer()
            HStack(spacing: 6) { keys }
        }
    }
}

struct Keycap: View {
    let label: String
    init(_ label: String) { self.label = label }

    var body: some View {
        Text(label)
            .font(.system(size: 11.5, weight: .medium, design: .rounded))
            .foregroundStyle(Theme.text)
            .padding(.horizontal, 9)
            .padding(.vertical, 5)
            .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(Color.black))
            .overlay(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .stroke(Color.white.opacity(0.22), lineWidth: 1)
            )
            // A slightly heavier bottom edge so it reads as a physical key.
            .shadow(color: .white.opacity(0.12), radius: 0, x: 0, y: 1.5)
    }
}

struct FieldLabel: View {
    let text: String
    init(_ text: String) { self.text = text }
    var body: some View {
        Text(text).font(.system(size: 12, weight: .medium)).foregroundStyle(Theme.secondary)
    }
}

struct BlackField: ViewModifier {
    @FocusState private var focused: Bool

    func body(content: Content) -> some View {
        content
            .textFieldStyle(.plain)
            .font(.system(size: 13, design: .monospaced))
            .foregroundStyle(Theme.text)
            .focused($focused)
            .padding(.horizontal, 12)
            .padding(.vertical, 9)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.black))
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .stroke(focused ? Color.white.opacity(0.45) : Theme.hairline, lineWidth: 1)
            )
            .animation(.easeOut(duration: 0.15), value: focused)
    }
}

struct PillButton: View {
    let title: String
    let primary: Bool
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(primary ? Color.black : Theme.text)
                .padding(.horizontal, 14)
                .padding(.vertical, 7)
                .background(Capsule().fill(primary ? Color.white.opacity(hovering ? 0.85 : 1) : Color.black))
                .overlay(Capsule().stroke(primary ? Color.clear : Color.white.opacity(hovering ? 0.5 : 0.25)))
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .animation(.easeOut(duration: 0.12), value: hovering)
    }
}

struct SegmentedPills: View {
    let options: [(value: String, label: String)]
    @Binding var selection: String

    var body: some View {
        HStack(spacing: 4) {
            ForEach(options, id: \.value) { option in
                let selected = selection == option.value
                Button {
                    selection = option.value
                } label: {
                    Text(option.label)
                        .font(.system(size: 12, weight: selected ? .semibold : .regular))
                        .foregroundStyle(selected ? Color.black : Theme.secondary)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 7)
                        .background(Capsule().fill(selected ? Color.white : Color.clear))
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
            }
        }
        .padding(3)
        .overlay(Capsule().stroke(Theme.hairline, lineWidth: 1))
        .animation(.spring(response: 0.3, dampingFraction: 0.8), value: selection)
    }
}

struct StatusText: View {
    let ok: Bool
    let text: String
    var body: some View {
        HStack(spacing: 6) {
            Circle().fill(ok ? Theme.good : Color.orange).frame(width: 6, height: 6)
            Text(text).font(.system(size: 11, weight: .medium)).foregroundStyle(Theme.secondary)
        }
    }
}

struct PermissionRow: View {
    let title: String
    let reason: String
    let granted: Bool
    let anchor: String

    var body: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                Text(reason).font(.system(size: 11)).foregroundStyle(Theme.tertiary)
            }
            Spacer()
            if granted {
                StatusText(ok: true, text: "Allowed")
            } else {
                PillButton(title: "Allow", primary: false) { Permissions.openSettingsPane(anchor) }
            }
        }
    }
}

struct ModelBadge: View {
    let status: String

    private var isReady: Bool { status.hasPrefix("Ready") }
    private var isFailed: Bool { status.hasPrefix("Failed") }

    var body: some View {
        HStack(spacing: 6) {
            Circle()
                .fill(isReady ? Theme.good : isFailed ? Color.red : Color.orange)
                .frame(width: 6, height: 6)
            Text(isReady ? "Parakeet ready" : isFailed ? "Speech failed" : "Loading speech…")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(Theme.secondary)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .overlay(Capsule().stroke(Theme.hairline, lineWidth: 1))
        .help(status)
    }
}
