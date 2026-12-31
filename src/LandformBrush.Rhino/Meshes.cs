using System.Runtime.InteropServices;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// Whole meshes in and out of Rhino in one piece. Its lists take and give faces, normals and texture coordinates one by one, which takes a
/// tenth of a second and more for a ground of a million cells.
/// </summary>
static class Meshes
{
    /// <summary>A mesh with a normal for every vertex, in single precision.</summary>
    public static Mesh Make(ReadOnlySpan<Point3f> vertices, ReadOnlySpan<Vector3f> normals, ReadOnlySpan<MeshFace> faces) => Make(vertices, default, normals, faces);

    /// <summary>The same, and in double precision too when asked for.</summary>
    public static Mesh Make(Point3d[] vertices, ReadOnlySpan<Vector3f> normals, ReadOnlySpan<MeshFace> faces, bool exact) =>
        Make(Array.ConvertAll(vertices, p => new Point3f((float)p.X, (float)p.Y, (float)p.Z)), exact ? vertices : default, normals, faces);

    static unsafe Mesh Make(ReadOnlySpan<Point3f> vertices, ReadOnlySpan<Point3d> exact, ReadOnlySpan<Vector3f> normals, ReadOnlySpan<MeshFace> faces)
    {
        var mesh = new Mesh();
        mesh.Vertices.Count = vertices.Length; mesh.Normals.Count = normals.Length; mesh.Faces.Count = faces.Length;
        mesh.Vertices.UseDoublePrecisionVertices = exact.Length > 0;
        using var access = mesh.GetUnsafeLock(true);
        vertices.CopyTo(new Span<Point3f>(access.VertexPoint3fArray(out int nv), nv));
        if (exact.Length > 0) exact.CopyTo(new Span<Point3d>(access.VertexPoint3dArray(out int nd), nd));
        normals.CopyTo(new Span<Vector3f>(access.NormalVector3fArray(out int nn), nn));
        faces.CopyTo(new Span<MeshFace>(access.FacesArray(out int nf), nf));
        mesh.ReleaseUnsafeLock(access);
        return mesh;
    }

    public static unsafe MeshFace[] Faces(Mesh mesh)
    {
        using var access = mesh.GetUnsafeLock(false);
        var faces = new Span<MeshFace>(access.FacesArray(out int n), n).ToArray();
        mesh.ReleaseUnsafeLock(access);
        return faces;
    }

    public static Point2f[] Texture(Mesh mesh) => MemoryMarshal.Cast<float, Point2f>(mesh.TextureCoordinates.ToFloatArray()).ToArray();
    public static Vector3f[] Normals(Mesh mesh) => MemoryMarshal.Cast<float, Vector3f>(mesh.Normals.ToFloatArray()).ToArray();
}
