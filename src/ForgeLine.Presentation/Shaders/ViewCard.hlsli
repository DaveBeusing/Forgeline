// Turns the card of ForgeLine.Assets.ViewCard to the viewer and finds out which pictures of the sheet show the object from there.
struct ViewCard
{
    float3 Place;            // of this corner in the world
    float3 Toward;           // from the middle to the front of the pictures in the world
    float2 Local;            // place within a picture, from 0 to 1
    float2 View;             // number of the picture around the object and above the ground, with fractions
    float2 Count, Picture;   // pictures of the object, and the size of one in the sheet
};

static const float CardLowest = 10 * 3.14159265 / 180, CardHighest = 85 * 3.14159265 / 180;

ViewCard TurnCard(float3 position, float3 normal, float4 tangent, float3x3 basis, float3 origin, float3 viewer, bool parallelLight)
{
    float half = tangent.w - 1;
    float2 corner = tangent.xy;
    float3 middle = position - float3(corner * half, 0);

    // Direction to the viewer in the space of the object. It stays exact if the object is stretched.
    float3 direction = parallelLight ? viewer : viewer - (mul(middle, basis) + origin);
    float3 a = cross(basis[1], basis[2]), b = cross(basis[2], basis[0]), c = cross(basis[0], basis[1]);
    direction = float3(dot(direction, a), dot(direction, b), dot(direction, c)) * (dot(basis[0], a) < 0 ? -1 : 1);
    direction /= max(length(direction), 1e-20);
    if (dot(direction.xz, direction.xz) < 1e-8) direction = normalize(float3(0, direction.y, 1e-3));

    float3 right = normalize(float3(direction.z, 0, -direction.x)), up = cross(direction, right);
    ViewCard result;
    result.Place = mul(middle + (right * corner.x + up * corner.y) * half, basis) + origin;
    result.Toward = mul(direction * half, basis);
    result.Local = float2(corner.x, -corner.y) * .5 + .5;
    result.Count = normal.xy;
    result.Picture = float2(normal.z, tangent.z);
    float around = atan2(direction.x, direction.z) / (2 * 3.14159265);
    result.View = float2((around - floor(around)) * result.Count.x,
        clamp((asin(clamp(direction.y, -1, 1)) - CardLowest) / (CardHighest - CardLowest), 0, 1) * (result.Count.y - 1));
    return result;
}

// The nearest picture. Around the middle between two of them, both share the pixels.
float2 PickView(float2 view, float2 count, float2 threshold)
{
    float2 whole = floor(view);
    float2 pick = whole + select(saturate((view - whole - .5) * 8 + .5) > threshold, 1.0, 0.0);
    return float2(pick.x >= count.x ? pick.x - count.x : pick.x, min(pick.y, count.y - 1));
}

// The line of sight through a place of the card, in the space of a picture that was taken from a slightly different direction.
struct PictureRay
{
    float3 Start, Along; // right, up and towards the front of the picture. The object fills -1 to 1.
};

PictureRay RayInPicture(float2 local, float2 view, float2 count, float2 pick)
{
    float turn = (view.x - pick.x) * 2 * 3.14159265 / count.x, step = (CardHighest - CardLowest) / max(count.y - 1, 1);
    float sinTurn, cosTurn, sinHere, cosHere, sinThere, cosThere;
    sincos(turn, sinTurn, cosTurn);
    sincos(CardLowest + view.y * step, sinHere, cosHere);
    sincos(CardLowest + pick.y * step, sinThere, cosThere);
    float2 place = float2(local.x * 2 - 1, 1 - local.y * 2);
    float3 start = float3(cosTurn, 0, -sinTurn) * place.x + float3(-sinTurn * sinHere, cosHere, -cosTurn * sinHere) * place.y;
    float3 along = float3(sinTurn * cosHere, sinHere, cosTurn * cosHere);
    PictureRay ray;
    ray.Start = float3(start.x, start.y * cosThere - start.z * sinThere, start.y * sinThere + start.z * cosThere);
    ray.Along = float3(along.x, along.y * cosThere - along.z * sinThere, along.y * sinThere + along.z * cosThere);
    return ray;
}

// How far before the middle of the object the line of sight meets a surface that lies this far before the middle of the picture.
float MeetSurface(PictureRay ray, float front) { return (front - ray.Start.z) / max(ray.Along.z, .5); }

float2 PlaceInPicture(PictureRay ray, float distance)
{
    float2 place = ray.Start.xy + ray.Along.xy * distance;
    return clamp(float2(place.x, -place.y) * .5 + .5, .004, .996);
}

// Edges are half a pixel wide. Where a picture is smaller than its texture, the pixels around an outline follow the alpha.
float CardCoverage(float alpha, float texelsPerPixel) { return saturate((alpha - .5) / clamp(texelsPerPixel * .5, .05, .5) + .5); }
