"""Derive settlement damage from authored surfaces, without changing the intact authoring path.

Every decision uses a recipe seed and a spatial bay, never Python's process-dependent hash or triangle order.
The caller pins the original bounds after derivation because runtime mesh normalization must keep the original pivot.
"""
import math
import zlib
import numpy as np
import models

STATES = ('damaged', 'ruined', 'rubble')
UNTAGGED_FORMS = ('silo', 'water_tower', 'smokestack', 'tank')
# How much of a wall still stands, from and to, as a share of its height. Every wall breaks from the top, so nothing floats.
STANDING = {'ruined': (.12, .8), 'rubble': (.04, .3)}
# This house is a ruin from the start, so each further state has to take away more.
STANDING_SHELL = {'damaged': (.3, .8), 'ruined': (.08, .35)}
# A tower breaks at about one height all around. Damage opens only the top of one side, and a thin chimney loses all of its top.
STANDING_TOWER = {'damaged': (.68, .74), 'ruined': (.38, .48), 'rubble': (.1, .18)}
TOWER, CHIMNEY = 3, 5
# An open steel frame carries the platforms of these forms, so they go when it breaks.
OPEN_FRAME = ('blast_furnace', 'gas_holder')


def bay_key(point, seed, part):
    # Shared across the three detail levels, including triangles split differently near windows.
    x, y, z = np.floor(np.asarray(point) / models.BAY).astype(int)
    return zlib.crc32(f'{seed}:{part}:{x}:{y}:{z}'.encode('ascii'))


def part_of(source_part, normal, centre, recipe):
    """The four older industrial generators do not label their upper surfaces. Classify only derived output."""
    if recipe['form'] not in UNTAGGED_FORMS or source_part != 0:
        return source_part
    if abs(normal[1]) > .65:
        return 2 if centre[1] > .1 else 1
    return 0


def clip(polygon, side):
    """The part of a polygon of (point, uv, normal) corners where side(point) is not negative."""
    result = []
    if not polygon:
        return result
    before = polygon[-1]
    before_side = side(before[0])
    for current in polygon:
        current_side = side(current[0])
        if (current_side >= -1e-8) != (before_side >= -1e-8):
            share = before_side / (before_side - current_side)
            result.append(tuple(a + (b - a) * share for a, b in zip(before, current)))
        if current_side >= -1e-8:
            result.append(current)
        before, before_side = current, current_side
    return result


class Standing:
    """What is left of the walls. Each bay of the ground has a slanted break of its own."""

    def __init__(self, source, recipe, state, lo, hi):
        height, width = hi[1] - lo[1], max((hi - lo)[[0, 2]])
        self.tower = height >= TOWER * width
        ranges = STANDING_TOWER if self.tower else STANDING_SHELL if recipe['form'] == 'shell' else STANDING
        self.range, self.seed, self.tops = ranges.get(state), recipe['seed'], {}
        self.side = None
        if self.tower:
            self.middle, self.top = (lo + hi) / 2, hi[1]
            self.side = zlib.crc32(f'{self.seed}:side'.encode('ascii')) % 4 if state == 'damaged' else None
            self.chimney = height >= CHIMNEY * width
        elif self.range:
            positions = np.asarray(source.positions)
            for triangle, part in zip(np.asarray(source.indices).reshape(-1, 3), source.parts):
                if part == 0:
                    bay = self.bay(positions[triangle].mean(0))
                    self.tops[bay] = max(self.tops.get(bay, 0), positions[triangle][:, 1].max())

    @staticmethod
    def bay(centre):
        return tuple(np.floor(centre[[0, 2]] / models.BAY).astype(int))

    def breaks(self, centre):
        """The height of the break over a point, or nothing if the wall stands in full."""
        bay = self.bay(centre)
        key = zlib.crc32(f'{self.seed}:standing:{bay[0]}:{bay[1]}'.encode('ascii'))
        low, high = self.range
        share = low + (high - low) * ((key & 1023) / 1023)
        top = self.top if self.tower else self.tops.get(bay, 0)
        if self.side is not None:
            away = (centre - self.middle)[0 if self.side < 2 else 2] * (1 if self.side % 2 else -1)
            if away < 0:
                if not self.chimney:
                    return None
                share += .14
        slopes = ((key >> 10 & 255) / 255 - .5, (key >> 18 & 255) / 255 - .5)
        corner = (np.asarray(bay) + .5) * models.BAY
        return lambda point: top * share + (point[0] - corner[0]) * slopes[0] + (point[2] - corner[1]) * slopes[1]

    def keep(self, points, uvs, normals):
        broken = self.breaks(points.mean(0))
        polygon = list(zip(points, uvs, normals))
        if broken is None:
            return polygon
        return clip(polygon, lambda point: broken(point) - point[1])


def broken_floor(target, points, uvs, normals, part, seed, lo, hi):
    """An upper floor of a ruin. Each bay has its own height up to which floors are left, so the floors end in steps."""
    first, last = (np.floor(edge / models.BAY).astype(int) for edge in (points[:, [0, 2]].min(0), points[:, [0, 2]].max(0)))
    low, high = STANDING['ruined']
    for x in range(first[0], last[0] + 1):
        for z in range(first[1], last[1] + 1):
            polygon = list(zip(points, uvs, normals))
            for side in (lambda p: p[0] - x * models.BAY, lambda p: (x + 1) * models.BAY - p[0],
                         lambda p: p[2] - z * models.BAY, lambda p: (z + 1) * models.BAY - p[2]):
                polygon = clip(polygon, side)
            if not polygon:
                continue
            centre = np.mean([corner[0] for corner in polygon], axis=0)
            # The edge of a floor belongs to the bay behind it, not to the one that begins there.
            bay = tuple(np.floor(np.clip(centre, lo + 1.5, hi - 1.5)[[0, 2]] / (2 * models.BAY)).astype(int))
            key = zlib.crc32(f'{seed}:floor:{bay[0]}:{bay[1]}'.encode('ascii'))
            if centre[1] > hi[1] * (low + (high - low) * ((key & 1023) / 1023)):
                continue
            add_polygon(target, polygon, part)


def add_triangle(target, points, uvs, normals, part, inside=False):
    target.part = models.PARTS[part]
    target.polygon(points, uvs, normals)
    if inside:
        # A hole must expose a real inner face when viewed from the opposite street.
        target.polygon(points[::-1], uvs[::-1], -normals[::-1])


def fallen(points, normals, lo, hi, key):
    """A bounded slab, wall panel or roof panel deposited inside the original footprint."""
    angle = ((key >> 16 & 255) / 255 - .5) * .35
    c, s = math.cos(angle), math.sin(angle)
    width, depth = (hi - lo)[[0, 2]]
    across, along = abs(c) * width + abs(s) * depth, abs(s) * width + abs(c) * depth
    share = min(.68, width / across, depth / along) * .98
    matrix = np.array(((c * share, 0, s * share), (0, .055, 0), (-s * share, 0, c * share)))
    centre = (lo + hi) / 2
    centre[1] = 0
    origin = np.array((centre[0], 0, centre[2]))
    result = (points - origin) @ matrix.T + origin
    result[:, 1] += .08 + (key >> 8 & 15) * .025
    transformed_normals = normals @ np.linalg.inv(matrix)
    transformed_normals /= np.linalg.norm(transformed_normals, axis=1, keepdims=True)
    return result, transformed_normals


def add_standing(target, standing, points, uvs, normals, part):
    add_polygon(target, standing.keep(points, uvs, normals), part)


def add_polygon(target, polygon, part):
    if len(polygon) < 3:
        return
    points, uvs, normals = (np.asarray(values) for values in zip(*polygon))
    normals = normals / np.linalg.norm(normals, axis=1, keepdims=True)
    for last in range(2, len(points)):
        corners = [0, last - 1, last]
        (across, down), (right, below) = uvs[corners[1:]] - uvs[0]
        # A sliver has no direction for its normal map, and nobody would see it.
        if abs(across * below - down * right) > 1e-7 and np.linalg.norm(
                np.cross(points[last - 1] - points[0], points[last] - points[0])) > 1e-4:
            add_triangle(target, points[corners], uvs[corners], normals[corners], part, inside=True)


def derive(source, recipe, state, lo, hi):
    if state not in STATES:
        raise ValueError(f'Unknown settlement damage state: {state}')
    target = models.Mesh(recipe['seed'])
    positions, normals, uvs = (np.asarray(value) for value in (source.positions, source.normals, source.uvs))
    tall = hi[1] - lo[1] >= 18
    standing = Standing(source, recipe, state, lo, hi)
    for triangle, source_part in zip(np.asarray(source.indices).reshape(-1, 3), source.parts):
        points, normal, uv = positions[triangle], normals[triangle], uvs[triangle]
        centre = points.mean(0)
        part = part_of(source_part, normal.mean(0), centre, recipe)
        key = bay_key(centre, recipe['seed'], part)
        # Foundation remains grounded, rather than becoming an airborne wall fragment.
        foundation = points[:, 1].max() < 0
        floor = part == 1 and not (recipe['form'] in OPEN_FRAME and centre[1] > 1)
        if state == 'rubble':
            if foundation:
                add_triangle(target, points, uv, normal, part)
                continue
            dropped, dropped_normals = fallen(points, normal, lo, hi, key)
            add_triangle(target, dropped, uv, dropped_normals, part, inside=True)
            # Large blocks and towers leave stumps of their walls.
            if standing.tower or tall and part in (0, 3):
                add_standing(target, standing, points, uv, normal, part)
            continue
        # A broken wall. Without one below it, nothing of the roof is left up there either.
        if standing.tower or standing.range and not floor:
            if foundation:
                add_triangle(target, points, uv, normal, part)
            elif standing.tower or part != 2:
                add_standing(target, standing, points, uv, normal, part)
            if not foundation and part in (0, 2) and key % 4 == 0 and (not standing.tower or state == 'ruined'):
                dropped, dropped_normals = fallen(points, normal, lo, hi, key)
                add_triangle(target, dropped, uv, dropped_normals, part, inside=True)
            continue
        if state == 'ruined' and floor and not foundation and centre[1] > 1:
            broken_floor(target, points, uv, normal, part, recipe['seed'], lo, hi)
            continue
        chance = (.18, .04, .40, .20) if state == 'damaged' else (.70, .20, .92, .75)
        removed = not foundation and key % 1000 < int(chance[part] * 1000)
        # Upper floors break open as well; lower floors remain visible through the missing frontage.
        if state == 'ruined' and part == 1 and centre[1] > hi[1] * .7:
            removed = True
        if not removed:
            add_triangle(target, points, uv, normal, part, inside=part in (0, 2))
        elif part in (0, 2) and key % 4 == 0:
            dropped, dropped_normals = fallen(points, normal, lo, hi, key)
            add_triangle(target, dropped, uv, dropped_normals, part, inside=True)
    if not target.indices:
        raise ValueError(f'Damage removed every surface of {recipe["form"]}.')
    return target


def collapse_sections(source, recipe, lo, hi):
    """Four bounded structural sections for a large block. Small buildings reuse their whole ruined model."""
    if max((hi - lo)[[0, 2]]) < 20 and hi[1] - lo[1] < 18:
        return []
    ruined = derive(source, recipe, 'ruined', lo, hi)
    axis = 0 if hi[0] - lo[0] >= hi[2] - lo[2] else 2
    result = [models.Mesh(recipe['seed']) for _ in range(4)]
    positions, normals, uvs = (np.asarray(value) for value in (ruined.positions, ruined.normals, ruined.uvs))
    for triangle, part in zip(np.asarray(ruined.indices).reshape(-1, 3), ruined.parts):
        for section in range(4):
            low = lo[axis] + (hi[axis] - lo[axis]) * section / 4
            high = lo[axis] + (hi[axis] - lo[axis]) * (section + 1) / 4
            polygon = [(positions[index], uvs[index], normals[index]) for index in triangle]
            for edge, sign in ((low, 1), (high, -1)):
                polygon = clip(polygon, lambda point: (point[axis] - edge) * sign)
            if len(polygon) >= 3:
                points, texture, normal = (np.asarray(values) for values in zip(*polygon))
                normal /= np.linalg.norm(normal, axis=1, keepdims=True)
                add_triangle(result[section], points, texture, normal, part)
    if any(not mesh.indices for mesh in result):
        raise ValueError(f'Large {recipe["form"]} has an empty collapse section.')
    return result
