// Puts single changes where they belong. Every change starts with the address of its first byte.
cbuffer Constants : register(b0)
{
    uint ChangeCount;
    uint WordCount;
};

ByteAddressBuffer Changes : register(t0);
RWByteAddressBuffer Table : register(u0);

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= ChangeCount) return;
    uint source = id.x * (WordCount + 1) * 4;
    uint target = Changes.Load(source);
    for (uint word = 0; word < WordCount; word++)
        Table.Store(target + word * 4, Changes.Load(source + 4 + word * 4));
}
