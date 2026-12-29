namespace ClaudeRevit.Services;

internal readonly record struct PaperBox(double X1, double Y1, double X2, double Y2)
{
    public bool Valid => double.IsFinite(X1 + Y1 + X2 + Y2) && X1 < X2 && Y1 < Y2;
    public bool Outside(PaperBox paper, double tol) => X1 < paper.X1 - tol || X2 > paper.X2 + tol || Y1 < paper.Y1 - tol || Y2 > paper.Y2 + tol;
    public bool Overlaps(PaperBox b, double tol) => Math.Min(X2, b.X2) - Math.Max(X1, b.X1) > tol && Math.Min(Y2, b.Y2) - Math.Max(Y1, b.Y1) > tol;
}
