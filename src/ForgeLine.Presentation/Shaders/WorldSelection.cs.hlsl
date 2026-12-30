// Chooses what every view of a picture shows and writes the instances and the draw arguments for it. The steps run one
// after the other over the same objects:
//   MARK       notes the objects that the processor draws in this picture, and what the player has marked
//   CHOOSE     tests every object against the views, picks its detail level and adds up the sizes of the lists
//   BUDGET     lowers the detail or leaves out the smallest shadows if a list would become too long
//   COUNT      counts the instances of every draw call
//   ARGUMENTS  gives every draw call its range
//   WRITE      writes the instances
//   CULL       leaves out what others cover
// If covered objects are left out, the main view has two lists. The first holds what the last picture has shown. CULL then
// compares the rest with the depth of the first, and COUNT, ARGUMENTS and WRITE run again for the second.
#define MARK 0
#define CHOOSE 1
#define BUDGET 2
#define COUNT 3
#define ARGUMENTS 4
#define WRITE 5
#define CULL 6

ByteAddressBuffer Frame : register(t0);
#if STEP == MARK
ByteAddressBuffer Named : register(t1);
RWByteAddressBuffer Marks : register(u0);
#elif STEP == CHOOSE
ByteAddressBuffer Objects : register(t1);
ByteAddressBuffer Records : register(t2);
ByteAddressBuffer Looks : register(t3);
ByteAddressBuffer Marks : register(t4);
RWByteAddressBuffer Choices : register(u0);
RWByteAddressBuffer Levels : register(u1);
RWByteAddressBuffer Totals : register(u2);
#elif STEP == BUDGET
RWByteAddressBuffer Totals : register(u0);
#elif STEP == COUNT
ByteAddressBuffer Objects : register(t1);
ByteAddressBuffer Records : register(t2);
ByteAddressBuffer Looks : register(t3);
ByteAddressBuffer Parts : register(t4);
ByteAddressBuffer Totals : register(t5);
ByteAddressBuffer EarlierPlaces : register(t6);
ByteAddressBuffer Levels : register(t7);
RWByteAddressBuffer Choices : register(u0);
RWByteAddressBuffer Counts : register(u1);
RWByteAddressBuffer Places : register(u2);
#elif STEP == ARGUMENTS
ByteAddressBuffer Groups : register(t1);
RWByteAddressBuffer Counts : register(u0);
RWByteAddressBuffer Arguments : register(u1);
RWByteAddressBuffer Totals : register(u2);
#elif STEP == WRITE
ByteAddressBuffer Objects : register(t1);
ByteAddressBuffer Records : register(t2);
ByteAddressBuffer Looks : register(t3);
ByteAddressBuffer Parts : register(t4);
ByteAddressBuffer Choices : register(t5);
ByteAddressBuffer EarlierPlaces : register(t6);
ByteAddressBuffer Levels : register(t7);
RWByteAddressBuffer Counts : register(u0);
RWByteAddressBuffer Rows : register(u1);
RWByteAddressBuffer MotionRows : register(u2);
#elif STEP == CULL
ByteAddressBuffer Objects : register(t1);
ByteAddressBuffer Records : register(t2);
ByteAddressBuffer Looks : register(t3);
RWByteAddressBuffer Choices : register(u0);
RWByteAddressBuffer Levels : register(u1);
RWByteAddressBuffer Totals : register(u2);
Texture2D<float> Pyramid : register(t0, space1);
#endif

// View 0 is the main camera, 1 to 4 are shadows. The others show objects of the main view again.
static const uint RealViews = 5, SilhouetteView = 5, OutlineView = 6, MotionView = 7, LateView = 8, Views = 13;
// The list for the kept part of a shadow view comes this many lists later.
static const uint StillLists = 8;
static const uint RecordBytes = 48, LookBytes = 64, PartBytes = 80, RowBytes = 112, MotionRowBytes = 128, PlaceBytes = 64;
static const uint Turns = 1, UnitTrait = 2, Plant = 4, Scenery = 8, CastsShadow = 16, Moves = 32, Still = 128;
// What the processor draws also names the detail level that it has shown, the one that goes and the age of the change.
static const uint Taken = 1, Marked = 2, Pointed = 4, TakenLevelShift = 3, TakenFromShift = 5, TakenAgeShift = 7, MarkBits = 15;
// A choice holds one bit for every view, then the level and the colors.
static const uint LevelShift = 13, DeepestShift = 15, EnemyBit = 1u << 17, PointedBit = 1u << 18, SizeShift = 19;
static const uint InMainView = 1u | (1u << LateView);
// Next to the last level of an object stands whether the last picture has shown it.
static const uint WasShown = 4;
// It was in the main view, so a new level appears gradually.
static const uint WasInView = 8;
// Then comes a bit for every shadow view whose kept part shows the object.
static const uint KeptShift = 4, KeptBits = 15;
// At the end stand the level that goes and the moment in which the change has begun, see LevelFade.cs.
static const uint FromShift = 8, StartShift = 10, ClockBits = 0x3FFFFF;
static const float FadeTime = 250;
// The totals begin with the parts of every view, then with what they would be at the lowest detail.
static const uint LowestTotals = 32, FilledDraws = 36, SeenTotals = 64, ReducedFlag = 80, MeshTotals = 84, CoveredParts = 92, Compared = 96, Cuts = 96, HiddenTotals = 116, RowsUsed = 124, Sizes = 128, SizeSteps = 256;

// Marked objects of different colors can cover each other. Every color has its own place in the range of a draw call, so that
// the picture does not depend on which object was written first. The first color uses the count of the view.
static const uint MoreColors = Views;
uint ListOf(uint view, uint choice)
{
    uint enemy = choice & EnemyBit ? 1 : 0, color = enemy * 2 + (choice & PointedBit ? 1 : 0);
    if (view == SilhouetteView) return enemy ? MoreColors : view;
    return view == OutlineView && color != 0 ? MoreColors + color : view;
}

static float Moment, ViewScale, LodScale;
static float4 ViewDepth;
static float2 Wind;

uint FrameWord(uint index) { return Frame.Load(index * 4); }
float FrameValue(uint index) { return asfloat(Frame.Load(index * 4)); }

// 0: covered objects are drawn too, 1: first list, 2: second list.
uint Phase() { return FrameWord(339); }
uint ViewsNow()
{
    const uint late = (1u << LateView) | (1u << MotionView), all = (1u << Views) - 1;
    return Phase() == 0 ? all & ~(1u << LateView) : Phase() == 1 ? all & ~late : late;
}

#if STEP == COUNT || STEP == WRITE
// The level that goes while the object changes to another one. If a list was too long, the object has changed at once.
bool Fades(uint slot, uint level, out uint from)
{
    uint last = Levels.Load(slot * 8);
    from = last >> FromShift & 3;
    return FrameWord(31) != 0 && (last & 3) == level && from != level;
}
#endif

#if STEP == CHOOSE || STEP == COUNT || STEP == WRITE || STEP == CULL
#include "WorldPlacement.hlsli"

void ReadMoment()
{
    float4 a = asfloat(Frame.Load4(16));
    Moment = a.x; ViewScale = a.y; LodScale = a.z;
    ViewDepth = asfloat(Frame.Load4(32));
    Wind = asfloat(Frame.Load2(48));
}

struct Selection
{
    uint Look, Traits, Identity, Owner;
    float Rank, Radius;
    float3 Center, HalfSize;
};

Selection ReadRecord(uint slot)
{
    uint4 a = Records.Load4(slot * RecordBytes), b = Records.Load4(slot * RecordBytes + 16), c = Records.Load4(slot * RecordBytes + 32);
    Selection result;
    result.Look = a.x; result.Traits = a.y; result.Identity = a.z; result.Rank = asfloat(a.w);
    result.Radius = asfloat(b.x); result.Center = asfloat(b.yzw);
    result.HalfSize = asfloat(c.xyz); result.Owner = c.w;
    return result;
}

// Plants shrink away while the camera rises to the overview. Units fade into their symbols instead.
float Shrink(Selection record)
{
    if (record.Traits & UnitTrait) return FrameValue(15) > 0 ? 1 : 0;
    float share = FrameValue(14);
    if (!(record.Traits & Scenery) || share >= 1) return 1;
    return share <= 0 ? 0 : saturate((share * 1.2 - record.Rank) / .2);
}

void BoundsOf(uint slot, Selection record, out float3 position, out float3 lowest, out float3 highest)
{
    uint address = slot * ObjectBytes;
    float4 a = asfloat(Objects.Load4(address)), b = asfloat(Objects.Load4(address + 16));
    float4 c = asfloat(Objects.Load4(address + 32)), d = asfloat(Objects.Load4(address + 48));
    float t = asuint(b.w) != 0 ? Moment : 1 - Moment;
    position = a.xyz + (c.xyz - a.xyz) * t;
    float3 center = position + record.Center, halfSize = record.HalfSize;
    if (record.Traits & Turns)
    {
        Placement turned = Place(0, TurnBetween(float4(a.w, b.xyz), float4(c.w, d.xyz), t), 1);
        halfSize = abs(turned.X) * halfSize.x + abs(turned.Y) * halfSize.y + abs(turned.Z) * halfSize.z;
    }
    lowest = center - halfSize;
    highest = center + halfSize;
}

uint2 PartsOf(uint look, uint level) { return Looks.Load2(look * LookBytes + 12 + level * 8); }
#endif

#if STEP == MARK
[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= FrameWord(28)) return;
    uint2 named = Named.Load2(id.x * 8);
    // The number of the picture makes the marks of earlier pictures worthless.
    Marks.InterlockedMax(named.x * 4, FrameWord(1) << MarkBits);
    Marks.InterlockedOr(named.x * 4, named.y);
}
#endif

#if STEP == CHOOSE
bool Inside(uint view, float3 lowest, float3 highest)
{
    uint start = 256 + view * 160;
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
    float smallest = asfloat(Frame.Load(256 + view * 160 + 128));
    if (dot(halfSize, halfSize) * 4 < smallest * smallest) return false;
    for (uint earlier = 1; earlier < view; earlier++)
    {
        uint start = 256 + earlier * 160;
        float4 x = asfloat(Frame.Load4(start + 96)), y = asfloat(Frame.Load4(start + 112));
        if (Frame.Load(start + 132) != 0 && abs(dot(center, x.xyz) + x.w) + dot(halfSize, abs(x.xyz)) <= asfloat(Frame.Load(start + 136)) &&
            abs(dot(center, y.xyz) + y.w) + dot(halfSize, abs(y.xyz)) <= asfloat(Frame.Load(start + 136))) return false;
    }
    return true;
}

uint SizeStep(float diameter)
{
    // Eight steps for every doubling, from one hundredth of a pixel to the largest size.
    const uint smallest = (127 - 7) << 3;
    return min(max(asuint(clamp(diameter, 0, 1e8)) >> 20, smallest) - smallest, SizeSteps - 1);
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= FrameWord(0)) return;
    Selection record = ReadRecord(slot);
    bool known = Levels.Load(slot * 8 + 4) == record.Identity;
    uint last = known ? Levels.Load(slot * 8) : 0, before = last & 3;
    // The choice of the last picture still tells what it has put into the kept shadows.
    uint renewed = FrameWord(264), kept = last >> KeptShift & KeptBits;
    if (known) kept = (kept & ~renewed) | (Choices.Load(slot * 4) >> (StillLists + 1) & renewed);
    if ((last >> KeptShift & KeptBits) != kept) { last = (last & ~(KeptBits << KeptShift)) | (kept << KeptShift); Levels.Store2(slot * 8, uint2(last, record.Identity)); }
    Choices.Store(slot * 4, 0);
    uint mark = Marks.Load(slot * 4);
    if (mark >> MarkBits != FrameWord(1)) mark = 0;
    // Shadows alone take the level that the camera has left.
    if (Frame.Load(256 + 140) != 0) Levels.Store2(slot * 8, uint2((mark >> TakenLevelShift & 3) | (mark >> TakenFromShift & 3) << FromShift | WasShown |
        (mark & Taken ? WasInView : 0) | (kept << KeptShift) | (FrameWord(31) - (mark >> TakenAgeShift & 255)) << StartShift, record.Identity));
    if (record.Look == 0 || mark & Taken) return;
    if (Shrink(record) <= 0) return;

    ReadMoment();
    float3 position, lowest, highest;
    BoundsOf(slot, record, position, lowest, highest);
    float3 toCamera = position - asfloat(Frame.Load3(64));
    if (record.Traits & Plant && dot(toCamera, toCamera) > FrameValue(19)) return;

    uint views = 0, count = FrameWord(3);
    for (uint view = 0; view < count; view++)
    {
        if (view > 0 && !(record.Traits & CastsShadow)) break;
        if (Frame.Load(256 + view * 160 + 140) != 0 && Inside(view, lowest, highest) && (view == 0 || CastsInto(view, (lowest + highest) / 2, (highest - lowest) / 2)))
        {
            uint state = Frame.Load(256 + view * 160 + 144);
            if (state == 1 && kept >> (view - 1) & 1) continue;
            views |= 1u << (state == 2 && record.Traits & Still ? view + StillLists : view);
        }
    }
    if (views == 0) return;

    float depth = -(dot(position, ViewDepth.xyz) + ViewDepth.w);
    float diameter = depth > record.Radius ? record.Radius * ViewScale / depth : 3.402823466e38;
    uint look = record.Look - 1;
    uint3 head = Looks.Load3(look * LookBytes);
    float2 limits = asfloat(head.xy);
    uint level;
    if (limits.x < 0)
    {
        float away = length(toCamera);
        level = away > -limits.y ? 2 : away > -limits.x ? 1 : 0;
    }
    else
    {
        // The last level holds on a little, so that nothing changes back and forth.
        float size = diameter > 1e30 ? diameter : diameter * LodScale;
        level = size < limits.y * (before >= 2 ? 1.12 : .88) ? 2 : size < limits.x * (before >= 1 ? 1.12 : .88) ? 1 : 0;
    }
    level = min(level, head.z);
    uint from = level;
    if (views & 1)
    {
        uint now = FrameWord(31), start = last >> StartShift;
        if (now != 0 && last & WasInView)
        {
            from = last >> FromShift & 3;
            if (level != before) { from = before; start = now & ClockBits; }
            else if (((now - start) & ClockBits) >= FadeTime) from = level;
        }
        Levels.Store2(slot * 8, uint2(level | (Phase() == 0 ? WasShown : (last & WasShown)) | WasInView | (kept << KeptShift) |
            (from << FromShift) | (start << StartShift), record.Identity));
    }

    uint parts = PartsOf(look, level).y, lowestParts = PartsOf(look, head.z).y, ignored;
    uint choice = views | (level << LevelShift) | (head.z << DeepestShift);
    if (views & 1)
    {
        Totals.InterlockedAdd(0, parts + (from != level ? PartsOf(look, from).y : 0), ignored);
        Totals.InterlockedAdd(LowestTotals, lowestParts, ignored);
        Totals.InterlockedAdd(SeenTotals + level * 4, 1, ignored);
        if (record.Traits & Moves || asfloat(Objects.Load(slot * ObjectBytes + 92)) > 0) choice |= 1u << MotionView;
        uint player = FrameWord(21), mode = FrameWord(22);
        if (mode != 0 && record.Owner != 0)
        {
            if (record.Owner != player) choice |= EnemyBit;
            if (mark & Pointed) choice |= PointedBit;
            if (mode == 1 || mark & (Marked | Pointed)) choice |= 1u << SilhouetteView;
            if (mark & (Marked | Pointed)) choice |= 1u << OutlineView;
        }
    }
    if (views & 1 && Phase() != 0 && !(last & WasShown)) choice = (choice & ~1u) | (1u << LateView);
    // The step of the size goes along, so that it is the same when the budget is known.
    uint step = SizeStep(diameter);
    for (uint shadow = 1; shadow < count; shadow++)
        if ((views | views >> StillLists) & 1u << shadow)
        {
            Totals.InterlockedAdd(shadow * 4, parts, ignored);
            // The limit changes nothing, but a software adapter does not check where an atomic operation writes.
            uint entry = min((shadow - 1) * SizeSteps + step, (RealViews - 1) * SizeSteps - 1);
            Totals.InterlockedAdd(Sizes + entry * 4, max(parts, lowestParts), ignored);
        }
    // Only then the next picture finds the object again in this choice.
    if (choice >> (StillLists + 1) & KeptBits && !known && !(views & 1)) Levels.Store2(slot * 8, uint2(0, record.Identity));
    Choices.Store(slot * 4, choice | (step << SizeShift));
}
#endif

#if STEP == BUDGET
[numthreads(1, 1, 1)]
void CSMain()
{
    // Everything keeps its place in the picture and only loses detail.
    Totals.Store(ReducedFlag, Totals.Load(0) > FrameWord(7) ? 1 : 0);
    uint casters = FrameWord(20);
    for (uint shadow = 1; shadow < RealViews; shadow++)
    {
        uint left = casters, cut = SizeSteps;
        // Large objects first.
        while (cut > 0)
        {
            uint parts = Totals.Load(Sizes + ((shadow - 1) * SizeSteps + cut - 1) * 4);
            if (parts > left) break;
            left -= parts;
            cut--;
        }
        Totals.Store(Cuts + shadow * 4, cut);
    }
}
#endif

#if STEP == COUNT
bool Differs(Placement now, Placement before)
{
    float3 turned = max(abs(now.X - before.X), max(abs(now.Y - before.Y), abs(now.Z - before.Z)));
    return any(max(turned, abs(now.Origin - before.Origin)) > 0);
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= FrameWord(0)) return;
    uint choice = Choices.Load(slot * 4);
    if (choice == 0) return;
    uint level = choice >> LevelShift & 3;
    if (Phase() != 2)
    {
    uint size = choice >> SizeShift;
    for (uint shadow = 1; shadow < RealViews; shadow++)
        if (size < Totals.Load(Cuts + shadow * 4)) choice &= ~((1u << shadow) | (1u << (shadow + StillLists)));
    if (Totals.Load(ReducedFlag) != 0) choice = (choice & ~(3u << LevelShift)) | ((choice >> DeepestShift & 3) << LevelShift);

    level = choice >> LevelShift & 3;
    uint stamp = FrameWord(24);
    if (stamp != 0 && choice & InMainView)
    {
        ReadMoment();
        Selection record = ReadRecord(slot);
        Placement now = PlaceObject(slot);
        float shrink = Shrink(record);
        now.X *= shrink; now.Y *= shrink; now.Z *= shrink;
        uint place = slot * PlaceBytes;
        uint4 head = EarlierPlaces.Load4(place);
        Placement before;
        before.X = asfloat(uint3(head.w, EarlierPlaces.Load2(place + 16)));
        before.Y = asfloat(EarlierPlaces.Load3(place + 24));
        before.Z = asfloat(EarlierPlaces.Load3(place + 36));
        before.Origin = asfloat(EarlierPlaces.Load3(place + 48));
        // Another detail level has other parts, and those start without a past.
        bool known = head.x == stamp - 1 && head.y == level && head.z == record.Identity;
        if (!known || !Differs(now, before)) choice &= ~(1u << MotionView);
        Places.Store4(place, uint4(stamp, level, record.Identity, asuint(now.X.x)));
        Places.Store2(place + 16, asuint(now.X.yz));
        Places.Store3(place + 24, asuint(now.Y));
        Places.Store3(place + 36, asuint(now.Z));
        Places.Store3(place + 48, asuint(now.Origin));
    }
    else choice &= ~(1u << MotionView);
    Choices.Store(slot * 4, choice);
    }

    uint views = choice & ViewsNow();
    uint look = Records.Load(slot * RecordBytes) - 1, groups = FrameWord(27), ignored;
    uint2 parts = PartsOf(look, level);
    for (uint part = parts.x; part < parts.x + parts.y; part++)
    {
        uint group = Parts.Load(part * PartBytes + 72);
        for (uint view = 0; view < Views; view++)
            if (views & 1u << view) Counts.InterlockedAdd((ListOf(view, choice) * groups + group) * 4, view == OutlineView ? FrameWord(23) : 1, ignored);
    }
    uint from;
    if (!(views & InMainView) || !Fades(slot, level, from)) return;
    parts = PartsOf(look, from);
    for (uint going = parts.x; going < parts.x + parts.y; going++)
        Counts.InterlockedAdd((ListOf(views & 1 ? 0 : LateView, choice) * groups + Parts.Load(going * PartBytes + 72)) * 4, 1, ignored);
}
#endif

#if STEP == ARGUMENTS
[numthreads(1, 1, 1)]
void CSMain()
{
    uint groups = FrameWord(27), used = FrameWord(2), next = Phase() == 2 ? Totals.Load(RowsUsed) : 0, now = ViewsNow();
    uint2 meshes = Phase() == 2 ? Totals.Load2(MeshTotals) : 0;
    // The draw calls that show something: those of the world, the late ones and those of the highlights.
    uint3 filled = Phase() == 2 ? Totals.Load3(FilledDraws) : 0;
    for (uint i = 0; i < Views; i++)
    {
        // The motion has a buffer of its own and comes last.
        uint view = i < MotionView ? i : i == Views - 1 ? MotionView : i + 1;
        if (!(now & 1u << view)) continue;
        uint room = FrameWord(view == MotionView ? 26 : 25);
        if (view == MotionView) { Totals.Store(RowsUsed, next); next = 0; }
        for (uint group = 0; group < used; group++)
        {
            uint entry = view * groups + group;
            uint count = 0, colors = view == SilhouetteView ? 2 : view == OutlineView ? 4 : 1;
            for (uint color = 0; color < colors; color++)
            {
                uint list = color == 0 ? entry : (MoreColors + (view == OutlineView ? color : 0)) * groups + group;
                uint rows = min(Counts.Load(list * 4), room - next - count);
                Counts.Store(list * 4, next + count);
                count += rows;
            }
            uint3 mesh = Groups.Load3(group * 12);
            if (count != 0) filled += uint3(view == 0, view == LateView, view == SilhouetteView || view == OutlineView);
            if ((view == 0 || view == LateView) && (mesh.z & 1)) meshes += uint2(count, (mesh.z & 2) ? count : 0);
            Arguments.Store4(entry * 20, uint4(mesh.x, count, mesh.y, 0));
            Arguments.Store(entry * 20 + 16, next);
            next += count;
        }
    }
    if (Phase() == 1) Totals.Store(RowsUsed, next);
    // The first cut belongs to no shadow.
    if (Phase() == 2) Totals.Store(Compared, 1);
    Totals.Store2(MeshTotals, meshes);
    Totals.Store3(FilledDraws, filled);
}
#endif

#if STEP == WRITE
void WriteRow(uint list, uint group, Placement placement, uint4 color, uint4 first, uint4 second)
{
    uint row;
    Counts.InterlockedAdd((list * FrameWord(27) + group) * 4, 1, row);
    if (row >= FrameWord(25)) return;
    row *= RowBytes;
    Rows.Store4(row, asuint(float4(placement.X, 0)));
    Rows.Store4(row + 16, asuint(float4(placement.Y, 0)));
    Rows.Store4(row + 32, asuint(float4(placement.Z, 0)));
    Rows.Store4(row + 48, asuint(float4(placement.Origin, 1)));
    Rows.Store4(row + 64, color);
    Rows.Store4(row + 80, first);
    Rows.Store4(row + 96, second);
}

void WriteMotion(uint row, Placement placement)
{
    MotionRows.Store4(row, asuint(float4(placement.X, 0)));
    MotionRows.Store4(row + 16, asuint(float4(placement.Y, 0)));
    MotionRows.Store4(row + 32, asuint(float4(placement.Z, 0)));
    MotionRows.Store4(row + 48, asuint(float4(placement.Origin, 1)));
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= FrameWord(0)) return;
    uint choice = Choices.Load(slot * 4), other = choice & ~((1u << Views) - 1);
    choice &= ViewsNow();
    if (choice == 0) return;
    choice |= other;
    ReadMoment();
    Selection record = ReadRecord(slot);
    Placement whole = PlaceObject(slot);
    float shrink = Shrink(record);
    float height = length(whole.Y);
    whole.X *= shrink; whole.Y *= shrink; whole.Z *= shrink;
    Placement before = whole;
    if (choice & 1u << MotionView)
    {
        uint place = slot * PlaceBytes;
        before.X = asfloat(uint3(EarlierPlaces.Load(place + 12), EarlierPlaces.Load2(place + 16)));
        before.Y = asfloat(EarlierPlaces.Load3(place + 24));
        before.Z = asfloat(EarlierPlaces.Load3(place + 36));
        before.Origin = asfloat(EarlierPlaces.Load3(place + 48));
    }

    // Colors of friends, then of enemies: hidden, marked and pointed at.
    uint colors = 192 + 1024 + (choice & EnemyBit ? 48 : 0);
    // All owners share a look, so the team comes from the object. Damage and the place above the ground come from the look.
    uint team = record.Owner == 0 ? 0 : record.Owner == FrameWord(21) ? 1 : 2;
    uint level = choice >> LevelShift & 3, from;
    bool fades = choice & InMainView && Fades(slot, level, from);
    float share = fades ? saturate(((FrameWord(31) - (Levels.Load(slot * 8) >> StartShift)) & ClockBits) / FadeTime) : 1;
    uint2 parts = PartsOf(record.Look - 1, level), going = fades ? PartsOf(record.Look - 1, from) : 0;
    for (uint number = 0; number < parts.y + going.y; number++)
    {
        bool goes = number >= parts.y;
        uint part = goes ? going.x + number - parts.y : parts.x + number;
        uint address = part * PartBytes;
        float4 a = asfloat(Parts.Load4(address)), b = asfloat(Parts.Load4(address + 16)), c = asfloat(Parts.Load4(address + 32));
        uint4 color = Parts.Load4(address + 48);
        uint4 rest = Parts.Load4(address + 64);
        uint4 light = LightOf(team | (uint(asfloat(rest.w)) & ~3u), height, rest.y);
        Placement local;
        local.X = a.xyz;
        local.Y = float3(a.w, b.xy);
        local.Z = float3(b.zw, c.x);
        local.Origin = c.yzw;
        Placement placement = Combine(local, whole);
        if (record.Traits & UnitTrait && FrameValue(15) < 1 && !fades) color.w = asuint(2 + FrameValue(15));
        uint4 blended = color;
        if (fades) blended.w = asuint(goes ? -share : 2 + share);
        if (goes)
        {
            WriteRow(choice & 1 ? 0 : LateView, rest.z, placement, blended, uint4(rest.x, 0, 0, 0), light);
            continue;
        }
        for (uint view = 0; view < RealViews; view++)
        {
            // The second list of the main view, or the kept part of a shadow.
            uint second = view + StillLists;
            if (choice & 1u << view) WriteRow(view, rest.z, placement, view == 0 ? blended : color, uint4(rest.x, 0, 0, 0), light);
            if (choice & 1u << second) WriteRow(second, rest.z, placement, view == 0 ? blended : color, uint4(rest.x, 0, 0, 0), light);
        }
        if (choice & 1u << SilhouetteView)
            WriteRow(ListOf(SilhouetteView, choice), rest.z, placement, Frame.Load4(colors), uint4(0, 0, FrameWord(29), 0), 0);
        if (choice & 1u << OutlineView)
            for (uint i = 0; i < FrameWord(23); i++)
                WriteRow(ListOf(OutlineView, choice), rest.z, placement, Frame.Load4(colors + (choice & PointedBit ? 32 : 16)),
                    uint4(Frame.Load2(128 + i * 8), FrameWord(30), 0), 0);
        if (choice & 1u << MotionView)
        {
            uint row;
            Counts.InterlockedAdd((MotionView * FrameWord(27) + rest.z) * 4, 1, row);
            if (row >= FrameWord(26)) continue;
            WriteMotion(row * MotionRowBytes, placement);
            WriteMotion(row * MotionRowBytes + 64, Combine(local, before));
        }
    }
}
#endif

#if STEP == CULL
// True if the depth picture shows something nearer at every pixel of the box.
bool Covered(Placement whole, float3 lowest, float3 highest)
{
    float4 rowX = asfloat(Frame.Load4(256 + 96)), rowY = asfloat(Frame.Load4(256 + 112));
    float4 rowZ = asfloat(Frame.Load4(328 * 4)), rowW = asfloat(Frame.Load4(332 * 4));
    float2 size = float2(FrameWord(336), FrameWord(337));
    float2 first = 1e30, last = -1e30;
    float nearest = 0;
    for (uint i = 0; i < 8; i++)
    {
        float4 corner = float4(whole.Origin + Turn(whole, float3(i & 1 ? highest.x : lowest.x, i & 2 ? highest.y : lowest.y, i & 4 ? highest.z : lowest.z)), 1);
        float w = dot(corner, rowW), z = dot(corner, rowZ);
        // Something at or behind the camera has no size on the screen.
        if (!(w > 1e-3) || !(z < w)) return false;
        float2 place = float2(dot(corner, rowX), dot(corner, rowY)) / w;
        first = min(first, place); last = max(last, place);
        nearest = max(nearest, z / w);
    }
    // The picture may be shifted by a part of a pixel, so one pixel more on every side has to be covered.
    float2 pixels0 = float2(first.x * .5 + .5, .5 - last.y * .5) * size - 1, pixels1 = float2(last.x * .5 + .5, .5 - first.y * .5) * size + 1;
    if (any(pixels1 < 0) || any(pixels0 >= size)) return false;
    uint2 from = uint2(clamp(pixels0, 0, size - 1)), to = uint2(clamp(pixels1, 0, size - 1));
    // The first mip has half the size of the picture.
    uint mips = FrameWord(338), mip = 0;
    while (mip + 1 < mips && any((to >> (mip + 1)) - (from >> (mip + 1)) > 1)) mip++;
    uint2 limit = max(uint2(size) >> (mip + 1), 1) - 1;
    uint2 a = min(from >> (mip + 1), limit), b = min(to >> (mip + 1), limit);
    float farthest = 1;
    for (uint y = a.y; y <= b.y; y++)
        for (uint x = a.x; x <= b.x; x++) farthest = min(farthest, Pyramid.Load(uint3(x, y, mip)));
    // Zero is the farthest depth.
    return nearest * 1.00001 < farthest;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= FrameWord(0)) return;
    uint choice = Choices.Load(slot * 4);
    if (!(choice & InMainView)) return;
    ReadMoment();
    Selection record = ReadRecord(slot);
    // The box around everything that is drawn. The one of the views follows the game and may be smaller.
    uint box = (record.Look - 1) * LookBytes + 36;
    Placement whole = PlaceObject(slot);
    float shrink = Shrink(record);
    whole.X *= shrink; whole.Y *= shrink; whole.Z *= shrink;
    bool covered = Covered(whole, asfloat(Looks.Load3(box)), asfloat(Looks.Load3(box + 12)));
    Levels.Store(slot * 8, (Levels.Load(slot * 8) & ~WasShown) | (covered ? 0 : WasShown));
    if (!covered) return;
    uint parts = PartsOf(record.Look - 1, choice >> LevelShift & 3).y, ignored;
    Totals.InterlockedAdd(CoveredParts, parts, ignored);
    if (choice & 1u << LateView)
    {
        Totals.InterlockedAdd(HiddenTotals, 1, ignored);
        Totals.InterlockedAdd(HiddenTotals + 4, parts, ignored);
    }
    Choices.Store(slot * 4, choice & ~((1u << LateView) | (1u << MotionView)));
}
#endif
