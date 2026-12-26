using System.Diagnostics;
using ForgeLine.Graphics;
using ForgeLine.Presentation;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: ForgeLine.ShaderCompiler <output file>");
    return 2;
}

long started = Stopwatch.GetTimestamp();
try
{
    Parallel.ForEach(PipelineCatalog.DescribeAll(), static describe => describe());
    Parallel.Invoke(static () => PipelineCatalog.DescribeCompute());
}
catch (AggregateException failures)
{
    // This form makes the message an error of the build.
    foreach (Exception failure in failures.Flatten().InnerExceptions)
        Console.Error.WriteLine($"ForgeLine.ShaderCompiler : error FLS0001: {failure.Message.ReplaceLineEndings(" ")}");
    return 1;
}

string path = Path.GetFullPath(args[0]);
byte[] package = GraphicsShaders.Default.WritePackage();
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
File.WriteAllBytes(path, package);
Console.WriteLine($"Compiled {GraphicsShaders.Default.CompiledCount} shaders in {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s ({package.Length / 1024} KB).");
return 0;
