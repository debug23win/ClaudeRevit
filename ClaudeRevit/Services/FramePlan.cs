namespace ClaudeRevit.Services;

internal sealed record FramePlan(double[] X, double[] Y, (int A,int B)[] Spans)
{
    internal static FramePlan Create(double[] x, double[] y)
    {
        foreach (var axis in new[]{x,y})
        {
            if(axis.Length is <2 or >20 || axis.Any(d=>!double.IsFinite(d) || Math.Abs(d)>15000000))
                throw new ArgumentException("Provide 2..20 finite project coordinates per axis within 15 km.");
            for(int i=1;i<axis.Length;i++)
                if(axis[i]-axis[i-1]<100) throw new ArgumentException("Grid coordinates must increase by at least 100 mm.");
        }
        if(x.Length*y.Length>100)throw new ArgumentException("Limit each frame to 100 nodes.");
        var spans=new List<(int,int)>();
        for(int n=0;n<x.Length*y.Length;n++)
        {
            if(n%x.Length>0)spans.Add((n-1,n));
            if(n>=x.Length)spans.Add((n-x.Length,n));
        }
        return new(x,y,spans.ToArray());
    }
}
