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

// MARK: - Atlas window (sidebar of tools)

enum AtlasSection: String, CaseIterable, Identifiable {
    case wispr, claudeNotch, general
    var id: String { rawValue }
}

struct SettingsView: View {
    @ObservedObject var controller: AppController
    @AppStorage("atlasSection") private var selection = AtlasSection.wispr.rawValue

    var body: some View {
        HStack(spacing: 0) {
            AtlasSidebar(controller: controller, selection: $selection)
                .frame(width: 220)
            Rectangle().fill(Theme.hairline).frame(width: 1)
            ScrollView(showsIndicators: false) {
                Group {
                    switch AtlasSection(rawValue: selection) ?? .wispr {
                    case .wispr: WisprPage(controller: controller)
                    case .claudeNotch: ClaudeNotchPage(monitor: controller.claudeMonitor)
                    case .general: GeneralPage(controller: controller)
                    }
                }
                .padding(.horizontal, 28)
                .padding(.top, 40)
                .padding(.bottom, 28)
            }
            .frame(maxWidth: .infinity)
        }
        .frame(width: 840, height: 640)
        .background(Theme.background)
        .preferredColorScheme(.dark)
        .onAppear { controller.refreshPermissions() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            controller.refreshPermissions()
        }
    }
}

// MARK: Sidebar

struct AtlasSidebar: View {
    @ObservedObject var controller: AppController
    @Binding var selection: String

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 10) {
                AtlasMark(size: 26)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Atlas")
                        .font(.system(size: 17, weight: .semibold, design: .rounded))
                        .foregroundStyle(Theme.text)
                    Text("Your Mac toolbox")
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.tertiary)
                }
            }
            .padding(.horizontal, 10)
            .padding(.top, 46) // clear the window's traffic lights
            .padding(.bottom, 18)

            SidebarHeading("Tools")
            SidebarItem(title: "Wispr", subtitle: "Dictation & Claude", isSelected: selection == AtlasSection.wispr.rawValue) {
                Image(systemName: "waveform").font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.text)
            } action: { selection = AtlasSection.wispr.rawValue }
            SidebarItem(title: "Claude Code Notch", subtitle: "Status in your notch",
                        isSelected: selection == AtlasSection.claudeNotch.rawValue) {
                ClaudeCritter(scurrying: false).scaleEffect(0.85)
            } action: { selection = AtlasSection.claudeNotch.rawValue }

            Spacer()

            SidebarItem(title: "General", subtitle: "Permissions & about", isSelected: selection == AtlasSection.general.rawValue) {
                Image(systemName: "gearshape").font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.text)
            } action: { selection = AtlasSection.general.rawValue }
                .padding(.bottom, 14)
        }
        .padding(.horizontal, 10)
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Theme.background)
    }
}

struct SidebarHeading: View {
    let text: String
    init(_ text: String) { self.text = text }
    var body: some View {
        Text(text.uppercased())
            .font(.system(size: 10, weight: .semibold))
            .tracking(1.3)
            .foregroundStyle(Theme.tertiary)
            .padding(.horizontal, 10)
            .padding(.bottom, 4)
    }
}

struct SidebarItem<Icon: View>: View {
    let title: String
    let subtitle: String
    let isSelected: Bool
    @ViewBuilder let icon: Icon
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                icon.frame(width: 24, height: 24)
                VStack(alignment: .leading, spacing: 1) {
                    Text(title)
                        .font(.system(size: 13, weight: isSelected ? .semibold : .medium))
                        .foregroundStyle(isSelected ? Theme.text : Theme.secondary)
                    Text(subtitle)
                        .font(.system(size: 10.5))
                        .foregroundStyle(Theme.tertiary)
                }
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(Color.white.opacity(isSelected ? 0.08 : (hovering ? 0.04 : 0)))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .stroke(Color.white.opacity(isSelected ? 0.10 : 0), lineWidth: 1)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .animation(.easeOut(duration: 0.12), value: hovering)
    }
}

struct PageHeader<Icon: View>: View {
    let title: String
    let subtitle: String
    var trailing: AnyView?
    let icon: Icon

    init(title: String, subtitle: String, trailing: AnyView? = nil, @ViewBuilder icon: () -> Icon) {
        self.title = title
        self.subtitle = subtitle
        self.trailing = trailing
        self.icon = icon()
    }

    var body: some View {
        HStack(alignment: .center, spacing: 14) {
            icon
                .frame(width: 42, height: 42)
                .overlay(RoundedRectangle(cornerRadius: 11, style: .continuous).stroke(Theme.hairline, lineWidth: 1))
            VStack(alignment: .leading, spacing: 3) {
                Text(title)
                    .font(.system(size: 22, weight: .semibold, design: .rounded))
                    .foregroundStyle(Theme.text)
                Text(subtitle)
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.secondary)
            }
            Spacer()
            if let trailing { trailing }
        }
        .padding(.bottom, 4)
    }
}

// MARK: Wispr page (dictation + Claude on your screen)

struct WisprPage: View {
    @ObservedObject var controller: AppController
    @State private var apiKeyDraft = ""
    @State private var hasSavedKey = Keychain.loadAPIKey() != nil
    @State private var justSaved = false
    @AppStorage("effort") private var effort = "medium"
    @AppStorage("model") private var model = ClaudeAgent.defaultModel

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "Wispr", subtitle: "Dictate anywhere, or have Claude see and control your screen.",
                       trailing: AnyView(ModelBadge(status: controller.speechModelStatus))) {
                Image(systemName: "waveform").font(.system(size: 18, weight: .semibold)).foregroundStyle(Theme.text)
            }

            Card(title: "Shortcuts") {
                ShortcutRow(title: "Dictate", detail: "hold") { Keycap("right ⌘") }
                Divider().overlay(Theme.hairline)
                ShortcutRow(title: "Hands-free dictation", detail: "double-tap, tap to finish") {
                    Keycap("right ⌘"); Keycap("right ⌘")
                }
                Divider().overlay(Theme.hairline)
                ShortcutRow(title: "Ask Claude or have it do anything", detail: "hold both · again to interrupt") {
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
                    if hasSavedKey { StatusText(ok: true, text: "Key saved") }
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
                    SegmentedPills(options: [("low", "Fast"), ("medium", "Balanced"), ("high", "Careful")],
                                   selection: $effort)
                }
            }

            Text("Speech never leaves your Mac. Only Claude requests (right ⌘ + ⌥) go to Claude.")
                .font(.system(size: 11))
                .foregroundStyle(Theme.tertiary)
                .padding(.horizontal, 4)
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
}

// MARK: Claude Code Notch page

struct ClaudeNotchPage: View {
    @ObservedObject var monitor: ClaudeCodeMonitor

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "Claude Code Notch", subtitle: "See when Claude Code is working or done, right in your notch.") {
                ClaudeCritter(scurrying: true)
            }

            ClaudeCodeCard(monitor: monitor)

            Card(title: "What you'll see") {
                NotchPreviewRow(label: "Working", detail: "live timer") {
                    ClaudeCritter(scurrying: true)
                } trailing: {
                    Text("2:14").font(.system(size: 12, weight: .semibold, design: .monospaced)).foregroundStyle(.white.opacity(0.9))
                }
                Divider().overlay(Theme.hairline)
                NotchPreviewRow(label: "Needs your permission", detail: "approve it in Claude") {
                    ClaudeCritter(scurrying: false)
                } trailing: {
                    Image(systemName: "exclamationmark.circle.fill").font(.system(size: 14, weight: .bold)).foregroundStyle(.orange)
                }
                Divider().overlay(Theme.hairline)
                NotchPreviewRow(label: "Done", detail: "chime + total time · click to jump back") {
                    ClaudeCritter(scurrying: false)
                } trailing: {
                    HStack(spacing: 5) {
                        Image(systemName: "checkmark.circle.fill").font(.system(size: 14, weight: .bold)).foregroundStyle(Theme.good)
                        Text("3:12").font(.system(size: 11, weight: .medium, design: .monospaced)).foregroundStyle(.white.opacity(0.6))
                    }
                }
            }

            Text("Works with Claude Code in Terminal, the Claude app and IDEs. Hover the notch for details; click it to jump back to that session's app.")
                .font(.system(size: 11))
                .foregroundStyle(Theme.tertiary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 4)
        }
    }
}

/// A mini notch pill showing one state.
struct NotchPreviewRow<Leading: View, Trailing: View>: View {
    let label: String
    let detail: String
    @ViewBuilder let leading: Leading
    @ViewBuilder let trailing: Trailing

    var body: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(label).font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                Text(detail).font(.system(size: 11)).foregroundStyle(Theme.tertiary)
            }
            Spacer()
            HStack(spacing: 0) {
                leading.frame(width: 44, alignment: .leading)
                Spacer(minLength: 46) // the camera housing
                trailing.frame(width: 56, alignment: .trailing)
            }
            .padding(.horizontal, 10)
            .frame(width: 190, height: 30)
            .background(NotchShape(bottomRadius: 12).fill(Color.black))
            .overlay(NotchShape(bottomRadius: 12).stroke(Color.white.opacity(0.14), lineWidth: 1))
        }
    }
}

// MARK: General page

struct GeneralPage: View {
    @ObservedObject var controller: AppController

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "General", subtitle: "Permissions and app info.") {
                Image(systemName: "gearshape").font(.system(size: 18, weight: .semibold)).foregroundStyle(Theme.text)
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
                PermissionRow(title: "Screen Recording", reason: "See your screen when you ask Claude",
                              granted: controller.permissions.screenRecording, anchor: "Privacy_ScreenCapture")
                HStack {
                    Spacer()
                    Button("Refresh") { controller.refreshPermissions() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(Theme.secondary)
                }
            }

            Card(title: "About") {
                HStack(spacing: 12) {
                    AtlasMark(size: 28)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Atlas \(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "")")
                            .font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                        Text("Your Mac toolbox · Wispr · Claude Code Notch")
                            .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    }
                }
            }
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


// MARK: - Claude Code in the notch

struct ClaudeCodeCard: View {
    @ObservedObject var monitor: ClaudeCodeMonitor
    @AppStorage(ClaudeCodeMonitor.enabledKey) private var enabled = false
    @AppStorage(ClaudeCodeMonitor.soundKey) private var sound = true
    @State private var error: String?

    var body: some View {
        Card(title: "Claude Code") {
            HStack(alignment: .center, spacing: 12) {
                ClaudeCritter(scurrying: enabled)
                VStack(alignment: .leading, spacing: 3) {
                    Text("Show Claude Code in the notch")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Theme.text)
                    Text("A timer while Claude works, a ✓ when it's done. Click the notch to jump back to it.")
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.tertiary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 12)
                BlackSwitch(isOn: Binding(get: { enabled }, set: { newValue in
                    do {
                        try monitor.setEnabled(newValue)
                        enabled = newValue
                        error = nil
                    } catch let failure {
                        error = failure.localizedDescription
                    }
                }))
            }
            if enabled {
                Divider().overlay(Theme.hairline)
                HStack {
                    Text("Chime when Claude finishes")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Theme.text)
                    Spacer()
                    BlackSwitch(isOn: $sound)
                }
                StatusText(ok: monitor.hooksInstalled,
                           text: monitor.hooksInstalled
                               ? "Hooked into ~/.claude/settings.json · new Claude sessions show up automatically"
                               : "Hooks missing — toggle off and on to reinstall")
            }
            if let error {
                Text(error).font(.system(size: 11)).foregroundStyle(Color.orange)
            }
        }
    }
}

/// On: white track, black knob. Off: black track with a hairline, dim knob.
struct BlackSwitch: View {
    @Binding var isOn: Bool

    var body: some View {
        Button { isOn.toggle() } label: {
            ZStack(alignment: isOn ? .trailing : .leading) {
                Capsule()
                    .fill(isOn ? Color.white : Color.black)
                    .overlay(Capsule().stroke(isOn ? Color.clear : Color.white.opacity(0.25), lineWidth: 1))
                    .frame(width: 40, height: 24)
                Circle()
                    .fill(isOn ? Color.black : Color.white.opacity(0.55))
                    .frame(width: 18, height: 18)
                    .padding(3)
            }
        }
        .buttonStyle(.plain)
        .animation(.spring(response: 0.25, dampingFraction: 0.8), value: isOn)
    }
}
