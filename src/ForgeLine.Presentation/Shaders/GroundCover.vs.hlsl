cbuffer CoverFrame : register(b0)
{
    row_major float4x4 ViewProjection;
    float4 SceneLightDirectionIntensity;
    float4 SceneDirectionalColorAmbientIntensity;
    float4 SceneAmbientColorExposure;
    float2 SceneGroundAmbientToneMapping;
    float2 FramePadding;
    float3 CameraPosition;
    float WindTime;
    // Blades of a full patch, distance up to which all are drawn, distance of the last blade, strength of the wind.
    float4 Cover;
#ifdef DOWNWASH
    // Air below helicopters: place, radius of the rotor and strength, which is zero for unused ones.
    float4 Downwash[6];
#endif
};

struct VertexInput
{
    // Place in the patch, number of the blade, random number.
    float4 Place : POSITION;
    // Side of the blade, height along it, two random numbers.
    float4 Blade : TEXCOORD0;
    // Corner of the patch, direction of the rows, shift of the places.
    float4 Patch : PATCH0;
    float4 Heights : PATCH1;
    // Two times 64 squares: where the cover stands and where it lies flat.
    uint4 Squares : PATCH2;
    uint4 Colors : PATCH3;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float3 Color : COLOR0;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldView : TEXCOORD1;
    float3 Normal : TEXCOORD2;
    // Share of sky light that reaches this height between the blades.
    float Open : TEXCOORD3;
    nointerpolation float4 SceneLight : TEXCOORD4;
    nointerpolation float4 SceneDirectionalAmbient : TEXCOORD5;
    nointerpolation float4 SceneAmbientExposure : TEXCOORD6;
    nointerpolation float2 SceneGroundTone : TEXCOORD7;
};

struct Plant
{
    float Height, Variation, Width;
    // Width of the lower part and of the top compared with the widest place.
    float Stem, Top;
    float Lean, Share;
    // Distance of the rows of a field in meters. Zero: the plants stand anywhere.
    float Rows;
    float3 Low, High;
    // How much of the color comes from the ground below.
    float Ground;
};

// The same order as GroundCoverKind. No plant is higher than GroundCoverSettings.MaximumHeightMeters.
static const Plant Plants[6] =
{
    { .52, .35, .130, 1.0, .15, .95, 1.0, 0, { .100, .120, .040 }, { .215, .250, .085 }, .45 },
    { .55, .40, .110, 1.0, .15, .95, .80, 0, { .150, .125, .060 }, { .400, .330, .160 }, .35 },
    { .80, .10, .120, .45, .80, .20, 1.0, .22, { .160, .110, .035 }, { .560, .390, .130 }, 0 },
    { .20, .30, .050, 1.0, .80, .12, .85, .34, { .150, .110, .050 }, { .440, .340, .160 }, .15 },
    { .42, .20, .210, .35, .30, .70, .75, .75, { .030, .060, .018 }, { .100, .190, .045 }, .05 },
    { .82, .12, .080, 1.0, .10, .28, .80, 0, { .060, .075, .025 }, { .210, .220, .080 }, .20 }
};

static const float Pi = 3.14159265;

float3 Unpack(uint packed)
{
    float3 value = float3(packed & 255, (packed >> 8) & 255, (packed >> 16) & 255) / 255;
    return value * value;
}

// Slow noise without a texture: a few waves of different length and direction.
float Meadow(float2 at)
{
    return .5 + .25 * (sin(at.x * .11 + 1.7 * sin(at.y * .07)) + sin(at.y * .13 + 1.3 * sin(at.x * .05 + 2)));
}

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output = (VertexOutput)0;
    float2 share = frac(input.Place.xy + input.Patch.w * float2(1, 7.31));
    uint2 square = min((uint2)(share * 8), 7);
    uint bit = square.y * 8 + square.x;
    uint half = bit >> 5, mask = 1u << (bit & 31);
    Plant plant = Plants[min(input.Colors.x >> 24, 5)];
    float3 root = float3(input.Patch.x + share.x * 4, 0, input.Patch.y + share.y * 4);
    if (plant.Rows > 0)
    {
        // Move the plant most of the way to the middle of its row.
        float2 across = float2(cos(input.Patch.z), -sin(input.Patch.z));
        root.xz -= across * (frac(dot(root.xz, across) / plant.Rows) - .5) * plant.Rows * .8;
    }
    root.y = lerp(lerp(input.Heights.x, input.Heights.y, share.x), lerp(input.Heights.z, input.Heights.w, share.x), share.y);

    float distance = length(CameraPosition - root);
    float further = max(1, distance / Cover.y);
    // The same formula as GroundCoverSettings.VisibleBlades. The last blades shrink before they go.
    float visible = Cover.x * plant.Share * pow(further, -1.5);
    float grown = saturate((visible - input.Place.z) / (visible * .3));
    float near = 1 - smoothstep(.7, 1, distance / Cover.z);
    float size = grown * near;
    [branch]
    if ((input.Squares[half] & mask) == 0 || size <= 0)
    {
        output.Position = float4(0, 0, -1, 1);
        return output;
    }

    float t = input.Blade.y;
    float2 random = frac(input.Blade.zw + input.Patch.w * float2(3.7, 5.3));
    float lush = Meadow(root.xz);
    float height = plant.Height * (1 - plant.Variation + plant.Variation * saturate(.55 * random.x + .45 * lush) * 2 * .5) * (.4 + .6 * grown) * near;
    float lean = plant.Lean * (.4 + .6 * random.y);
    if (input.Squares[2 + half] & mask) { height *= .28; lean = 3; }

    float angle = frac(input.Place.w + input.Patch.w) * 2 * Pi;
    float2 facing = float2(cos(angle), sin(angle));
    // Far away the blades turn their broad side to the camera, because a narrow edge would only flicker.
    float2 right = normalize(float2(CameraPosition.z - root.z, root.x - CameraPosition.x) + 1e-4);
    right *= dot(right, facing) < 0 ? -1 : 1;
    float2 broad = normalize(lerp(facing, right, .75 * saturate((further - 1) * .5)));

    float profile = t < .5 ? lerp(plant.Stem, 1, t * 2) : lerp(1, plant.Top, t * 2 - 1);
    float width = plant.Width * further * grown * (.8 + .4 * random.x) * .5 * profile;
    // The gust of WindField, with shorter ones on top. All of them travel with the wind and repeat after the same eight seconds.
    static const float2 Downwind = float2(.916157, .400819);
    float along = dot(root.xz, Downwind), across = dot(root.xz, float2(Downwind.y, -Downwind.x));
    float phase = .9 * sin(across * .021 + along * .004) - along * (2 * Pi / 112);
    float wind = sin(WindTime + phase) + .25 * sin(2 * WindTime + phase) + .45 * sin(3 * WindTime - along * .21 + across * .06 + random.y);
    float2 bend = float2(facing.y, -facing.x) * lean + Downwind * (wind + .4) * Cover.w * (plant.Rows > 0 ? .7 : 1);
#ifdef DOWNWASH
    for (int source = 0; source < 6; source++)
    {
        [branch]
        if (Downwash[source].w > 0)
        {
            // Calm in the middle, strongest at the edge of the rotor, and gone three radii away. Rings of gusts run outward.
            float2 outward = root.xz - Downwash[source].xy;
            float away = length(outward) / Downwash[source].z;
            float push = Downwash[source].w * smoothstep(.05, .9, away) * (1 - smoothstep(1.1, 3.2, away));
            push *= .75 + .25 * sin(WindTime * 20 - away * 5 + random.x * 2);
            bend = lerp(bend, outward / max(.01, length(outward)) * 1.7, saturate(push * 1.6));
        }
    }
#endif
    float3 position = root;
    position.xz += broad * input.Blade.x * width + bend * height * t * t;
    // Roots start a little below the ground, because the drawn ground is not exactly as high as the patch.
    position.y += height * t * (1 - .25 * min(1, dot(bend, bend)) * t) - .06 * (1 - t);

    float3 low = Unpack(input.Colors.x), high = Unpack(input.Colors.z);
    float3 ground = lerp(lerp(low, Unpack(input.Colors.y), share.x), lerp(high, Unpack(input.Colors.w), share.x), share.y);
    float3 color = lerp(plant.Low, plant.High, t) * (.75 + .5 * random.y) * (.8 + .4 * lush);
    // Toward the far edge the cover takes the color of the ground it sinks into.
    // Single tufts would stand out from high above, so wild plants already lose their own color on the way there.
    float worn = plant.Rows > 0 ? plant.Ground : lerp(plant.Ground, .72, saturate((further - 1) * .6));
    color = lerp(color, ground * (.6 + .6 * t), max(worn, 1 - near));
    output.Color = color;
    output.Open = lerp(1, .6 + .4 * saturate(t * 1.4), near);

    float3 slope = normalize(float3(input.Heights.x + input.Heights.z - input.Heights.y - input.Heights.w, 8,
        input.Heights.x + input.Heights.y - input.Heights.z - input.Heights.w));
    // Mostly the normal of the ground: single blades would sparkle, a meadow is a soft surface.
    output.Normal = normalize(slope + .18 * near * float3(facing.y, 0, -facing.x));
    output.WorldPosition = position;
    output.WorldView = CameraPosition - position;
    output.Position = mul(float4(position, 1), ViewProjection);
    output.SceneLight = SceneLightDirectionIntensity;
    output.SceneDirectionalAmbient = SceneDirectionalColorAmbientIntensity;
    output.SceneAmbientExposure = SceneAmbientColorExposure;
    output.SceneGroundTone = SceneGroundAmbientToneMapping;
    return output;
}
