"""Simulate and draw the sheet of explosion pictures: fireballs, fuel smoke, earth fountains, dust rings, sparks and debris.

assets/source/vfx/authoring/explosions.sheet.json holds the clips with their seeds and settings. The same recipe always
gives the same pictures. Requires NumPy and Pillow. Run without arguments after a change and commit the result.
"""
import argparse
from concurrent.futures import ProcessPoolExecutor
import json
import os
from pathlib import Path
import sys

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).parent / 'explosions'))
import clouds    # noqa: E402
from gas import Gas    # noqa: E402
import picture    # noqa: E402
import pieces    # noqa: E402

VFX = Path(__file__).parents[1] / 'assets/source/vfx'


def simulate(job):
    """All frames of one clip: 6 lights, cover, glow and 2 motions, each frame as (10, size, size)."""
    clip, size = job
    rng = np.random.default_rng(clip['seed'])
    result = []
    if clip['kind'] in ('sparks', 'debris'):
        for light, cover, glow, motion in getattr(pieces, clip['kind'])(size, rng, clip['frames'], clip['base']):
            result.append(np.stack([*light, cover, glow, *motion]))
        return np.stack(result).astype(np.float32)
    gas = Gas(tuple(clip['box']))
    view = picture.View(gas, size, clip['span'], clip['elevation'], clip['base'])
    settings = {key: clip[key] for key in ('force', 'rise', 'soot_share') if key in clip}
    for soot, heat, velocity in getattr(clouds, clip['kind'])(gas, rng, clip['frames'], clip['steps'], **settings):
        light, cover, glow, motion = view.draw(soot, .5 * heat * heat, velocity, clip['thickness'])
        # The motion is measured in pictures per frame of the sheet.
        result.append(np.stack([*light, cover, glow, *(m * clip['steps'] for m in motion)]))
    return np.stack(result).astype(np.float32)


def spread(values, cover, rounds=5):
    """Continues the light beyond the edge of a cloud, so that smaller versions of the picture keep it clean."""
    weight = np.clip(cover * 8, 0, 1)
    values = values * weight
    for step in (1, 2, 4, 8, 16)[:rounds]:
        near, near_weight = (sum(np.roll(np.roll(part, x * step, -1), y * step, -2) for x in (-1, 0, 1) for y in (-1, 0, 1))
                             for part in (values, weight))
        grown = np.maximum(weight, np.clip(near_weight * 4, 0, 1))
        values = values + near / np.maximum(near_weight, 1e-4) * (grown - weight)
        weight = grown
    return values / np.maximum(weight, 1e-4)


def surroundings(used):
    """The used pixels and eight more around them. Compression reads no further, and an even rest keeps the files small."""
    for step in (1, 2, 4, 1):
        used = used | sum(np.roll(used, way, axis) for axis in (0, 1) for way in (step, -step)).astype(bool)
    return used


def compose(kit, clips):
    size, columns = kit['frameSize'], kit['columns']
    total = sum(len(frames) for frames in clips)
    if total != columns * columns:
        raise ValueError(f'The sheet holds {columns * columns} frames, the clips have {total}.')
    side = size * columns
    first, second = (np.zeros((side, side, 4), np.float32) for _ in range(2))
    motion = np.full((side, side, 2), .5, np.float32)
    index = 0
    for frames in clips:
        for frame in frames:
            row, column = divmod(index, columns)
            area = slice(row * size, (row + 1) * size), slice(column * size, (column + 1) * size)
            cover = np.clip(frame[6], 0, 1)
            light = spread(np.clip(frame[:6], 0, 1), cover)
            first[area] = np.stack([light[0], light[1], light[2], cover], -1)
            glow = np.sqrt(np.clip(frame[7] / kit['glowRange'], 0, 1))
            # Fire outshines the light from outside. Leaving that out gives all precision of a compressed block to the fire.
            second[area] = np.concatenate((light[3:6] * (1 - np.clip((glow - .3) / .4, 0, 1)), glow[None])).transpose(1, 2, 0)
            moved = spread(frame[8:10], np.maximum(cover, glow))
            motion[area] = np.clip(.5 + moved.transpose(1, 2, 0) / (2 * kit['motionRange']), 0, 1)
            index += 1
    motion = motion.reshape(side // 2, 2, side // 2, 2, 2).mean((1, 3))
    motion = np.concatenate((motion, np.zeros_like(motion[..., :1])), -1)
    return first, second, motion


def brightness(kit, clips):
    """How strongly a fireball lights its surroundings, frame by frame, against its brightest moment."""
    fires = [frames[:, 7].mean((1, 2)) for clip, frames in zip(kit['clips'], clips) if clip['kind'] == 'fireball']
    total = sum(fires)
    return total / total.max()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=VFX / 'textures', help='folder for the sheet')
    parser.add_argument('--only', help='simulate the clips of this kind alone and store them in --output for a look')
    arguments = parser.parse_args()
    kit = json.loads((VFX / 'authoring/explosions.sheet.json').read_text(encoding='utf-8'))
    clips = [kit['defaults'][clip['kind']] | clip for clip in kit['clips'] if arguments.only in (None, clip['kind'])]
    arguments.output.mkdir(parents=True, exist_ok=True)
    with ProcessPoolExecutor(max(1, (os.cpu_count() or 2) - 1)) as pool:
        frames = list(pool.map(simulate, [(clip, kit['frameSize']) for clip in clips]))
    if arguments.only:
        for clip, picture_frames in zip(clips, frames):
            np.save(arguments.output / f"{clip['name']}.npy", picture_frames)
        return
    exports = dict(columns=kit['columns'], fireBrightness=[round(float(v), 3) for v in brightness(kit, frames)])
    (VFX / 'authoring/explosions.exports.json').write_text(json.dumps(exports, indent=2) + '\n', encoding='utf-8', newline='\n')
    sheets = [np.round(sheet * 255).astype(np.uint8) for sheet in compose(kit, frames)]
    around = surroundings(np.maximum(sheets[0][..., 3], sheets[1][..., 3]) > 0)
    for pixels in sheets[:2]:
        # Compression blurs the last levels of light anyway, and the source gets a fifth smaller.
        pixels[..., :3] = np.round(pixels[..., :3] / 5) * 5
        pixels[~around, :3] = 0
    sheets[2][~(around[::2, ::2] | around[1::2, 1::2]), :2] = 128
    for name, pixels in zip(('light_a', 'light_b', 'motion'), sheets):
        Image.fromarray(pixels).save(arguments.output / f'explosion_{name}.png', optimize=True)


if __name__ == '__main__':
    main()
