// Creates the visible plants and objects of the scenery from their compact places. The steps run one after the other:
//   CHOOSE     tests every item against the views, thins out what is small on the screen and picks the detail level
//   BUDGET     finds out how much has to go if a list would become too long
//   COUNT      counts the instances of every draw call
//   ARGUMENTS  gives every draw call its range
//   WRITE      writes the instances
#define CHOOSE 0
#define BUDGET 1
#define COUNT 2
#define ARGUMENTS 3
#define WRITE 4

ByteAddressBuffer Frame : register(t0);
#if STEP == CHOOSE
ByteAddressBuffer Items : register(t1);
ByteAddressBuffer Looks : register(t2);
ByteAddressBuffer Clusters : register(t3);
ByteAddressBuffer Removed : register(t4);
ByteAddressBuffer BuildingStages : register(t5);
ByteAddressBuffer Rests : register(t6);
RWByteAddressBuffer Choices : register(u0);
RWByteAddressBuffer Totals : register(u1);
#elif STEP == BUDGET
RWByteAddressBuffer Totals : register(u0);
#elif STEP == COUNT
ByteAddressBuffer Items : register(t1);
ByteAddressBuffer Looks : register(t2);
ByteAddressBuffer Totals : register(t3);
ByteAddressBuffer BuildingStages : register(t4);
ByteAddressBuffer Rests : register(t5);
RWByteAddressBuffer Choices : register(u0);
RWByteAddressBuffer Counts : register(u1);
#elif STEP == ARGUMENTS
ByteAddressBuffer Groups : register(t1);
RWByteAddressBuffer Counts : register(u0);
RWByteAddressBuffer Arguments : register(u1);
RWByteAddressBuffer Totals : register(u2);
#elif STEP == WRITE
ByteAddressBuffer Items : register(t1);
ByteAddressBuffer Looks : register(t2);
ByteAddressBuffer Choices : register(t3);
ByteAddressBuffer BuildingStages : register(t4);
ByteAddressBuffer Rests : register(t5);
RWByteAddressBuffer Counts : register(u0);
RWByteAddressBuffer Rows : register(u1);
RWByteAddressBuffer MotionRows : register(u2);
#endif

// View 0 is the main camera, 1 to 4 are shadows. The last list shows what moves in the main view once more.
static const uint RealViews = 5, MotionList = 5, Lists = 6;
static const uint ItemBytes = 24, LookBytes = 192, ClusterBytes = 32, RowBytes = 112, MotionRowBytes = 128;
static const uint PlantTrait = 1, Forest = 2, LimitsBySize = 4, Crop = 8, CardsAtTheEnd = 16, Field = 32, Landmark = 1;
// A choice holds a bit for every list, then the level, whether the next one shows too, the rank and the size.
static const uint LevelShift = 6, FadeBit = 1u << 8, RankShift = 9, SizeShift = 17;
// The totals begin with the parts of the views and with numbers for the diagnostics.
static const uint VisibleTotal = 20, LevelTotals = 24, MovingTotal = 40, KeptShare = 44, Cuts = 48, ShownTotals = 68, FilledDraws = 88, Sizes = 128, SizeSteps = 256;
// Where the views begin in the frame, in bytes.
static const uint ViewStart = 128, ViewBytes = 160;

uint FrameWord(uint index) { return Frame.Load(index * 4); }
float FrameValue(uint index) { return asfloat(Frame.Load(index * 4)); }

#if STEP == CHOOSE || STEP == COUNT || STEP == WRITE
// What a vehicle or a shell has done to an item, see SceneryRest.
static const uint Fallen = 1, Flattened = 2, Stump = 4, Trunk = 5;
uint RestOf(uint number)
{
    uint first = Rests.Load((number >> 6) * 4);
    return first == 0 ? 0 : Rests.Load((first + (number & 63)) * 4);
}

// All passes resolve the same copied state before choosing/counting/writing main, shadow and motion rows.
uint LookNow(uint number, uint encodedLook)
{
    if (encodedLook == 0) return 0;
    uint packed = Items.Load(number * ItemBytes + 20);
    // Only mapped plan buildings repurpose their unused thinning rank. Arbitrary authored scatter keeps its original rank.
    uint first = Looks.Load((encodedLook - 1) * LookBytes + 28) >> 16;
    if ((packed >> 24 & 4) == 0)
    {
        uint fate = first == 0 ? 0 : RestOf(number) & 7;
        return fate < Stump ? encodedLook : fate == Trunk ? first + 1 : first;
    }
    uint objectIndex = (packed & 65535) - 1;
    uint stage = BuildingStages.Load((objectIndex >> 4) * 4) >> ((objectIndex & 15) * 2) & 3;
    return first != 0 && stage != 0 ? first + stage - 1 : encodedLook;
}
#endif

#if STEP == CHOOSE || STEP == WRITE
static float4 ViewDepth;
static float ViewScale;
#include "Placement.hlsli"

struct Item
{
    float3 Position;
    float2 Turn;
    float Size, Rank, Tint;
    uint Look, Marks, Rest;
};

Item ReadItem(uint number)
{
    uint4 a = Items.Load4(number * ItemBytes);
    uint2 b = Items.Load2(number * ItemBytes + 16);
    Item result;
    result.Position = asfloat(a.xyz);
    result.Turn = float2(int2(a.w << 16, a.w) >> 16) / 32767;
    result.Size = (b.x & 0xFFFF) / 1000.0; result.Look = LookNow(number, b.x >> 16);
    result.Rank = (b.y & 0xFFFF) / 65536.0; result.Tint = (b.y >> 16 & 0xFF) / 255.0; result.Marks = b.y >> 24;
    result.Rest = RestOf(number);
    return result;
}

struct Shape
{
    float3 Size, Limits, Color;
    float Radius, Sway, Pivot;
    uint Traits, Deepest, ShadowLevel;
};

// The way to which an item has fallen, for the angle of this picture or of the one before.
float2 TowardOf(Item item)
{
    float2 toward;
    sincos((item.Rest >> 3 & 15) * (6.28318531 / 16), toward.y, toward.x);
    return toward;
}
float TiltOf(Item item, bool earlier) { return (item.Rest >> (earlier ? 19 : 7) & 4095) * (2.1 / 4095); }

Shape ReadShape(uint look)
{
    uint address = look * LookBytes;
    float4 a = asfloat(Looks.Load4(address)), c = asfloat(Looks.Load4(address + 32));
    uint4 b = Looks.Load4(address + 16);
    uint3 d = Looks.Load3(address + 48);
    Shape result;
    result.Size = a.xyz; result.Radius = a.w;
    result.Limits = asfloat(b.xyz); result.Traits = b.w;
    result.Color = c.xyz; result.Sway = c.w;
    result.Deepest = d.x; result.ShadowLevel = d.y; result.Pivot = asfloat(d.z);
    return result;
}

// Size on the reference display. What the camera touches counts as very large.
float PixelsOf(Item item, float radius)
{
    float depth = -(dot(item.Position, ViewDepth.xyz) + ViewDepth.w);
    return depth > radius ? radius * ViewScale / depth : 3.402823466e38;
}

// Items go one after the other in the order of their rank. The others grow, so that a wood stays as dense as before.
float ScaleOf(Item item, bool plant, float pixels, out float place)
{
    place = 0;
    if (item.Marks & Landmark) return 1;
    const float last = FrameValue(23) * FrameValue(23);
    float ratio = min(pixels / FrameValue(22), 1);
    float share = saturate((ratio * ratio - last) / (1 - last));
    float shrink = share >= 1 ? 1 : share <= 0 ? 0 : saturate((share * 1.2 - item.Rank) / .2);
    if (shrink <= 0) return 0;
    place = item.Rank / min(1, share * 1.2);
    return plant ? shrink * min(1 / sqrt(share), 1.5) : shrink;
}

void ReadMoment()
{
    ViewScale = FrameValue(4);
    ViewDepth = asfloat(Frame.Load4(32));
}

uint GroupOf(uint look, uint level) { return Looks.Load(look * LookBytes + 64 + level * 32); }

// The size falls from one level to the next around a limit. There both cover a part of the pixels.
uint LevelOf(Shape shape, Item item, float pixels, out float next)
{
    next = 0;
    float shown = pixels > 1e30 ? pixels : pixels * FrameValue(5);
    // Every item has limits of its own, see SceneryDetail.
    float3 limits = shape.Limits * (shape.Traits & LimitsBySize ? item.Size : 1) * (1 + .25 * (((uint)(item.Rank * 65536) * 40503 & 0xFFFF) / 32768.0 - 1));
    for (uint level = 0; level < 3; level++)
    {
        float upper = limits[level] * 1.008, lower = limits[level] * .992;
        if (shown >= upper) return level;
        if (shown > lower) { next = (upper - shown) / (upper - lower); return level; }
    }
    return 3;
}
#endif

#if STEP == CHOOSE
bool Inside(uint view, float3 lowest, float3 highest)
{
    uint start = ViewStart + view * ViewBytes;
    for (uint i = 0; i < 6; i++)
    {
        float4 plane = asfloat(Frame.Load4(start + i * 16));
        float3 corner = float3(plane.x >= 0 ? highest.x : lowest.x, plane.y >= 0 ? highest.y : lowest.y, plane.z >= 0 ? highest.z : lowest.z);
        if (!(dot(plane.xyz, corner) + plane.w >= 0)) return false;
    }
    return true;
}

// A shadow is left out if it is smaller than the texels, or if an earlier view already shows all of it.
bool CastsInto(uint view, float3 center, float3 halfSize)
{
    uint own = ViewStart + view * ViewBytes;
    float smallest = asfloat(Frame.Load(own + 128));
    if (dot(halfSize, halfSize) * 4 < smallest * smallest) return false;
    if (Frame.Load(own + 144) != 0) return true;
    for (uint earlier = 1; earlier < view; earlier++)
    {
        uint start = ViewStart + earlier * ViewBytes;
        float4 x = asfloat(Frame.Load4(start + 96)), y = asfloat(Frame.Load4(start + 112));
        float limit = asfloat(Frame.Load(start + 136));
        if (Frame.Load(start + 132) != 0 && abs(dot(center, x.xyz) + x.w) + dot(halfSize, abs(x.xyz)) <= limit &&
            abs(dot(center, y.xyz) + y.w) + dot(halfSize, abs(y.xyz)) <= limit) return false;
    }
    return true;
}

uint SizeStep(float pixels)
{
    // Eight steps for every doubling, from one hundredth of a pixel to the largest size.
    const uint smallest = (127 - 7) << 3;
    return min(max(asuint(clamp(pixels, 0, 1e8)) >> 20, smallest) - smallest, SizeSteps - 1);
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID)
{
    if (group.x >= FrameWord(0)) return;
    uint number = id.x;
    Choices.Store(number * 4, 0);

    // Most groups of items lie outside of every view.
    uint4 lowEnd = Clusters.Load4(group.x * ClusterBytes);
    float3 highEnd = asfloat(Clusters.Load3(group.x * ClusterBytes + 16));
    if ((number & 63) >= lowEnd.w) return;
    uint views = 0, view;
    for (view = 0; view < RealViews; view++)
        if (Frame.Load(ViewStart + view * ViewBytes + 140) != 0 && Inside(view, asfloat(lowEnd.xyz), highEnd)) views |= 1u << view;
    if (views == 0) return;
    Item item = ReadItem(number);
    if (item.Look == 0 || Removed.Load((number >> 5) * 4) >> (number & 31) & 1) return;

    ReadMoment();
    uint look = item.Look - 1;
    Shape shape = ReadShape(look);
    bool plant = shape.Traits & PlantTrait;
    float3 toCamera = item.Position - asfloat(Frame.Load3(64));
    if (plant && dot(toCamera, toCamera) > FrameValue(6)) return;
    float pixels = PixelsOf(item, shape.Radius * item.Size), place;
    float scale = ScaleOf(item, plant, pixels, place);
    if (scale <= 0) return;

    float3 size = shape.Size * item.Size * scale;
    float side = length(size.xz) * .5, sweep = shape.Sway > 0 ? length(size) * .025 : 0;
    float3 center = item.Position + float3(0, size.y * (.5 - shape.Pivot), 0), halfSize = float3(side, size.y * .5, side) + sweep;
    if (item.Rest != 0)
    {
        // Encloses the item at every angle of its fall.
        shape.Sway = 0;
        float tilt = TiltOf(item, false);
        float2 toward = TowardOf(item) * sin(tilt);
        center = item.Position + float3(toward.x, cos(tilt), toward.y) * (size.y * (.5 - shape.Pivot));
        if (tilt > 0) halfSize = side + size.y * .5;
    }
    bool casts = shape.Size.y * item.Size >= FrameValue(24);
    uint shown = 0;
    for (view = 0; view < RealViews; view++)
        if (views >> view & 1 && (view == 0 || casts) && Inside(view, center - halfSize, center + halfSize) && (view == 0 || CastsInto(view, center, halfSize))) shown |= 1u << view;
    if (shown == 0) return;

    float next;
    uint level = LevelOf(shape, item, pixels, next), ignored;
    bool fades = next > 0 && GroupOf(look, level + 1) != GroupOf(look, level);
    uint choice = shown | level << LevelShift | (fades ? FadeBit : 0) | min((uint)(place * 256), 255) << RankShift;
    if (shown & 1)
    {
        Totals.InterlockedAdd(0, fades ? 2 : 1, ignored);
        Totals.InterlockedAdd(VisibleTotal, 1, ignored);
        Totals.InterlockedAdd(LevelTotals + level * 4, 1, ignored);
        if (FrameWord(20) != 0 && ((shape.Sway > 0 && pixels > 18 && !(shape.Traits & CardsAtTheEnd && level == 3)) || (item.Rest >> 7 & 4095) != item.Rest >> 19))
        {
            Totals.InterlockedAdd(MovingTotal, 1, ignored);
            if (FrameWord(21) != 0) choice |= 1u << MotionList;
        }
    }
    uint step = SizeStep(pixels);
    for (uint shadow = 1; shadow < RealViews; shadow++)
        if (shown >> shadow & 1)
        {
            Totals.InterlockedAdd(shadow * 4, 1, ignored);
            // The limit changes nothing, but a software adapter does not check where an atomic operation writes.
            Totals.InterlockedAdd(Sizes + min((shadow - 1) * SizeSteps + step, (RealViews - 1) * SizeSteps - 1) * 4, 1, ignored);
        }
    Choices.Store(number * 4, choice | step << SizeShift);
}
#endif

#if STEP == BUDGET
[numthreads(1, 1, 1)]
void CSMain()
{
    // The main view thins out evenly. A little room stays, because the ranks are not spread perfectly.
    uint parts = Totals.Load(0), room = FrameWord(7);
    Totals.Store(KeptShare, parts <= room ? 256 : (uint)(256.0 * .98 * room / parts));
    for (uint shadow = 1; shadow < RealViews; shadow++)
    {
        uint left = FrameWord(19), cut = SizeSteps;
        // Large items first.
        while (cut > 0)
        {
            uint step = Totals.Load(Sizes + ((shadow - 1) * SizeSteps + cut - 1) * 4);
            if (step > left) break;
            left -= step;
            cut--;
        }
        Totals.Store(Cuts + shadow * 4, cut);
    }
}
#endif

#if STEP == COUNT
uint GroupOf(uint look, uint level) { return Looks.Load(look * LookBytes + 64 + level * 32); }

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID)
{
    if (group.x >= FrameWord(0)) return;
    uint choice = Choices.Load(id.x * 4), before = choice;
    if (choice == 0) return;
    if ((choice >> RankShift & 255) >= Totals.Load(KeptShare)) choice &= ~(1u | 1u << MotionList);
    for (uint shadow = 1; shadow < RealViews; shadow++)
        if (choice >> SizeShift < Totals.Load(Cuts + shadow * 4)) choice &= ~(1u << shadow);
    if ((choice & 63) == 0) choice = 0;
    if (choice != before) Choices.Store(id.x * 4, choice);
    if (choice == 0) return;

    uint look = LookNow(id.x, Items.Load(id.x * ItemBytes + 16) >> 16) - 1, level = choice >> LevelShift & 3, groups = FrameWord(1), ignored;
    uint near = GroupOf(look, level), shaded = GroupOf(look, max(level, Looks.Load(look * LookBytes + 52)));
    for (uint list = 0; list < Lists; list++)
    {
        if (!(choice >> list & 1)) continue;
        bool shadowList = list > 0 && list < RealViews;
        Counts.InterlockedAdd((list * groups + (shadowList ? shaded : near)) * 4, 1, ignored);
        if (!shadowList && choice & FadeBit && !(list == MotionList && level == 2)) Counts.InterlockedAdd((list * groups + GroupOf(look, level + 1)) * 4, 1, ignored);
    }
}
#endif

#if STEP == ARGUMENTS
// Every thread takes a run of draw calls. One thread alone would need longer than all other steps together.
static const uint Threads = 256;
groupshared uint RunTotals[Threads];
groupshared uint ListTotals[Lists];
groupshared uint Filled;

[numthreads(Threads, 1, 1)]
void CSMain(uint thread : SV_GroupIndex)
{
    uint groups = FrameWord(1), entries = groups * Lists, length = (entries + Threads - 1) / Threads;
    uint first = min(thread * length, entries), end = min(first + length, entries), entry, list, ignored;
    if (thread < Lists) ListTotals[thread] = 0;
    if (thread == 0) Filled = 0;
    GroupMemoryBarrierWithGroupSync();

    uint own = 0;
    for (entry = first; entry < end; entry++)
    {
        uint count = Counts.Load(entry * 4);
        own += count;
        if (count > 0) InterlockedAdd(ListTotals[entry / groups], count, ignored);
    }
    RunTotals[thread] = own;
    GroupMemoryBarrierWithGroupSync();

    uint next = 0, filled = 0, motionStart = 0;
    for (uint run = 0; run < thread; run++) next += RunTotals[run];
    for (list = 0; list < MotionList; list++) motionStart += ListTotals[list];
    for (entry = first; entry < end; entry++)
    {
        list = entry / groups;
        // The motion has a buffer of its own.
        uint origin = list == MotionList ? motionStart : 0, room = FrameWord(list == MotionList ? 21 : 25);
        uint count = Counts.Load(entry * 4), start = min(next - origin, room), shown = min(next - origin + count, room) - start;
        uint3 mesh = Groups.Load3((entry - list * groups) * 12);
        Counts.Store(entry * 4, start);
        Arguments.Store4(entry * 20, uint4(mesh.x, shown, mesh.y, mesh.z));
        Arguments.Store(entry * 20 + 16, start);
        next += count;
        if (list == 0 && shown > 0) filled++;
    }
    if (filled > 0) InterlockedAdd(Filled, filled, ignored);
    GroupMemoryBarrierWithGroupSync();

    if (thread != 0) return;
    uint before = 0, all = FrameWord(25);
    for (list = 0; list < MotionList; list++)
    {
        uint after = before + ListTotals[list];
        Totals.Store(ShownTotals + list * 4, min(after, all) - min(before, all));
        before = after;
    }
    Totals.Store(FilledDraws, Filled);
}
#endif

#if STEP == WRITE
void WritePlace(RWByteAddressBuffer target, uint row, Placement placement)
{
    target.Store4(row, asuint(float4(placement.X, 0)));
    target.Store4(row + 16, asuint(float4(placement.Y, 0)));
    target.Store4(row + 32, asuint(float4(placement.Z, 0)));
    target.Store4(row + 48, asuint(float4(placement.Origin, 1)));
}

// Shares of the height that a crop keeps below the plants of the ground cover, see GroundCoverSettings.
float CropHeight(float distance)
{
    float range = FrameValue(26);
    if (range <= 0) return 1;
    float t = saturate((distance / range - .7) / .3);
    return .2 + .8 * t * t * (3 - 2 * t);
}

Placement PlaceItem(Item item, Shape shape, float scale, float height, float2 wind, bool earlier)
{
    float3 size = shape.Size * item.Size;
    Placement whole;
    whole.X = size.x * float3(item.Turn.x, 0, -item.Turn.y);
    whole.Y = float3(0, size.y, 0);
    whole.Z = size.z * float3(item.Turn.y, 0, item.Turn.x);
    whole.Origin = item.Position;
    if (shape.Sway > 0 && FrameWord(20) != 0 && item.Rest == 0)
    {
        float phase = GustPhase(item.Position);
        whole = Sway(whole, float3(shape.Sway * cos(phase), shape.Sway * sin(phase), shape.Radius * item.Size), wind);
    }
    if ((item.Rest & 7) == Flattened) height = .3;
    whole.X *= scale; whole.Y *= scale * height; whole.Z *= scale;
    float tilt = TiltOf(item, earlier);
    if (tilt > 0)
    {
        // Turns the upright direction to the side to which the item falls.
        float2 toward = TowardOf(item);
        float s, c;
        sincos(tilt, s, c);
        Placement turn;
        turn.X = float3(1 + (c - 1) * toward.x * toward.x, -s * toward.x, (c - 1) * toward.x * toward.y);
        turn.Y = float3(s * toward.x, c, s * toward.y);
        turn.Z = float3((c - 1) * toward.x * toward.y, -s * toward.y, 1 + (c - 1) * toward.y * toward.y);
        turn.Origin = 0;
        float3 origin = whole.Origin;
        whole.Origin = 0;
        whole = Combine(whole, turn);
        whole.Origin = origin;
    }
    return whole;
}

void WriteLevel(uint look, uint level, uint list, Placement whole, Placement before, float3 color, float share, float mark)
{
    uint address = look * LookBytes + 64 + level * 32;
    uint4 a = Looks.Load4(address), b = Looks.Load4(address + 16);
    Placement local;
    local.X = float3(asfloat(b.y), 0, 0);
    local.Y = float3(0, asfloat(b.z), 0);
    local.Z = float3(0, 0, asfloat(b.w));
    local.Origin = asfloat(uint3(a.zw, b.x));
    uint row;
    Counts.InterlockedAdd((list * FrameWord(1) + a.x) * 4, 1, row);
    if (list == MotionList)
    {
        if (row >= FrameWord(21)) return;
        WritePlace(MotionRows, row * MotionRowBytes, Combine(local, whole));
        WritePlace(MotionRows, row * MotionRowBytes + 64, Combine(local, before));
        return;
    }
    if (row >= FrameWord(25)) return;
    row *= RowBytes;
    WritePlace(Rows, row, Combine(local, whole));
    Rows.Store4(row + 64, asuint(float4(color, share)));
    Rows.Store4(row + 80, uint4(a.y, 0, 0, 0));
    Rows.Store4(row + 96, asuint(float4(0, 0, 0, mark)));
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID)
{
    if (group.x >= FrameWord(0)) return;
    uint choice = Choices.Load(id.x * 4);
    if (choice == 0) return;
    ReadMoment();
    Item item = ReadItem(id.x);
    uint look = item.Look - 1;
    Shape shape = ReadShape(look);
    float pixels = PixelsOf(item, shape.Radius * item.Size), place, next;
    float scale = ScaleOf(item, shape.Traits & PlantTrait, pixels, place);
    float height = shape.Traits & Crop ? CropHeight(distance(item.Position, asfloat(Frame.Load3(64)))) : 1;
    uint level = LevelOf(shape, item, pixels, next);
    float stays = choice & FadeBit ? 1 - next : 1, opacity = choice & FadeBit ? 2 + stays : 1;
    Placement whole = PlaceItem(item, shape, scale, height, asfloat(Frame.Load2(48)), false), before = whole;
    if (choice >> MotionList & 1) before = PlaceItem(item, shape, scale, height, asfloat(Frame.Load2(56)), true);
    float3 color = shape.Color * item.Tint;
    // Marks an old thing of the map, on which moss grows. It is too weak to be seen as light.
    float mark = shape.Traits & Field ? 0 : .0005;
    for (uint list = 0; list < Lists; list++)
    {
        if (!(choice >> list & 1)) continue;
        bool shadowList = list > 0 && list < RealViews;
        WriteLevel(look, shadowList ? max(level, shape.ShadowLevel) : level, list, whole, before, color, shadowList ? 1 : opacity, mark);
        // What is still a mesh moves with the wind, the card that comes after it does not.
        if (!shadowList && choice & FadeBit && !(list == MotionList && level == 2)) WriteLevel(look, level + 1, list, whole, before, color, -stays, mark);
    }
}
#endif
