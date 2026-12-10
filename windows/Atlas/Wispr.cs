using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Atlas;

/// <summary>Everything you've dictated, kept on this PC only (%LOCALAPPDATA%\Atlas\dictation-history.json).</summary>
internal sealed class DictationHistory
{
    public sealed record Entry(Guid Id, string Text, DateTime Date, string? AppName);

    public ObservableCollection<Entry> Entries { get; } = [];
    private const int Limit = 500;

    public DictationHistory()
    {
        try
        {
            if (File.Exists(Paths.HistoryFile))
                foreach (var e in JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(Paths.HistoryFile)) ?? [])
                    Entries.Add(e);
        }
        catch (Exception ex) { Log.Error("History unreadable", ex); }
    }

    public void Add(string text, string? appName)
    {
        if (!Settings.Data.HistoryEnabled || string.IsNullOrWhiteSpace(text)) return;
        Entries.Insert(0, new Entry(Guid.NewGuid(), text, DateTime.Now, appName));
        while (Entries.Count > Limit) Entries.RemoveAt(Entries.Count - 1);
        Save();
    }

    public void Delete(Entry entry)
    {
        Entries.Remove(entry);
        Save();
    }

    public void Clear()
    {
        Entries.Clear();
        Save();
    }

    private void Save()
    {
        try
        {
            var tmp = Paths.HistoryFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Entries.ToList()));
            File.Move(tmp, Paths.HistoryFile, overwrite: true);
        }
        catch (Exception ex) { Log.Error("Couldn't save history", ex); }
    }
}

/// <summary>Words Wispr should spell your way, plus exact "heard → write" fixes. Stored in settings.</summary>
internal static class PersonalDictionary
{
    public static string Apply(string text) =>
        DictionaryCorrector.Correct(text, Settings.Data.DictionaryWords,
            Settings.Data.DictionaryFixes.Select(f => (f.Heard, f.Write)).ToList());
}

/// <summary>Pure text logic (a port of the Mac version), kept separate so it's easy to reason about and test.</summary>
internal static class DictionaryCorrector
{
    /// 1) Snap anything that looks or sounds like one of your words onto it.
    /// 2) Apply your exact fixes last, so a fix always has the final say.
    public static string Correct(string text, IReadOnlyList<string> words, IReadOnlyList<(string Heard, string Write)> fixes)
    {
        var result = ApplyWords(text, words);
        foreach (var (heard, write) in fixes)
        {
            var h = heard.Trim();
            if (h.Length == 0) continue;
            var pattern = @"(?<![\p{L}\p{N}])" + Regex.Escape(h) + @"(?![\p{L}\p{N}])";
            result = Regex.Replace(result, pattern, write.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }
        return result;
    }

    private static string ApplyWords(string text, IReadOnlyList<string> words)
    {
        var targets = words.Select(w => w.Trim()).Where(w => w.Length >= 2).ToList();
        if (targets.Count == 0) return text;
        var tokens = text.Split(' ').ToList();
        int index = 0;
        while (index < tokens.Count)
        {
            // Longest span first: "L M A O" (4), "super bass" (2), "atlass" (1).
            for (int span = Math.Min(4, tokens.Count - index); span >= 1; span--)
            {
                var (core, prefix, suffix) = SplitPunctuation(string.Join(" ", tokens.GetRange(index, span)));
                if (core.Length == 0) continue;
                var target = BestMatch(core, targets, span);
                if (target == null) continue;
                if (span == 1 && core == target) break; // already right
                tokens.RemoveRange(index, span);
                tokens.Insert(index, prefix + target + suffix);
                break;
            }
            index++;
        }
        return string.Join(" ", tokens);
    }

    /// <summary>The dictionary word this span is (or sounds like), if any.</summary>
    public static string? BestMatch(string span, IReadOnlyList<string> targets, int wordCount = 1)
    {
        var heard = Normalized(span);
        if (heard.Length < 2) return null;
        foreach (var target in targets)
        {
            var wanted = Normalized(target);
            // Exact letters, ignoring case, spaces and punctuation ("L M A O" → "lmao").
            if (heard == wanted) return target;
            // Sound-alike ("super bass" → "Supabase"), only for distinctive sound keys.
            var wantedKey = SoundKey(wanted);
            double ratio = (double)heard.Length / wanted.Length;
            if (wordCount <= 2 && wanted.Length >= 5 && wantedKey.Length >= 4 && SoundKey(heard) == wantedKey && ratio > 0.6 && ratio < 1.6)
                return target;
            // Small spelling slips in a single word ("atlass" → "Atlas").
            if (wordCount != 1) continue;
            if (wanted.Length < 5)
            {
                // Short words collide easily: only one changed letter, same first and last letter.
                bool sameEnds = heard.Length == wanted.Length && heard[0] == wanted[0]
                    && (heard[^1] == wanted[^1] || (wanted.Length == 4 && heard[..^1] == wanted[..^1]));
                if (sameEnds && Levenshtein(heard, wanted) == 1) return target;
                continue;
            }
            int allowed = wanted.Length >= 8 ? 2 : 1;
            if (Math.Abs(heard.Length - wanted.Length) <= allowed && heard[0] == wanted[0] && Levenshtein(heard, wanted) <= allowed)
                return target;
        }
        return null;
    }

    /// <summary>A rough "how it sounds" key: "supabase", "superbass", "super base" → "spbs".</summary>
    public static string SoundKey(string letters)
    {
        if (letters.Length == 0) return "";
        static char Group(char c) => c switch
        {
            'c' or 'k' or 'q' => 'k',
            's' or 'z' or 'x' => 's',
            'd' or 't' => 't',
            'f' or 'v' => 'f',
            'g' or 'j' => 'j',
            'm' or 'n' => 'n',
            _ => c,
        };
        var key = new StringBuilder().Append(Group(letters[0]));
        char last = Group(letters[0]);
        foreach (var ch in letters.Skip(1))
        {
            if ("aeiouyhwr".Contains(ch)) { last = '_'; continue; }
            var sound = Group(ch);
            if (sound == last) continue;
            key.Append(sound);
            last = sound;
        }
        return key.ToString();
    }

    private static string Normalized(string text) =>
        new(text.ToLower(CultureInfo.InvariantCulture).Where(char.IsLetterOrDigit).ToArray());

    private static (string Core, string Prefix, string Suffix) SplitPunctuation(string phrase)
    {
        int start = 0, end = phrase.Length;
        while (start < end && !char.IsLetterOrDigit(phrase[start])) start++;
        while (end > start && !char.IsLetterOrDigit(phrase[end - 1])) end--;
        return (phrase[start..end], phrase[..start], phrase[end..]);
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[b.Length];
    }
}
