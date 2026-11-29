using System.Text.RegularExpressions;

namespace XXB.Core.CreatureOcr;

public sealed class RecognitionHistory(IReadOnlyDictionary<string, string> catalog, Dictionary<string, int> existing,
    Dictionary<string, int>? sessionCounts = null)
{
    private static readonly Regex Spaces = new(@"\s+");
    private static readonly Regex Chinese = new(@"\A[\u3400-\u4dbf\u4e00-\u9fff]+\z");
    private static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>
    {
        ["桂鱼"] = "鲑鱼", ["彩石磅皱"] = "彩石鳑鲏", ["庶目鱼"] = "遮目鱼", ["赵目鱼"] = "遮目鱼", ["意目鱼"] = "遮目鱼"
    };
    private static readonly IReadOnlyDictionary<char, string> Confusions = new Dictionary<char, string>
    {
        ['毬'] = "球", ['魟'] = "红虹缸江", ['鮨'] = "指旨脂鳍", ['鲀'] = "纯吨钝炖屯",
        ['鲏'] = "皱披波破皮", ['鲔'] = "伟有佑侑", ['鲹'] = "参掺渗惨", ['鳀'] = "提堤题缇是",
        ['鳇'] = "皇煌蝗凰惶", ['鳉'] = "将蒋奖桨酱", ['鳑'] = "磅旁傍膀榜", ['鳢'] = "礼醴理鲤",
        ['鿕'] = "丹舟凡", ['鲑'] = "桂娃洼蛙", ['鳜'] = "桂撅蕨厥"
    };

    private readonly Queue<string> votes = new();
    private int emptyReadings;
    private string? lastVote;
    private string? activePopup;
    public Dictionary<string, int> ThisSession { get; } = sessionCounts ?? new();
    public Dictionary<string, int> Total { get; } = new(existing);

    public string? Observe(string text)
    {
        text = Spaces.Replace(text.Trim(), " ");
        if (text.Length == 0)
        {
            if (++emptyReadings >= 3)
            {
                emptyReadings = 3;
                votes.Clear();
                lastVote = activePopup = null;
            }
            return null;
        }

        emptyReadings = 0;
        var compact = text.Replace(" ", "");
        votes.Enqueue(Chinese.IsMatch(compact) ? compact : text);
        if (votes.Count > 5)
            votes.Dequeue();
        var winner = votes.GroupBy(value => value).OrderByDescending(group => group.Count()).First();
        if (winner.Count() < 3 || winner.Key == lastVote)
            return null;
        lastVote = winner.Key;

        var name = Correct(winner.Key);
        if (activePopup == name || activePopup is not null && !catalog.ContainsKey(name))
            return null;
        if (activePopup is not null)
        {
            Change(ThisSession, activePopup, -1);
            Change(Total, activePopup, -1);
        }
        activePopup = name;
        Change(ThisSession, name, 1);
        Change(Total, name, 1);
        return name;
    }

    private string Correct(string text)
    {
        if (catalog.ContainsKey(text))
            return text;
        if (Aliases.TryGetValue(text, out var alias) && catalog.ContainsKey(alias))
            return alias;
        if (text.Length < 2 || !Chinese.IsMatch(text) || !catalog.Keys.Any(name => name.Length >= text.Length))
            return text;

        var visual = catalog.Keys.Where(name => name.Length == text.Length &&
            name.Select((character, index) => character == text[index] ||
                Confusions.TryGetValue(character, out var values) && values.Contains(text[index])).All(match => match))
            .Take(2).ToArray();
        if (visual.Length > 0)
            return visual.Length == 1 ? visual[0] : text;
        for (var length = text.Length; length >= 2; length--)
        {
            var prefix = text[..length];
            var matches = catalog.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Take(2).ToArray();
            if (matches.Length > 0)
                return matches.Length == 1 && matches[0].Length >= text.Length ? matches[0] : text;
        }
        var substitutions = catalog.Keys.Where(name => text.Length >= 3 && name.Length == text.Length &&
            name.Where((character, index) => character != text[index]).Count() == 1).Take(2).ToArray();
        return substitutions.Length == 1 ? substitutions[0] : text;
    }

    private static void Change(Dictionary<string, int> counts, string name, int increment)
    {
        var count = counts.GetValueOrDefault(name) + increment;
        if (count == 0)
            counts.Remove(name);
        else
            counts[name] = count;
    }
}
