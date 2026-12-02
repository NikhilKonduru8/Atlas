import AppKit
import Foundation

// MARK: - Dictation history

/// Everything you've dictated, kept on this Mac only
/// (~/Library/Application Support/Atlas/dictation-history.json, readable only by you).
@MainActor
final class DictationHistory: ObservableObject {
    struct Entry: Codable, Identifiable, Equatable {
        let id: UUID
        let text: String
        let date: Date
        let appName: String?
    }

    @Published private(set) var entries: [Entry] = []

    static let enabledKey = "dictationHistoryEnabled"
    static var isEnabled: Bool { UserDefaults.standard.object(forKey: enabledKey) as? Bool ?? true }
    private static let limit = 500

    private let fileURL: URL = {
        let directory = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Atlas", isDirectory: true)
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        return directory.appendingPathComponent("dictation-history.json")
    }()

    init() {
        if let data = try? Data(contentsOf: fileURL),
           let saved = try? JSONDecoder().decode([Entry].self, from: data) {
            entries = saved
        }
    }

    func add(_ text: String, appName: String?) {
        guard Self.isEnabled, !text.isEmpty else { return }
        entries.insert(Entry(id: UUID(), text: text, date: Date(), appName: appName), at: 0)
        if entries.count > Self.limit { entries.removeLast(entries.count - Self.limit) }
        save()
    }

    func delete(_ entry: Entry) {
        entries.removeAll { $0.id == entry.id }
        save()
    }

    func clear() {
        entries = []
        save()
    }

    private func save() {
        guard let data = try? JSONEncoder().encode(entries) else { return }
        try? data.write(to: fileURL, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: fileURL.path)
    }
}

// MARK: - Personal dictionary

/// Words Wispr should spell your way, plus exact "heard → write" fixes.
@MainActor
final class PersonalDictionary: ObservableObject {
    struct Fix: Codable, Identifiable, Equatable {
        var id = UUID()
        var heard: String
        var write: String
    }

    @Published var words: [String] = [] { didSet { save() } }
    @Published var fixes: [Fix] = [] { didSet { save() } }

    private static let wordsKey = "dictionaryWords"
    private static let fixesKey = "dictionaryFixes"

    init() {
        words = UserDefaults.standard.stringArray(forKey: Self.wordsKey) ?? []
        if let data = UserDefaults.standard.data(forKey: Self.fixesKey),
           let saved = try? JSONDecoder().decode([Fix].self, from: data) {
            fixes = saved
        }
    }

    private func save() {
        UserDefaults.standard.set(words, forKey: Self.wordsKey)
        UserDefaults.standard.set(try? JSONEncoder().encode(fixes), forKey: Self.fixesKey)
    }

    /// Applies fixes first (exact phrases), then snaps near-misses onto your words.
    func apply(to text: String) -> String {
        DictionaryCorrector.correct(text, words: words, fixes: fixes.map { ($0.heard, $0.write) })
    }
}

/// Pure text logic, kept separate so it's easy to reason about.
enum DictionaryCorrector {
    static func correct(_ text: String, words: [String], fixes: [(heard: String, write: String)]) -> String {
        var result = text
        for fix in fixes where !fix.heard.trimmingCharacters(in: .whitespaces).isEmpty {
            let pattern = "(?i)\\b" + NSRegularExpression.escapedPattern(for: fix.heard.trimmingCharacters(in: .whitespaces)) + "\\b"
            result = result.replacingOccurrences(of: pattern, with: NSRegularExpression.escapedTemplate(for: fix.write),
                                                 options: .regularExpression)
        }
        let targets = words.map { $0.trimmingCharacters(in: .whitespaces) }.filter { $0.count >= 3 }
        guard !targets.isEmpty else { return result }

        // Tokenize, keeping punctuation attached so it survives replacement.
        var tokens = result.components(separatedBy: " ")
        var index = 0
        while index < tokens.count {
            var replaced = false
            // Try 3-, 2- then 1-word spans so "super base" can become "Supabase".
            for span in stride(from: min(3, tokens.count - index), through: 1, by: -1) {
                let slice = tokens[index..<index + span]
                let (core, prefix, suffix) = split(slice.joined(separator: " "))
                // Multi-word spans must match exactly ("super base" → "Supabase" only if you added
                // that spelling); fuzzy matching is for single words so "at last" never becomes "Atlas".
                guard !core.isEmpty, let target = bestMatch(for: core, in: targets, fuzzy: span == 1) else { continue }
                if span == 1 && core == target { break } // already right
                tokens.replaceSubrange(index..<index + span, with: [prefix + target + suffix])
                replaced = true
                break
            }
            index += 1
            _ = replaced
        }
        return tokens.joined(separator: " ")
    }

    /// The dictionary word this span is a near-miss of, if any.
    static func bestMatch(for span: String, in targets: [String], fuzzy: Bool = true) -> String? {
        let heard = normalized(span)
        guard heard.count >= 3 else { return nil }
        for target in targets {
            let wanted = normalized(target)
            if heard == wanted { return target }
            // Allow small spelling differences, scaled to word length (and never for short words).
            guard fuzzy else { continue }
            let allowed = wanted.count >= 8 ? 2 : (wanted.count >= 5 ? 1 : 0)
            if allowed > 0, abs(heard.count - wanted.count) <= allowed,
               heard.first == wanted.first, levenshtein(heard, wanted) <= allowed {
                return target
            }
        }
        return nil
    }

    private static func normalized(_ text: String) -> String {
        String(text.lowercased().unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) })
    }

    /// Splits leading/trailing punctuation off a phrase.
    private static func split(_ phrase: String) -> (core: String, prefix: String, suffix: String) {
        let scalars = Array(phrase)
        var start = 0, end = scalars.count
        while start < end, !scalars[start].isLetter && !scalars[start].isNumber { start += 1 }
        while end > start, !scalars[end - 1].isLetter && !scalars[end - 1].isNumber { end -= 1 }
        return (String(scalars[start..<end]), String(scalars[0..<start]), String(scalars[end...]))
    }

    private static func levenshtein(_ a: String, _ b: String) -> Int {
        let a = Array(a), b = Array(b)
        var previous = Array(0...b.count)
        for i in 1...max(1, a.count) where !a.isEmpty {
            var current = [i] + Array(repeating: 0, count: b.count)
            for j in 1...max(1, b.count) where !b.isEmpty {
                current[j] = min(previous[j] + 1, current[j - 1] + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1))
            }
            previous = current
        }
        return a.isEmpty ? b.count : (b.isEmpty ? a.count : previous[b.count])
    }
}
