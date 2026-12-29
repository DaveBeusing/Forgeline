// Turns the batches of this picture into particles, see ParticleBatch.cs. A particle follows from its batch, its number and
// its age alone. Nothing is kept between pictures, so a pause, a jump in time or another frame rate changes nothing.
// ParticleMotion in the same file does the same steps on the processor.
cbuffer Clouds : register(b0)
{
    uint BatchCount, ParticleCount;
    uint2 HeightPoints;   // zero without ground
    float2 HeightOrigin;
    float HeightCell, LowestHeight, HeightStep;
};
struct Batch
{
    float3 Origin; float Elapsed;
    float4 Tint;
    float4 Turn;
    uint Seed; int First; int Count; int Start;
    float Radius, Gravity, Life, Speed;
    float Rise, Delay, Stagger, TrailSeconds;
    float3 Drift; float Drag;
    float Kind, KindStep; uint Look; float LargestTurn;
    uint Options; int Trail; float CloudRadius; int Variants;
    float Layers, Kept; int Stride; float Enlarged;
};
struct Particle { float4 OriginAge, VelocityLife, Color, Shape; };
StructuredBuffer<Batch> Batches : register(t0);
ByteAddressBuffer Heights : register(t1);
RWStructuredBuffer<Particle> Particles : register(u0);

static const float Tau = 6.283185307;
static const uint LaunchRise = 0, LaunchDust = 1, LaunchPlume = 2, LaunchMuzzle = 3, LaunchCasing = 4, LaunchLying = 6, LaunchSegment = 7;
static const uint Continuous = 1 << 4, Lands = 1 << 5, HasPictures = 1 << 6, FillsRadius = 1 << 7;
static const float KindRibbon = 11, KindCasing = 14, Mirrored = 16;
static const int FlightSteps = 24, Refinements = 6;
static const float Never = 1e9, RibbonSeconds = .12, CasingTurns = 18, Bounce = .3, Slide = .5, SmallestSpread = .3, PuffShare = .38;

float HeightAt(uint2 place)
{
    uint index = place.y * HeightPoints.x + place.x, two = Heights.Load((index >> 1) * 4);
    return LowestHeight + ((index & 1) != 0 ? two >> 16 : two & 65535) * HeightStep;
}

// Direction of the ground in xyz and its height in w.
float4 Ground(float2 place)
{
    float2 grid = clamp((place - HeightOrigin) / HeightCell, 0, float2(HeightPoints - 1));
    uint2 corner = min((uint2)grid, HeightPoints - 2);
    grid -= corner;
    float a = HeightAt(corner), b = HeightAt(corner + uint2(1, 0)), c = HeightAt(corner + uint2(0, 1)), d = HeightAt(corner + 1);
    float near = a + (b - a) * grid.x, far = c + (d - c) * grid.x;
    float slopeX = (b - a + (d - c - b + a) * grid.y) / HeightCell, slopeZ = (far - near) / HeightCell;
    return float4(normalize(float3(-slopeX, 1, -slopeZ)), near + (far - near) * grid.y);
}

float3 Rotate(float3 value, float4 turn) { return value + 2 * cross(turn.xyz, cross(turn.xyz, value) + turn.w * value); }

float3 Launch(Batch batch, uint launch, float angle, float spread)
{
    float sine, cosine; sincos(angle, sine, cosine);
    if (launch == LaunchRise)
        return normalize(float3(cosine, batch.Rise * (.6 + spread * .6), sine)) *
            (batch.Speed * (.12 + .88 * saturate((spread - SmallestSpread) / .7)));
    float3 direction = float3(cosine, .2 + spread, sine);
    if (launch == LaunchDust) direction.y = .08 + spread * .12;
    if (launch == LaunchPlume) direction = float3(cosine * .18, 1, sine * .18);
    if (launch == LaunchMuzzle) direction = Rotate(float3(cosine * .18, sine * .18, 1), batch.Turn);
    if (launch == LaunchCasing) direction = Rotate(float3(1, .4 + spread * .3, sine * .1), batch.Turn);
    return normalize(direction) * (batch.Speed * (.4 + spread * .6));
}

float Reached(float drag, float time) { return drag > 0 ? (1 - exp(-drag * time)) / drag : time; }

float3 Flight(Batch batch, float3 launch, float time)
{
    float reached = Reached(batch.Drag, time);
    float fallen = batch.Drag > 0 ? (time - reached) / batch.Drag : .5 * time * time;
    return batch.Drift * time + launch * reached + float3(0, batch.Gravity * fallen, 0);
}

float Above(Batch batch, float3 place) { return place.y - Ground(place.xz).w - batch.Radius * .5; }

float Landing(Batch batch, float3 origin, float3 launch)
{
    float step = batch.Life / FlightSteps, last = origin.y;
    for (int i = 1; i <= FlightSteps; i++)
    {
        float3 place = origin + Flight(batch, launch, i * step);
        if (place.y < last && Above(batch, place) < 0)
        {
            float low = (i - 1) * step, high = i * step;
            for (int refine = 0; refine < Refinements; refine++)
            {
                float middle = (low + high) * .5;
                if (Above(batch, origin + Flight(batch, launch, middle)) < 0) high = middle; else low = middle;
            }
            return low;
        }
        last = place.y;
    }
    return Never;
}

float3 Jump(float3 start, float3 speed, float time) { return start + speed * time + float3(0, -4.9 * time * time, 0); }

float3 Rebound(Batch batch, float3 origin, float3 launch, float landed, float age, out float moved)
{
    float3 start = origin + Flight(batch, launch, landed);
    float3 speed = batch.Drift + launch * exp(-batch.Drag * landed) + float3(0, batch.Gravity * Reached(batch.Drag, landed), 0);
    float4 ground = Ground(start.xz);
    start.y = max(start.y, ground.w + batch.Radius * .5);
    float into = dot(speed, ground.xyz);
    speed = (speed - ground.xyz * into) * Slide - ground.xyz * (min(into, 0) * Bounce);
    float step = batch.Life / FlightSteps, time = age - landed, low = 0;
    moved = age;
    for (int i = 1; i <= FlightSteps && low < time; i++)
    {
        float high = i * step;
        if (Above(batch, Jump(start, speed, high)) < 0)
        {
            for (int refine = 0; refine < Refinements; refine++)
            {
                float middle = (low + high) * .5;
                if (Above(batch, Jump(start, speed, middle)) < 0) high = middle; else low = middle;
            }
            if (low < time) { moved = landed + low; return Jump(start, speed, low); }
            break;
        }
        low = high;
    }
    return Jump(start, speed, time);
}

Particle Create(Batch batch, int number)
{
    Particle result;
    uint launch = batch.Options & 15;
    if (launch == LaunchSegment)
    {
        result.OriginAge = float4(batch.Origin, batch.Elapsed); result.VelocityLife = float4(batch.Turn.xyz, batch.Life);
        result.Color = batch.Tint; result.Shape = float4(batch.Radius, 0, batch.Kind, 0);
        return result;
    }
    float age = (batch.Options & Continuous) != 0 ? fmod(batch.Elapsed + number * batch.Life / batch.Count, batch.Life)
        : batch.Elapsed - batch.Delay - number * batch.Stagger - (batch.Trail > 0 ? number % max(batch.Trail, 1) * batch.TrailSeconds : 0);
    bool shown = batch.Trail <= 0 || (age >= 0 && age < batch.Life);
    uint seed = batch.Seed ^ (uint)(batch.Trail > 0 ? number / max(batch.Trail, 1) : number) * 277803737u;
    seed ^= seed >> 16; seed *= 2246822519u; seed ^= seed >> 13;
    float angle = (seed & 65535) / 65535.0 * Tau, spread = SmallestSpread + ((seed >> 16) & 255) / 255.0 * .7;
    float3 speed = launch == LaunchLying ? batch.Turn.xyz : Launch(batch, launch, angle, spread), place = batch.Origin;
    if ((batch.Options & FillsRadius) != 0)
    {
        int outer = max(1, batch.Count * 2 / 3);
        bool border = number < outer;
        float around = Tau * (border ? number : number - outer + .5) / (border ? outer : batch.Count - outer);
        float away = batch.CloudRadius * (border ? 1 - PuffShare : .25);
        place += float3(cos(around) * away, batch.CloudRadius * PuffShare * .9, sin(around) * away);
    }
    float kind = batch.Kind, gravity = batch.Gravity;
    if ((batch.Options & HasPictures) != 0)
    {
        kind += (batch.Look + (uint)number) % (uint)max(batch.Variants, 1) * batch.KindStep;
        angle = (angle / Tau * 2 - 1) * batch.LargestTurn + ((seed >> 24 & 1) == 0 ? 0 : Mirrored);
    }
    bool lands = HeightPoints.x > 0 && (batch.Options & Lands) != 0;
    if (launch != LaunchLying && (lands || batch.Drag > 0))
    {
        float landed = lands ? Landing(batch, place, speed) : Never;
        if (batch.Kind == KindRibbon)
        {
            float before = max(0, age - RibbonSeconds);
            shown = shown && before < landed;
            float3 start = place + Flight(batch, speed, before);
            speed = place + Flight(batch, speed, min(age, landed)) - start;
            place = start;
        }
        else
        {
            float moved = age;
            if (age <= landed) place += Flight(batch, speed, age);
            else place = Rebound(batch, place, speed, landed, age, moved);
            if (batch.Kind == KindCasing) angle += (moved - age) * CasingTurns * .5;
            speed = 0;
        }
        gravity = 0;
    }
    else if (launch != LaunchLying) speed += batch.Drift;
    result.OriginAge = float4(place, age); result.VelocityLife = float4(speed, batch.Life); result.Color = batch.Tint;
    float radius = batch.Radius;
    if (batch.Layers > 0)
    {
        // Fewer, larger and denser particles, see ParticleBatch.Thin and GraphicsParticle.StandFor.
        float layers = saturate(batch.Kept - (uint)(number * batch.Stride) % (uint)batch.Count) * batch.Layers;
        shown = shown && layers > 0;
        radius *= batch.Enlarged;
        result.Color.w = 2 + floor(clamp(layers, 0, 64) * 64 + .5) + clamp(batch.Tint.w, 0, .999);
    }
    // Without a size nothing is drawn.
    result.Shape = float4(shown ? radius : 0, gravity, kind, angle);
    return result;
}

[numthreads(64, 1, 1)]
void CSMain(uint index : SV_DispatchThreadID)
{
    if (index >= ParticleCount) return;
    // The last batch that starts at or before this particle.
    uint low = 0, high = BatchCount;
    while (high - low > 1)
    {
        uint middle = (low + high) >> 1;
        if ((uint)Batches[middle].Start <= index) low = middle; else high = middle;
    }
    Batch batch = Batches[low];
    Particles[index] = Create(batch, batch.First + (int)index - batch.Start);
}
