"""Poses of the Directorate soldiers. Hands follow the weapon and feet follow the ground, so nothing floats.

A pose is one rotation and one position for each bone of infantry_shapes.BONES, in metres in the frame of the figure.
Only NumPy is needed.
"""
import math
import numpy as np
from infantry_shapes import BONES, FOREARM, GRIPS, JOINTS, PARENTS, SHIN, THIGH, UPPER_ARM, smooth, turn, unit

ACTIONS = ('idle', 'walk', 'run', 'aim', 'fire', 'reload', 'hit', 'suppression', 'death', 'cover', 'pinned', 'crouch_fire', 'crouch_walk',
           'sprint', 'crouch_run', 'crawl', 'step_left', 'step_right', 'step_back', 'turn_left', 'turn_right', 'idle_check', 'idle_radio', 'idle_kneel')
LOOPS = ('idle', 'walk', 'run', 'aim', 'suppression', 'cover', 'pinned', 'crouch_walk', 'sprint', 'crouch_run', 'crawl', 'step_left', 'step_right', 'step_back', 'turn_left', 'turn_right')
# Share of a cycle in which a foot stands, and how far it moves to either side of the body meanwhile, in metres.
GAITS = dict(walk=(.6, .40), run=(.36, .47), sprint=(.27, .56), crouch_walk=(.6, .31), crouch_run=(.42, .42), crawl=(.6, .20), step_left=(.6, .19), step_right=(.6, .19), step_back=(.62, .28))
# Way of the body in one cycle. The game plays a cycle in exactly this distance, so that a standing foot does not slide. InfantryGaits.cs has the same numbers.
STRIDES = {gait: 2 * reach / stance for gait, (stance, reach) in GAITS.items()}
# Angle that a squad turns in one cycle, in radians.
TURN = 1.2
X, Y, Z = np.eye(3)
GAME_SCALE = 1.8
# Where the four figures stand around the squad centre, in metres (left, forward).
PLACES = ((.09, .40), (-.72, .25), (.72, -.25), (-.34, -.72))
# Soldiers who wait do not all look the same way.
RESTING_YAW = (.0, -.45, .5, .2)
RIGHT_GRIP = np.array((0, -.035, -.008))
HAND_LENGTH = .062
# Ends of the sole, ahead of the ankle.
TOE, HEEL = .198, -.092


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
            # A lifted heel turns the foot around the tip of the shoe, a lifted toe around the heel. Neither slides on the ground.
            ankle = JOINTS[foot] - np.array((JOINTS[foot][0], 0, 0)); edge = np.array((0, 0, TOE if lift > 0 else HEEL if lift < 0 else 0.))
            target = np.array((x, y, z)) + turn(Y, yaw) @ edge + turns[foot] @ (ankle - edge)
            knee, end = bend(places[thigh], target, THIGH, SHIN, self.knees[side])
            self._limb(turns, thigh, shin, places[thigh], knee, end, self.knees[side], Z)
            places[shin], places[foot] = knee, end
        return {bone: (turns[bone], places[bone]) for bone in BONES}

    @staticmethod
    def _limb(turns, first, second, start, middle, end, pole, rest_pole):
        # Both bones turn around the same axis across the limb. It keeps its side even when a bone swings past the pole.
        across = unit(np.cross(end - start, pole))
        for bone, child, a, b in ((first, second, start, middle), (second, {'forearm': 'hand', 'shin': 'foot'}[second.split('_')[0]] + '_' + second.split('_')[1], middle, end)):
            along = unit(b - a); turns[bone] = np.column_stack((along, across, np.cross(along, across))) @ frame(JOINTS[child] - JOINTS[bone], rest_pole).T


def stride(phase, stance, reach, lift):
    """Position along the path, height and heel lift of a foot. For the share `stance` it stands and moves back with the ground."""
    phase %= 1.
    if phase < stance:
        share = phase / stance; return reach * (1 - 2 * share), 0., .75 * smooth(.62, 1., share) - .18 * (1 - smooth(0., .16, share))
    share = (phase - stance) / (1 - stance); height = math.sin(math.pi * share)
    return -reach * math.cos(math.pi * share), lift * height, .75 * (1 - share) ** 1.5 - .18 * share ** 3


def steps(pose, phase, gait, lift, width=.085):
    stance, reach = GAITS[gait]
    for side, sign, offset in (('left', 1, 0.), ('right', -1, .5)):
        z, y, heel = stride(phase + offset, stance, reach, lift); pose.feet[side] = ((sign * width, y, z), heel, sign * .08); pose.knees[side] = (sign * .05, .1, 1.)


def sidesteps(pose, phase, gait, direction, lift):
    """Steps to a side or back while the body keeps looking ahead. The feet stay flat and pass each other without crossing."""
    stance, reach = GAITS[gait]
    for side, sign, offset in (('left', 1, 0.), ('right', -1, .5)):
        z, y, _ = stride(phase + offset, stance, reach, lift)
        pose.feet[side] = ((sign * (.14 if direction[0] else .09) + direction[0] * z, y, sign * .07 * abs(direction[0]) + direction[1] * z), 0., sign * .14); pose.knees[side] = (sign * .15, .1, 1.)


def turning(pose, phase, direction, place):
    """Steps on the spot. A standing foot keeps its place on the ground while the squad turns around its centre."""
    place = np.array((place[0], 0, place[1]))
    for side, sign, offset in (('left', 1, 0.), ('right', -1, .5)):
        share, y, _ = stride(phase + offset, .6, 1., .07); angle = direction * share * TURN * .3
        x, _, z = turn(Y, angle) @ (np.array((sign * .11, 0, sign * .04)) + place) - place
        pose.feet[side] = ((x, y, z), 0., sign * .14 + angle); pose.knees[side] = (sign * .15 + math.sin(angle), .1, 1.)


def between(first, second, share):
    """The pose between two others. Feet that change their place are lifted."""
    result = Pose(first.weapon)
    def turned(a, b):
        u, _, v = np.linalg.svd(a * (1 - share) + b * share); return u @ v
    for name in ('pelvis', 'grip'): setattr(result, name, mix(getattr(first, name), getattr(second, name), share))
    for name in ('pelvis_turn', 'chest', 'neck', 'head', 'gun'): setattr(result, name, turned(getattr(first, name), getattr(second, name)))
    for side, start, end in (('left', 0., .6), ('right', .4, 1.)):
        step = smooth(start, end, share); (a, lift_a, yaw_a), (b, lift_b, yaw_b) = first.feet[side], second.feet[side]
        place = mix(a, b, step) + (0, .08 * math.sin(math.pi * step), 0)
        result.feet[side] = (tuple(place), lift_a + (lift_b - lift_a) * step, yaw_a + (yaw_b - yaw_a) * step)
        result.knees[side] = tuple(mix(first.knees[side], second.knees[side], step)); result.elbows[side] = tuple(mix(first.elbows[side], second.elbows[side], share))
    return result


def resting(pose, member, time):
    """The quiet stance of a waiting soldier."""
    offset = member * 1.7 / math.tau; wave = math.sin(math.tau * (time + offset))
    pose.grip = pose.grip + (0, .004 * wave, 0); pose.chest = rotation(.04 + .008 * wave, -.35)
    look = .45 * math.sin(math.tau * (time + offset)); pose.neck = rotation(.04, look * .4 - .05); pose.head = rotation(.03, look)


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
        yaw = RESTING_YAW[member]; resting(pose, member, time)
    elif action in ('idle_check', 'idle_radio', 'idle_kneel'):
        # These begin and end in the quiet stance, so that they fit into it at any time.
        yaw = RESTING_YAW[member]; resting(pose, member, 0); share = smooth(0, .22, time) * (1 - smooth(.78, 1, time))
        if action == 'idle_check':
            base, tilt = pose.grip, share * (.75 + .25 * math.sin(math.tau * 2 * time))
            pose.grip = mix(base, (-.10, 1.20, .27), share); pose.gun = pose.gun @ rotation(-.45 * share, 0, .7 * tilt); pose.neck = pose.neck @ rotation(.22 * share); pose.head = pose.head @ rotation(.40 * share, -.12 * share)
        elif action == 'idle_radio':
            # The left hand goes to the headset. The right one keeps the weapon down.
            grasp = pose.grip + pose.gun @ pose.hold['left']; pose.gun = rotation(.20 * share) @ pose.gun; grasp = mix(grasp, pose.grip + pose.gun @ pose.hold['left'], share)
            pose.hands['left'] = mix(grasp, (.15, 1.565, .035), share) + np.array((.25, 0, .1)) * 4 * share * (1 - share); pose.elbows['left'] = tuple(mix(pose.elbows['left'], (1., -.5, .35), share)); pose.neck = pose.neck @ rotation(.08 * share); pose.head = pose.head @ rotation(.10 * share, .30 * share + .12 * share * math.sin(math.tau * 2 * time))
        else:
            low = Pose(weapon)
            if gunner: low.grip, low.gun = pose.grip.copy(), pose.gun.copy()
            kneel(low); bent(low, .16); look = .5 * math.sin(math.tau * 1.5 * time); low.neck = rotation(.12, look * .4); low.head = rotation(.06, look); pose = between(pose, low, share)
    elif action in ('walk', 'run', 'crouch_walk', 'sprint', 'crouch_run'):
        phase = time + offset; sway = math.sin(math.tau * phase); bob = abs(math.cos(math.tau * phase))
        if action == 'walk':
            steps(pose, phase, 'walk', .10); lower(pose, (0, -.035 + .022 * (1 - bob), .02)); pose.chest = rotation(.09, -.28 + .07 * sway); pose.neck = rotation(.05, -.08)
        elif action == 'run':
            steps(pose, phase, 'run', .27); lower(pose, (0, -.085 + .055 * bob, .03)); pose.chest = rotation(.30, -.10 + .16 * sway)
            pose.neck = rotation(.12); pose.head = rotation(.04)
            pose.grip, pose.gun = np.array((-.15, 1.08 + .04 * bob, .27)), rotation(-.32 if not gunner else -.1, .85 if not gunner else .5)
        elif action == 'sprint':
            steps(pose, phase, 'sprint', .36, .07); lower(pose, (0, -.105 + .07 * bob, .05)); pose.chest = rotation(.44, -.06 + .22 * sway); pose.neck = rotation(.03); pose.head = rotation(-.12)
            pose.grip, pose.gun = np.array((-.16 - .03 * sway, 1.03 + .05 * bob, .33)), rotation(-.40 if not gunner else -.15, .95 if not gunner else .6)
        elif action == 'crouch_run':
            steps(pose, phase, 'crouch_run', .18, .10); lower(pose, (0, -.215 + .035 * bob, -.05)); bent(pose, .62); pose.chest = pose.chest @ rotation(0, .10 * sway); pose.neck = rotation(.30, -.05); pose.head = rotation(.02)
        else:
            steps(pose, phase, 'crouch_walk', .09, .11); lower(pose, (0, -.225 + .02 * (1 - bob), -.06)); bent(pose, .5); pose.neck = rotation(.36, -.05); pose.head = rotation(.12)
    elif action in ('step_left', 'step_right', 'step_back'):
        phase = time + offset; bob = abs(math.cos(math.tau * phase)); back = action == 'step_back'
        sidesteps(pose, phase, action, (0, -1) if back else (1 if action == 'step_left' else -1, 0), .08); lower(pose, (0, -.055 + .02 * (1 - bob), 0)); pose.chest = rotation(.02 if back else .08, -.30)
    elif action in ('turn_left', 'turn_right'):
        phase = time + offset; bob = abs(math.cos(math.tau * phase)); direction = 1 if action == 'turn_left' else -1
        turning(pose, phase, direction, PLACES[member]); lower(pose, (0, -.045 + .02 * (1 - bob), 0)); pose.chest = rotation(.05, -.32 + .10 * direction); pose.head = rotation(.02, .30 * direction)
    elif action == 'crawl':
        # Flat on the ground, pushed by one leg after the other. The upper body swings towards the leg that is drawn up.
        phase = time + offset; sway = math.sin(math.tau * phase); wave = 0.
        pose.pelvis = np.array((.03 * sway, .135, -.22)); pose.pelvis_turn = rotation(0, .16 * sway) @ rotation(1.50); pose.chest = rotation(0, -.14 * sway) @ rotation(1.30, 0, .05 * sway); pose.neck = rotation(.98); pose.head = rotation(.46, -.08 * sway)
        pose.grip = np.array((-.12 - .02 * sway, .17, .50 + .05 * math.cos(math.tau * phase))) if not gunner else np.array((-.15, .17, .43 + .04 * math.cos(math.tau * phase))); pose.gun = rotation(-.01, .03 - .06 * sway)
        pose.elbows = dict(left=(1., -.6, .1), right=(-1., -.6, .1))
        for side, sign, late in (('left', 1, 0.), ('right', -1, .5)):
            z, y, _ = stride(phase + late, *GAITS['crawl'], .05); pose.feet[side] = ((sign * .25, y, -.84 + z), 1.30, sign * .6); pose.knees[side] = (sign * 1., -.05, .15)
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
