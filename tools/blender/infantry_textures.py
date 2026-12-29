"""Paints the surface atlas of the Directorate infantry: three camouflage sets that share one normal and one ORM map.

Alpha of the colour maps is the share of the surface's own colour. Where it is 0 the renderer puts the colour of the team.
Requires NumPy and Pillow. Every value follows from the fixed seed.
"""
import argparse
from pathlib import Path
import numpy as np
from PIL import Image
from infantry_shapes import ATLAS, CELLS

# Four colours of the pattern, then vest, pouches, pack and webbing; sRGB, from 0 to 255.
CAMOUFLAGE = dict(
    temperate=dict(pattern=((104, 106, 74), (74, 84, 54), (92, 76, 54), (48, 52, 38)), vest=(76, 80, 56), pouch=(96, 88, 62), pack=(82, 84, 58), strap=(58, 58, 42), paint=(74, 84, 56)),
    winter=dict(pattern=((214, 218, 220), (180, 187, 191), (232, 235, 236), (128, 137, 141)), vest=(166, 172, 172), pouch=(140, 146, 145), pack=(186, 191, 191), strap=(98, 103, 103), paint=(178, 184, 184)),
    desert=dict(pattern=((186, 160, 120), (162, 132, 94), (204, 183, 146), (124, 99, 70)), vest=(158, 134, 98), pouch=(142, 116, 82), pack=(168, 144, 106), strap=(112, 92, 66), paint=(164, 140, 100)))
SKIN = (186, 138, 108)


def noise(random, height, width, cells_x, cells_y, wrap=True):
    """Smooth value noise from 0 to 1. It continues around the left and right edge, where a tube closes."""
    grid = random.random((cells_y + 1, cells_x + 1))
    if wrap: grid[:, -1] = grid[:, 0]
    x, y = np.linspace(0, cells_x, width, endpoint=False), np.linspace(0, cells_y, height, endpoint=False)
    ix, iy = x.astype(int), y.astype(int); fx, fy = x - ix, y - iy; fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    a, b, c, d = grid[iy][:, ix], grid[iy][:, ix + 1], grid[iy + 1][:, ix], grid[iy + 1][:, ix + 1]
    return (a * (1 - fx) + b * fx) * (1 - fy)[:, None] + (c * (1 - fx) + d * fx) * fy[:, None]


def layers(random, height, width, x, y, octaves=4):
    result = sum(noise(random, height, width, x << k, y << k) * .5 ** k for k in range(octaves)) / sum(.5 ** k for k in range(octaves))
    return (result - result.min()) / (result.max() - result.min())


class Atlas:
    def __init__(self, seed=552):
        self.random = np.random.default_rng(seed)
        self.height = np.zeros((ATLAS, ATLAS)); self.shade = np.ones((ATLAS, ATLAS)); self.rough = np.full((ATLAS, ATLAS), .85); self.metal = np.zeros((ATLAS, ATLAS))
        self.team = np.zeros((ATLAS, ATLAS)); self.colours = {name: np.full((ATLAS, ATLAS, 3), 90.) for name in CAMOUFLAGE}

    def view(self, layer, cell):
        x, y, width, height = CELLS[cell]; return layer[y:y + height, x:x + width]

    def fill(self, cell, colour):
        """A fixed colour, or a name from the camouflage set."""
        for name, camouflage in CAMOUFLAGE.items(): self.view(self.colours[name], cell)[:] = camouflage[colour] if isinstance(colour, str) else colour

    def pattern(self, cell, metres):
        """Printed camouflage. `metres` is the size of the cell on the figure, so that the patches are equally large everywhere."""
        x, y, width, height = CELLS[cell]; across, down = (max(2, round(m / .13)) for m in metres)
        first, second, third = (layers(self.random, height, width, across, down, 3) for _ in range(3))
        zones = np.zeros((height, width), int); zones[first > .56] = 1; zones[(second > .62) & (first < .72)] = 2; zones[third > .72] = 3
        for name, camouflage in CAMOUFLAGE.items(): self.view(self.colours[name], cell)[:] = np.array(camouflage['pattern'], float)[zones]

    def cloth(self, cell, folds, weave=.10, depth=1.):
        """Folds and weave. `folds` are heights along the cell (0 to 1) where the cloth bunches up."""
        x, y, width, height = CELLS[cell]; v = np.linspace(0, 1, height)[:, None]; u = np.arange(width) / width
        soft = layers(self.random, height, width, 3, 5, 3) * 1.6
        for place, spread, strength in folds:
            wobble = noise(self.random, height, width, 5, 3) * 1.1; ridge = np.sin(((v - place) / spread + wobble) * 6.) * np.exp(-((v - place) / spread) ** 2)
            soft = soft + ridge * strength * layers(self.random, height, width, 7, 4, 2) ** 2
        view = self.view(self.height, cell); view += soft * 5. * depth
        gradient = np.gradient(soft, axis=0); self.view(self.shade, cell)[:] *= np.clip(1 + gradient * 3.6 * depth, .78, 1.14)
        yy, xx = np.mgrid[0:height, 0:width]; view += ((xx + yy) % 4 < 2) * weave * 2 + ((xx * 2 + yy) % 6 < 3) * weave
        self.view(self.shade, cell)[:] *= 1 + (self.random.random((height, width)) - .5) * .10

    def lines(self, cell, places, depth, dark=.75, vertical=False, width=2):
        """Seams, straps and gaps at the given shares of the cell."""
        _, _, w, h = CELLS[cell]; height, shade = self.view(self.height, cell), self.view(self.shade, cell)
        for place in places:
            at = int(place * (w if vertical else h)); index = (slice(None), slice(max(0, at), at + width)) if vertical else (slice(max(0, at), at + width), slice(None))
            height[index] -= depth; shade[index] *= dark

    def edges(self, cell, amount, reach=.12):
        """Darker towards the upper and lower end, as if other equipment covered it there."""
        _, _, w, h = CELLS[cell]; v = np.linspace(0, 1, h)[:, None]
        self.view(self.shade, cell)[:] *= 1 - amount * np.exp(-np.minimum(v, 1 - v) / reach)

    def dirt(self, cell, start, end, colour=(98, 84, 64), amount=.45):
        """Dust that gets thicker from one height of the cell to another."""
        _, _, w, h = CELLS[cell]; v = np.linspace(0, 1, h)[:, None]
        share = np.clip((v - start) / (end - start), 0, 1) * amount * (.4 + .9 * layers(self.random, h, w, 6, 6)); share = np.clip(share, 0, 1)[..., None]
        for name, layer in self.colours.items():
            tint = np.array(colour, float) * (1.45 if name == 'desert' else 1.25 if name == 'winter' else 1); view = self.view(layer, cell); view[:] = view * (1 - share) + tint * share

    def wear(self, cell, colour, amount=.1):
        """Bright scratches and rubbed spots on metal, plastic and paint."""
        _, _, w, h = CELLS[cell]; share = np.clip((layers(self.random, h, w, 9, 7, 5) - (1 - amount * 2)) * 9, 0, .8)[..., None]
        for layer in self.colours.values(): view = self.view(layer, cell); view[:] = view * (1 - share) + np.array(colour, float) * share

    def surface(self, cell, rough, metal=0., grain=.05):
        _, _, w, h = CELLS[cell]; self.view(self.rough, cell)[:] = np.clip(rough + (layers(self.random, h, w, 8, 8) - .5) * grain * 4, .05, 1); self.view(self.metal, cell)[:] = metal

    def ellipse(self, cell, centre, size, colour=None, shade=None, height=0., soft=.35):
        _, _, w, h = CELLS[cell]; yy, xx = np.mgrid[0:h, 0:w]; r = np.hypot((xx / w - centre[0]) / size[0], (yy / h - centre[1]) / size[1]); share = np.clip((1 - r) / soft, 0, 1)
        if colour is not None:
            for layer in self.colours.values(): view = self.view(layer, cell); view[:] = view * (1 - share[..., None]) + np.array(colour, float) * share[..., None]
        if shade is not None: self.view(self.shade, cell)[:] *= 1 + (shade - 1) * share
        self.view(self.height, cell)[:] += height * share

    def paint(self):
        # Clothing. In all these cells the figure's front lies in the middle and its upper end on top.
        self.pattern('torso', (1.1, .6)); self.cloth('torso', ((.75, .12, .5), (.35, .2, .3))); self.lines('torso', (.5,), 3, .7, True); self.edges('torso', .3); self.surface('torso', .9)
        self.pattern('leg', (.55, .85)); self.cloth('leg', ((.52, .10, .75), (.93, .07, .9), (.08, .08, .5))); self.lines('leg', (.25, .75), 2.5, .72, True); self.lines('leg', (.30, .43), 2, .75)
        self.dirt('leg', .55, 1.); self.edges('leg', .3, .08); self.surface('leg', .9)
        self.pattern('arm', (.4, .65)); self.cloth('arm', ((.60, .10, .8), (.95, .06, .8), (.2, .1, .4))); self.edges('arm', .25, .07); self.dirt('arm', .55, .72, amount=.2); self.surface('arm', .9)
        self.pattern('helmet', (.8, .28)); self.cloth('helmet', ((.8, .2, .3),), depth=.5); self.lines('helmet', (.2, .5, .8), 2, .82, True, 1); self.edges('helmet', .2, .1); self.surface('helmet', .88)
        # Vest: rows of webbing with stitches.
        self.fill('vest', 'vest'); self.cloth('vest', (), .16, .35); _, _, w, h = CELLS['vest']
        for row in np.arange(.10, .95, .12):
            top, high = int(row * h), int(.062 * h); self.view(self.height, 'vest')[top:top + high] += 4; self.view(self.shade, 'vest')[top:top + high] *= 1.12
            self.view(self.shade, 'vest')[top + high:top + high + 3] *= .62
            for column in range(6, w, 24): self.view(self.height, 'vest')[top:top + high, column:column + 2] -= 3; self.view(self.shade, 'vest')[top:top + high, column:column + 2] *= .78
        self.edges('vest', .3, .06); self.surface('vest', .92)
        for cell, name in (('pack', 'pack'), ('pouch', 'pouch'), ('roll', 'pack'), ('strap', 'strap')):
            self.fill(cell, name); self.cloth(cell, ((.5, .3, .3),) if cell != 'strap' else (), .16, .7); self.surface(cell, .93)
        self.lines('pack', (.24, .62), 4, .68); self.lines('pack', (.5,), 2, .8, True); self.edges('pack', .3); self.dirt('pack', .6, 1., amount=.3)
        self.lines('pouch', (.36,), 5, .6, width=3); self.lines('pouch', (.5,), 2, .85, True, 4); self.edges('pouch', .3); self.lines('roll', (.22, .24, .76, .78), 4, .6); self.lines('strap', (.12, .84), 2, .75)
        # Team colour: light cloth, so that the colour stays clear, with stitched borders.
        self.fill('team', (214, 214, 214)); self.view(self.team, 'team')[:] = 1; self.cloth('team', (), .14, .5); self.lines('team', (.07, .9), 2, .8); self.surface('team', .85)
        # Face: eyes, brows and mouth sit in the middle of the cell. Stubble and shadow under the helmet give it depth.
        for cell in ('face', 'skin'): self.fill(cell, SKIN); self.surface(cell, .62); self.view(self.shade, cell)[:] *= .95 + .1 * layers(self.random, *CELLS[cell][:1:-1], 6, 6)
        self.ellipse('face', (.5, .82), (.24, .30), (150, 112, 92), soft=.8)
        for side in (-1, 1):
            self.ellipse('face', (.5 + .075 * side, .34), (.06, .075), shade=.62, height=-3, soft=.9); self.ellipse('face', (.5 + .075 * side, .345), (.034, .026), (222, 216, 208)); self.ellipse('face', (.5 + .075 * side, .345), (.014, .026), (46, 36, 30))
            self.ellipse('face', (.5 + .078 * side, .265), (.052, .018), (70, 48, 36)); self.ellipse('face', (.5 + .16 * side, .55), (.07, .14), shade=1.08, soft=.9)
        self.ellipse('face', (.5, .745), (.062, .020), (140, 82, 72)); self.lines('face', (.747,), 1, .9, width=1)
        for u in (0., 1.): self.ellipse('face', (u, .4), (.30, 1.2), (74, 54, 42), soft=.4)       # hair at the back
        self.view(self.shade, 'face')[:36] *= np.linspace(.55, 1, 36)[:, None]
        # Gloves, boots and hard materials.
        self.fill('glove', (54, 53, 48)); self.cloth('glove', ((.4, .2, .6),), .1, .8); self.lines('glove', (.25, .5, .75), 5, .6, True, 3); self.surface('glove', .8)
        self.fill('boot', (74, 58, 42)); self.cloth('boot', ((.3, .2, .6),), .05, .8); self.dirt('boot', .3, 1., amount=.6); self.lines('boot', np.arange(.06, .5, .055), 4, .7, width=2); self.surface('boot', .72)
        self.fill('sole', (38, 35, 32)); self.lines('sole', np.arange(.1, 1, .16), 5, .6, True, 4); self.surface('sole', .9)
        self.fill('metal', (58, 59, 62)); self.wear('metal', (118, 118, 120)); self.surface('metal', .48, .75); self.lines('metal', (.3, .7), 3, .75)
        self.fill('polymer', (46, 47, 46)); self.wear('polymer', (84, 84, 82), .05); self.surface('polymer', .7); self.lines('polymer', (.25, .5, .75), 3, .8)
        self.fill('paint', 'paint'); self.wear('paint', (92, 92, 90), .07); self.surface('paint', .72); self.lines('paint', (.15, .85), 3, .75, True)
        self.fill('steel', (142, 144, 146)); self.wear('steel', (92, 72, 54), .16); self.surface('steel', .42, .85)
        self.fill('brass', (178, 138, 66)); self.lines('brass', np.arange(.05, 1, .1), 5, .5, True, 5); self.surface('brass', .38, .9)
        self.fill('wood', (150, 112, 70)); self.view(self.shade, 'wood')[:] *= .82 + .3 * layers(self.random, 64, 192, 2, 12); self.surface('wood', .8)
        self.fill('lens', (26, 34, 52)); self.ellipse('lens', (.35, .3), (.35, .5), (86, 112, 150), soft=.9); self.surface('lens', .12)
        self.fill('light', (230, 226, 214)); self.surface('light', .4)
        return self

    def images(self):
        result = {}
        for name, colour in self.colours.items():
            rgb = np.clip(colour * np.clip(self.shade, .35, 1.3)[..., None], 0, 255)
            result['base_' + name] = Image.fromarray(np.round(np.dstack((rgb, 255 * (1 - self.team)))).astype(np.uint8), 'RGBA')
        dy, dx = np.gradient(self.height); normal = np.dstack((-dx * .28, dy * .28, np.ones_like(dx))); normal /= np.linalg.norm(normal, axis=2, keepdims=True)
        result['normal'] = Image.fromarray(np.round(normal * 127.5 + 127.5).astype(np.uint8), 'RGB')
        occlusion = np.clip(self.shade * 1.02, .4, 1)
        result['orm'] = Image.fromarray(np.round(np.dstack((occlusion, self.rough, self.metal)) * 255).astype(np.uint8), 'RGB')
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=Path(__file__).resolve().parents[2] / 'assets/source/materials/directorate/surfaces/infantry')
    output = parser.parse_args().output; output.mkdir(parents=True, exist_ok=True)
    for name, image in Atlas().paint().images().items(): image.save(output / f'infantry_{name}.png')


if __name__ == '__main__': main()
