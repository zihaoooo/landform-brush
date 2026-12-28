using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>The face of one line, from its foot to its top, with the two edges as lines and the contours across it.</summary>
sealed record WallMesh(Mesh Mesh, Line[] Edges, Line[] Thin, Line[] Heavy)
{
    public static WallMesh Build(Ground g, IReadOnlyList<Breaks.Face> faces, double scale)
    {
        var br = g.Breaks!;
        Point3d P(int id) { var (x, y) = br.Place(id); return new Point3d(x, y, br.Height(id)) * scale; }
        int n = faces.Count;
        var quads = new (Point3d A, Point3d B, Point3d C, Point3d D)[n]; var normals = new Vector3d[n];
        for (int k = 0; k < n; k++)
        {
            var f = faces[k];
            var q = quads[k] = (P(f.Right0), P(f.Right1), P(f.Left1), P(f.Left0));
            var along = q.B - q.A + (q.C - q.D); var up = q.D - q.A + (q.C - q.B);
            bool leftHigh = up.Z >= 0;
            if (!leftHigh) up = -up;
            if (up.Length < 0.02 * scale) up = Vector3d.ZAxis;
            var m = Vector3d.CrossProduct(along, up); m.Unitize();
            normals[k] = leftHigh ? m : -m;         // the face looks out over the lower ground
        }
        // Neighbours share a normal where the wall bends softly, and keep their own at a corner.
        Vector3d Shared(int a, int b)
        {
            if (b < 0 || b >= n || normals[a] * normals[b] < 0.85 || quads[a].A.DistanceTo(quads[b].B) > 1e-6 * scale && quads[a].B.DistanceTo(quads[b].A) > 1e-6 * scale) return normals[a];
            var s = normals[a] + normals[b]; s.Unitize(); return s;
        }
        var mesh = new Mesh(); var edges = new Line[2 * n];
        var points = new Point3d[4 * n]; var shade = new Vector3f[4 * n]; var made = new MeshFace[n];
        for (int k = 0; k < n; k++)
        {
            var q = quads[k];
            (points[4 * k], points[4 * k + 1], points[4 * k + 2], points[4 * k + 3]) = (q.A, q.B, q.C, q.D);
            shade[4 * k] = shade[4 * k + 3] = (Vector3f)Shared(k, k - 1); shade[4 * k + 1] = shade[4 * k + 2] = (Vector3f)Shared(k, k + 1);
            made[k] = new(4 * k, 4 * k + 1, 4 * k + 2, 4 * k + 3);
            edges[2 * k] = new(q.A, q.B); edges[2 * k + 1] = new(q.D, q.C);
        }
        mesh.Vertices.AddVertices(points); mesh.Normals.AddRange(shade); mesh.Faces.AddFaces(made);
        mesh.TextureCoordinates.SetTextureCoordinates(shade.Select(Relief.WallTone).ToArray());
        var thin = new List<Line>(); var heavy = new List<Line>();
        foreach (var c in Contours.OnFaces(g, faces))
        {
            var to = c.Level % GroundDisplay.IndexEvery == 0 ? heavy : thin;
            Point3d At(Vec3 p) => new Point3d(p.X, p.Y, p.Z) * scale;
            for (int k = 1; k < c.Points.Length; k++) to.Add(new(At(c.Points[k - 1]), At(c.Points[k])));
        }
        return new(mesh, edges, thin.ToArray(), heavy.ToArray());
    }
}
