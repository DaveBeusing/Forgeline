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


def derive(source, recipe, state, lo, hi):
    if state not in STATES:
        raise ValueError(f'Unknown settlement damage state: {state}')
    target = models.Mesh(recipe['seed'])
    positions, normals, uvs = (np.asarray(value) for value in (source.positions, source.normals, source.uvs))
    tall = hi[1] - lo[1] >= 18
    core_origin = np.array(((lo[0] + hi[0]) / 2, lo[1], (lo[2] + hi[2]) / 2))
    for triangle, source_part in zip(np.asarray(source.indices).reshape(-1, 3), source.parts):
        points, normal, uv = positions[triangle], normals[triangle], uvs[triangle]
        centre = points.mean(0)
        part = part_of(source_part, normal.mean(0), centre, recipe)
        key = bay_key(centre, recipe['seed'], part)
        # Foundation remains grounded, rather than becoming an airborne wall fragment.
        foundation = points[:, 1].max() < 0
        if state == 'rubble':
            if foundation:
                add_triangle(target, points, uv, normal, part)
                continue
            dropped, dropped_normals = fallen(points, normal, lo, hi, key)
            add_triangle(target, dropped, uv, dropped_normals, part, inside=True)
            if tall and part != 2 and key % 10 < 7:
                add_triangle(target, core_origin + (points - core_origin) * .4, uv, normal, part, inside=True)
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
                clipped = []
                if not polygon:
                    break
                before = polygon[-1]
                before_inside = (before[0][axis] - edge) * sign >= -1e-8
                for current in polygon:
                    inside = (current[0][axis] - edge) * sign >= -1e-8
                    if inside != before_inside:
                        share = (edge - before[0][axis]) / (current[0][axis] - before[0][axis])
                        clipped.append(tuple(a + (b - a) * share for a, b in zip(before, current)))
                    if inside:
                        clipped.append(current)
                    before, before_inside = current, inside
                polygon = clipped
            if len(polygon) >= 3:
                points, texture, normal = (np.asarray(values) for values in zip(*polygon))
                normal /= np.linalg.norm(normal, axis=1, keepdims=True)
                add_triangle(result[section], points, texture, normal, part)
    if any(not mesh.indices for mesh in result):
        raise ValueError(f'Large {recipe["form"]} has an empty collapse section.')
    return result
