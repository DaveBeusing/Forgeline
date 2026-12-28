"""The clouds of the explosion sheet. Every function yields one frame after another."""
import math

import numpy as np

from gas import Gas, octaves, smooth


def ball(gas, centre, radius, rng, rough=.35, cells=5):
    x, y, z = gas.grid
    distance = np.sqrt((x - centre[0]) ** 2 + (y - centre[1]) ** 2 + (z - centre[2]) ** 2) / radius
    return smooth(1.15, .75, distance + rough * octaves(gas.shape, cells, rng))


def fireball(gas, rng, frames, steps, force=1., rise=1., soot_share=1.):
    """Burning fuel: it swells, tears open, rolls upwards and turns to soot."""
    nx, ny, nz = gas.shape
    soot, heat = np.zeros(gas.shape, np.float32), np.zeros(gas.shape, np.float32)
    for part in range(7):
        a = part * 2.4 + rng.uniform(-.5, .5)
        far = rng.uniform(1, 8)
        at = nx / 2 + far * math.cos(a), rng.uniform(5, 14), nz / 2 + far * math.sin(a)
        heat = np.maximum(heat, ball(gas, at, rng.uniform(3.5, 7), rng, .6, 14))
    x, y, z = gas.grid
    push = [x - nx / 2, y - 3, z - nz / 2]
    length = np.sqrt(sum(p * p for p in push)) + 1
    burst = np.maximum(1 + 1.6 * octaves(gas.shape, 9, rng), .1)
    for axis in range(3):
        gas.velocity[axis] = (push[axis] / length * heat * burst * 2.6 * force + heat * 1.2 * force * octaves(gas.shape, 16, rng)).astype(np.float32)
    uneven = np.maximum(1 + 1.5 * octaves(gas.shape, 12, rng), 0)
    clock = 0
    for frame in range(frames):
        for _ in range(steps):
            clock += 1
            back = gas.paths(1.)
            forward = [2 * g - b for g, b in zip(gas.grid, back)]
            heat = gas.advect(heat, 1., back, forward) * gas.fade
            soot = gas.advect(soot, 1., back, forward) * gas.fade
            gas.velocity = [gas.advect(v, 1., back, forward) * (.4 + .6 * gas.fade) * .988 for v in gas.velocity]
            burning = heat * math.exp(-clock / 10)
            soot += (.075 * soot_share * heat * smooth(.95, .35, heat)).astype(np.float32)
            soot *= .994
            heat = np.maximum(heat * .972 - .0065, 0)
            gas.velocity[1] += .13 * rise * heat
            gas.swirl(.3)
            gas.project((.36 * force * burning * uneven).astype(np.float32))
        yield soot + heat * .5, heat, gas.velocity


def smoke(gas, rng, frames, steps):
    """Black fuel smoke: a rolling puff that grows, thins out and frays."""
    nx, ny, nz = gas.shape
    soot = np.zeros(gas.shape, np.float32)
    for part in range(8):
        a = part * 2.4 + rng.uniform(-.5, .5)
        far = rng.uniform(1, 9)
        at = nx / 2 + far * math.cos(a), rng.uniform(14, 28), nz / 2 + far * math.sin(a)
        soot = np.maximum(soot, ball(gas, at, rng.uniform(5, 9), rng, .7, 14))
    warm = soot.copy()
    for axis in range(3):
        gas.velocity[axis] = (soot * 2.8 * octaves(gas.shape, 8, rng)).astype(np.float32)
    uneven = np.maximum(1 + 2 * octaves(gas.shape, 9, rng), 0)
    clock = 0
    for frame in range(frames):
        yield soot, warm * 0, gas.velocity
        for _ in range(steps):
            clock += 1
            back = gas.paths(1.)
            forward = [2 * g - b for g, b in zip(gas.grid, back)]
            soot = gas.advect(soot, 1., back, forward) * gas.fade
            warm = gas.advect(warm, 1., back, forward) * gas.fade * .985
            gas.velocity = [gas.advect(v, 1., back, forward) * (.4 + .6 * gas.fade) * .985 for v in gas.velocity]
            gas.velocity[1] += .08 * warm - .01
            gas.swirl(.3)
            gas.project((.15 * warm * uneven * math.exp(-clock / 16)).astype(np.float32))


def splat(shape, places, amounts):
    """Adds many small grains to a grid."""
    result = np.zeros(shape[0] * shape[1] * shape[2], np.float32)
    low = np.floor(places).astype(int)
    share = places - low
    for corner in range(8):
        step = np.array([corner >> 2 & 1, corner >> 1 & 1, corner & 1])
        at = low + step
        inside = ((at >= 0) & (at < np.array(shape))).all(1)
        weight = np.abs(1 - step - share).prod(1) * amounts
        index = (at[inside, 0] * shape[1] + at[inside, 1]) * shape[2] + at[inside, 2]
        result += np.bincount(index, weight[inside], len(result)).astype(np.float32)
    return result.reshape(shape)


def earth(gas, rng, frames, steps):
    """A fountain of soil: ragged jets fly up, slow down and rain back, and dust stays in the air."""
    nx, ny, nz = gas.shape
    places, speeds, sizes = [], [], []
    for jet in range(18):
        a = jet * 2.4 + rng.uniform(-.4, .4)
        lean = rng.uniform(.35, 1) * (.1, .45, .85)[jet % 3]
        way = np.array([math.sin(lean) * math.cos(a), math.cos(lean), math.sin(lean) * math.sin(a)])
        speed = rng.uniform(4.6, 9.4) * (1 - .3 * lean)
        count = 2600
        along = rng.beta(1.3, 1.7, count)
        spread = rng.normal(0, .018 + .03 * rng.uniform(), (count, 3)) * (1.3 - along[:, None])
        places.append(np.array([nx / 2, 1.5, nz / 2]) + rng.normal(0, 2.2, (count, 3)) * (.7, .3, .7))
        speeds.append((way + spread) * (speed * (.12 + .88 * along))[:, None])
        # Clods come in clumps, so that a jet breaks up into threads.
        clump = rng.integers(0, 60, count)
        speeds[-1] *= 1 + rng.normal(0, .07, 60)[clump][:, None]
        speeds[-1] += rng.normal(0, .11, (60, 3))[clump]
        sizes.append(rng.uniform(.3, 1, count) * (.1 + 1.9 * rng.uniform(size=60)[clump] ** 2))
    places, speeds, sizes = np.vstack(places), np.vstack(speeds), np.concatenate(sizes)
    dust = np.zeros(gas.shape, np.float32)
    clock = 0
    for frame in range(frames):
        for _ in range(steps):
            clock += 1
            speeds *= 1 - .045 * (1.35 - sizes[:, None] * .5)
            speeds[:, 1] -= .105
            places += speeds
            flying = places[:, 1] > .5
            shed = splat(gas.shape, places[flying], sizes[flying] * .005)
            if clock < 5:
                x, y, z = gas.grid
                base = ball(gas, (nx / 2, 3, nz / 2), 8, rng, .5, 12) if clock == 1 else base
                shed += .22 * base
                gas.velocity[1] += .5 * base
            back = gas.paths(1.)
            forward = [2 * g - b for g, b in zip(gas.grid, back)]
            dust = gas.advect(dust, 1., back, forward) * gas.fade * .985 + shed
            gas.velocity = [gas.advect(v, 1., back, forward) * (.4 + .6 * gas.fade) * .97 for v in gas.velocity]
            load = np.maximum(splat(gas.shape, places[flying], sizes[flying]), .001)
            drag = np.minimum(load * .05, .25)
            for axis in range(3):
                pull = splat(gas.shape, places[flying], sizes[flying] * speeds[flying, axis]) / load
                gas.velocity[axis] += (drag * (pull - gas.velocity[axis])).astype(np.float32)
            gas.swirl(.2)
            gas.project()
        body = splat(gas.shape, places[flying], sizes[flying])
        for axis in range(3):
            body = body * .6 + .2 * (np.roll(body, 1, axis) + np.roll(body, -1, axis))
        # The grains themselves carry most of the picture, so their speed sets the motion.
        moving = [v + 0 for v in gas.velocity]
        yield 1.1 * body + dust, body * 0, moving


def ring(gas, rng, frames, steps):
    """Dust that the pressure wave drives over the ground, seen from above."""
    nx, ny, nz = gas.shape
    x, y, z = gas.grid
    px, pz = x - nx / 2, z - nz / 2
    far = np.sqrt(px * px + pz * pz) + .01
    uneven = 1 + .8 * octaves(gas.shape, 14, rng)
    dust = (smooth(16, 12, far) * smooth(4, 8, far) * smooth(6, 2, y) * np.maximum(uneven, .1)).astype(np.float32)
    speed = smooth(17, 10, far) * smooth(7, 2, y) * 3.6 * (1 + .35 * octaves(gas.shape, 9, rng))
    gas.velocity = [(px / far * speed).astype(np.float32), (.4 * speed * octaves(gas.shape, 16, rng)).astype(np.float32), (pz / far * speed).astype(np.float32)]
    clock = 0
    for frame in range(frames):
        yield dust, dust * 0, gas.velocity
        for _ in range(steps):
            clock += 1
            back = gas.paths(1.)
            forward = [2 * g - b for g, b in zip(gas.grid, back)]
            front = np.exp(-((far - 12 - 1.7 * clock * math.exp(-clock / 45)) / 3) ** 2) * smooth(5, 1, y)
            dust = gas.advect(dust, 1., back, forward) * gas.fade + (.12 * front * np.maximum(uneven, 0) * math.exp(-clock / 14)).astype(np.float32)
            gas.velocity = [gas.advect(v, 1., back, forward) * (.4 + .6 * gas.fade) * .985 for v in gas.velocity]
            gas.swirl(.25)
            push = math.exp(-clock / 12) * .5
            gas.velocity[0] += (push * front * px / far).astype(np.float32)
            gas.velocity[2] += (push * front * pz / far).astype(np.float32)
            gas.project()
