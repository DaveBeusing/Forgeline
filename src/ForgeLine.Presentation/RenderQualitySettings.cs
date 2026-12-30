using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public enum RenderQuality { Low, Medium, High, Ultra }
public enum TextureDetailQuality { Full, Half, Quarter }

public readonly record struct RenderQualitySettings
{
    public RenderQualitySettings() { }
    public RenderQuality Quality { get; init; } = RenderQuality.Medium;
    public GraphicsPostProcessingSettings ColorGrade { get; init; } = GraphicsPostProcessingSettings.Neutral;
    public float? ResolutionScale { get; init; }
    /// <summary>Pictures per second that the world gives up size for, down to <see cref="SmallestResolutionScale"/>. Zero keeps the size.</summary>
    public int? HeldFrameRate { get; init; }
    public float? SmallestResolutionScale { get; init; }
    public AntialiasingMode? Antialiasing { get; init; }
    public DirectionalShadowQuality? Shadows { get; init; }
    public AmbientOcclusionQuality? AmbientOcclusion { get; init; }
    public TextureDetailQuality? Textures { get; init; }
    public RenderQuality? ObjectDetail { get; init; }
    public bool? SurfaceDetail { get; init; }
    public bool? VegetationMotion { get; init; }
    public GroundCoverDensity? GroundCover { get; init; }
    public bool? UnitBrightening { get; init; }
    public bool? SoldierMotion { get; init; }
    public bool? FallenSoldiers { get; init; }
    /// <summary>Clouds and their shadows move over the map.</summary>
    public bool? MovingClouds { get; init; }
    /// <summary>How much bright light spreads in the picture, from zero to one.</summary>
    public float? Glow { get; init; }
    /// <summary>How crisp the picture is, from zero to one.</summary>
    public float? Sharpness { get; init; }
    public AtmosphereQuality? Atmosphere { get; init; }
    /// <summary>Light beams and fog in the air. It needs the atmosphere and shadows.</summary>
    public AirLightQuality? AirLight { get; init; }
    public ParticleQuality? Particles { get; init; }
    public bool? LocalLights { get; init; }
    public WorldEnvironmentSettings Environment { get; init; } = new();
    public VegetationRenderSettings Vegetation { get; init; } = new();
    public TerrainResidencySettings TerrainResidency { get; init; } = TerrainResidencySettings.Default;

    public void Validate()
    {
        Require(Quality, nameof(Quality));
        ColorGrade.Validate();
        Environment.Validate(); Vegetation.Validate(); TerrainResidency.Validate();
        if (ResolutionScale is { } scale && (!float.IsFinite(scale) || scale is < .5f or > 1))
            throw new ArgumentOutOfRangeException(nameof(ResolutionScale));
        if (SmallestResolutionScale is { } smallest && (!float.IsFinite(smallest) || smallest is < GraphicsSceneOutputSettings.SmallestScale or > 1))
            throw new ArgumentOutOfRangeException(nameof(SmallestResolutionScale));
        if (HeldFrameRate is { } rate && rate != 0 && rate is < 24 or > 500) throw new ArgumentOutOfRangeException(nameof(HeldFrameRate));
        if (Glow is { } glow && (!float.IsFinite(glow) || glow is < 0 or > 1)) throw new ArgumentOutOfRangeException(nameof(Glow));
        if (Sharpness is { } sharpness && (!float.IsFinite(sharpness) || sharpness is < 0 or > 1)) throw new ArgumentOutOfRangeException(nameof(Sharpness));
        if (Antialiasing is { } aa) Require(aa, nameof(Antialiasing));
        if (Shadows is { } shadow) Require(shadow, nameof(Shadows));
        if (AmbientOcclusion is { } occlusion) Require(occlusion, nameof(AmbientOcclusion));
        if (Textures is { } texture) Require(texture, nameof(Textures));
        if (ObjectDetail is { } detail) Require(detail, nameof(ObjectDetail));
        if (Atmosphere is { } atmosphere) Require(atmosphere, nameof(Atmosphere));
        if (AirLight is { } air) Require(air, nameof(AirLight));
        if (Particles is { } particles) Require(particles, nameof(Particles));
        if (GroundCover is { } cover) Require(cover, nameof(GroundCover));
    }

    public RenderQualityProfile Resolve(bool supported, bool software, int width, int height, int buffers,
        ulong? availableBytes = null, bool particlesSupported = true,
        bool shadowsSupported = true, bool atmosphereSupported = true, bool occlusionSupported = true)
    {
        Validate();
        if (width <= 0 || height <= 0 || buffers is < 2 or > 4) throw new ArgumentOutOfRangeException(nameof(width));
        RenderQualitySettings input = this;
        RenderQuality active = software ? RenderQuality.Low : Quality;
        string? reason = software ? "Software adapter uses Low quality." : null;
        if (!supported) return Profile(RenderQuality.Low, false, "Linear scene formats or postprocessing are unsupported.");
        while (true)
        {
            RenderQualityProfile profile = Profile(active, true, reason);
            if (!availableBytes.HasValue || Payload(profile) <= availableBytes.Value) return profile;
            if (active == RenderQuality.Low) return Profile(active, false, "Insufficient budget for linear scene targets.");
            active--;
            reason = "Quality reduced to fit the available graphics budget.";
        }

        ulong Payload(RenderQualityProfile profile)
        {
            int w = Math.Max(1, (int)Math.Ceiling(width * (double)profile.ResolutionScale));
            int h = Math.Max(1, (int)Math.Ceiling(height * (double)profile.ResolutionScale));
            ulong textureAllowance = (64UL * 1024 * 1024) >> (2 * (int)profile.Textures);
            bool enlarges = profile.PostProcessing.Temporal && (profile.ResolutionScale < 1 || profile.VariableScale);
            ulong world = checked((ulong)w * (ulong)h);
            // What follows after a small world was enlarged has the size of the window.
            if (enlarges) (w, h) = (width, height);
            return checked(world * (8 + 4) +
                (profile.ResolutionScale < 1 || enlarges ? (ulong)width * (ulong)height * 4 : 0) + (enlarges ? (ulong)width * (ulong)height * 8 : 0) + textureAllowance +
                (profile.AmbientOcclusion.Enabled ? world * 2 : 0) +
                (profile.Reflections ? (ulong)((w + 1) / 2) * (ulong)((h + 1) / 2) * 8 : 0) +
                // Motion, and the smoothed picture of this frame and of the one before.
                (profile.PostProcessing.Temporal ? world * 4 + (ulong)w * (ulong)h * (2 * 8) : 0) +
                // The colored picture, two sets of shrinking pictures for the glow, and the color table.
                (profile.PostProcessing.InSteps ? (ulong)w * (ulong)h * 7 + 256 * 1024 : 0) +
                (ulong)GraphicsAirFrame.BytesFor(profile.AirLight) + (ulong)profile.Shadows.PayloadBytes + (ulong)profile.Shadows.ConstantUploadPayloadBytes(buffers) +
                (ulong)profile.Particles.GroundMarkCapacity * GraphicsParticle.SizeInBytes * (ulong)buffers + 12 +
                (ulong)profile.Particles.Capacity * GraphicsParticle.SizeInBytes);
        }

        RenderQualityProfile Profile(RenderQuality selected, bool linear, string? fallback)
        {
            bool limited = selected < input.Quality || software;
            int tier = Math.Min((int)selected, (int)RenderQuality.High);
            var shadow = input.Shadows ?? (DirectionalShadowQuality)(tier + 1);
            var particles = input.Particles ?? (ParticleQuality)((int)selected + 1);
            var textures = input.Textures ?? (selected == RenderQuality.Low ? TextureDetailQuality.Quarter : TextureDetailQuality.Full);
            var detail = input.ObjectDetail ?? selected;
            if (limited)
            {
                shadow = (DirectionalShadowQuality)Math.Min((int)shadow, tier + 1);
                particles = (ParticleQuality)Math.Min((int)particles, (int)selected + 1);
                textures = (TextureDetailQuality)Math.Max((int)textures, selected == RenderQuality.Low ? 2 : 0);
                detail = (RenderQuality)Math.Min((int)detail, (int)selected);
            }
            var atmosphere = input.Atmosphere ?? (selected == RenderQuality.Low ? AtmosphereQuality.Disabled : AtmosphereQuality.Height);
            // Several pictures together replace what a smaller one leaves out. Holding a frame rate is only possible that way.
            bool holds = input.HeldFrameRate > 0;
            var aa = holds ? AntialiasingMode.Temporal : input.Antialiasing ?? (input.ResolutionScale < 1 ? AntialiasingMode.Temporal : selected == RenderQuality.Low ? AntialiasingMode.Disabled :
                selected >= RenderQuality.High ? AntialiasingMode.High : AntialiasingMode.Low);
            var occlusion = input.AmbientOcclusion ?? (AmbientOcclusionQuality)tier;
            if (limited) occlusion = (AmbientOcclusionQuality)Math.Min((int)occlusion, tier);
            var cover = input.GroundCover ?? (GroundCoverDensity)(tier + 1);
            // Software rendering only grows it when asked: thousands of blades would take most of the frame.
            if (software) cover = input.GroundCover ?? GroundCoverDensity.Off;
            else if (limited) cover = (GroundCoverDensity)Math.Min((int)cover, tier + 1);
            if (software || !linear || !occlusionSupported) occlusion = AmbientOcclusionQuality.Disabled;
            // A capped preset falls back to the best mode that works on a single picture.
            if (limited)
            {
                aa = (AntialiasingMode)Math.Min((int)aa, selected == RenderQuality.Low ? 0 : selected == RenderQuality.Medium ? 1 : 2);
                if (software) atmosphere = AtmosphereQuality.Disabled;
            }
            // Low keeps the single cheaper pass unless the player asks for more.
            bool inSteps = linear && !software && (selected != RenderQuality.Low || !limited && (input.Glow > 0 || input.Sharpness > 0 || input.AirLight > AirLightQuality.Off));
            if (!shadowsSupported && shadow != DirectionalShadowQuality.Disabled)
            {
                shadow = DirectionalShadowQuality.Disabled;
                fallback = AppendReason(fallback, "Directional shadows are unsupported.");
            }
            if (!atmosphereSupported && atmosphere != AtmosphereQuality.Disabled)
            {
                atmosphere = AtmosphereQuality.Disabled;
                fallback = AppendReason(fallback, "Atmospheric depth composition is unsupported.");
            }
            if (!particlesSupported && particles != ParticleQuality.Disabled)
                fallback = string.IsNullOrEmpty(fallback) ? "Particle rendering is unsupported." : fallback + " Particle rendering is unsupported.";
            var air = input.AirLight ?? (AirLightQuality)tier;
            if (limited) air = (AirLightQuality)Math.Min((int)air, tier);
            if (!inSteps || atmosphere == AtmosphereQuality.Disabled || shadow == DirectionalShadowQuality.Disabled) air = AirLightQuality.Off;
            return new(input.Quality, selected, linear,
                new(linear ? shadow : DirectionalShadowQuality.Disabled),
                linear ? atmosphere : AtmosphereQuality.Disabled,
                new(linear && particlesSupported ? particles : ParticleQuality.Disabled),
                (input.SurfaceDetail ?? selected != RenderQuality.Low) && (!limited || selected != RenderQuality.Low)
                    ? TerrainSurfaceDetailSettings.Default : TerrainSurfaceDetailSettings.Disabled,
                detail switch { RenderQuality.Low => .8f, RenderQuality.High => 1.1f, RenderQuality.Ultra => 1.25f, _ => 1 },
                linear ? input.ColorGrade with { Antialiasing = aa, InSteps = inSteps, Glow = input.Glow ?? (selected == RenderQuality.Low ? 0 : .5f),
                    // The temporal mode takes some detail, so there it is never left out by default.
                    Sharpness = input.Sharpness ?? (selected == RenderQuality.Low && aa != AntialiasingMode.Temporal ? 0 : .5f) } : GraphicsPostProcessingSettings.Neutral, fallback)
            {
                LocalLights = linear && (input.LocalLights ?? true) && shadow != DirectionalShadowQuality.Disabled && selected != RenderQuality.Low
                    ? new(GraphicsLocalLightSettings.MaximumLights, selected == RenderQuality.Medium ? 4 : GraphicsLocalLightSettings.MaximumShadows) : default,
                AmbientOcclusion = new(occlusion) { ContactShadows = occlusion != AmbientOcclusionQuality.Disabled && selected >= RenderQuality.High },
                AirLight = air,
                Reflections = linear && !software && selected >= RenderQuality.High,
                ResolutionScale = linear ? input.ResolutionScale ?? 1 : 1,
                HeldFrameRate = linear && holds && aa == AntialiasingMode.Temporal ? input.HeldFrameRate!.Value : 0,
                SmallestResolutionScale = Math.Min(input.SmallestResolutionScale ?? GraphicsSceneOutputSettings.SmallestScale, input.ResolutionScale ?? 1),
                Textures = linear ? textures : TextureDetailQuality.Quarter,
                VegetationMotion = !limited || selected != RenderQuality.Low ? input.VegetationMotion ?? selected != RenderQuality.Low : false,
                GroundCover = new(cover),
                UnitBrightening = input.UnitBrightening ?? true,
                MovingFittings = detail != RenderQuality.Low,
                MovingClouds = input.MovingClouds ?? selected != RenderQuality.Low,
                FallenSoldiers = input.FallenSoldiers ?? selected != RenderQuality.Low,
                SoldierMotion = (input.SoldierMotion ?? selected != RenderQuality.Low) && (!limited || selected != RenderQuality.Low),
                RequestedSettings = input,
                Environment = (limited && selected == RenderQuality.Low ? input.Environment with { CloudCover = 0, Wetness = 0 } : input.Environment) with
                {
                    FineSurfaces = (input.SurfaceDetail ?? selected != RenderQuality.Low) && (!limited || selected != RenderQuality.Low)
                },
                Vegetation = input.Vegetation, TerrainResidency = input.TerrainResidency
            };
        }
    }

    private static void Require<T>(T value, string name) where T : struct, Enum
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(name);
    }

    private static string AppendReason(string? reason, string addition) =>
        string.IsNullOrEmpty(reason) ? addition : reason + " " + addition;
}

public readonly record struct RenderQualityProfile(RenderQuality Requested, RenderQuality Active, bool LinearScene,
    GraphicsDirectionalShadowSettings Shadows, AtmosphereQuality Atmosphere, ParticleSettings Particles,
    TerrainSurfaceDetailSettings TerrainDetail, float LodDiameterScale, GraphicsPostProcessingSettings PostProcessing, string? FallbackReason)
{
    public GraphicsLocalLightSettings LocalLights { get; init; }
    public GraphicsAmbientOcclusionSettings AmbientOcclusion { get; init; }
    public AirLightQuality AirLight { get; init; }
    /// <summary>Water and puddles mirror what the picture shows around them, not only the sky.</summary>
    public bool Reflections { get; init; }
    /// <summary>Hatches open and antennas sway. Without it they are drawn together with the vehicle.</summary>
    public bool MovingFittings { get; init; } = true;
    public float ResolutionScale { get; init; } = 1;
    /// <summary>Pictures per second that the size of the world adapts to, or zero for a fixed size.</summary>
    public int HeldFrameRate { get; init; }
    public float SmallestResolutionScale { get; init; } = 1;
    public bool VariableScale => HeldFrameRate > 0 && SmallestResolutionScale < ResolutionScale;
    public TextureDetailQuality Textures { get; init; } = TextureDetailQuality.Full;
    public bool VegetationMotion { get; init; } = true;
    public GroundCoverSettings GroundCover { get; init; }
    public bool UnitBrightening { get; init; } = true;
    /// <summary>Soldiers take steps between two postures, lean and pass the time. Otherwise they also move with fewer poses per second.</summary>
    public bool SoldierMotion { get; init; } = true;
    /// <summary>Fallen soldiers stay on the battlefield for a while. Otherwise they disappear as soon as they lie on the ground.</summary>
    public bool FallenSoldiers { get; init; } = true;
    /// <summary>Clouds and their shadows move over the map with the wind.</summary>
    public bool MovingClouds { get; init; } = true;
    public RenderQualitySettings RequestedSettings { get; init; }
    public WorldEnvironmentSettings Environment { get; init; } = new();
    public VegetationRenderSettings Vegetation { get; init; } = new();
    public TerrainResidencySettings TerrainResidency { get; init; } = TerrainResidencySettings.Default;
}
