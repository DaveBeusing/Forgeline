"""Take a picture of a plant from the side and from above, and put it on a few flat cards.

A plant that is only a few pixels high is drawn with these cards.
"""
import math
import numpy as np
from atlas import CELL, GUTTER, SEASONS

SCALE = 3


def picture(mesh, atlas, right, up, towards, centre, half):
    """Colour per season and coverage of the plant. half is the half width and height of the picture."""
    side = (CELL - 2 * GUTTER) * SCALE
    positions = np.asarray(mesh.positions) - centre
    x = (positions @ right / half[0] * .5 + .5) * side
    y = (.5 - positions @ up / half[1] * .5) * side
    depth = positions @ towards
    uvs = np.asarray(mesh.uvs)
    size = atlas.normal.shape[0]
    nearest = np.full((side, side), -np.inf)
    texel = np.full((side, side, 2), -1, int)
    cover = atlas.base[SEASONS[0]][..., 3]
    for a, b, c in np.asarray(mesh.indices).reshape(-1, 3):
        px, py = x[[a, b, c]], y[[a, b, c]]
        x0, x1 = max(int(px.min()), 0), min(int(px.max()) + 1, side - 1)
        y0, y1 = max(int(py.min()), 0), min(int(py.max()) + 1, side - 1)
        area = (px[1] - px[0]) * (py[2] - py[0]) - (px[2] - px[0]) * (py[1] - py[0])
        if x1 < x0 or y1 < y0 or abs(area) < 1e-9:
            continue
        gx, gy = np.meshgrid(np.arange(x0, x1 + 1) + .5, np.arange(y0, y1 + 1) + .5)
        wb = ((gx - px[0]) * (py[2] - py[0]) - (px[2] - px[0]) * (gy - py[0])) / area
        wc = ((px[1] - px[0]) * (gy - py[0]) - (gx - px[0]) * (py[1] - py[0])) / area
        wa = 1 - wb - wc
        z = wa * depth[a] + wb * depth[b] + wc * depth[c]
        box = np.s_[y0:y1 + 1, x0:x1 + 1]
        u = np.clip((wa * uvs[a][0] + wb * uvs[b][0] + wc * uvs[c][0]) * size, 0, size - 1).astype(int)
        v = np.clip((wa * uvs[a][1] + wb * uvs[b][1] + wc * uvs[c][1]) * size, 0, size - 1).astype(int)
        seen = (wa >= 0) & (wb >= 0) & (wc >= 0) & (z > nearest[box]) & (cover[v, u] > 127)
        nearest[box][seen] = z[seen]
        texel[box][seen] = np.dstack((v, u))[seen]
    filled = texel[..., 0] >= 0
    # Leaves deep inside the crown get less light. The cards cannot shade themselves, so the picture contains it.
    shade = np.where(filled, np.clip(1.02 + .42 * np.where(filled, nearest, 0) / max(half), .55, 1.1), 0)

    def reduce(values):
        return values.reshape(side // SCALE, SCALE, side // SCALE, SCALE, -1).mean((1, 3))
    amount = reduce(filled.astype(float))[..., 0]
    colours = {}
    for season in SEASONS:
        colour = atlas.base[season][texel[..., 0], texel[..., 1], :3] * shade[..., None]
        total = reduce(np.where(filled[..., None], colour, 0))
        average = total.sum((0, 1)) / max(amount.sum(), 1e-6)
        colours[season] = pad((total + average * .02) / (amount[..., None] + .02), average)
    return colours, pad(amount[..., None], 0)[..., 0]


def pad(values, fill):
    result = np.empty((CELL, CELL, values.shape[2]))
    result[:] = fill
    result[GUTTER:-GUTTER, GUTTER:-GUTTER] = values
    return result


def add(mesh_type, detailed, atlas, first, lo, hi, widest, standing=2):
    """Store both pictures in the atlas, starting at the given cell, and return the flat plant.

    widest is the height of the lying card as a share of the plant.
    """
    centre = (lo + hi) / 2
    reach = max(hi[0] - lo[0], hi[2] - lo[2]) / 2
    tall = (hi[1] - lo[1]) / 2
    x, y, z = np.eye(3)
    colours, cover = picture(detailed, atlas, x, y, z, centre, (reach, tall))
    atlas.store(first, colours, cover)
    colours, cover = picture(detailed, atlas, x, -z, y, centre, (reach, reach))
    atlas.store(first + 1, colours, cover)
    mesh = mesh_type()
    for i in range(standing):
        angle = math.pi * i / standing
        side = np.array((math.cos(angle), 0, math.sin(angle))) * reach
        foot, top = np.array((centre[0], lo[1], centre[2])), np.array((centre[0], hi[1], centre[2]))
        points = [foot - side, foot + side, top + side, top - side]
        normals = [(-side / reach * .7 + (0, .25, 0)), (side / reach * .7 + (0, .25, 0)), (side / reach * .5 + (0, .9, 0)), (-side / reach * .5 + (0, .9, 0))]
        mesh.card(points, first, [n / np.linalg.norm(n) for n in normals])
    level = lo[1] + (hi[1] - lo[1]) * widest
    corners = [(-1, 1), (1, 1), (1, -1), (-1, -1)]
    points = [np.array((centre[0] + a * reach, level, centre[2] + b * reach)) for a, b in corners]
    normals = [np.array((a * .45, 1, b * .45)) for a, b in corners]
    mesh.card(points, first + 1, [n / np.linalg.norm(n) for n in normals])
    return mesh
