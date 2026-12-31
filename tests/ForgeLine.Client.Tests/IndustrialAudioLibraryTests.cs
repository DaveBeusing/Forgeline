using ForgeLine.Presentation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Audio;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class IndustrialAudioLibraryTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "assets/source/audio/library.json"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Industrial audio source library was not found.");
    }

    [Fact]
    public void AllClipsPassTheirSeparatePcmContractsAndManifestIdentity()
    {
        string root = Root();
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "assets/source/audio/library.json")));
        Assert.False(manifest.RootElement.GetProperty("runtime_manifest_supported_by_master").GetBoolean());
        int count = 0, loops = 0, ui = 0;
        long total = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.RootElement.GetProperty("assets").EnumerateArray())
        {
            Assert.True(ids.Add(entry.GetProperty("id").GetString()!));
            byte[] bytes = File.ReadAllBytes(Path.Combine(root, entry.GetProperty("path").GetString()!));
            Assert.Equal(entry.GetProperty("sha256").GetString()!.ToUpperInvariant(), Convert.ToHexString(SHA256.HashData(bytes)));
            bool loop = entry.GetProperty("loop").GetBoolean();
            using var stream = new MemoryStream(bytes);
            if (entry.GetProperty("bus").GetString() == "ui")
            {
                Assert.Equal(entry.GetProperty("pcm_bytes").GetInt32(), UiPcmClip.Read(stream).Samples.Length);
                ui++;
            }
            else
            {
                var clip = WorldPcmClip.Read(stream, loop ? entry.GetProperty("loop_start_frame").GetInt32() : null,
                    loop ? entry.GetProperty("loop_end_frame_exclusive").GetInt32() : null);
                Assert.Equal(entry.GetProperty("frames").GetInt32(), clip.SampleFrames);
                Assert.Equal(entry.GetProperty("channels").GetInt32(), clip.Channels);
                Assert.Equal(entry.GetProperty("pcm_bytes").GetInt32(), clip.Samples.Length);
                Assert.Equal(loop, clip.LoopStartFrame.HasValue);
                if (clip.Channels == 1) Assert.Throws<InvalidDataException>(() => UiPcmClip.Read(new MemoryStream(bytes)));
            }
            if (loop) loops++;
            total += entry.GetProperty("pcm_bytes").GetInt32(); count++;
        }
        Assert.Equal(66, count); Assert.Equal(19, loops); Assert.Equal(5, ui); Assert.Equal(22440000, total);
    }

    [Theory]
    [InlineData("unit_ready", WorldAudioAlertLevel.Notice, true)] [InlineData("power_restored", WorldAudioAlertLevel.Notice, false)]
    [InlineData("supply_low", WorldAudioAlertLevel.Warning, true)] [InlineData("power_low", WorldAudioAlertLevel.Warning, false)] [InlineData("warning", WorldAudioAlertLevel.Warning, true)]
    [InlineData("supply_critical", WorldAudioAlertLevel.Critical, true)] [InlineData("base_under_attack", WorldAudioAlertLevel.Critical, false)]
    public void WarningLevelsDifferInRhythmAndLoudness(string name, WorldAudioAlertLevel level, bool radio)
    {
        var definition = WorldAudioCatalog.All.ToArray().Single(d => d.AssetId == "audio.alerts." + name);
        Assert.Equal(level, WorldAudioCatalog.Level(definition.Cue));
        Assert.Equal(2 + (int)level, WorldAudioPlayback.Priority(definition.Cue));
        var clip = WorldPcmClip.Read(new MemoryStream(File.ReadAllBytes(Path.Combine(WorldAudioMixerTests.RepositoryRoot(), "assets/source/audio/alerts", name + ".wav"))), null, null);
        // Loudness in steps of 5 ms. A tone is a run above a third of the peak; the radio noise stays below it.
        var samples = MemoryMarshal.Cast<byte, short>(clip.Samples); int step = 240 * clip.Channels;
        var loud = new List<float>();
        for (int i = 0; i + step <= samples.Length; i += step) { float peak = 0; foreach (short x in samples.Slice(i, step)) peak = MathF.Max(peak, MathF.Abs(x / 32768f)); loud.Add(peak); }
        float top = loud.Max(); int tones = 0;
        for (int i = 1; i < loud.Count; i++) if (loud[i] > top / 3 && loud[i - 1] <= top / 3) tones++;
        Assert.Equal(level switch { WorldAudioAlertLevel.Notice => 1, WorldAudioAlertLevel.Warning => 2, _ => 8 }, tones);
        Assert.InRange(20 * MathF.Log10(top), level switch { WorldAudioAlertLevel.Notice => -18.1f, WorldAudioAlertLevel.Warning => -15.1f, _ => -11.1f },
            level switch { WorldAudioAlertLevel.Notice => -17.9f, WorldAudioAlertLevel.Warning => -14.9f, _ => -10.9f });
        Assert.Equal(radio, loud.Take(10).Max() > top / 20);
    }

    [Theory]
    [InlineData(-1, 100)] [InlineData(100, 100)] [InlineData(200, 100)] [InlineData(0, int.MaxValue)]
    public void LoopEndpointsAreExclusiveFrameIndicesWithinTheClip(int start, int end)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Root(), "assets/source/audio/vehicles/truck_idle_loop.wav"));
        Assert.Throws<InvalidDataException>(() => WorldPcmClip.Read(new MemoryStream(bytes), start, end));
        Assert.Throws<InvalidDataException>(() => WorldPcmClip.Read(new MemoryStream(bytes), start, null));
    }

    [Fact]
    public void WorldParserRejectsOversizedOrMalformedContent()
    {
        Assert.Throws<InvalidDataException>(() => WorldPcmClip.Read(new MemoryStream(new byte[44])));
        Assert.Throws<InvalidDataException>(() => WorldPcmClip.Read(new MemoryStream(new byte[WorldPcmClip.MaximumBytes + 1025])));
    }
}
