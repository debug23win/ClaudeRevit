using System.Text.Json;

namespace ClaudeRevit.Services;

internal static class Engineering
{
    // Volumes in mm³. Two vertical probes distinguish a planar interface from a small air gap.
    public static (string State,double? Area,double? Gap) Interface(bool unknown,bool eligible,double overlap,double half,double full,double depth)
    {
        if(unknown||!double.IsFinite(overlap+half+full+depth)||depth<=0)return ("unknown",null,null);
        if(overlap>.03)return ("interference",null,null);
        if(full<=.03)return ("no_vertical_contact",null,null);
        if(half<=.03)return ("gap_or_curvature",null,null);
        var area=(full-half)*2/depth;
        if(area<=0)return ("unknown",null,null);
        var gap=depth-full/area;
        if(Math.Abs(gap)>.01)return ("gap_or_curvature",area,gap);
        return (eligible?"potential_bearing":"excluded_or_layer_review",area,gap);
    }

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
    public static bool Complete(string role,JsonElement row,int size)
    {
        if(size>48000||row.ValueKind!=JsonValueKind.Object||
           new[]{"next_offset","next_cursor","next_finding_offset","next_after_id"}.Any(k=>row.TryGetProperty(k,out var v)&&v.ValueKind!=JsonValueKind.Null)||
           new[]{"stale","truncated"}.Any(k=>row.TryGetProperty(k,out var v)&&v.ValueKind!=JsonValueKind.False))return false;
        bool Zero(string key)=>row.TryGetProperty(key,out var n)&&n.ValueKind==JsonValueKind.Number&&n.TryGetInt32(out var count)&&count==0;
        return role switch
        {
            "drawing"=>Zero("count")&&Zero("incomplete_checks"),
            "model" or "quantities"=>row.TryGetProperty("rows",out var rows)&&rows.ValueKind==JsonValueKind.Array&&
                (role=="model"||rows.GetArrayLength()>0),
            _=>false
        };
    }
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
