// The clouds of a match. One map, which repeats, drives their shadows, the light in the haze and the clouds themselves.
// The C# side is GraphicsCloudFrame.
static const float CloudHeight = 600;   // meters
// 32 x 32 heights of one byte. Every value is equally common, so a limit of .7 leaves clouds on about a third of the sky.
static const uint CloudCells = 32;
static const uint4 CloudMap[64] =
{
    uint4(0x7AABC3BF, 0xF5E6C07D, 0x5F9FD4EE, 0x1D2A3641), uint4(0x602E1817, 0xE3E5D9B2, 0xAFAEBDD5, 0xA6939EAD),
    uint4(0x53567184, 0xFAF3D18A, 0x62A2D5EF, 0x191F2D3F), uint4(0x54331C17, 0xC6CABA8B, 0x685B73AB, 0x8D939686),
    uint4(0x4A353B58, 0xEDEDD99E, 0x5782BADC, 0x1E27323F), uint4(0x3E32221D, 0x85755D4B, 0x38375175, 0x7883724F),
    uint4(0x6C444968, 0xB6CECEB1, 0x43475880, 0x202F3940), uint4(0x34291B19, 0x5F3B2E31, 0x223C6779, 0x7F734829),
    uint4(0xA083869B, 0x2F6FACB5, 0x321C1112, 0x19344240), uint4(0x4128110D, 0x6F3D3640, 0x1E57A0A6, 0x9A6A3014),
    uint4(0xAEA4A5AD, 0x062A72A9, 0x1C0A0301, 0x1738463A), uint4(0x743A0F0A, 0x8A595F7C, 0x206CB9BC, 0xA2642710),
    uint4(0x998B858F, 0x07235E90, 0x10040202, 0x28494E32), uint4(0xA65E1F13, 0x836177A8, 0x2263AFB3, 0x8E643015),
    uint4(0x8B71636B, 0x24477491, 0x0B04050E, 0x516E5A28), uint4(0xA87E4439, 0x6442538D, 0x244D8D97, 0x7B734626),
    uint4(0xB4A18784, 0x658AA7B4, 0x0D0B183D, 0x7E8F692C), uint4(0x808A7067, 0x56272249, 0x2B437C8E, 0x9B9F753E),
    uint4(0xE0DDD2C7, 0xA5B3C3D6, 0x2125477F, 0x88937640), uint4(0x6890877A, 0x6920102B, 0x334590AA, 0xC8C3A452),
    uint4(0xF8FBF3E5, 0xC0C2D2E7, 0x54669ABA, 0x6E7E7C63), uint4(0x81A89170, 0x89331838, 0x354FA3BD, 0xDDD2B159),
    uint4(0xFDFEF5E2, 0xD6D3DEF2, 0x87ACC8D7, 0x576E7D7E), uint4(0xBCC19C62, 0x93453D77, 0x3753A2BB, 0xD7C9A555),
    uint4(0xFAF2DCBE, 0xE4E4EBF7, 0x8EB9D8E2, 0x5E74807D), uint4(0xD5CB9C62, 0x7F5971B9, 0x436198A9, 0xAEA58958),
    uint4(0xF0D89E5C, 0xECF0F5F8, 0x6BA3D0E3, 0x7B948567), uint4(0xD1BC8167, 0x786C99C7, 0x6D829F9C, 0x556A766F),
    uint4(0xE4BC5A2E, 0xE0EBF4F4, 0x4572B6D3, 0x9BAB8350), uint4(0xB77F5666, 0x9695B2C2, 0xA1B1B7AD, 0x314F7791),
    uint4(0xD8A84925, 0xB8CCDFE3, 0x3F5C88A6, 0xA3AA7944), uint4(0x92504166, 0xBFC0C6BE, 0xB9C1C5C2, 0x2A4D80A9),
    uint4(0xBD8D4325, 0x5171AAC1, 0x4E5D6152, 0x9D956A4C), uint4(0x965C5477, 0xD7DBDAC6, 0xBBBFC4CD, 0x274681AE),
    uint4(0x8468391A, 0x16234875, 0x615A3C1D, 0x95785D57), uint4(0xB899929B, 0xDFE6E2D4, 0xAFADB5CA, 0x193773A7),
    uint4(0x524E3112, 0x040C1D3B, 0x59381406, 0x946F6062), uint4(0xCAC1BFB3, 0xE1EEE8DA, 0xA18F9DC5, 0x0D205F9C),
    uint4(0x3A4C3914, 0x02070F1F, 0x3B0E0100, 0xA4827665), uint4(0xCECECDC0, 0xE7F3EADB, 0x967D91C7, 0x09154E90),
    uint4(0x305A5B2D, 0x01050A11, 0x26030000, 0xC2B6A772), uint4(0xD5D6D8D0, 0xEFF7EFDE, 0x927C98CF, 0x0F154588),
    uint4(0x23668254, 0x03070508, 0x24010000, 0xE1DBC88C), uint4(0xE3E6EAE8, 0xF2FCF6EA, 0x9286A2D4, 0x24214A84),
    uint4(0x1A5D8C6D, 0x09090405, 0x35070203, 0xF7ECD79D), uint4(0xF9FBFDFC, 0xEEFBFCF9, 0x9894ACD2, 0x3D365587),
    uint4(0x17426963, 0x0C0A0608, 0x3E160C0B, 0xF9E9CB8C), uint4(0xFEFEFFFE, 0xE7F6FDFD, 0x9FA7B8D1, 0x4A46648C),
    uint4(0x1A293A48, 0x080C0D13, 0x3723120B, 0xDDC48F55), uint4(0xF6EFEAE5, 0xE5F1F8FA, 0xAABAC9DA, 0x55657B95),
    uint4(0x21151C3C, 0x060E2630, 0x2D2C1608, 0x7A583629), uint4(0xD3B08E86, 0xECF0F1E8, 0xB5CCDEE7, 0x7097A0A4),
    uint4(0x280E1342, 0x102A504F, 0x343F2C12, 0x261E161B), uint4(0x8935181B, 0xF4F0E6D0, 0xC3DCEEF5, 0x9ABEBEB7),
    uint4(0x2F111B5B, 0x4B6C896A, 0x4B6D654D, 0x21251E2B), uint4(0x5113090F, 0xF6ECDDB8, 0xD3E9F8FB, 0xB4CCC9C4),
    uint4(0x3C2B4185, 0xB2B5AB74, 0x6D9DB0B0, 0x4D534447), uint4(0x481A142D, 0xF1E1CFA3, 0xDFF2FCFA, 0xBBC7C5CD),
    uint4(0x5E6E99B4, 0xD6CAAF78, 0x76AAC6D4, 0x7B816B60), uint4(0x502E3152, 0xEBDCC598, 0xE2F4F9F7, 0xB7B2B6CB),
    uint4(0x88BBD0CD, 0xE0CFA979, 0x6B9EC9DE, 0x7079695B), uint4(0x5634334C, 0xEBE0CCA0, 0xDFEDF3F1, 0xB394A1C4),
    uint4(0x97C8DBD1, 0xE9D9AC7A, 0x6097CBE4, 0x3E4A4B4C), uint4(0x5C2F1F2C, 0xEDE9D9B0, 0xCFDAE1E8, 0xB18B9ABD)
};
float CloudCell(uint2 cell) {
    uint place = (cell.y & 31) * CloudCells + (cell.x & 31);
    return (CloudMap[place >> 4][(place >> 2) & 3] >> ((place & 3) * 8) & 255) / 255.0;
}
float CloudValue(float2 place) {
    place = frac(place) * CloudCells;
    uint2 cell = (uint2)place;
    float2 part = place - cell; part = part * part * (3 - 2 * part);
    return lerp(lerp(CloudCell(cell), CloudCell(cell + uint2(1, 0)), part.x),
        lerp(CloudCell(cell + uint2(0, 1)), CloudCell(cell + uint2(1, 1)), part.x), part.y);
}
// Zero in the open sky, one in the middle of a cloud. The frame holds how far the wind has moved the map, the strength
// of the shadows and one over the size of the map. The finer part moves a third faster, so the clouds slowly change.
float CloudCover(float2 place, float4 frame) {
    place *= frame.w;
    return smoothstep(.44, .9, CloudValue(place - frame.xy) * .8 + CloudValue(place * 3 - frame.xy * 4) * .2);
}
// Share of the sun that reaches a place on the ground.
float CloudSun(float3 position, float3 toSun, float4 frame) {
    if (frame.z <= 0) return 1;
    // A low sun would throw the shadow of a cloud far away and stretch it.
    float2 along = toSun.xz / max(toSun.y, .35);
    return 1 - frame.z * CloudCover(position.xz + along * max(0, CloudHeight - position.y), frame);
}
