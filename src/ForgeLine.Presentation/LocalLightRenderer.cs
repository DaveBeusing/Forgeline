using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;

namespace ForgeLine.Presentation;

public readonly record struct LocalLightDiagnostics(int Capacity, int Candidates, int Submitted);

/// <summary>Hands the lights of visible fires, shots, explosions and buildings to terrain and object shading.</summary>
public sealed class LocalLightRenderer
{
    private readonly GraphicsLocalLightSettings _settings;
    private readonly LocalLightSubmission _submission;

    public LocalLightRenderer(IGraphicsDevice graphics, SceneLightingSettings? lighting = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _settings = graphics.LocalLights;
        _submission = new(_settings, lighting ?? SceneLightingSettings.Default);
    }

    /// <summary>Keeps fires from flickering, for players who reduce motion.</summary>
    public bool Steady { get; set; }

    public LocalLightDiagnostics Diagnostics { get; private set; }

    /// <summary>Call after the shadow pass and before the first world draw.</summary>
    public void Render(IGraphicsCommandContext context, RenderWorld world, RtsCamera camera, float alpha, double visualSeconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_settings.Enabled) return;
        _submission.Prepare(world, camera, context.Width, context.Height, alpha, visualSeconds, Steady);
        context.SetLocalLights(_submission.Frame);
        Diagnostics = new(_settings.Capacity, _submission.Candidates, _submission.Frame.Count);
    }
}
