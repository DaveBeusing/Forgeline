"""A small solver for hot gas, soot and thrown soil on a regular grid. It needs only NumPy and repeats exactly."""
from concurrent.futures import ThreadPoolExecutor
import os

import numpy as np

WORKERS = ThreadPoolExecutor(os.cpu_count() or 1)


def smooth(low, high, value):
    t = np.clip((value - low) / (high - low), 0, 1)
    return t * t * (3 - 2 * t)


def noise(shape, cells, rng):
    """Smooth values between -1 and 1 with the given number of cells along the first axis."""
    counts = [max(2, round(cells * n / shape[0])) + 2 for n in shape]
    result = rng.uniform(-1, 1, counts).astype(np.float32)
    for axis, n in enumerate(shape):
        at = np.linspace(0, counts[axis] - 2.001, n, dtype=np.float32)
        low = at.astype(int)
        part = (at - low).reshape([-1 if k == axis else 1 for k in range(3)])
        part = part * part * (3 - 2 * part)
        result = result.take(low, axis) * (1 - part) + result.take(low + 1, axis) * part
    return result


def octaves(shape, cells, rng, count=3):
    return sum(noise(shape, cells * 2 ** k, rng) * .5 ** k for k in range(count)) / (2 - .5 ** (count - 1))


class Gas:
    """Axes are x, y (up) and z. Lengths are in cells, times in steps."""

    def __init__(self, shape):
        self.shape = shape
        self.velocity = [np.zeros(shape, np.float32) for _ in range(3)]
        self.grid = np.meshgrid(*(np.arange(n, dtype=np.float32) for n in shape), indexing='ij')
        # Eigenvalues of the discrete Laplace operator with closed walls, used with the cosine transform below.
        waves = [2 - 2 * np.cos(np.pi * np.arange(n) / n) for n in shape]
        total = waves[0][:, None, None] + waves[1][None, :, None] + waves[2][None, None, :]
        total[0, 0, 0] = 1
        self.inverse = (-1 / total).astype(np.float32)
        self.inverse[0, 0, 0] = 0
        # The open air around the box takes up what reaches its walls.
        fade = np.ones(shape, np.float32)
        for axis, n in enumerate(shape):
            index = np.arange(n, dtype=np.float32)
            edge = np.minimum(n - 1 - index, index if axis != 1 else n)
            fade *= smooth(-1, 7, edge).astype(np.float32).reshape([-1 if k == axis else 1 for k in range(3)])
        self.fade = fade

    def sample(self, field, places):
        """Trilinear values of a field at the given places."""
        _, ny, nz = self.shape
        flat = field.reshape(-1)

        def part(rows):
            low, share = [], []
            for place, n in zip(places, self.shape):
                at = np.clip(place[rows], 0, n - 1.001)
                whole = at.astype(np.int32)
                low.append(whole)
                share.append(at - whole)
            index = (low[0] * ny + low[1]) * nz + low[2]
            u, v, w = share
            a = flat[index] * (1 - w) + flat[index + 1] * w
            b = flat[index + nz] * (1 - w) + flat[index + nz + 1] * w
            c = flat[index + ny * nz] * (1 - w) + flat[index + ny * nz + 1] * w
            d = flat[index + ny * nz + nz] * (1 - w) + flat[index + ny * nz + nz + 1] * w
            return (a * (1 - v) + b * v) * (1 - u) + (c * (1 - v) + d * v) * u
        rows = [slice(k, k + 16) for k in range(0, len(places[0]), 16)]
        return np.concatenate(list(WORKERS.map(part, rows)))

    def paths(self, dt, velocity=None):
        """Where the content of every cell came from, found with a middle step."""
        velocity = velocity or self.velocity
        half = [g - .5 * dt * v for g, v in zip(self.grid, velocity)]
        middle = [self.sample(v, half) for v in velocity]
        return [g - dt * v for g, v in zip(self.grid, middle)]

    def advect(self, field, dt, back, forward):
        """Second order transport. The limits keep a sharp front free of ringing."""
        first = self.sample(field, back)
        better = first + .5 * (field - self.sample(first, forward))
        spread = .5 * np.abs(first - field) + .02 * np.abs(first)
        return np.clip(better, first - spread, first + spread)

    def project(self, source=0.):
        """Removes what would compress the gas, apart from the given expansion."""
        u, v, w = self.velocity
        divergence = np.zeros(self.shape, np.float32)
        divergence[:-1] += .5 * u[1:]
        divergence[1:] -= .5 * u[:-1]
        divergence[:, :-1] += .5 * v[:, 1:]
        divergence[:, 1:] -= .5 * v[:, :-1]
        divergence[:, :, :-1] += .5 * w[:, :, 1:]
        divergence[:, :, 1:] -= .5 * w[:, :, :-1]
        pressure = cosine(cosine(divergence - source) * self.inverse, back=True)
        for axis in range(3):
            self.velocity[axis] -= np.gradient(pressure, axis=axis).astype(np.float32)
        # Nothing flows into the ground.
        self.velocity[1][:, 0] = np.maximum(self.velocity[1][:, 0], 0)

    def swirl(self, strength):
        """Gives back the small eddies that the grid swallows."""
        u, v, w = self.velocity
        turn = [np.gradient(w, axis=1) - np.gradient(v, axis=2), np.gradient(u, axis=2) - np.gradient(w, axis=0),
                np.gradient(v, axis=0) - np.gradient(u, axis=1)]
        size = np.sqrt(sum(t * t for t in turn))
        slope = [np.gradient(size, axis=k) for k in range(3)]
        length = np.sqrt(sum(s * s for s in slope)) + 1e-4
        x, y, z = (s / length for s in slope)
        self.velocity[0] += strength * (y * turn[2] - z * turn[1])
        self.velocity[1] += strength * (z * turn[0] - x * turn[2])
        self.velocity[2] += strength * (x * turn[1] - y * turn[0])


def cosine(field, back=False):
    """Cosine transform along all axes, built on the fast Fourier transform."""
    for axis in range(3):
        field = np.moveaxis(field, axis, -1)
        n = field.shape[-1]
        turn = np.exp(-1j * np.pi * np.arange(n) / (2 * n)).astype(np.complex64)
        if back:
            spectrum = field.astype(np.complex64) / turn
            other = np.zeros_like(spectrum)
            other[..., 1:] = field[..., :0:-1] / turn[1:]
            half = (spectrum - 1j * other)[..., :n // 2 + 1]
            mixed = np.fft.irfft(half, n) / 2
            result = np.empty(field.shape, np.float32)
            result[..., ::2] = mixed[..., :(n + 1) // 2]
            result[..., 1::2] = mixed[..., :(n - 1) // 2:-1]
        else:
            mixed = np.concatenate((field[..., ::2], field[..., 1::2][..., ::-1]), -1)
            spectrum = np.fft.fft(mixed)
            result = (2 * (spectrum * turn).real).astype(np.float32)
        field = np.moveaxis(result, -1, axis)
    return field
