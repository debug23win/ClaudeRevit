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
