namespace LandformBrush.Core;

/// <summary>One step of undo. Applying it swaps before and after, so it works both ways.</summary>
public abstract class Step
{
    public abstract bool IsEmpty { get; }
    public abstract long Bytes { get; }
    /// <summary>Swaps before and after, and returns the blocks of nodes whose soft ground changed or that have to be drawn again.</summary>
    internal abstract List<NodeRect> Swap(Ground g);
}

/// <summary>The heights one stroke changed, in square blocks of nodes. Applying it swaps old and new, so it works both ways.</summary>
public sealed class StrokeRecord : Step
{
    internal const int Size = 64;
    readonly Dictionary<int, float[]> _blocks;

    internal StrokeRecord(Dictionary<int, float[]> blocks) => _blocks = blocks;

    public override bool IsEmpty => _blocks.Count == 0;
    public override long Bytes => (long)_blocks.Count * Size * Size * sizeof(float);

    internal static int TileOf(Ground g, int i, int j) => j / Size * ((g.Nx - 1) / Size + 1) + i / Size;

    static NodeRect Nodes(Ground g, int block)
    {
        int across = (g.Nx - 1) / Size + 1, i = block % across * Size, j = block / across * Size;
        return new(i, j, Math.Min(i + Size, g.Nx) - 1, Math.Min(j + Size, g.Ny) - 1);
    }

    /// <summary>What changed in the soft ground since a copy of it was made.</summary>
    public static StrokeRecord Since(Ground g, float[] before)
    {
        var blocks = new Dictionary<int, float[]>();
        for (int j = 0; j < g.Ny; j += Size)
            for (int i = 0; i < g.Nx; i += Size)
            {
                int block = TileOf(g, i, j);
                var data = new float[Size * Size];
                var r = Nodes(g, block);
                for (int y = r.J0; y <= r.J1; y++) before.AsSpan(y * g.Nx + r.I0, r.I1 - r.I0 + 1).CopyTo(data.AsSpan((y - r.J0) * Size));
                if (!Same(g, block, data)) blocks[block] = data;
            }
        return new(blocks);
    }

    internal static float[] Read(Ground g, int block)
    {
        var r = Nodes(g, block);
        var data = new float[Size * Size];
        for (int j = r.J0; j <= r.J1; j++) g.H.AsSpan(j * g.Nx + r.I0, r.I1 - r.I0 + 1).CopyTo(data.AsSpan((j - r.J0) * Size));
        return data;
    }

    internal static bool Same(Ground g, int block, float[] data)
    {
        var r = Nodes(g, block);
        for (int j = r.J0; j <= r.J1; j++)
        {
            int n = r.I1 - r.I0 + 1;
            if (!g.H.AsSpan(j * g.Nx + r.I0, n).SequenceEqual(data.AsSpan((j - r.J0) * Size, n))) return false;
        }
        return true;
    }

    internal override List<NodeRect> Swap(Ground g)
    {
        var dirty = new List<NodeRect>();
        foreach (int block in _blocks.Keys.ToArray())
        {
            var now = Read(g, block);
            var r = Nodes(g, block);
            var data = _blocks[block];
            for (int j = r.J0; j <= r.J1; j++) data.AsSpan((j - r.J0) * Size, r.I1 - r.I0 + 1).CopyTo(g.H.AsSpan(j * g.Nx + r.I0));
            _blocks[block] = now;
            dirty.Add(r);
        }
        return dirty;
    }
}

/// <summary>Undo and redo, one step per stroke or change of a line.</summary>
public sealed class History
{
    readonly Ground _g;
    readonly LinkedList<Step> _undo = new();
    readonly Stack<Step> _redo = new();
    readonly long _limit;
    long _bytes;

    public History(Ground ground, long limitBytes = 512L << 20) { _g = ground; _limit = limitBytes; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Add(Step stroke)
    {
        if (stroke.IsEmpty) return;
        _redo.Clear();
        _undo.AddLast(stroke);
        _bytes = _undo.Sum(s => s.Bytes);
        while (_bytes > _limit && _undo.Count > 1) { _bytes -= _undo.First!.Value.Bytes; _undo.RemoveFirst(); }
    }

    /// <summary>Takes back the last stroke and returns the blocks of nodes that changed.</summary>
    public IReadOnlyList<NodeRect> Undo()
    {
        if (_undo.Last is not { } last) return Array.Empty<NodeRect>();
        _undo.RemoveLast();
        _redo.Push(last.Value);
        return last.Value.Swap(_g);
    }

    public IReadOnlyList<NodeRect> Redo()
    {
        if (!_redo.TryPop(out var s)) return Array.Empty<NodeRect>();
        _undo.AddLast(s);
        return s.Swap(_g);
    }
}
