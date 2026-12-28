"""Solid pieces of the explosion sheet: glowing sparks and tumbling fragments. Both yield finished frames."""
import math

import numpy as np
from PIL import Image, ImageDraw

SCALE = 4


def throw(rng, count, frames, speed, fall, drag, base):
    """Paths in the picture, from 0 to 1 with y upwards. The last value is the frame."""
    angle = rng.uniform(.06, .94, count) * math.pi
    pace = speed * rng.beta(2, 2.2, count) * (.65 + .5 * np.sin(angle))
    speeds = np.stack((np.cos(angle), np.sin(angle)), 1) * pace[:, None]
    # A part of the pieces flies towards the eye or away from it and seems to rise less.
    speeds *= rng.uniform(.35, 1, count)[:, None]
    places = np.array([.5, base]) + rng.normal(0, .012, (count, 2))
    path = [places.copy()]
    for _ in range(frames):
        for _ in range(4):
            speeds *= drag
            speeds[:, 1] -= fall
            places = places + speeds
        path.append(places.copy())
    return np.stack(path, 1)


def blank(size):
    return np.zeros((size, size), np.float32)


def sparks(size, rng, frames, base):
    count = 130
    path = throw(rng, count, frames, .05, .0009, .95, base)
    life = rng.uniform(.35, 1, count) * frames
    power = rng.uniform(.4, 1, count) ** 2
    for frame in range(frames):
        image = Image.new('F', (size * SCALE, size * SCALE))
        pen = ImageDraw.Draw(image)
        for k in np.argsort(power):
            left = 1 - frame / life[k]
            if left <= 0:
                continue
            a, b = path[k, frame], path[k, frame + 1]
            line = [(p[0] * size * SCALE, (1 - p[1]) * size * SCALE) for p in (a + (b - a) * .25, b)]
            pen.line(line, fill=float(power[k] * (.25 + .75 * left)), width=3 if power[k] > .5 else 2)
        glow = np.asarray(image.resize((size, size), Image.BOX), np.float32) * 2.2
        yield [blank(size)] * 6, np.clip(glow * .15, 0, 1), glow, [blank(size)] * 2


def debris(size, rng, frames, base):
    count = 54
    path = throw(rng, count, frames, .046, .0011, .96, base)
    extent = rng.uniform(.008, .03, count) * rng.uniform(.5, 1, count)
    shape = rng.uniform(.4, 1, (count, 5))
    turn, spin = rng.uniform(0, 6.28, count), rng.uniform(-1.1, 1.1, count)
    axis = rng.normal(size=(count, 3))
    axis /= np.linalg.norm(axis, axis=1)[:, None]
    for frame in range(frames):
        layers = [Image.new('F', (size * SCALE, size * SCALE)) for _ in range(7)]
        pens = [ImageDraw.Draw(layer) for layer in layers]
        for k in range(count):
            place = path[k, frame] + (path[k, frame + 1] - path[k, frame]) * .5
            if frame and place[1] < base - .1:
                continue
            around = turn[k] + spin[k] * frame + np.arange(5) * 1.2566
            corners = [((place[0] + extent[k] * s * math.cos(a)) * size * SCALE, (1 - place[1] - extent[k] * s * math.sin(a)) * size * SCALE)
                       for a, s in zip(around, shape[k])]
            tilt = spin[k] * frame * 1.4
            normal = np.array([axis[k, 0] * math.cos(tilt) - axis[k, 1] * math.sin(tilt),
                               axis[k, 0] * math.sin(tilt) + axis[k, 1] * math.cos(tilt), abs(axis[k, 2]) + .3])
            normal /= np.linalg.norm(normal)
            sides = [max(normal[i % 3] * (1 if i < 3 else -1), 0) for i in range(6)]
            for pen, value in zip(pens, sides + [1.]):
                pen.polygon(corners, fill=float(value))
        cover, *light = [np.asarray(layer.resize((size, size), Image.BOX), np.float32) for layer in [layers[6], *layers[:6]]]
        yield [l / np.maximum(cover, 1e-3) for l in light], cover, blank(size), [blank(size)] * 2
