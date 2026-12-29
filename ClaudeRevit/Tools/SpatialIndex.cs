namespace ClaudeRevit.Tools;

// Immutable broad phase. Only numbers and indices, no Revit objects.
internal readonly record struct Bounds3(double X, double Y, double Z, double U, double V, double W)
{
    public bool Overlaps(Bounds3 b) =>
        X <= b.U && U >= b.X && Y <= b.V && V >= b.Y && Z <= b.W && W >= b.Z;

    public Bounds3 Union(Bounds3 b) => new(Math.Min(X,b.X), Math.Min(Y,b.Y), Math.Min(Z,b.Z),
        Math.Max(U,b.U), Math.Max(V,b.V), Math.Max(W,b.W));

    public double CenterSum(int axis) => axis == 0 ? X + U : axis == 1 ? Y + V : Z + W;
}

internal sealed class SpatialIndex
{
    private readonly (Bounds3 Box, int Id)[] _entries;
    private sealed record Node(Bounds3 Box, int Start, int End, Node? Left, Node? Right);
    private readonly Node? _root;

    public SpatialIndex(IEnumerable<(Bounds3 Box, int Id)> entries)
    {
        _entries = entries.ToArray();
        if (_entries.Length > 0) _root = Build(0, _entries.Length);
    }

    private Node Build(int start, int end)
    {
        var box = _entries[start].Box;
        for (int i = start + 1; i < end; ++i) box = box.Union(_entries[i].Box);
        if (end - start <= 12) return new(box, start, end, null, null);
        double x = box.U - box.X, y = box.V - box.Y, z = box.W - box.Z;
        int axis = x >= y && x >= z ? 0 : y >= z ? 1 : 2;
        Array.Sort(_entries, start, end - start, Comparer<(Bounds3 Box, int Id)>.Create(
            (a,b) => a.Box.CenterSum(axis).CompareTo(b.Box.CenterSum(axis))));
        int mid = (start + end) / 2;
        return new(box, start, end, Build(start, mid), Build(mid, end));
    }

    public List<int> Find(Bounds3 query)
    {
        var result = new List<int>();
        void Visit(Node? node)
        {
            if (node == null || !query.Overlaps(node.Box)) return;
            if (node.Left != null) { Visit(node.Left); Visit(node.Right); return; }
            for (int i = node.Start; i < node.End; i++)
                if (query.Overlaps(_entries[i].Box)) result.Add(_entries[i].Id);
        }
        Visit(_root);
        return result;
    }
}
