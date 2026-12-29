"""Poses of the Directorate soldiers. Hands follow the weapon and feet follow the ground, so nothing floats.

A pose is one rotation and one position for each bone of infantry_shapes.BONES, in metres in the frame of the figure.
Only NumPy is needed.
"""
import math
import numpy as np
from infantry_shapes import BONES, FOREARM, GRIPS, JOINTS, PARENTS, SHIN, THIGH, UPPER_ARM, smooth, turn, unit

ACTIONS = ('idle', 'walk', 'run', 'aim', 'fire', 'reload', 'hit', 'suppression', 'death', 'cover', 'pinned', 'crouch_fire', 'crouch_walk')
LOOPS = ('idle', 'walk', 'run', 'aim', 'suppression', 'cover', 'pinned', 'crouch_walk')
X, Y, Z = np.eye(3)
GAME_SCALE = 1.8
# Where the four figures stand around the squad centre, in metres (left, forward).
PLACES = ((.09, .40), (-.72, .25), (.72, -.25), (-.34, -.72))
# Soldiers who wait do not all look the same way.
RESTING_YAW = (.0, -.45, .5, .2)
RIGHT_GRIP = np.array((0, -.035, -.008))
HAND_LENGTH = .062


def rotation(pitch=0., yaw=0., roll=0.):
    """Positive pitch bends forward and down, positive yaw turns to the left hand, positive roll leans to the right hand."""
    return turn(Y, yaw) @ turn(X, pitch) @ turn(Z, roll)


def mix(a, b, share): return np.asarray(a, float) * (1 - share) + np.asarray(b, float) * share


def frame(direction, pole):
    direction = unit(direction); side = np.cross(direction, pole)
    side = unit(side) if np.linalg.norm(side) > 1e-6 else unit(np.cross(direction, X))
    return np.column_stack((direction, side, np.cross(direction, side)))


def bend(start, target, first, second, pole):
    """Position of the elbow or knee, and the reached end, for a limb of two bones."""
    offset = target - start; reach = min(np.linalg.norm(offset), (first + second) * .999); along = unit(offset)
    side = np.asarray(pole, float) - along * (along @ np.asarray(pole, float)); side = unit(side)
    a = (first ** 2 - second ** 2 + reach ** 2) / (2 * reach); height = math.sqrt(max(0., first ** 2 - a ** 2))
    return start + along * a + side * height, start + along * reach


class Pose:
    def __init__(self, weapon):
        self.weapon = weapon; self.pelvis, self.pelvis_turn = np.array((0, .925, 0.)), np.eye(3)
        self.chest = rotation(.04, -.35); self.neck = rotation(.05, -.1); self.head = rotation(.02)
        self.grip, self.gun = np.array((-.12, 1.17, .24)), rotation(.55, .5)
        self.feet = dict(left=((.11, .0, .15), .0, .12), right=((-.12, .0, -.14), .0, -.38))     # position, heel lift, yaw
        self.knees = dict(left=(.12, .1, 1.), right=(-.25, .1, 1.)); self.elbows = dict(left=(.6, -1., -.2), right=(-.7, -1., -.35))
        self.hands = dict(left=None, right=None)      # a free target instead of the weapon
        self.hold = dict(left=np.array(GRIPS[weapon][0]), right=RIGHT_GRIP)

    def solve(self):
        turns, places = {}, {}
        turns['pelvis'], places['pelvis'] = self.pelvis_turn, self.pelvis

        def attach(bone, parent): places[bone] = places[parent] + turns[parent] @ (JOINTS[bone] - JOINTS[parent])
        attach('spine', 'pelvis'); turns['spine'] = self.chest
        attach('neck', 'spine'); turns['neck'] = self.neck
        attach('head', 'neck'); turns['head'] = self.head
        places['weapon'], turns['weapon'] = np.asarray(self.grip, float), self.gun
        for side, sign in (('left', 1), ('right', -1)):
            upper, fore, hand, thigh, shin, foot = (f'{b}_{side}' for b in ('upperarm', 'forearm', 'hand', 'thigh', 'shin', 'foot'))
            attach(upper, 'spine'); attach(thigh, 'pelvis')
            free = self.hands[side]; grasp = places['weapon'] + turns['weapon'] @ self.hold[side] if free is None else np.asarray(free, float)
            wrist = grasp
            for _ in range(6):
                elbow, reached = bend(places[upper], wrist, UPPER_ARM, FOREARM, self.elbows[side]); wrist = grasp - unit(reached - elbow) * HAND_LENGTH
            elbow, wrist = bend(places[upper], wrist, UPPER_ARM, FOREARM, self.elbows[side])
            self._limb(turns, upper, fore, places[upper], elbow, wrist, self.elbows[side], -Z)
            places[fore], places[hand] = elbow, wrist; turns[hand] = turns[fore]
            (x, y, z), lift, yaw = self.feet[side]
            turns[foot] = turn(Y, yaw) @ turn(X, lift)
            # A lifted heel turns the foot around the ball and then the toe, a lifted toe around the heel.
            ankle = JOINTS[foot] - np.array((JOINTS[foot][0], 0, 0)); ball = np.array((0, 0, .11 + .08 * min(1., lift) if lift > 0 else -.07))
            target = np.array((x, y, z)) + turn(Y, yaw) @ ball + turns[foot] @ (ankle - ball)
            knee, end = bend(places[thigh], target, THIGH, SHIN, self.knees[side])
            self._limb(turns, thigh, shin, places[thigh], knee, end, self.knees[side], Z)
            places[shin], places[foot] = knee, end
        return {bone: (turns[bone], places[bone]) for bone in BONES}

    @staticmethod
    def _limb(turns, first, second, start, middle, end, pole, rest_pole):
        for bone, child, a, b in ((first, second, start, middle), (second, {'forearm': 'hand', 'shin': 'foot'}[second.split('_')[0]] + '_' + second.split('_')[1], middle, end)):
            turns[bone] = frame(b - a, pole) @ frame(JOINTS[child] - JOINTS[bone], rest_pole).T


def stride(phase, stance, reach, lift):
    """Position along the path, height and heel lift of a foot. For the share `stance` it stands and moves back with the ground."""
    phase %= 1.
    if phase < stance:
        share = phase / stance; return reach * (1 - 2 * share), 0., .75 * smooth(.62, 1., share) - .18 * (1 - smooth(0., .16, share))
    share = (phase - stance) / (1 - stance); height = math.sin(math.pi * share)
    return -reach * math.cos(math.pi * share), lift * height, .75 * (1 - share) ** 1.5 - .18 * share ** 3


def steps(pose, phase, stance, reach, lift, width=.085):
    for side, sign, offset in (('left', 1, 0.), ('right', -1, .5)):
        z, y, heel = stride(phase + offset, stance, reach, lift); pose.feet[side] = ((sign * width, y, z), heel, sign * .08); pose.knees[side] = (sign * .05, .1, 1.)


def aim(pose, low=False):
    """The weapon at the shoulder and the eye behind the sight. A machine gun fires from the hip, or from the knee."""
    if pose.weapon == 'machine_gun':
        pose.grip = np.array((-.235, 1.08, .10)); pose.gun = rotation(.02, .06); pose.chest = rotation(.12, -.45); pose.neck = rotation(.05, -.1); pose.head = rotation(.05)
        pose.elbows['right'] = (-.6, -.5, -1.)
    else:
        pose.grip = np.array((-.075, 1.445, .315)); pose.gun = rotation(0., .0); pose.chest = rotation(.09, -.62); pose.neck = rotation(.16, -.3); pose.head = rotation(.10, -.06, .16)
        pose.elbows['right'] = (-1., -.75, 0.); pose.elbows['left'] = (.3, -1., 0.)
    if not low: pose.feet = dict(left=((.12, 0, .23), 0., .1), right=((-.13, 0, -.22), 0., -.5)); pose.pelvis[1] = .90


def lower(pose, offset):
    """Moves the upper body and the weapon together."""
    pose.pelvis = pose.pelvis + offset; pose.grip = pose.grip + offset


def bent(pose, angle):
    """Bends the body forward at the waist. The weapon keeps its place at the chest."""
    turned = turn(X, angle); waist = pose.pelvis + JOINTS['spine'] - JOINTS['pelvis']
    pose.chest, pose.gun = turned @ pose.chest, turned @ pose.gun; pose.grip = waist + turned @ (pose.grip - waist)


def kneel(pose):
    lower(pose, (0, .50 - pose.pelvis[1], -.03))
    pose.feet = dict(left=((.13, 0, .31), 0., .1), right=((-.13, .0, -.45), 1.15, -.12)); pose.knees = dict(left=(.12, .5, 1.), right=(-.2, -.6, 1.))


def figure_pose(action, member, weapon, time):
    """The pose of one figure of the squad. Loops start and end alike; the figures move out of step."""
    offset = member * 1.7 / math.tau; wave = math.sin(math.tau * (time + offset)); pose = Pose(weapon); gunner = weapon == 'machine_gun'
    if gunner: pose.grip, pose.gun = np.array((-.215, 1.10, .12)), rotation(.38, .32)
    kick = math.sin(math.pi * min(1., time * 3)) if time < 1 / 3 else 0.
    yaw = 0.
    if action == 'idle':
        yaw = RESTING_YAW[member]; pose.grip = pose.grip + (0, .004 * wave, 0); pose.chest = rotation(.04 + .008 * wave, -.35)
        look = .45 * math.sin(math.tau * (time + offset)); pose.neck = rotation(.04, look * .4 - .05); pose.head = rotation(.03, look)
    elif action in ('walk', 'run', 'crouch_walk'):
        phase = time + offset; sway = math.sin(math.tau * phase); bob = abs(math.cos(math.tau * phase))
        if action == 'walk':
            steps(pose, phase, .6, .40, .10); lower(pose, (0, -.035 + .022 * (1 - bob), .02)); pose.chest = rotation(.09, -.28 + .07 * sway); pose.neck = rotation(.05, -.08)
        elif action == 'run':
            steps(pose, phase, .36, .47, .27); lower(pose, (0, -.085 + .055 * bob, .03)); pose.chest = rotation(.30, -.10 + .16 * sway)
            pose.neck = rotation(.12); pose.head = rotation(.04)
            pose.grip, pose.gun = np.array((-.15, 1.08 + .04 * bob, .27)), rotation(-.32 if not gunner else -.1, .85 if not gunner else .5)
        else:
            steps(pose, phase, .6, .31, .09, .11); lower(pose, (0, -.225 + .02 * (1 - bob), -.06)); bent(pose, .5); pose.neck = rotation(.36, -.05); pose.head = rotation(.12)
    elif action in ('aim', 'fire'):
        aim(pose); pose.grip = pose.grip + (0, .003 * wave * (action == 'aim'), -.035 * kick); pose.gun = turn(X, -.05 * kick) @ pose.gun; pose.chest = turn(X, -.05 * kick) @ pose.chest
    elif action == 'reload':
        base = pose.grip; share = smooth(0, .15, time) * (1 - smooth(.85, 1, time))
        pose.grip = mix(base, (-.17, 1.20, .26), share); pose.gun = turn(Y, .25 * share) @ pose.gun @ rotation(-.75 * share, 0, -.55 * share); pose.head = rotation(.02 + .32 * share, .12 * share)
        # Foregrip, magazine, pouch, magazine, foregrip.
        at = lambda local: pose.grip + pose.gun @ np.asarray(local, float)
        stops = ((0, at(GRIPS[weapon][0])), (.15, at(GRIPS[weapon][0])), (.30, at((0, -.12, .115))), (.48, np.array((.10, 1.10, .20))), (.68, at((0, -.13, .12))), (.78, at((0, -.10, .11))),
                 (.90, at(GRIPS[weapon][0])), (1, at(GRIPS[weapon][0])))
        for (start, a), (end, b) in zip(stops, stops[1:]):
            if start <= time <= end: pose.hands['left'] = mix(a, b, smooth(start, end, time)); break
    elif action == 'hit':
        jolt = math.sin(math.pi * time); lower(pose, (0, -.10 * jolt, -.05 * jolt)); side = 1 if member % 2 else -1
        pose.chest = rotation(.04 - .20 * jolt, -.35 + .3 * side * jolt, .18 * side * jolt); pose.neck = rotation(.05 + .1 * jolt); pose.head = rotation(.02 + .35 * jolt, .2 * side * jolt)
    elif action in ('suppression', 'cover', 'crouch_fire'):
        if action == 'crouch_fire':
            aim(pose, True); kneel(pose); pose.grip = pose.grip + (0, 0, -.03 * kick); pose.gun = turn(X, -.05 * kick) @ pose.gun; pose.chest = turn(X, -.04 * kick) @ pose.chest
        elif action == 'cover':
            yaw = RESTING_YAW[member] * .6; look = max(0., wave) ** 3; kneel(pose); bent(pose, .24 - .18 * look); pose.neck = rotation(.25 - .15 * look, -.1)
            pose.head = rotation(.18 - .16 * look, .35 * math.sin(math.tau * (time + offset) * 1) * look)
        else:
            yaw = RESTING_YAW[member] * .4; kneel(pose); pose.pelvis[1] -= .03; pose.grip[1] -= .03; bent(pose, .62 + .03 * wave + .06 * (member % 2)); pose.neck = rotation(.95); pose.head = rotation(.85 + .05 * wave)
    elif action == 'pinned':
        breath = .006 * wave; up = member % 2 == 0
        pose.pelvis = np.array((0, .125, -.22)); pose.pelvis_turn = rotation(1.52); pose.chest = rotation(1.33 + breath); pose.neck = rotation(.95 if up else 1.30)
        pose.head = rotation((.42 if up else 1.12) + .04 * wave, .12 * wave)
        pose.grip = np.array((-.12, .165, .52)) if not gunner else np.array((-.15, .165, .47)); pose.gun = rotation(-.01, .03)
        pose.elbows = dict(left=(1., -.6, .1), right=(-1., -.6, .1))
        spread = .16 + .05 * (member % 3)
        pose.feet = dict(left=((spread, .0, -.99), 1.35, .5), right=((-.18, .0, -.97), 1.35, -.5)); pose.knees = dict(left=(1., -.12, 0), right=(-1., -.12, 0))
    elif action == 'death':
        fall = smooth(0, .67, time) ** 1.4; ahead = 1 if member % 2 == 0 else -1; sink = math.sin(math.pi * fall) * .10
        pose.pelvis = mix((0, .925, 0), (0, .125, .12 * ahead), fall) - (0, sink, 0) + (0, 0 if ahead > 0 else .09 * fall, 0); pose.pelvis_turn = rotation(1.5 * ahead * fall, .25 * ahead * fall)
        pose.chest = rotation(.04 + ((1.46 if ahead > 0 else -1.28) - .04) * fall, -.35 + (.35 + .2 * ahead) * fall, .1 * fall); pose.neck = rotation(.05 + 1.45 * ahead * fall, .3 * fall)
        pose.head = rotation(.02 + 1.42 * ahead * fall, .55 * fall)
        start = Pose(weapon); toes = 1.35 if ahead > 0 else -1.25
        for side, sign in (('left', 1), ('right', -1)):
            place, _, turned = start.feet[side]; end = (sign * (.17 + .05 * (sign > 0)), 0. if ahead > 0 else .07, -.78 if ahead > 0 else .70 - .10 * (sign > 0))
            pose.feet[side] = (tuple(mix(place, end, smooth(.15, 1, fall))), toes * smooth(.2, 1, fall), turned + sign * .45 * fall); pose.knees[side] = (sign * (.2 + fall), .1, 1 - .6 * fall)
        # The weapon slips out of the hands and lies flat on the ground beside the figure.
        slip = smooth(.25, .95, fall); pose.gun = turn(Y, .5 * slip) @ turn(X, .55 * (1 - slip)) @ turn(Y, .5 * (1 - slip)) @ turn(Z, 1.5 * slip)
        pose.grip = mix(pose.grip + (0, -.35 * fall, .1 * ahead * fall), (-.50, .035 if not gunner else .07, .30 * ahead), slip)
        grips = {side: pose.grip + pose.gun @ pose.hold[side] for side in ('left', 'right')}
        # Loose arms: beside the head when the figure falls forward, beside the hips when it falls back.
        reach = {'left': np.array((.40, .05, .12 * ahead + .52 * ahead)), 'right': np.array((-.36, .05, .12 * ahead + (.42 if ahead > 0 else -.02)))}
        for side in ('left', 'right'):
            loose = smooth(.2, .75, fall); target = mix(grips[side], reach[side], loose); target[1] = max(target[1], .05); pose.hands[side] = target
        pose.elbows = dict(left=mix(pose.elbows['left'], (1., .1, 0), fall), right=mix(pose.elbows['right'], (-1., .1, 0), fall))
    result = pose.solve()
    if yaw:
        around = turn(Y, yaw); result = {bone: (around @ r, around @ p) for bone, (r, p) in result.items()}
    return result


def bind_pose(weapon): return Pose(weapon).solve() if weapon != 'machine_gun' else figure_pose('hit', 0, weapon, 0)


def apply(pose, positions, normals, weights):
    """Moves the modelled figure. Used for the bind pose and for pictures; the game does the same with its own code."""
    turns = np.array([pose[bone][0] for bone in BONES]); origins = np.array([JOINTS[bone] for bone in BONES]); places = np.array([pose[bone][1] for bone in BONES])
    moved = np.einsum('vb,bij,vbj->vi', weights, turns, positions[:, None] - origins[None]) + weights @ places
    turned = np.einsum('vb,bij,vj->vi', weights, turns, normals)
    return moved, turned / np.linalg.norm(turned, axis=1, keepdims=True)


def to_game(points, member):
    """Metres of one figure to the normalised space of the squad mesh, where the ground is at -0.5."""
    x, z = PLACES[member]
    return (np.asarray(points) + (x, 0, z)) / GAME_SCALE - (0, .5, 0)


assert set(PARENTS) == set(BONES)
