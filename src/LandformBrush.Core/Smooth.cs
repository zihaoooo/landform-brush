namespace LandformBrush.Core;

/// <summary>
/// Smooth: every node moves towards the average of the ground around it, so humps sink, hollows fill and an even slope
/// stays as it is. The reach of the average grows with the brush, so a wide brush evens out wide humps.
/// </summary>
public sealed partial class Stroke
{
    readonly float _evening;
    float[] _dose = Array.Empty<float>(), _across = Array.Empty<float>(), _average = Array.Empty<float>();

    /// <summary>Seconds each node of a rectangle spends under the brush, weighed by the brush profile. Starts at zero.</summary>
    float[] Dose(NodeRect r)
    {
        int n = (r.I1 - r.I0 + 1) * (r.J1 - r.J0 + 1);
        if (_dose.Length < n) _dose = new float[n]; else Array.Clear(_dose, 0, n);
        return _dose;
    }

    void Even(NodeRect rect, float[] dose)
    {
        int half = Math.Max(1, (int)Math.Round(_r / 3 / _g.Cell)), pad = 2 * half, nx = _g.Nx;
        var win = new NodeRect(Math.Max(0, rect.I0 - pad), Math.Max(0, rect.J0 - pad), Math.Min(nx - 1, rect.I1 + pad), Math.Min(_g.Ny - 1, rect.J1 + pad));
        int w = win.I1 - win.I0 + 1, h = win.J1 - win.J0 + 1;
        if (_average.Length < w * h) { _average = new float[w * h]; _across = new float[w * h]; }

        // Along rows, then along columns, twice. A line of nodes ends at a fixed curve and at the edge of the site, so the
        // average never reaches through a wall.
        Func<int, int, bool>? linkX = null, linkY = null;
        if (_g.Breaks != null || _g.Missing != null)
        {
            linkX = (j, i) => LinkedX(i + win.I0, j + win.J0);
            linkY = (i, j) => LinkedY(i + win.I0, j + win.J0);
        }
        Average(_g.H, win.J0 * nx + win.I0, nx, _across, w, h, half, linkX);
        Average(_across, 0, h, _average, h, w, half, linkY);
        Average(_average, 0, w, _across, w, h, half, linkX);
        Average(_across, 0, h, _average, h, w, half, linkY);

        int rw = rect.I1 - rect.I0 + 1;
        ForRows(rect, j =>
        {
            int d = (j - rect.J0) * rw, a = (j - win.J0) * w + rect.I0 - win.I0, k = j * nx + rect.I0;
            for (int i = 0; i < rw; i++)
                if (dose[d + i] > 0) _g.H[k + i] += (_average[a + i] - _g.H[k + i]) * (1 - MathF.Exp(-_evening * dose[d + i]));
        });
    }

    // The running average along each line, written with lines and positions swapped. Where a line ends inside the reach,
    // the average is lopsided; the mean slope of the lines corrects it, so a plane stays a plane up to the edge.
    static void Average(float[] from, int first, int stride, float[] to, int length, int lines, int half, Func<int, int, bool>? linked)
    {
        double rise = 0; long run = 0;
        for (int l = 0; l < lines; l++)
            for (int a = 0, b; a < length; a = b + 1)
            {
                b = End(l, a);
                rise += from[first + l * stride + b] - from[first + l * stride + a]; run += b - a;
            }
        double slope = run > 0 ? rise / run : 0;
        ForRows(new NodeRect(0, 0, length - 1, lines - 1), l =>
        {
            int at = first + l * stride;
            for (int a = 0, b; a < length; a = b + 1)
            {
                b = End(l, a);
                double sum = 0; int lo = a, hi = a - 1;
                for (int i = a; i <= b; i++)
                {
                    int newLo = Math.Max(a, i - half), newHi = Math.Min(b, i + half);
                    while (hi < newHi) sum += from[at + ++hi];
                    while (lo < newLo) sum -= from[at + lo++];
                    to[i * lines + l] = (float)(sum / (hi - lo + 1) + slope * (i - (lo + hi) * 0.5));
                }
            }
        });

        int End(int line, int start)
        {
            if (linked == null) return length - 1;
            while (start < length - 1 && linked(line, start)) start++;
            return start;
        }
    }

    // Whether a node and the next one along x, or along y, lie on the same piece of ground.
    bool LinkedX(int i, int j)
    {
        int k = j * _g.Nx + i;
        return _g.Breaks?.CutX(k) != true && (_g.Missing == null || j < _g.Ny - 1 && !_g.Missing[k] || j > 0 && !_g.Missing[k - _g.Nx]);
    }
    bool LinkedY(int i, int j)
    {
        int k = j * _g.Nx + i;
        return _g.Breaks?.CutY(k) != true && (_g.Missing == null || i < _g.Nx - 1 && !_g.Missing[k] || i > 0 && !_g.Missing[k - 1]);
    }
}
