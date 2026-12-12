using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ImpinjR700;

/// <summary>将参考手套的分节网格按当前关节姿态绘制到掌心视图。</summary>
internal sealed class GloveRenderer : IDisposable
{
    private const int Width = 520;
    private const int Height = 350;
    private const float ModelScale = 98;
    private static readonly Vector3 Light = Vector3.Normalize(new(-.35f, .7f, 1));
    private static readonly Vector3 Fill = Vector3.Normalize(new(.8f, -.5f, .3f));
    private static readonly Vector3 Eye = Vector3.Normalize(new(-.10f, .20f, 1));
    private static readonly Vector3 Right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Eye));
    private static readonly Vector3 Up = Vector3.Cross(Eye, Right);
    private static readonly Vector3 HalfLight = Vector3.Normalize(Light + Eye);
    private static readonly Vector3[] Materials = [new(27, 31, 37), new(19, 22, 27), new(38, 43, 51)];
    private readonly GloveMesh _model = GloveMesh.Reference;
    private readonly int[] _pixels = new int[Width * Height];
    private readonly float[] _depth = new float[Width * Height];
    private readonly int[] _basePixels;
    private readonly float[] _baseDepth;
    private readonly Bitmap _bitmap = new(Width, Height, PixelFormat.Format32bppArgb);
    private readonly HandSkeleton.JointAngles[] _lastAngles = new HandSkeleton.JointAngles[HandSkeleton.FingerCount];
    private bool _hasFrame;

    internal GloveRenderer()
    {
        Array.Fill(_depth, float.NegativeInfinity);
        foreach (var id in _model.Palm)
        {
            var node = _model.Nodes[id];
            DrawMesh(_model.Meshes[node.Mesh], Matrix4x4.CreateTranslation(node.Offset));
        }
        _basePixels = (int[])_pixels.Clone();
        _baseDepth = (float[])_depth.Clone();
    }

    internal void Draw(Graphics graphics, HandMotion pose, TimeSpan time)
    {
        var changed = !_hasFrame;
        for (var f = 0; f < _lastAngles.Length; f++)
        {
            var next = pose.GetAngles(f, time);
            changed |= next != _lastAngles[f];
            _lastAngles[f] = next;
        }
        if (changed)
        {
            Array.Copy(_basePixels, _pixels, _pixels.Length);
            Array.Copy(_baseDepth, _depth, _depth.Length);
            for (var f = 0; f < _lastAngles.Length; f++)
            {
                DrawFinger(f, _lastAngles[f]);
            }
            var data = _bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length);
            }
            finally
            {
                _bitmap.UnlockBits(data);
            }
            _hasFrame = true;
        }
        graphics.DrawImage(_bitmap, new Rectangle(23, 14, Width - 30, Height - 22), 0, 0, Width, Height, GraphicsUnit.Pixel);
    }

    private void DrawFinger(int finger, HandSkeleton.JointAngles angles)
    {
        Span<Matrix4x4> joints = stackalloc Matrix4x4[HandSkeleton.JointCount];
        _model.PlaceFinger(finger, angles, joints);
        var chain = _model.Fingers[finger];
        for (var joint = 0; joint < chain.Length; joint++)
        {
            foreach (var partId in _model.Nodes[chain[joint]].Children)
            {
                var part = _model.Nodes[partId];
                if (part.Mesh >= 0)
                {
                    DrawMesh(_model.Meshes[part.Mesh], Matrix4x4.CreateTranslation(part.Offset) * joints[joint]);
                }
            }
        }
    }

    private readonly record struct Vertex(float X, float Y, float Z, Vector3 Color);

    private void DrawMesh(GloveMesh.Mesh mesh, Matrix4x4 transform)
    {
        var vertexPool = System.Buffers.ArrayPool<Vertex>.Shared;
        var vertices = vertexPool.Rent(mesh.Positions.Length);
        try
        {
            for (var i = 0; i < mesh.Positions.Length; i++)
            {
                var position = Vector3.Transform(mesh.Positions[i], transform);
                var normal = Vector3.TransformNormal(mesh.Normals[i], transform);
                var diffuse = MathF.Max(0, Vector3.Dot(normal, Light));
                var fill = MathF.Max(0, Vector3.Dot(normal, Fill));
                var rim = 1 - MathF.Max(0, Vector3.Dot(normal, Eye));
                var shine = MathF.Pow(MathF.Max(0, Vector3.Dot(normal, HalfLight)), 28);
                var color = Materials[mesh.Material] * (.49f + 1.10f * diffuse + .28f * fill)
                    + new Vector3(19 * rim * rim + 33 * shine);
                vertices[i] = new Vertex(
                    291 + Vector3.Dot(position, Right) * ModelScale,
                    179 - Vector3.Dot(position, Up) * ModelScale,
                    Vector3.Dot(position, Eye), color);
            }

            var indices = mesh.Indices;
            for (var i = 0; i < indices.Length; i += 3)
            {
                Triangle(vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]);
            }
        }
        finally
        {
            vertexPool.Return(vertices);
        }
    }

    private void Triangle(Vertex a, Vertex b, Vertex c)
    {
        var bx = b.X - a.X;
        var by = b.Y - a.Y;
        var cx = c.X - a.X;
        var cy = c.Y - a.Y;
        var area = bx * cy - by * cx;
        if (area >= -.0001f) return;
        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        var maxX = Math.Min(Width - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        var maxY = Math.Min(Height - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        var inv = 1 / area;
        var colorB = b.Color - a.Color;
        var colorC = c.Color - a.Color;
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                var dx = x + .5f - a.X;
                var dy = y + .5f - a.Y;
                var u = (dx * cy - dy * cx) * inv;
                var v = (bx * dy - by * dx) * inv;
                if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                var z = a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z);
                var idx = y * Width + x;
                if (z <= _depth[idx]) continue;
                _depth[idx] = z;
                var color = a.Color + u * colorB + v * colorC;
                _pixels[idx] = unchecked((int)0xff000000) | ((int)color.X << 16) | ((int)color.Y << 8) | (int)color.Z;
            }
        }
    }

    public void Dispose() => _bitmap.Dispose();
}
