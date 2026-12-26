using System.Numerics;
using Meitou.Simulation;

namespace ItemFinder;

public enum PlaceKind : byte { Building, Container, Person, Ground }

// One place that holds an item. Id: the building or container to outline. Who: the person carrying it
public sealed record Place(PlaceKind Kind, string Id, CharacterId Who, string Name, Vector3 Position, int Count);

// An item and everywhere it is. Lower and Words are the name made ready for searching
public sealed record Entry(string Name, string Lower, string[] Words, int Total, IReadOnlyList<Place> Places);

// Everything you own by item name. Never changed once published
public sealed record ItemIndex(IReadOnlyList<Entry> Entries)
{
    public static readonly ItemIndex Empty = new([]);
}

static class Places
{
    // Containers first, then people, then the ground, each nearest first
    public static IEnumerable<Place> InOrder(Entry entry, Vector3 from) => entry.Places
        .OrderBy(p => p.Kind switch { PlaceKind.Person => 1, PlaceKind.Ground => 2, _ => 0 }).ThenBy(p => Vector3.DistanceSquared(p.Position, from));
}

static class Search
{
    // The entries that match every word of the query, best first, or everything when it's empty. Forgives typos and words left unfinished
    public static List<Entry> Find(ItemIndex index, string query)
    {
        var asked = Words(query);
        if (asked.Length == 0) return [.. index.Entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];     // nothing typed: everything you have
        string whole = string.Join(' ', asked);
        var found = new List<(Entry Entry, float Score)>();
        foreach (var entry in index.Entries)
        {
            float score = Score(entry, asked, whole);
            if (score > 0) found.Add((entry, score));
        }
        found.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : string.CompareOrdinal(a.Entry.Name, b.Entry.Name));
        // Loose matches only count when nothing better turned up, or "water" would list every wanted poster
        if (found.Count > 0 && found[0].Score > Loose) found.RemoveAll(f => f.Score <= Loose);
        return found.ConvertAll(f => f.Entry);
    }

    const float Loose = 10;     // the most a name gets for only having the letters in the right order

    public static string[] Words(string text) =>
        text.ToLowerInvariant().Split([' ', '-', '\'', '(', ')', '[', ']', ',', '.', ':', '/'], StringSplitOptions.RemoveEmptyEntries);

    static float Score(Entry entry, string[] asked, string whole)
    {
        if (entry.Lower == whole) return 1000;
        float sum = 0;
        foreach (string word in asked)
        {
            float best = 0;
            foreach (string own in entry.Words) best = MathF.Max(best, Word(word, own));
            if (best == 0)
            {
                // Letters in the right order, like "bldmat" for Building Materials
                if (asked.Length > 1 || word.Length < 3 || !InOrder(word, entry.Lower)) return 0;
                best = Loose;
            }
            sum += best;
        }
        // A name that starts with what was typed comes first, then shorter names
        return sum / asked.Length + (entry.Lower.StartsWith(whole, StringComparison.Ordinal) ? 20 : 0) - MathF.Min(entry.Lower.Length, 40) * 0.1f;
    }

    static float Word(string asked, string own)
    {
        if (own == asked) return 100;
        if (own.StartsWith(asked, StringComparison.Ordinal)) return 90;
        if (asked.Length >= 2 && own.Contains(asked, StringComparison.Ordinal)) return 60;
        int allowed = asked.Length >= 7 ? 2 : asked.Length >= 4 ? 1 : 0;
        if (allowed == 0 || own.Length < asked.Length - allowed) return 0;
        int off = Typos(asked, own, allowed);
        return off <= allowed ? 50 - 10 * off : 0;
    }

    // How many typos turn what was typed into the start of the word: a wrong, missing or extra letter, or two letters swapped
    static int Typos(string asked, string own, int allowed)
    {
        int width = Math.Min(own.Length, asked.Length + allowed);
        Span<int> before = stackalloc int[width + 1], last = stackalloc int[width + 1], now = stackalloc int[width + 1];
        for (int j = 0; j <= width; j++) last[j] = j;
        for (int i = 1; i <= asked.Length; i++)
        {
            now[0] = i;
            int least = i;
            for (int j = 1; j <= width; j++)
            {
                int cost = asked[i - 1] == own[j - 1] ? 0 : 1;
                now[j] = Math.Min(Math.Min(now[j - 1], last[j]) + 1, last[j - 1] + cost);
                if (i > 1 && j > 1 && asked[i - 1] == own[j - 2] && asked[i - 2] == own[j - 1]) now[j] = Math.Min(now[j], before[j - 2] + 1);
                least = Math.Min(least, now[j]);
            }
            if (least > allowed) return least;
            var spare = before;
            before = last;
            last = now;
            now = spare;
        }
        int best = last[0];
        foreach (int cost in last) best = Math.Min(best, cost);
        return best;
    }

    static bool InOrder(string letters, string text)
    {
        int at = 0;
        foreach (char c in text)
            if (at < letters.Length && c == letters[at]) at++;
        return at == letters.Length;
    }
}
