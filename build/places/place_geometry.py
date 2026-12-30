"""Projection, clipping and simplification for real places. Standard library only, so every machine gets the same result."""
import math

CHUNK = 256


class Frame:
    """Local meters of a place: x to the right, z down, (0, 0) at the upper left corner of the map.

    Without rotation, up is grid north of the UTM zone. A rotation turns the map clockwise.
    """

    def __init__(self, description):
        self.latitude, self.longitude = description["center"]
        self.edge, self.margin = description["edgeMeters"], description["marginMeters"]
        if self.edge % CHUNK or self.margin % CHUNK or self.edge <= 0 or self.margin < 0:
            raise ValueError("Edge and margin must be whole 256 m chunks.")
        self.zone = int((self.longitude + 180) // 6) + 1
        angle = math.radians(description.get("rotationDegrees", 0))
        self.cos, self.sin = math.cos(angle), math.sin(angle)
        self.east, self.north = to_utm(self.latitude, self.longitude, self.zone)

    def local(self, longitude, latitude):
        east, north = to_utm(latitude, longitude, self.zone)
        east, north = east - self.east, north - self.north
        return east * self.cos - north * self.sin + self.edge / 2, -(east * self.sin + north * self.cos) + self.edge / 2

    def geographic(self, x, z):
        x, up = x - self.edge / 2, self.edge / 2 - z
        return to_geographic(self.east + x * self.cos + up * self.sin, self.north - x * self.sin + up * self.cos, self.zone)

    def outer(self):
        return -self.margin, -self.margin, self.edge + self.margin, self.edge + self.margin

    def geographic_bounds(self):
        low, _, high, _ = self.outer()
        edge = [low + (high - low) * i / 16 for i in range(17)]
        points = [self.geographic(*p) for v in edge for p in ((v, low), (v, high), (low, v), (high, v))]
        return min(p[1] for p in points), min(p[0] for p in points), max(p[1] for p in points), max(p[0] for p in points)


# WGS84 transverse Mercator after Krueger, series to the third order: exact to about a millimeter.
_A, _F, _K0 = 6378137.0, 1 / 298.257223563, 0.9996
_N = _F / (2 - _F)
_R = _A / (1 + _N) * (1 + _N ** 2 / 4 + _N ** 4 / 64)
_ALPHA = (_N / 2 - 2 * _N ** 2 / 3 + 5 * _N ** 3 / 16, 13 * _N ** 2 / 48 - 3 * _N ** 3 / 5, 61 * _N ** 3 / 240)
_BETA = (_N / 2 - 2 * _N ** 2 / 3 + 37 * _N ** 3 / 96, _N ** 2 / 48 + _N ** 3 / 15, 17 * _N ** 3 / 480)
_DELTA = (2 * _N - 2 * _N ** 2 / 3 - 2 * _N ** 3, 7 * _N ** 2 / 3 - 8 * _N ** 3 / 5, 56 * _N ** 3 / 15)
_E = 2 * math.sqrt(_N) / (1 + _N)


def to_utm(latitude, longitude, zone):
    """East and north in meters. South of the equator north is negative, without the usual offset."""
    phi, lam = math.radians(latitude), math.radians(longitude - (zone * 6 - 183))
    t = math.sinh(math.atanh(math.sin(phi)) - _E * math.atanh(_E * math.sin(phi)))
    xi, eta = math.atan2(t, math.cos(lam)), math.atanh(math.sin(lam) / math.hypot(1, t))
    north = xi + sum(a * math.sin(2 * j * xi) * math.cosh(2 * j * eta) for j, a in enumerate(_ALPHA, 1))
    east = eta + sum(a * math.cos(2 * j * xi) * math.sinh(2 * j * eta) for j, a in enumerate(_ALPHA, 1))
    return 500000 + _K0 * _R * east, _K0 * _R * north


def to_geographic(east, north, zone):
    xi, eta = north / (_K0 * _R), (east - 500000) / (_K0 * _R)
    x = xi - sum(b * math.sin(2 * j * xi) * math.cosh(2 * j * eta) for j, b in enumerate(_BETA, 1))
    y = eta - sum(b * math.cos(2 * j * xi) * math.sinh(2 * j * eta) for j, b in enumerate(_BETA, 1))
    chi = math.asin(math.sin(x) / math.cosh(y))
    phi = chi + sum(d * math.sin(2 * j * chi) for j, d in enumerate(_DELTA, 1))
    return math.degrees(phi), zone * 6 - 183 + math.degrees(math.atan2(math.sinh(y), math.cos(x)))


def area(ring):
    """Twice-signed area halved; the ring is open."""
    return sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(ring, ring[1:] + ring[:1])) / 2


def clip_ring(ring, box):
    """Sutherland-Hodgman against a rectangle. Parts that fall apart stay joined along the edge."""
    low_x, low_z, high_x, high_z = box
    for axis, limit, sign in ((0, low_x, 1), (0, high_x, -1), (1, low_z, 1), (1, high_z, -1)):
        result = []
        for a, b in zip(ring[-1:] + ring[:-1], ring):
            inside_a, inside_b = (a[axis] - limit) * sign >= 0, (b[axis] - limit) * sign >= 0
            if inside_a != inside_b:
                t = (limit - a[axis]) / (b[axis] - a[axis])
                cut = [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t]
                cut[axis] = limit
                result.append(tuple(cut))
            if inside_b:
                result.append(b)
        ring = result
        if not ring:
            break
    return ring


def clip_line(line, box):
    """Returns the pieces of an open line inside a rectangle."""
    pieces, current = [], []
    for a, b in zip(line, line[1:]):
        start, end = 0.0, 1.0
        for axis in (0, 1):
            delta = b[axis] - a[axis]
            for limit, sign in ((box[axis], 1), (box[axis + 2], -1)):
                distance = (a[axis] - limit) * sign
                if delta == 0:
                    if distance < 0:
                        end = -1.0
                elif delta * sign > 0:
                    start = max(start, -distance / (delta * sign))
                else:
                    end = min(end, distance / (-delta * sign))
        if start > end:
            if current:
                pieces.append(current)
            current = []
            continue
        first = a if start == 0 else (a[0] + (b[0] - a[0]) * start, a[1] + (b[1] - a[1]) * start)
        last = b if end == 1 else (a[0] + (b[0] - a[0]) * end, a[1] + (b[1] - a[1]) * end)
        if start > 0 and current:
            pieces.append(current)
            current = []
        current = current or [first]
        current.append(last)
        if end < 1:
            pieces.append(current)
            current = []
    if current:
        pieces.append(current)
    return [piece for piece in pieces if any(p != piece[0] for p in piece)]


def simplify_line(points, tolerance):
    """Douglas-Peucker. The first and last point stay."""
    keep, stack = {0, len(points) - 1}, [(0, len(points) - 1)]
    while stack:
        first, last = stack.pop()
        (ax, az), (bx, bz) = points[first], points[last]
        dx, dz = bx - ax, bz - az
        length = dx * dx + dz * dz
        worst, index = tolerance, None
        for i in range(first + 1, last):
            x, z = points[i][0] - ax, points[i][1] - az
            t = min(1, max(0, (x * dx + z * dz) / length)) if length else 0
            distance = math.hypot(x - t * dx, z - t * dz)
            if distance > worst:
                worst, index = distance, i
        if index is not None:
            keep.add(index)
            stack += [(first, index), (index, last)]
    return [points[i] for i in sorted(keep)]


def simplify_ring(ring, tolerance):
    """Splits an open ring at its two far corners, so the start point does not matter."""
    if len(ring) < 4:
        return ring
    start = min(range(len(ring)), key=lambda i: ring[i])
    ring = ring[start:] + ring[:start]
    far = max(range(len(ring)), key=lambda i: (math.dist(ring[0], ring[i]), ring[i]))
    return simplify_line(ring[:far + 1], tolerance)[:-1] + simplify_line(ring[far:] + ring[:1], tolerance)[:-1]


def read_wkb(data):
    """Returns (kind, coordinates) with kind point, line or polygon; collections become lists of parts."""
    import struct
    offset = 0

    def take(form):
        nonlocal offset
        values = struct.unpack_from(form, data, offset)
        offset += struct.calcsize(form)
        return values

    def shape():
        order = "<" if take("B")[0] else ">"
        kind = take(order + "I")[0]
        points = lambda count: list(zip(*[iter(take(f"{order}{2 * count}d"))] * 2))
        if kind == 1:
            return [("point", points(1)[0])]
        if kind == 2:
            return [("line", points(take(order + "I")[0]))]
        if kind == 3:
            return [("polygon", [points(take(order + "I")[0]) for _ in range(take(order + "I")[0])])]
        if kind in (4, 5, 6, 7):
            return [part for _ in range(take(order + "I")[0]) for part in shape()]
        raise ValueError(f"Unsupported geometry type {kind}.")

    return shape()
