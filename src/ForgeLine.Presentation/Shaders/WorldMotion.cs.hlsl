// Puts together where the moving parts are and where the last picture has shown them.
cbuffer Constants : register(b0)
{
    uint RowCount;
};

ByteAddressBuffer List : register(t0);
ByteAddressBuffer Places : register(t1);
ByteAddressBuffer EarlierPlaces : register(t2);
RWByteAddressBuffer Rows : register(u0);

void Write(uint target, ByteAddressBuffer places, uint place)
{
    uint4 a = places.Load4(place), b = places.Load4(place + 16), c = places.Load4(place + 32);
    Rows.Store4(target, uint4(a.xyz, 0));
    Rows.Store4(target + 16, uint4(a.w, b.xy, 0));
    Rows.Store4(target + 32, uint4(b.zw, c.x, 0));
    Rows.Store4(target + 48, uint4(c.yzw, asuint(1.0f)));
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= RowCount) return;
    uint place = List.Load(id.x * 4) * 48;
    Write(id.x * 128, Places, place);
    Write(id.x * 128 + 64, EarlierPlaces, place);
}
