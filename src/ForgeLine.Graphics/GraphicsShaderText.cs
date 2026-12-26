using System.Collections.Concurrent;
using System.Reflection;
using System.Text;

namespace ForgeLine.Graphics;

/// <summary>Reads the HLSL files embedded in an assembly and puts each included file in the place of its include line.</summary>
public static class GraphicsShaderText
{
    private const string IncludeStart = "#include \"";
    private static readonly ConcurrentDictionary<(Assembly, string), string> s_texts = new();

    public static string Read(Assembly assembly, string name)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return s_texts.GetOrAdd((assembly, name), static key =>
        {
            var text = new StringBuilder();
            Append(text, key.Item1, key.Item2, []);
            return text.ToString();
        });
    }

    private static void Append(StringBuilder text, Assembly assembly, string name, HashSet<string> files)
    {
        // A second copy would define everything twice, and a file that includes itself would never end.
        if (!files.Add(name)) throw new InvalidDataException($"Shader file '{name}' is included more than once.");
        using Stream stream = assembly.GetManifestResourceStream("Shaders/" + name)
            ?? throw new FileNotFoundException($"Shader file '{name}' is not embedded in {assembly.GetName().Name}.", name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith(IncludeStart, StringComparison.Ordinal) && line.EndsWith('"'))
                Append(text, assembly, line[IncludeStart.Length..^1], files);
            // Always the same line ends, so that a shader has the same key on every checkout.
            else text.Append(line).Append('\n');
        }
    }
}
