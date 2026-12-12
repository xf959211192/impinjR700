using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ImpinjR700;

/// <summary>读取实验版随附的手套网格和关节层级。</summary>
internal sealed class GloveMesh
{
    internal static GloveMesh Reference { get; } = Load();

    private GloveMesh(Node[] nodes, Mesh[] meshes, int[] palm, int[][] fingers)
    {
        Nodes = nodes;
        Meshes = meshes;
        Palm = palm;
        Fingers = fingers;
    }

    internal Node[] Nodes { get; }
    internal Mesh[] Meshes { get; }
    internal int[] Palm { get; }
    internal int[][] Fingers { get; }

    internal void PlaceFinger(int finger, HandSkeleton.JointAngles angles, Span<Matrix4x4> joints)
    {
        const float radians = MathF.PI / 180;
        var parent = Matrix4x4.Identity;
        var chain = Fingers[finger];
        for (var joint = 0; joint < chain.Length; joint++)
        {
            parent = Matrix4x4.CreateRotationY(angles.FlexAt(joint) * radians) *
                Matrix4x4.CreateRotationZ(angles.SplayAt(joint) * radians) *
                Matrix4x4.CreateTranslation(Nodes[chain[joint]].Offset) * parent;
            joints[joint] = parent;
        }
    }

    private static GloveMesh Load()
    {
        using var stream = typeof(GloveMesh).Assembly.GetManifestResourceStream(
            "ImpinjR700.GestureAssets.RFID_Gesture_Hand_Palm.glb")
            ?? throw new InvalidOperationException("缺少实验手套的三维模型资源。");
        using var file = new BinaryReader(stream);
        if (file.ReadUInt32() != 0x46546c67 || file.ReadUInt32() != 2 || file.ReadUInt32() != stream.Length)
        {
            throw new InvalidDataException("手套模型的 GLB 文件头无效。");
        }

        using var document = JsonDocument.Parse(ReadChunk(file, 0x4e4f534a));
        var data = ReadChunk(file, 0x004e4942);
        var model = document.RootElement;
        var accessors = model.GetProperty("accessors");
        var views = model.GetProperty("bufferViews");

        T[] ReadAccessor<T>(int index, int componentType, string shape) where T : unmanaged
        {
            var accessor = accessors[index];
            var view = views[accessor.GetProperty("bufferView").GetInt32()];
            var offset = IntOr(view, "byteOffset", 0) + IntOr(accessor, "byteOffset", 0);
            var count = accessor.GetProperty("count").GetInt32();
            var size = Marshal.SizeOf<T>();
            if (accessor.GetProperty("componentType").GetInt32() != componentType ||
                accessor.GetProperty("type").GetString() != shape ||
                view.GetProperty("buffer").GetInt32() != 0 || IntOr(view, "byteStride", size) != size)
            {
                throw new InvalidDataException("手套网格的顶点格式无效。");
            }
            return MemoryMarshal.Cast<byte, T>(data.AsSpan(offset, checked(count * size))).ToArray();
        }

        var meshes = model.GetProperty("meshes").EnumerateArray().Select(mesh =>
        {
            var primitive = mesh.GetProperty("primitives")[0];
            var attributes = primitive.GetProperty("attributes");
            return new Mesh(
                ReadAccessor<Vector3>(attributes.GetProperty("POSITION").GetInt32(), 5126, "VEC3"),
                ReadAccessor<Vector3>(attributes.GetProperty("NORMAL").GetInt32(), 5126, "VEC3"),
                ReadAccessor<ushort>(primitive.GetProperty("indices").GetInt32(), 5123, "SCALAR"),
                primitive.GetProperty("material").GetInt32());
        }).ToArray();
        var nodes = model.GetProperty("nodes").EnumerateArray().Select(node =>
        {
            var offset = node.TryGetProperty("translation", out var translation)
                ? new Vector3(translation[0].GetSingle(), translation[1].GetSingle(), translation[2].GetSingle())
                : Vector3.Zero;
            var children = node.TryGetProperty("children", out var list) ? ReadIndices(list) : [];
            return new Node(offset, children, IntOr(node, "mesh", -1));
        }).ToArray();
        var scene = model.GetProperty("scenes")[model.GetProperty("scene").GetInt32()];
        var root = scene.GetProperty("nodes")[0].GetInt32();
        var palm = nodes[root].Children.Where(child => nodes[child].Mesh >= 0).ToArray();
        var fingers = model.GetProperty("extras").GetProperty("fingerRig").EnumerateArray()
            .Select(finger => ReadIndices(finger.GetProperty("nodes"))).ToArray();
        if (palm.Length == 0 || fingers.Length != HandSkeleton.FingerCount ||
            fingers.Any(finger => finger.Length != HandSkeleton.JointCount))
        {
            throw new InvalidDataException("手套模型的掌部或指节层级不完整。");
        }
        return new GloveMesh(nodes, meshes, palm, fingers);
    }

    private static byte[] ReadChunk(BinaryReader reader, uint expectedKind)
    {
        var length = reader.ReadInt32();
        if (reader.ReadUInt32() != expectedKind || length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException("手套模型的数据块无效。");
        }
        return reader.ReadBytes(length);
    }

    private static int IntOr(JsonElement element, string key, int fallback) =>
        element.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;

    private static int[] ReadIndices(JsonElement element) =>
        element.EnumerateArray().Select(item => item.GetInt32()).ToArray();

    internal sealed record Node(Vector3 Offset, int[] Children, int Mesh);

    internal sealed record Mesh(Vector3[] Positions, Vector3[] Normals, ushort[] Indices, int Material);
}
