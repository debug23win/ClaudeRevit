namespace ClaudeRevit.Services;

internal readonly record struct PaperBox(double X1, double Y1, double X2, double Y2)
{
    public bool Valid => double.IsFinite(X1 + Y1 + X2 + Y2) && X1 < X2 && Y1 < Y2;
    public bool Outside(PaperBox paper, double tol) => X1 < paper.X1 - tol || X2 > paper.X2 + tol || Y1 < paper.Y1 - tol || Y2 > paper.Y2 + tol;
    public bool Overlaps(PaperBox b, double tol) => Math.Min(X2, b.X2) - Math.Max(X1, b.X1) > tol && Math.Min(Y2, b.Y2) - Math.Max(Y1, b.Y1) > tol;
}

internal static class SheetPacking
{
    internal static (double X,double Y)? Nearest(PaperBox paper,IReadOnlyList<PaperBox> parts,
        IReadOnlyList<PaperBox> occupied,double gap,double step,int rings)
    {
        if(!paper.Valid||parts.Count==0||parts.Any(p=>!p.Valid)||occupied.Any(p=>!p.Valid)||step<=0||gap<0)return null;
        bool Fits(double x,double y)
        {
            foreach(var p in parts)
            {
                var shifted=new PaperBox(p.X1+x,p.Y1+y,p.X2+x,p.Y2+y);
                if(shifted.Outside(paper,-gap))return false;
                foreach(var b in occupied)if(shifted.Overlaps(b,-gap))return false;
            }
            return true;
        }
        for(int r=1;r<=rings;r++)
        {
            for(int n=0;n<=r;n++)
            foreach(int sign in new[]{1,-1})
            foreach(int side in new[]{1,-1})
            {
                double a=r*side*step,b=n*sign*step;
                if(Fits(a,b))return(a,b);
                if(Fits(b,a))return(b,a);
            }
        }
        return null;
    }
}

internal static class SheetPrint
{
    internal static bool Accept(System.Text.Json.JsonElement before,System.Text.Json.JsonElement after)
    {
        var ink=before.GetProperty("ink_fraction").GetDouble();
        var final=after.GetProperty("ink_fraction").GetDouble();
        return !before.GetProperty("possible_blank").GetBoolean() && !after.GetProperty("possible_blank").GetBoolean()
            && after.GetProperty("pages").GetInt32()==1 && before.GetProperty("pages").GetInt32()==1
            && final>=ink*.85 && final<=ink*1.2
            && after.GetProperty("edge_pixels").GetInt32()<=before.GetProperty("edge_pixels").GetInt32()
            && (after.GetProperty("edge_mask").GetInt32() & ~before.GetProperty("edge_mask").GetInt32())==0;
    }
}
