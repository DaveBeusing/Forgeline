using System.Reflection;
using System.Runtime.CompilerServices;
using ForgeLine.Assets;

namespace ForgeLine.Presentation.Tests;

/// <summary>Actual managed backing storage, with shared catalog roots excluded and cross-bucket aliases counted once.</summary>
internal sealed class SettlementAssetMemoryCensus
{
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Type, (int Stride, bool References)> _elements = [];
    private readonly Dictionary<Type, FieldInfo[]> _fields = [];
    private long _arrayBytes, _stringBytes, _arrays, _objects;

    internal SettlementAssetMemoryCensus(RuntimeAssetCatalog catalog) => Visit(catalog);

    internal long PoolBackingArrayBytes(MeshVertexPools pools)
    {
        long before = _arrayBytes;
        Visit(pools);
        return _arrayBytes - before;
    }

    internal object Measure(PreparedAssetSet prepared)
    {
        object meshes = Bucket(prepared.Meshes), pools = Bucket(prepared.Vertices), textures = Bucket(prepared.Textures);
        object other = Bucket(prepared.Materials, prepared.Skins, prepared.Animations), remainder = Bucket(prepared);
        return new
        {
            decodedMeshes = meshes, vertexPoolsAndRemappedIndices = pools, decodedTextures = textures,
            decodedMaterialsSkinsAnimations = other, remainingPreparationMetadata = remainder,
            scope = "Actual array lengths times CLR element stride plus string UTF16 storage, reference-deduplicated across buckets after excluding the shared catalog graph. Includes dictionary/list backing capacity, not only live counts. Object headers, allocator overhead, JIT/testhost/native/GPU allocations are outside this backing-storage subtotal. Serialized PayloadBytes is a separate admission counter, not additional retained storage."
        };
    }

    private object Bucket(params object[] roots)
    {
        long arrays = _arrays, bytes = _arrayBytes, strings = _stringBytes, objects = _objects;
        foreach (object root in roots) Visit(root);
        return new { backingArrayBytes = _arrayBytes - bytes, arrays = _arrays - arrays,
            stringUtf16Bytes = _stringBytes - strings, referenceObjects = _objects - objects };
    }

    private void Visit(object? value)
    {
        if (value is null) return;
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is decimal or IntPtr or UIntPtr || value is Type or MemberInfo or Delegate) return;
        if (!type.IsValueType)
        {
            if (!_seen.Add(value)) return;
            _objects++;
        }
        if (value is string text) { _stringBytes += (long)text.Length * sizeof(char); return; }
        if (value is Array array)
        {
            Type element = type.GetElementType()!;
            if (!_elements.TryGetValue(element, out var layout))
            {
                MethodInfo method = typeof(SettlementAssetMemoryCensus).GetMethod(nameof(Layout), BindingFlags.Static | BindingFlags.NonPublic)!;
                _elements.Add(element, layout = ((int, bool))method.MakeGenericMethod(element).Invoke(null, null)!);
            }
            _arrayBytes += array.LongLength * layout.Stride; _arrays++;
            if (layout.References) foreach (object? item in array) Visit(item);
            return;
        }
        if (!_fields.TryGetValue(type, out FieldInfo[]? fields))
        {
            var all = new List<FieldInfo>();
            for (Type? current = type; current is not null; current = current.BaseType)
                all.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            _fields.Add(type, fields = [.. all]);
        }
        foreach (FieldInfo field in fields) Visit(field.GetValue(value));
    }

    private static (int, bool) Layout<T>() => (Unsafe.SizeOf<T>(), RuntimeHelpers.IsReferenceOrContainsReferences<T>());
}
