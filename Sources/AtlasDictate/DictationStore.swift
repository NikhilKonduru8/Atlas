import AppKit
import Foundation

// MARK: - Dictation history

/// Everything you've dictated, kept on this Mac only
/// (~/Library/Application Support/Atlas Dictate/dictation-history.json, readable only by you).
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
            .appendingPathComponent("Atlas Dictate", isDirectory: true)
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

/// Words Atlas Dictate should spell your way, plus exact "heard → write" fixes.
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

    /// Set when saved fixes couldn't be read, so we never overwrite them with an empty list.
    private var fixesUnreadable = false

    /// True while loading, so assigning the saved values doesn't write them back half-loaded.
    private var loading = true

    init() {
        // Read everything before assigning anything: each assignment saves both lists.
        let savedWords = UserDefaults.standard.stringArray(forKey: Self.wordsKey) ?? []
        var savedFixes: [Fix] = []
        if let data = UserDefaults.standard.data(forKey: Self.fixesKey) {
            if let decoded = try? JSONDecoder().decode([Fix].self, from: data) {
                savedFixes = decoded
            } else {
                fixesUnreadable = true
            }
        }
        words = savedWords
        fixes = savedFixes
        loading = false
    }

    private func save() {
        if loading { return }
        UserDefaults.standard.set(words, forKey: Self.wordsKey)
        if fixesUnreadable && fixes.isEmpty { return }
        fixesUnreadable = false
        UserDefaults.standard.set(try? JSONEncoder().encode(fixes), forKey: Self.fixesKey)
    }

    /// Applies fixes first (exact phrases), then snaps near-misses onto your words.
    func apply(to text: String) -> String {
        DictionaryCorrector.correct(text, words: words, fixes: fixes.map { ($0.heard, $0.write) })
    }
}

/// Pure text logic, kept separate so it's easy to reason about.
enum DictionaryCorrector {
    /// 1) Snap anything that looks or sounds like one of your words onto it.
    /// 2) Apply your exact fixes last, so a fix always has the final say.
    static func correct(_ text: String, words: [String], fixes: [(heard: String, write: String)]) -> String {
        var result = applyWords(text, words: words)
        for fix in fixes where !fix.heard.trimmingCharacters(in: .whitespaces).isEmpty {
            let pattern = "(?i)(?<![\\p{L}\\p{N}])" + NSRegularExpression.escapedPattern(for: fix.heard.trimmingCharacters(in: .whitespaces))
                + "(?![\\p{L}\\p{N}])"
            result = result.replacingOccurrences(of: pattern, with: NSRegularExpression.escapedTemplate(for: fix.write),
                                                 options: .regularExpression)
        }
        return result
    }

    private static func applyWords(_ text: String, words: [String]) -> String {
        let targets = words.map { $0.trimmingCharacters(in: .whitespaces) }.filter { $0.count >= 2 }
        guard !targets.isEmpty else { return text }
        var tokens = text.components(separatedBy: " ")
        var index = 0
        while index < tokens.count {
            // Longest span first: "L M A O" (4), "super bass" (2), "atlass" (1).
            for span in stride(from: min(4, tokens.count - index), through: 1, by: -1) {
                let (core, prefix, suffix) = split(tokens[index..<index + span].joined(separator: " "))
                guard !core.isEmpty, let target = bestMatch(for: core, in: targets, wordCount: span) else { continue }
                if span == 1 && core == target { break } // already right
                tokens.replaceSubrange(index..<index + span, with: [prefix + target + suffix])
                break
            }
            index += 1
        }
        return tokens.joined(separator: " ")
    }

    /// The dictionary word this span is (or sounds like), if any.
    static func bestMatch(for span: String, in targets: [String], wordCount: Int = 1) -> String? {
        let heard = normalized(span)
        guard heard.count >= 2 else { return nil }
        for target in targets {
            let wanted = normalized(target)
            // Exact letters, ignoring case, spaces and punctuation ("L M A O" → "lmao", "LOL" → "lol").
            if heard == wanted { return target }
            // Sound-alike ("super bass" / "Superbase" → "Supabase"): only for distinctive sound keys,
            // so everyday words ("cloud") never turn into yours ("Claude").
            let wantedKey = soundKey(wanted)
            if wordCount <= 2, wanted.count >= 5, wantedKey.count >= 4, soundKey(heard) == wantedKey,
               Double(heard.count) / Double(wanted.count) > 0.6, Double(heard.count) / Double(wanted.count) < 1.6 {
                return target
            }
            // Small spelling slips in a single word ("atlass" → "Atlas").
            guard wordCount == 1 else { continue }
            if wanted.count < 5 {
                // Short words ("lol", "lmao") are easy to collide with, so only one swapped letter
                // with the same first and last letter: "lal" → "lol", "lmau" → "lmao".
                if heard.count == wanted.count, heard.first == wanted.first, heard.last == wanted.last
                    || wanted.count == 4 && heard.dropLast() == wanted.dropLast(),
                   levenshtein(heard, wanted) == 1 {
                    return target
                }
                continue
            }
            let allowed = wanted.count >= 8 ? 2 : 1
            if abs(heard.count - wanted.count) <= allowed, heard.first == wanted.first,
               levenshtein(heard, wanted) <= allowed {
                return target
            }
        }
        return nil
    }

    /// A rough "how it sounds" key: keep the first letter, drop vowels and soft letters
    /// (h, w, y, r), merge similar consonants and repeats. "supabase", "superbass", "super base" → "spbs".
    static func soundKey(_ letters: String) -> String {
        guard let first = letters.first else { return "" }
        func group(_ c: Character) -> Character {
            switch c {
            case "c", "k", "q": return "k"
            case "s", "z", "x": return "s"
            case "d", "t": return "t"
            case "f", "v": return "f"
            case "g", "j": return "j"
            case "m", "n": return "n"
            default: return c
            }
        }
        var key = String(group(first))
        var last = group(first)
        for character in letters.dropFirst() {
            if "aeiouyhwr".contains(character) { last = "_"; continue }
            let sound = group(character)
            if sound == last { continue }
            key.append(sound)
            last = sound
        }
        return key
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
        guard !a.isEmpty else { return b.count }
        guard !b.isEmpty else { return a.count }
        var previous = Array(0...b.count)
        for i in 1...a.count {
            var current = [i] + Array(repeating: 0, count: b.count)
            for j in 1...b.count {
                current[j] = min(previous[j] + 1, current[j - 1] + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1))
            }
            previous = current
        }
        return previous[b.count]
    }
}
