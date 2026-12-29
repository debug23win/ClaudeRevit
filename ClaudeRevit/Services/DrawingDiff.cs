using System.Text.RegularExpressions;
namespace ClaudeRevit.Services;

internal static class DrawingDiff
{
    private sealed record Feature(Pt A, Pt B, string? Text);
    private static IEnumerable<Feature> Features(PdfVectorPage page, Similarity transform)
    {
        foreach (var s in page.Segments) yield return new(transform.Apply(s.A), transform.Apply(s.B), null);
        foreach (var l in page.Labels)
        {
            var center = transform.Apply(l.Center);
            yield return new(center, center, l.Text);
        }
    }

    // Bucket by midpoint. Matching by both endpoints handles reversed path direction.
    // Consume each match once, including repeated labels.
    internal static object Compare(PdfVectorPage reference, PdfVectorPage actual, Similarity transform,
        double tolerance, CancellationToken ct)
    {
        if (!double.IsFinite(tolerance) || tolerance is < .01 or > 10)
            throw new ArgumentException("Paper tolerance must be 0.01..10 mm.");
        var mm = Similarity.FromScale(1,default,default);
        var cells = new Dictionary<(long,long),List<Feature>>();
        (long,long) Cell(Feature f) => (checked((long)Math.Floor((f.A.X+f.B.X)/2/tolerance)),
            checked((long)Math.Floor((f.A.Y+f.B.Y)/2/tolerance)));
        var missing = new List<object>();
        var added = new List<object>();
        static void Sample(List<object> list, Feature f)
        {
            if (list.Count<20) list.Add(new { a_mm=new[]{f.A.X,f.A.Y}, b_mm=new[]{f.B.X,f.B.Y},
                text=f.Text is {Length:>100} ? f.Text[..100] : f.Text });
        }
        foreach (var f in Features(actual,mm))
        {
            ct.ThrowIfCancellationRequested();
            var key = Cell(f);
            if (!cells.TryGetValue(key,out var group)) cells[key]=group=new();
            group.Add(f);
        }
        int matchedLines=0, matchedWords=0, attempts=0;
        foreach (var f in Features(reference,transform))
        {
            ct.ThrowIfCancellationRequested();
            var (x,y)=Cell(f);
            List<Feature>? selected=null;
            int index=-1;
            double best=tolerance;
            for (int i=-1;i<=1;i++)
            for (int j=-1;j<=1;j++)
            {
                if (!cells.TryGetValue((x+i,y+j),out var group)) continue;
                for (int k=0;k<group.Count;k++)
                {
                    if (++attempts>3000000) throw new ArgumentException("Dense drawing. Reduce tolerance.");
                    var g=group[k];
                    if (f.Text!=g.Text) continue;
                    double d=Math.Min(Math.Max((f.A-g.A).Length,(f.B-g.B).Length), Math.Max((f.A-g.B).Length,(f.B-g.A).Length));
                    if (d>best) continue;
                    best=d; selected=group; index=k;
                }
            }
            if (selected==null) { Sample(missing,f); continue; }
            selected[index]=selected[^1]; selected.RemoveAt(selected.Count-1);
            if (f.Text==null) matchedLines++; else matchedWords++;
        }
        foreach (var f in cells.Values.SelectMany(g=>g)) Sample(added,f);
        var candidates=actual.Labels.Where(l=>l.Text.Length<=32 && Regex.IsMatch(l.Text,
            @"^(?:[+−-]?\d+[.,]\d{3}|[А-ЯA-Z]\d{0,2}|\d{1,3}|[Ø⌀]\d+)$"))
            .Take(40).Select(l=>new { text=l.Text,x_mm=l.Center.X*Similarity.MmPerPoint,y_mm=l.Center.Y*Similarity.MmPerPoint });
        return new {
            paper_tolerance_mm=tolerance, reference_pages=reference.PageCount, actual_pages=actual.PageCount,
            different_format=reference.Rotation!=actual.Rotation || Math.Abs(reference.WidthPt-actual.WidthPt)>.5 || Math.Abs(reference.HeightPt-actual.HeightPt)>.5,
            truncated=reference.Truncated||actual.Truncated, curves_ignored=actual.Curves+reference.Curves,
            vector_comparable=reference.Segments.Count>0&&actual.Segments.Count>0&&!reference.Truncated&&!actual.Truncated,
            missing_lines=reference.Segments.Count-matchedLines, added_lines=actual.Segments.Count-matchedLines,
            missing_words=reference.Labels.Count-matchedWords, added_words=actual.Labels.Count-matchedWords,
            missing,added,axis_level_diameter_candidates=candidates,
            limitations="Straight lines and word centers only. Check raster, fonts, curves, styles, segmentation and print visually."
        };
    }
}
