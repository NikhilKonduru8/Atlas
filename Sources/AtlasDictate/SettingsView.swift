import AppKit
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

// MARK: - Settings window (sidebar of pages)

enum DictateSection: String, CaseIterable, Identifiable {
    case overview, history, dictionary, general
    var id: String { rawValue }
}

struct DictateSettingsView: View {
    static let size = CGSize(width: 800, height: 600)

    @ObservedObject var controller: DictationController
    @AppStorage("dictateSection") private var selection = DictateSection.overview.rawValue

    var body: some View {
        HStack(spacing: 0) {
            DictateSidebar(selection: $selection)
                .frame(width: 220)
            Rectangle().fill(Theme.hairline).frame(width: 1)
            ScrollView(showsIndicators: false) {
                Group {
                    switch DictateSection(rawValue: selection) ?? .overview {
                    case .overview: OverviewPage(controller: controller)
                    case .history: HistoryPage(history: controller.history)
                    case .dictionary: DictionaryPage(dictionary: controller.dictionary)
                    case .general: GeneralPage()
                    }
                }
                .padding(.horizontal, 28)
                .padding(.top, 40)
                .padding(.bottom, 28)
            }
            .frame(maxWidth: .infinity)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .background(Theme.background)
        .preferredColorScheme(.dark)
        .onAppear { controller.refreshPermissions() }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            controller.refreshPermissions()
        }
    }
}

// MARK: Sidebar

struct DictateSidebar: View {
    @Binding var selection: String

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 10) {
                AtlasMark(size: 26)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Atlas Dictate")
                        .font(.system(size: 17, weight: .semibold, design: .rounded))
                        .foregroundStyle(Theme.text)
                    Text("On-device dictation")
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.tertiary)
                }
            }
            .padding(.horizontal, 10)
            .padding(.top, 46) // clear the window's traffic lights
            .padding(.bottom, 18)

            SidebarHeading("Dictation")
            item(.overview, "Overview", "Shortcuts & permissions", "waveform")
            item(.history, "History", "Everything you've said", "clock.arrow.circlepath")
            item(.dictionary, "Dictionary", "Your words & fixes", "character.book.closed")

            Spacer()

            item(.general, "General", "About & quit", "gearshape")
                .padding(.bottom, 14)
        }
        .padding(.horizontal, 10)
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Theme.background)
    }

    private func item(_ section: DictateSection, _ title: String, _ subtitle: String, _ symbol: String) -> some View {
        SidebarItem(title: title, subtitle: subtitle, isSelected: selection == section.rawValue) {
            Image(systemName: symbol).font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.text)
        } action: { selection = section.rawValue }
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

// MARK: Overview page

struct OverviewPage: View {
    @ObservedObject var controller: DictationController

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "Dictation", subtitle: "Hold right ⌘, talk, let go. Your words appear where your cursor is.",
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
                ShortcutRow(title: "Cancel", detail: nil) { Keycap("esc") }
            }

            DictationIndicatorCard()

            Card(title: "Speech model") {
                HStack(alignment: .center, spacing: 12) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("NVIDIA Parakeet, on the Neural Engine")
                            .font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                        Text(controller.speechModelStatus)
                            .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Spacer(minLength: 12)
                }
            }

            Card(title: "Permissions") {
                PermissionRow(title: "Microphone", reason: "Hear you while you hold the key",
                              granted: controller.permissions.microphone) {
                    controller.requestMicrophoneAccess()
                }
                Divider().overlay(Theme.hairline)
                PermissionRow(title: "Accessibility", reason: "Paste the text where your cursor is",
                              granted: controller.permissions.accessibility) {
                    Permissions.openSettingsPane("Privacy_Accessibility")
                }
                Divider().overlay(Theme.hairline)
                PermissionRow(title: "Input Monitoring", reason: "Notice the right ⌘ shortcut",
                              granted: controller.permissions.inputMonitoring) {
                    _ = CGRequestListenEventAccess()
                    Permissions.openSettingsPane("Privacy_ListenEvent")
                }
                HStack {
                    Spacer()
                    Button("Refresh") { controller.refreshPermissions() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(Theme.secondary)
                }
            }

            Text("Speech never leaves your Mac. Works offline once the model is downloaded.")
                .font(.system(size: 11))
                .foregroundStyle(Theme.tertiary)
                .padding(.horizontal, 4)
        }
    }
}

/// Where dictation feedback shows: a notch-like tab at the top, or a pill at the bottom.
struct DictationIndicatorCard: View {
    @AppStorage(DictationIndicator.key) private var indicator = DictationIndicator.defaultValue.rawValue

    var body: some View {
        Card(title: "Dictation indicator") {
            HStack(alignment: .center, spacing: 12) {
                VStack(alignment: .leading, spacing: 3) {
                    Text("Show dictation in")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Theme.text)
                    Text(indicator == DictationIndicator.notch.rawValue
                         ? "A small black tab at the top of the screen, under the camera, like the notch."
                         : "A small pill at the bottom of the screen shows the waveform, ✓ and errors.")
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.tertiary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 12)
                SegmentedPills(options: [(DictationIndicator.notch.rawValue, "Notch"), (DictationIndicator.pill.rawValue, "Pill")],
                               selection: $indicator)
                    .frame(width: 180)
            }
        }
    }
}

// MARK: History & Dictionary pages

struct HistoryPage: View {
    @ObservedObject var history: DictationHistory

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "History", subtitle: "Search everything you've dictated. Stored only on this Mac.") {
                Image(systemName: "clock.arrow.circlepath").font(.system(size: 18, weight: .semibold)).foregroundStyle(Theme.text)
            }
            HistoryPanel(history: history)
        }
    }
}

struct DictionaryPage: View {
    @ObservedObject var dictionary: PersonalDictionary

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "Dictionary", subtitle: "Spell names and jargon your way, and fix what it mishears.") {
                Image(systemName: "character.book.closed").font(.system(size: 18, weight: .semibold)).foregroundStyle(Theme.text)
            }
            DictionaryPanel(dictionary: dictionary)
        }
    }
}

// MARK: General page

struct GeneralPage: View {
    private var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            PageHeader(title: "General", subtitle: "About Atlas Dictate.") {
                Image(systemName: "gearshape").font(.system(size: 18, weight: .semibold)).foregroundStyle(Theme.text)
            }

            Card(title: "About") {
                HStack(spacing: 12) {
                    AtlasMark(size: 28)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Atlas Dictate \(version)")
                            .font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                        Text("Just the dictation from Atlas · on-device Parakeet speech-to-text")
                            .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    }
                }
                Divider().overlay(Theme.hairline)
                Text("The speech model is shared with the full Atlas app, so it only downloads once. History is kept in ~/Library/Application Support/Atlas Dictate.")
                    .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Card(title: "App") {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Quit Atlas Dictate").font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                        Text("Right ⌘ stops dictating until you open it again.")
                            .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    }
                    Spacer()
                    PillButton(title: "Quit", primary: false) { NSApp.terminate(nil) }
                }
            }
        }
    }
}

// MARK: - Components

/// The Atlas mark: a white ring with a glowing core.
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
    let allow: () -> Void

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
                PillButton(title: "Allow", primary: false, action: allow)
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

// MARK: - History & dictionary panels

struct HistoryPanel: View {
    @ObservedObject var history: DictationHistory
    @AppStorage(DictationHistory.enabledKey) private var enabled = true
    @State private var query = ""
    @State private var copiedID: UUID?

    private var results: [DictationHistory.Entry] {
        query.isEmpty ? history.entries : history.entries.filter { $0.text.localizedCaseInsensitiveContains(query) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Card(title: "History") {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Keep dictation history").font(.system(size: 13, weight: .medium)).foregroundStyle(Theme.text)
                        Text("Stored only on this Mac. \(history.entries.count) saved.")
                            .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    }
                    Spacer()
                    if !history.entries.isEmpty {
                        PillButton(title: "Clear all", primary: false) { history.clear() }
                    }
                    BlackSwitch(isOn: $enabled)
                }
                TextField("", text: $query, prompt: Text("Search what you said…").foregroundColor(Theme.tertiary))
                    .modifier(BlackField())
            }

            if results.isEmpty {
                Text(history.entries.isEmpty ? "Nothing yet. Hold right ⌘ and talk." : "No matches.")
                    .font(.system(size: 12)).foregroundStyle(Theme.tertiary).padding(.horizontal, 4)
            }
            ForEach(results.prefix(150)) { entry in
                HStack(alignment: .top, spacing: 12) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(entry.text).font(.system(size: 13)).foregroundStyle(Theme.text.opacity(0.92))
                            .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                        Text("\(entry.date.formatted(date: .abbreviated, time: .shortened))\(entry.appName.map { " · \($0)" } ?? "")")
                            .font(.system(size: 10.5)).foregroundStyle(Theme.tertiary)
                    }
                    Spacer(minLength: 8)
                    PillButton(title: copiedID == entry.id ? "Copied" : "Copy", primary: false) {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(entry.text, forType: .string)
                        copiedID = entry.id
                    }
                    Button { history.delete(entry) } label: {
                        Image(systemName: "trash").font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    }
                    .buttonStyle(.plain)
                    .padding(.top, 7)
                }
                .padding(12)
                .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Theme.hairline, lineWidth: 1))
            }
        }
    }
}

struct DictionaryPanel: View {
    @ObservedObject var dictionary: PersonalDictionary
    @State private var newWord = ""
    @State private var heard = ""
    @State private var write = ""
    @State private var testInput = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Card(title: "Your words") {
                Text("Names and jargon to spell your way. Close misses are corrected automatically (\"atlass\" → \"Atlas\").")
                    .font(.system(size: 11)).foregroundStyle(Theme.tertiary).fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 10) {
                    TextField("", text: $newWord, prompt: Text("e.g. Supabase").foregroundColor(Theme.tertiary))
                        .modifier(BlackField())
                        .onSubmit(addWord)
                    PillButton(title: "Add", primary: true, action: addWord)
                }
                if !dictionary.words.isEmpty {
                    FlowChips(items: dictionary.words) { word in dictionary.words.removeAll { $0 == word } }
                }
            }

            Card(title: "Fixes") {
                Text("Exact replacements for things dictation keeps getting wrong.")
                    .font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                HStack(spacing: 8) {
                    TextField("", text: $heard, prompt: Text("When I say…").foregroundColor(Theme.tertiary)).modifier(BlackField())
                    Image(systemName: "arrow.right").font(.system(size: 11)).foregroundStyle(Theme.tertiary)
                    TextField("", text: $write, prompt: Text("Write…").foregroundColor(Theme.tertiary)).modifier(BlackField())
                    PillButton(title: "Add", primary: true, action: addFix)
                }
                ForEach(dictionary.fixes) { fix in
                    HStack {
                        Text(fix.heard).font(.system(size: 12, design: .monospaced)).foregroundStyle(Theme.secondary)
                        Image(systemName: "arrow.right").font(.system(size: 10)).foregroundStyle(Theme.tertiary)
                        Text(fix.write).font(.system(size: 12, weight: .semibold, design: .monospaced)).foregroundStyle(Theme.text)
                        Spacer()
                        Button { dictionary.fixes.removeAll { $0.id == fix.id } } label: {
                            Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundStyle(Theme.tertiary)
                        }
                        .buttonStyle(.plain)
                    }
                }
            }

            Card(title: "Try it") {
                TextField("", text: $testInput, prompt: Text("Type a sentence to see how it would be fixed").foregroundColor(Theme.tertiary))
                    .modifier(BlackField())
                if !testInput.isEmpty {
                    Text(dictionary.apply(to: testInput)).font(.system(size: 13)).foregroundStyle(Theme.good)
                }
            }
        }
    }

    private func addWord() {
        let word = newWord.trimmingCharacters(in: .whitespaces)
        guard !word.isEmpty, !dictionary.words.contains(word) else { return }
        dictionary.words.append(word)
        newWord = ""
    }

    private func addFix() {
        let h = heard.trimmingCharacters(in: .whitespaces), w = write.trimmingCharacters(in: .whitespaces)
        guard !h.isEmpty, !w.isEmpty else { return }
        dictionary.fixes.append(PersonalDictionary.Fix(heard: h, write: w))
        heard = ""; write = ""
    }
}

/// Removable chips that wrap onto new lines.
struct FlowChips: View {
    let items: [String]
    let onRemove: (String) -> Void

    var body: some View {
        FlowLayout(spacing: 6) {
            ForEach(items, id: \.self) { item in
                HStack(spacing: 5) {
                    Text(item).font(.system(size: 12, weight: .medium)).foregroundStyle(Theme.text)
                    Button { onRemove(item) } label: {
                        Image(systemName: "xmark").font(.system(size: 8, weight: .bold)).foregroundStyle(Theme.tertiary)
                    }
                    .buttonStyle(.plain)
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 5)
                .overlay(Capsule().stroke(Color.white.opacity(0.18), lineWidth: 1))
            }
        }
    }
}

struct FlowLayout: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width ?? 400
        var x: CGFloat = 0, y: CGFloat = 0, rowHeight: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x + size.width > width, x > 0 { x = 0; y += rowHeight + spacing; rowHeight = 0 }
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
        return CGSize(width: width, height: y + rowHeight)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, rowHeight: CGFloat = 0
        for view in subviews {
            let size = view.sizeThatFits(.unspecified)
            if x + size.width > bounds.maxX, x > bounds.minX { x = bounds.minX; y += rowHeight + spacing; rowHeight = 0 }
            view.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(size))
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
    }
}
