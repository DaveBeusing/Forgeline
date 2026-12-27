"""Draws a simulated cloud as sprite frames: light from six sides, cover, glow and the way its parts move."""
import math

import numpy as np

from gas import smooth

SIDES = ('right', 'top', 'front', 'left', 'bottom', 'back')


def shade(body, axis, forward):
    """The soot between each point and the light. A shadow gets wider and softer on its way, as in real smoke."""
    slices = np.moveaxis(body, axis, 0)
    slices = slices if forward else slices[::-1]
    result, passed = np.empty_like(slices), np.zeros_like(slices[0])
    for i, part in enumerate(slices):
        for across in (0, 1):
            passed = passed * .5 + (np.roll(passed, 1, across) + np.roll(passed, -1, across)) * .25
        result[i] = passed + part * .5
        passed = passed + part
    return np.moveaxis(result if forward else result[::-1], 0, axis)


class View:
    """Looks at the box from the height at which the player usually sees a battle."""

    def __init__(self, gas, size, span, elevation, base=.2):
        """The picture covers the given number of cells. The base is the height of the ground point in the picture."""
        self.gas, self.size, self.span = gas, size, span
        self.sin, self.cos = math.sin(math.radians(elevation)), math.cos(math.radians(elevation))
        nx, ny, nz = gas.shape
        across = (np.arange(size, dtype=np.float32) + .5) / size - .5
        up = (np.arange(size, dtype=np.float32) + .5) / size - base
        self.depth = size * 3 // 4
        # Depth zero is closest to the eye.
        away = (np.arange(self.depth, dtype=np.float32) + .5) / size - self.depth / size / 2
        middle = up.mean() if elevation < 80 else 0
        x, u, d = np.meshgrid(across * span, up * span, away * span, indexing='ij')
        # The slab of depth follows the column, so that its top stays inside.
        d = d + (u - middle * 0) * self.sin / max(self.cos, .35) * (.6 if elevation < 80 else 0)
        y = u * self.cos - d * self.sin
        z = -u * self.sin - d * self.cos
        self.places = [x + nx / 2, y, z + nz / 2]
        self.inside = np.ones(x.shape, bool)
        for place, n in zip(self.places, gas.shape):
            self.inside &= (place > 0) & (place < n - 1.01)
        self.step = span / size

    def look(self, field):
        return self.gas.sample(field, [p.astype(np.float32) for p in self.places]) * self.inside

    def draw(self, soot, glow, velocity, thickness):
        """Returns light (6), cover, glow and motion (2) for one frame, each as a square with the top row first."""
        body = np.maximum(self.look(soot), 0) * thickness * self.step
        shine = np.maximum(self.look(glow), 0) * self.step
        before = np.cumsum(body, 2) - body * .5
        clear = np.exp(-before)
        weight = clear * (1 - np.exp(-body))
        cover = weight.sum(2)
        safe = np.maximum(cover, 1e-4)
        light = []
        for axis, forward in ((0, False), (1, False), (2, True), (0, True), (1, True), (2, False)):
            depth = shade(body, axis, forward)
            # The second and third part stand for light that several scatterings carry deeper.
            lit = .58 * np.exp(-depth) + .28 * np.exp(-.3 * depth) + .14 * np.exp(-.08 * depth)
            light.append((weight * lit).sum(2) / safe)
        # The scene itself hides nothing from the glow, but the soot in front of it does.
        bright = (clear * shine).sum(2)
        u = self.look(velocity[0])
        rise = self.look(velocity[1]) * self.cos - self.look(velocity[2]) * self.sin
        mass = weight + shine * clear * .5
        total = np.maximum(mass.sum(2), 1e-4)
        motion = [(u * mass).sum(2) / total / self.span, (rise * mass).sum(2) / total / self.span]
        turn = lambda image: image.T[::-1]
        edge = np.minimum(np.arange(self.size), np.arange(self.size)[::-1])
        frame = smooth(1, 7, np.minimum(edge[:, None], edge[None, :]))
        return [turn(l) for l in light], turn(cover) * frame, turn(bright) * frame, [turn(m) for m in motion]
