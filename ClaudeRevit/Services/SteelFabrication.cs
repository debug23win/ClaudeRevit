namespace ClaudeRevit.Services;

internal static class SteelFabrication
{
    internal record Layer(string Part,double Start,double End,bool Bore);
    internal record Interface(string Left,string Right,double GapMm,double OverlapMm);
    internal record Stack(double MaterialMm,double GripMm,Interface[] Interfaces,double? RequiredMm,double[] CandidatesMm);
    public static Stack Measure(IEnumerable<Layer> input,double? allowance,IEnumerable<double> lengths)
    {
        var layers=input.OrderBy(l=>l.Start).ThenByDescending(l=>l.End).ToArray();
        if(layers.Length==0||layers.Any(l=>!double.IsFinite(l.Start+l.End)||l.End<=l.Start))
            throw new ArgumentException("Expected finite stack layers.");
        var stock=lengths.Distinct().Order().ToArray();
        if(stock.Any(n=>!double.IsFinite(n)||n<=0)||allowance.HasValue&&(!double.IsFinite(allowance.Value)||allowance<0))
            throw new ArgumentException("Invalid bolt lengths or allowance.");
        var edges=new List<Interface>();
        var last=layers[0];
        foreach(var layer in layers.Skip(1))
        {
            edges.Add(new(last.Part,layer.Part,Math.Max(layer.Start-last.End,0),
                Math.Max(Math.Min(layer.End,last.End)-layer.Start,0)));
            if(layer.End>last.End)last=layer;
        }
        double grip=last.End-layers[0].Start;
        double? required=grip+allowance;
        return new(layers.Sum(l=>l.End-l.Start),grip,edges.ToArray(),required,
            stock.Where(v=>required.HasValue&&v>=required.Value).ToArray());
    }

    internal record Item(string Mark,string Designation,int Count);
    internal record Difference(string Mark,string Designation,int Detail,int Schedule);
    public static Difference[] Compare(IEnumerable<Item> detail,IEnumerable<Item> schedule)
    {
        static Dictionary<(string Mark,string Designation),int> Counts(IEnumerable<Item> items)=>
            items.GroupBy(i=>(i.Mark.Trim().ToUpperInvariant(),i.Designation.Trim().ToUpperInvariant()))
                .ToDictionary(g=>g.Key,g=>g.Sum(i=>i.Count>0?i.Count:throw new ArgumentException("Expected positive counts.")));
        var a=Counts(detail);var b=Counts(schedule);
        return a.Keys.Union(b.Keys).Where(k=>a.GetValueOrDefault(k)!=b.GetValueOrDefault(k))
            .Select(k=>new Difference(k.Mark,k.Designation,a.GetValueOrDefault(k),b.GetValueOrDefault(k))).ToArray();
    }
}
