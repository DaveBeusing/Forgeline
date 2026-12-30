"""Draws the tiling detail textures of paint, metal, concrete, brick, wood, fabric and rubber.

Every texture comes from one height field, so relief, color and roughness agree. Red and green hold the slope, blue the
tone and alpha the roughness; one half always means no change. One tile covers TILE_METERS on every object.
Run without arguments to write assets/source/world/textures/surfaces, or with --check to compare.
"""
import argparse
import hashlib
import io
import json
import sys
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1] / 'assets/source/world/textures/surfaces'
SIZE = 512
TILE_METERS = 2.56


class Field:
    """Periodic building blocks with a seed of their own."""

    def __init__(self, seed):
        self.random = np.random.Generator(np.random.PCG64(seed))
        y, x = np.mgrid[0:SIZE, 0:SIZE]
        self.x, self.y = x / SIZE, y / SIZE

    def noise(self, across, down=None, sharp=2.0):
        """Smooth noise with about this many features along each side, with deviation one."""
        down = across if down is None else down
        f = np.fft.fftfreq(SIZE, 1 / SIZE)
        r = np.sqrt((f[None, :] / across) ** 2 + (f[:, None] / down) ** 2)
        spectrum = np.fft.fft2(self.random.standard_normal((SIZE, SIZE))) * np.exp(-r ** sharp)
        spectrum[0, 0] = 0
        value = np.fft.ifft2(spectrum).real
        return value / value.std()

    def clouds(self, first, octaves):
        """Large stains with ever smaller edges."""
        value = sum(self.noise(first * 2 ** i) * .6 ** i for i in range(octaves))
        return value / value.std()

    def spots(self, count, smallest, largest):
        """Round dents from zero to one, sizes in meters."""
        value = np.zeros((SIZE, SIZE))
        for _ in range(count):
            cx, cy = self.random.random(2)
            radius = smallest * (largest / smallest) ** self.random.random() ** 2 / TILE_METERS
            dx = np.abs(self.x - cx); dy = np.abs(self.y - cy)
            d = np.hypot(np.minimum(dx, 1 - dx), np.minimum(dy, 1 - dy)) / radius
            value = np.maximum(value, np.clip(1.4 - 1.4 * d, 0, 1))
        return value

    def scratches(self, count, longest, spread, width=.006):
        """Thin lines from zero to one. A spread of zero keeps them level."""
        value = np.zeros((SIZE, SIZE))
        for _ in range(count):
            cx, cy = self.random.random(2)
            turn = self.random.normal(0, spread)
            length = longest * self.random.uniform(.2, 1) / TILE_METERS
            dx = (self.x - cx + .5) % 1 - .5; dy = (self.y - cy + .5) % 1 - .5
            along = dx * np.cos(turn) + dy * np.sin(turn); beside = dy * np.cos(turn) - dx * np.sin(turn)
            bend = self.random.normal(0, .02) * np.cos(along / max(length, .01) * 3)
            line = np.clip(1.5 - np.abs(beside - bend * length) * TILE_METERS / width, 0, 1) * np.clip(2 - 4 * np.abs(along) / length, 0, 1)
            value = np.maximum(value, line * self.random.uniform(.4, 1))
        return value


def step(value, low, high):
    t = np.clip((value - low) / (high - low), 0, 1)
    return t * t * (3 - 2 * t)


# Each returns height in millimeters, tone and roughness. Tone and roughness are zero where nothing changes.
def paint(f):
    lines = f.scratches(70, .5, 1.5)
    stain, grime = f.clouds(3, 5), f.noise(5, 40)
    runs = step(f.noise(26, 1.6), .9, 2.2)
    chips = step(f.clouds(12, 4), 1.9, 2.3)
    return .12 * f.noise(60) - .9 * lines - .8 * chips, .09 * stain + .30 * lines - .22 * runs - .35 * chips + .03 * grime, .10 * stain - .22 * lines + .12 * runs - .15 * chips


def metal(f):
    lines = f.scratches(160, .8, .25, .005)
    brushed, heat, rust = f.noise(4, 170), f.clouds(3, 4), step(f.clouds(5, 5), 1.2, 2.2)
    return .10 * brushed - .8 * lines + .5 * rust * f.noise(110), .07 * brushed + .12 * heat + .28 * lines - .30 * rust, .10 * heat + .05 * brushed - .15 * lines + .35 * rust


def concrete(f):
    holes = f.spots(260, .006, .035)
    cracks = step(-np.abs(f.clouds(3, 6)), -.035, -.008) * step(f.noise(3), .3, 1)
    boards = np.exp(-((((f.y * 4) % 1) - .5) / .02) ** 2)
    stain, grain = f.clouds(2, 6), f.noise(150)
    return .7 * grain + 2.0 * f.noise(18) - 9 * holes - 7 * cracks + 1.6 * boards, .13 * stain + .05 * grain - .40 * holes - .40 * cracks + .05 * boards, .05 * stain + .08 * holes


def brick(f):
    grain, chips = f.noise(130), step(f.clouds(9, 5), 1.3, 1.8)
    lime, soot = step(f.clouds(3, 5), .7, 2), f.clouds(4, 5)
    return 1.0 * grain + 1.8 * f.noise(35) - 7 * chips, .09 * grain + .14 * soot + .22 * lime - .26 * chips, .08 * lime + .05 * grain


def wood(f):
    warp = .03 * f.noise(3)
    rings = np.sin(2 * np.pi * (f.y * 22 + 2.2 * f.noise(1.2, 5) + 8 * warp))
    fibre, crack = f.noise(3, 190), f.scratches(60, .9, .03, .008)
    knots = f.spots(9, .03, .07)
    return .7 * rings + .8 * fibre - 5 * crack + 2 * knots, .11 * rings + .09 * fibre + .08 * f.clouds(3, 4) - .42 * crack - .30 * knots, .05 * fibre + .08 * crack


def fabric(f):
    threads = SIZE // 8
    weave = np.sin(2 * np.pi * threads * f.x) * np.sin(2 * np.pi * threads * f.y)
    folds, worn = f.noise(7, 4), f.clouds(4, 4)
    return .9 * weave + 7 * folds, .06 * weave + .08 * folds + .10 * worn, .04 * worn


def rubber(f):
    grain, scuff = f.noise(120), step(f.clouds(6, 5), .6, 1.8)
    lines = f.scratches(60, .25, 1.5, .007)
    return .6 * grain - 1.2 * lines + 1.5 * f.noise(20), .05 * grain + .30 * scuff + .22 * lines, .12 * scuff - .06 * grain


SURFACES = {'paint': paint, 'metal': metal, 'concrete': concrete, 'brick': brick, 'wood': wood, 'fabric': fabric, 'rubber': rubber}


def fine_only(value):
    """Takes out most of what is larger than a third of a meter. A stain of that size would show how the texture repeats."""
    f = np.fft.fftfreq(SIZE, 1 / SIZE)
    r = np.hypot(f[None, :], f[:, None]) * .33 / TILE_METERS
    return np.fft.ifft2(np.fft.fft2(value) * (1 - .8 * np.exp(-r ** 4))).real


def draw(name):
    seed = int.from_bytes(hashlib.sha256(name.encode()).digest()[:8], 'little')
    height, tone, rough = SURFACES[name](Field(seed))
    tone, rough = fine_only(tone), fine_only(rough)
    texel = TILE_METERS * 1000 / SIZE
    across = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) / (2 * texel)
    down = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) / (2 * texel)
    # Neither tone nor roughness may shift the mean of a surface, or it would change with the distance.
    layers = [across, down, tone - tone.mean(), rough - rough.mean()]
    return np.stack([np.clip(np.rint(128 + 127 * v), 1, 255) for v in layers], -1).astype(np.uint8)


def definition(name):
    return json.dumps({
        'id': f'texture.world.surface.{name}', 'type': 'texture', 'source': f'{name}.png', 'textureUsage': 'fineSurface',
        'textureColorSpace': 'linear', 'textureGenerateMipmaps': True, 'textureMaxDimension': SIZE, 'textureFormat': 'bc7Unorm',
        'textureMaxMipLevels': 8, 'textureCompressionQuality': 'balanced'}, indent=2) + '\n'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    check = parser.parse_args().check
    stale = []
    for name in SURFACES:
        pixels, record = draw(name), definition(name)
        picture, metadata = ROOT / f'{name}.png', ROOT / f'{name}.asset.json'
        if check:
            same = picture.exists() and metadata.exists() and metadata.read_text() == record
            # Other processors may round the last step differently.
            if not same or np.abs(np.asarray(Image.open(picture)).astype(int) - pixels).max() > 1: stale.append(name)
            continue
        ROOT.mkdir(parents=True, exist_ok=True)
        buffer = io.BytesIO()
        Image.fromarray(pixels, 'RGBA').save(buffer, 'PNG', optimize=True)
        picture.write_bytes(buffer.getvalue()); metadata.write_text(record)
    if stale: sys.exit('Out of date: ' + ', '.join(stale))


if __name__ == '__main__':
    main()
