using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// The test mod's bill_search events: one per ingredient search of a named worker, after the mods changed its pick,
/// with the tick, the first pick and where it came from ("fresh", "cache", "skipped" or "none"). See
/// <see cref="CompatSuite.NextBillSearchAsync"/> for reading the next one on each peer.
/// </summary>
internal static class BillSearches
{
    /// <summary>The event's data when a log line is a bill_search event, otherwise null.</summary>
    public static JsonObject? Event(string line)
    {
        if (Peer.ParseEvent(line) is JsonObject e && ((string?)e["phase"] == "bill_search"))
        {
            return e["data"]?.AsObject();
        }

        return null;
    }

    /// <summary>
    /// The worker's first search in these log lines at or after the tick that found ingredients and that the game tick
    /// or a command ran, not a player's interface; null when there is none.
    /// </summary>
    public static JsonObject? First(IEnumerable<string> lines, string worker, int tick)
    {
        return lines.Select(Event).FirstOrDefault(e => (e != null) && ((string?)e["pawn"] == worker)
            && ((bool?)e["interface"] != true) && ((bool?)e["result"] == true) && (Tick(e) >= tick));
    }

    public static string? Pick(JsonObject search)
    {
        return (string?)search["pick"];
    }

    public static int Tick(JsonObject search)
    {
        return (int)search["tick"]!;
    }

    /// <summary>A search for a failure message: the pick, the tick and where the pick came from.</summary>
    public static string Describe(JsonObject search)
    {
        if ((string?)search["source"] == "cache")
        {
            return $"got {Pick(search)} at tick {Tick(search)} from its cache, picked there at tick "
                + $"{(int?)search["cached_at"]}";
        }

        return $"picked {Pick(search)} at tick {Tick(search)} ({(string?)search["source"]})";
    }
}
