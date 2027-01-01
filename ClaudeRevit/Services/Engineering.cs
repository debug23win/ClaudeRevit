namespace ClaudeRevit.Services;

internal static class Engineering
{
    // Reverse traversal gives a shortest supported chain even for cyclic frames.
    public static Dictionary<long,long> Paths(IEnumerable<long> roots, IEnumerable<(long upper,long lower)> links)
    {
        var incoming = links.ToLookup(x=>x.lower,x=>x.upper);
        var next = roots.Distinct().ToDictionary(x=>x);
        var queue = new Queue<long>(next.Keys);
        while(queue.TryDequeue(out var id))
            foreach(var upper in incoming[id])
                if(next.TryAdd(upper,id)) queue.Enqueue(upper);
        return next;
    }
}

internal sealed record ReviewVote(string Role,string Decision,string Evidence)
{
    public static ReviewVote Parse(string role,string text)
    {
        using var json=System.Text.Json.JsonDocument.Parse(text);
        var root=json.RootElement;
        var decision=root.GetProperty("decision").GetString();
        var evidence=root.GetProperty("evidence").GetString();
        if(decision is not ("pass" or "veto" or "incomplete")||string.IsNullOrWhiteSpace(evidence)||evidence.Length>3000)
            throw new ArgumentException("Invalid specialist response.");
        return new(role,decision,evidence);
    }
    public static bool Accepted(IEnumerable<ReviewVote> votes,bool complete,bool stale)
    {
        var all=votes.ToArray();
        return complete&&!stale&&all.Length==3&&all.All(v=>v.Decision=="pass")&&
            all.Select(v=>v.Role).ToHashSet().SetEquals(["model","quantities","drawing"]);
    }
}
