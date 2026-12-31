"""Poses of the Directorate soldiers. Hands follow the weapon and feet follow the ground, so nothing floats.

A pose is one rotation and one position for each bone of infantry_shapes.BONES, in metres in the frame of the figure.
Only NumPy is needed.
"""
import math
import numpy as np
from infantry_shapes import BONES, FOREARM, GRIPS, JOINTS, MORTAR_CARRIED, MORTAR_MIDDLE, PARENTS, SHIN, SLUNG, THIGH, UPPER_ARM, smooth, turn, unit

ACTIONS = ('idle', 'walk', 'run', 'aim', 'fire', 'reload', 'hit', 'suppression', 'death', 'cover', 'pinned', 'crouch_fire', 'crouch_walk',
           'sprint', 'crouch_run', 'crawl', 'step_left', 'step_right', 'step_back', 'turn_left', 'turn_right', 'idle_check', 'idle_radio', 'idle_kneel',
           'prone_fire', 'launcher_aim', 'crouch_reload', 'prone_reload', 'signal', 'hit_ahead', 'hit_left', 'hit_right',
           'fall_ahead', 'fall_back', 'fall_left', 'fall_right', 'blown_ahead', 'blown_back')
LOOPS = ('idle', 'walk', 'run', 'aim', 'suppression', 'cover', 'pinned', 'crouch_walk', 'sprint', 'crouch_run', 'crawl', 'step_left', 'step_right', 'step_back', 'turn_left', 'turn_right', 'launcher_aim')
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
        self.tube = None                              # place and direction of the launcher when it is not on the back
        self.hold = dict(left=np.array(GRIPS[weapon][0]), right=RIGHT_GRIP)

    def solve(self):
        turns, places = {}, {}
        turns['pelvis'], places['pelvis'] = self.pelvis_turn, self.pelvis

        def attach(bone, parent): places[bone] = places[parent] + turns[parent] @ (JOINTS[bone] - JOINTS[parent])
        attach('spine', 'pelvis'); turns['spine'] = self.chest
        attach('neck', 'spine'); turns['neck'] = self.neck
        attach('head', 'neck'); turns['head'] = self.head
        places['weapon'], turns['weapon'] = np.asarray(self.grip, float), self.gun
        attach('launcher', 'spine'); turns['launcher'] = self.chest
        if self.tube is not None: places['launcher'], turns['launcher'] = np.asarray(self.tube[0], float), self.tube[1] @ SLUNG.T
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


def turning(pose, phase, direction):
    """Steps on the spot. A standing foot keeps its place on the ground while the soldier turns around himself."""
    for side, sign, offset in (('left', 1, 0.), ('right', -1, .5)):
        share, y, _ = stride(phase + offset, .6, 1., .07); angle = direction * share * TURN * .3
        x, _, z = turn(Y, angle) @ np.array((sign * .11, 0, sign * .04))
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


def flat(pose, gunner, raised=0., wave=0.):
    """Lying on the stomach behind the weapon. `raised` lifts the shoulders to look over the sight."""
    pose.pelvis = np.array((0, .125, -.22)); pose.pelvis_turn = rotation(1.52); pose.chest = rotation(1.33 - .20 * raised + .006 * wave); pose.neck = rotation(.95 - .30 * raised)
    pose.head = rotation(.42 - .36 * raised + .04 * wave, .12 * wave * (1 - raised), .14 * raised)
    pose.grip = (np.array((-.12, .165, .52)) if not gunner else np.array((-.15, .165, .47))) + np.array((.03, .075, -.05)) * raised; pose.gun = rotation(-.01, .03)
    pose.elbows = dict(left=(1., -.6, .1), right=(-1., -.6, .1))
    pose.knees = dict(left=(1., -.12, 0), right=(-1., -.12, 0))


def lying_feet(pose, member):
    spread = .16 + .05 * (member % 3)
    pose.feet = dict(left=((spread, .0, -.99), 1.35, .5), right=((-.18, .0, -.97), 1.35, -.5))


def load(pose, time, lying=False):
    """A new magazine from the belt, or a new belt under the opened cover of the machine gun."""
    base, weapon = pose.grip.copy(), pose.weapon; share = smooth(0, .15, time) * (1 - smooth(.85, 1, time)); gunner = weapon == 'machine_gun'
    grip = GRIPS[weapon][0]; at = lambda local: pose.grip + pose.gun @ np.asarray(local, float)
    if lying:
        pose.grip = base + np.array((.0, .03, -.04)) * share; pose.gun = pose.gun @ rotation(0, 0, (-.55 if not gunner else -.1) * share); pose.head = pose.head @ rotation(.18 * share, .15 * share)
        pouch = np.array((.30, .10, .18))
    else:
        low = pose.pelvis - (0, .925, 0)
        pose.grip = mix(base, np.array((-.17, 1.20, .26)) + low, share); pose.gun = turn(Y, .25 * share) @ pose.gun @ (rotation(-.75 * share, 0, -.55 * share) if not gunner else rotation(-.30 * share, 0, .1 * share)); pose.head = pose.head @ rotation(.32 * share, .12 * share)
        pouch = np.array((.10, 1.10, .20)) + low
    if gunner: stops = ((0, at(grip)), (.12, at(grip)), (.24, at((.02, .13, .16))), (.32, at((.02, .20, .05))), (.48, pouch + (.06, 0, -.03)), (.66, at((.05, .10, .10))), (.74, at((.02, .20, .06))), (.82, at((.02, .12, .14))), (.92, at(grip)), (1, at(grip)))
    else: stops = ((0, at(grip)), (.15, at(grip)), (.30, at((0, -.12, .115))), (.48, pouch), (.68, at((0, -.13, .12))), (.78, at((0, -.10, .11))), (.90, at(grip)), (1, at(grip)))
    for (start, a), (end, b) in zip(stops, stops[1:]):
        if start <= time <= end: pose.hands['left'] = mix(a, b, smooth(start, end, time)); break


def tumble(pose, way, share, start):
    """Falls to the ground in a direction: ahead or back over the knees, or over one side. `share` runs from 0 to 1."""
    gunner = pose.weapon == 'machine_gun'; side = {'left': 1, 'right': -1}.get(way, 0); ahead = {'ahead': 1, 'back': -1}.get(way, 0)
    if side:
        # Over the hip onto the side, and a little onto the stomach.
        body = lambda angle, twist: turn(Z, -side * angle) @ turn(Y, -side * twist)
        pose.pelvis = mix((0, .925, 0), (side * .30, .165, -.04), share) - (0, .10 * math.sin(math.pi * share), 0); pose.pelvis_turn = body(1.50 * share, -.30 * share)
        pose.chest = body(.04 + 1.44 * share, -.40 * share) @ rotation(.04 + .18 * share, -.35 * (1 - share)); pose.neck = body(1.36 * share, -.3 * share) @ rotation(.05 + .1 * share); pose.head = body(1.50 * share, -.3 * share) @ rotation(.02 + .1 * share, .3 * share)
        feet = {'left': (-side * .46, .035 + (.06 if side < 0 else 0), .16 if side > 0 else -.12), 'right': (-side * .46, .035 + (.06 if side > 0 else 0), -.12 if side > 0 else .16)}
    else:
        pose.pelvis = mix((0, .925, 0), (0, .125, .12 * ahead), share) - (0, .10 * math.sin(math.pi * share), 0) + (0, 0 if ahead > 0 else .15 * share, 0); pose.pelvis_turn = rotation(1.5 * ahead * share, .25 * ahead * share)
        pose.chest = rotation(.04 + ((1.46 if ahead > 0 else -1.28) - .04) * share, -.35 + (.35 + .2 * ahead) * share, .1 * share); pose.neck = rotation(.05 + 1.45 * ahead * share, .3 * share)
        pose.head = rotation(.02 + 1.42 * ahead * share, .55 * share)
        feet = {name: (sign * (.17 + .05 * (sign > 0)), 0. if ahead > 0 else .07, -.78 if ahead > 0 else .70 - .10 * (sign > 0)) for name, sign in (('left', 1), ('right', -1))}
    toes = 1.35 if ahead > 0 else -1.25 if ahead < 0 else .35
    for name, sign in (('left', 1), ('right', -1)):
        place, _, turned = start.feet[name]
        pose.feet[name] = (tuple(mix(place, feet[name], smooth(.15, 1, share))), toes * smooth(.2, 1, share), turned + sign * .45 * share * (not side)); pose.knees[name] = (sign * (.2 + share), .1, 1 - .6 * share) if not side else (sign * .2 * (1 - share), .1 * (1 - share), 1.)
    # The weapon slips out of the hands and lies flat on the ground beside the figure.
    slip = smooth(.25, .95, share); drop = np.array((-.50, .035 if not gunner else .07, .30 * ahead)) if not side else np.array((side * .55, .035 if not gunner else .07, .62))
    pose.gun = turn(Y, .5 * slip) @ turn(X, .55 * (1 - slip)) @ turn(Y, .5 * (1 - slip)) @ turn(Z, 1.5 * slip); pose.grip = mix(pose.grip + (0, -.35 * share, .1 * ahead * share), drop, slip)
    grips = {name: pose.grip + pose.gun @ pose.hold[name] for name in ('left', 'right')}
    if ahead < 0:
        # Nobody can lie on the launcher. It slides off the back.
        free = smooth(.1, .8, share); spine = pose.pelvis + pose.pelvis_turn @ (JOINTS['spine'] - JOINTS['pelvis']); hung = pose.chest @ SLUNG; u, _, v = np.linalg.svd(mix(hung, rotation(0, .35), free))
        pose.tube = (mix(spine + pose.chest @ (JOINTS['launcher'] - JOINTS['spine']), (.62, .07, -.45), free), u @ v)
    # Loose arms: beside the head when the figure falls forward, beside the hips when it falls back, in front of it on the side.
    if side: reach = {'left': np.array((side * .92, .07, .40 if side > 0 else .30)), 'right': np.array((side * .92, .07, .30 if side > 0 else .40))}
    else: reach = {'left': np.array((.40, .05, .64 * ahead)), 'right': np.array((-.36, .05, .12 * ahead + (.42 if ahead > 0 else -.02)))}
    for name in ('left', 'right'):
        target = mix(grips[name], reach[name], smooth(.2, .75, share)); target[1] = max(target[1], .05); pose.hands[name] = target
    if side: pose.elbows = dict(left=mix(pose.elbows['left'], (0, .4, 1.), share), right=mix(pose.elbows['right'], (0, .4, 1.), share))
    else: pose.elbows = dict(left=mix(pose.elbows['left'], (1., .1, 0), share), right=mix(pose.elbows['right'], (-1., .1, 0), share))


# How far an explosion throws a soldier, in metres, and the share of the action in which he touches the ground.
THROW, LANDING = 1.2, .55


def blown(pose, way, time):
    """Thrown off the feet: a jolt, a short flight with loose limbs, and a slide on the ground."""
    ahead = 1 if way == 'ahead' else -1; share = smooth(0, LANDING, time) ** .8; tumble(pose, way, share, Pose(pose.weapon))
    flight = max(0., 1 - (time / LANDING * 2 - 1) ** 2) if time < LANDING else 0.; slide = 1 - (1 - min(1., time / .85)) ** 2; way = np.array((0, .42 * flight, ahead * THROW * slide)); spread = flight
    if pose.tube is not None: pose.tube = (pose.tube[0] + way, pose.tube[1])
    pose.pelvis = pose.pelvis + way; pose.grip = pose.grip + way * (1, 1, .8)
    for name, sign in (('left', 1), ('right', -1)):
        (x, y, z), lift, turned = pose.feet[name]; pose.feet[name] = ((x + sign * .12 * spread, y + way[1] * (1.1 if sign > 0 else .7), z + way[2]), lift, turned)
        pose.hands[name] = pose.hands[name] + way + np.array((sign * .28, .25, .10 * ahead)) * spread


def figure_pose(action, member, weapon, time, role=None):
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
        turning(pose, phase, direction); lower(pose, (0, -.045 + .02 * (1 - bob), 0)); pose.chest = rotation(.05, -.32 + .10 * direction); pose.head = rotation(.02, .30 * direction)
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
        load(pose, time)
    elif action == 'crouch_reload':
        kneel(pose); load(pose, time)
    elif action == 'prone_reload':
        flat(pose, gunner, 1.); lying_feet(pose, member); load(pose, time, True)
    elif action == 'prone_fire':
        flat(pose, gunner, 1.); lying_feet(pose, member); pose.grip = pose.grip + (0, .004 * kick, -.03 * kick); pose.gun = turn(X, -.03 * kick) @ pose.gun; pose.chest = turn(X, -.03 * kick) @ pose.chest
    elif action == 'launcher_aim' and role == 'mortar_gunner':
        # The mortar stands on the ground in front of him. One hand steadies the tube, the other one is at the sight.
        kneel(pose); pose.chest = rotation(.24 + .010 * wave, -.10); pose.neck = rotation(.16, -.05); pose.head = rotation(.14, .06, .05)
        turned, foot = rotation(0, -.05), np.array((.12, 0, .86)); pose.tube = (foot + turned @ MORTAR_MIDDLE, turned @ MORTAR_CARRIED.T @ SLUNG)
        pose.hands = dict(left=foot + turned @ (.05, .50 + .004 * wave, -.03), right=foot + turned @ (-.10, .70 + .01 * wave, .08)); pose.elbows = dict(left=(.8, -.8, 0), right=(-.9, -.7, 0))
        pose.grip = np.array((.13, .74, .20)); pose.gun = turn(Z, .35) @ turn(X, 1.25)
    elif action == 'launcher_aim' and role == 'air_gunner':
        # He stands and points the tube at the sky. He leans back a little, and the rifle hangs on its sling.
        pose.chest = rotation(-.14 + .008 * wave, -.14); pose.neck = rotation(-.16, -.05); pose.head = rotation(-.22, -.03, .14)
        tube = rotation(-.62 + .010 * wave, .02 * wave); place = np.array((-.195, 1.545 + .003 * wave, .02)); pose.tube = (place, tube)
        pose.hands = dict(right=place + tube @ (0, -.150, .03), left=place + tube @ (0, -.150, .23)); pose.elbows = dict(left=(.55, -1., .1), right=(-.6, -1., -.1))
        pose.grip = np.array((.15, 1.10, .16)); pose.gun = turn(Z, .35) @ turn(X, 1.25)
    elif action == 'launcher_aim':
        # The tube lies on the right shoulder, both hands hold its grips and the rifle hangs on its sling.
        kneel(pose); pose.chest = rotation(.02 + .008 * wave, -.12); pose.neck = rotation(.10, -.08); pose.head = rotation(.05, -.05, .16)
        tube = rotation(-.02 + .006 * wave, .0); place = np.array((-.205, 1.085 + .003 * wave, .13)); pose.tube = (place, tube)
        pose.hands = dict(right=place + tube @ (0, -.145, .03), left=place + tube @ (.0, -.145, .23)); pose.elbows = dict(left=(.55, -1., .1), right=(-.6, -1., -.1))
        pose.grip = np.array((.13, .74, .20)); pose.gun = turn(Z, .35) @ turn(X, 1.25)
    elif action == 'signal':
        # The arm goes up and points ahead twice.
        share = smooth(0, .22, time) * (1 - smooth(.80, 1, time)); grasp = pose.grip + pose.gun @ pose.hold['left']; wave_ahead = .5 - .5 * math.cos(math.tau * 2 * min(1., max(0., (time - .2) / .6)))
        pose.hands['left'] = mix(grasp, mix((.30, 1.86, .10), (.24, 1.56, .52), wave_ahead), share) + np.array((.16, 0, .12)) * 4 * share * (1 - share); pose.elbows['left'] = tuple(mix(pose.elbows['left'], (1., -.3, -.1), share)); pose.head = pose.head @ rotation(0, .35 * share)
    elif action in ('hit_ahead', 'hit_left', 'hit_right'):
        # Pushed in this direction, with one step to keep the balance.
        jolt = math.sin(math.pi * time); push = {'hit_ahead': (0, 1), 'hit_left': (1, 0), 'hit_right': (-1, 0)}[action]; lower(pose, (.09 * push[0] * jolt, -.09 * jolt, .09 * push[1] * jolt))
        pose.chest = rotation(.04 + .34 * push[1] * jolt, -.35 + .1 * push[0] * jolt, -.30 * push[0] * jolt); pose.neck = rotation(.05 - .15 * push[1] * jolt); pose.head = rotation(.02 - .25 * push[1] * jolt, 0, .22 * push[0] * jolt)
        name = 'left' if push[0] > 0 or push[1] and member % 2 else 'right'; (x, _, z), lift, turned = pose.feet[name]; pose.feet[name] = ((x + .14 * push[0] * jolt, .05 * math.sin(math.tau * time) ** 2, z + .16 * push[1] * jolt), lift, turned)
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
        tumble(pose, 'ahead' if member % 2 == 0 else 'back', smooth(0, .67, time) ** 1.4, Pose(weapon))
    elif action.startswith('fall_'): tumble(pose, action[5:], smooth(0, .67, time) ** 1.4, Pose(weapon))
    elif action.startswith('blown_'): blown(pose, action[6:], time)
    if role == 'mortar_gunner' and (action in ('pinned', 'crawl', 'prone_fire', 'prone_reload') or action == 'death' or action.startswith(('fall_', 'blown_'))):
        # Nobody lies flat with a mortar on the back. It lies beside him, or slides there while he falls.
        beside = turn(Y, 1.087) @ turn(Z, math.pi / 2); place = pose.pelvis * (1, 0, 1) + (-.62 if action == 'fall_left' else .62, .20, -.33) + beside @ MORTAR_MIDDLE; turned = beside @ MORTAR_CARRIED.T @ SLUNG
        free = smooth(.1, .5, time) if action not in ('pinned', 'crawl', 'prone_fire', 'prone_reload') else 1.; spine = pose.pelvis + pose.pelvis_turn @ (JOINTS['spine'] - JOINTS['pelvis']); u, _, v = np.linalg.svd(mix(pose.chest @ SLUNG, turned, free))
        pose.tube = (mix(spine + pose.chest @ (JOINTS['launcher'] - JOINTS['spine']), place, free), u @ v)
    if weapon == 'marksman_rifle':
        # The long barrel stays above the ground, and the far hand still reaches it.
        if action == 'suppression': pose.gun = turn(X, -.38) @ pose.gun
        elif action == 'crawl': pose.grip = pose.grip - (0, 0, .04)
    if role == 'medic': carry(pose, action, time)
    elif role in ('engineer', 'rifleman', 'breacher', 'assault') and action == 'launcher_aim': build(pose, (time + offset) % 1)
    elif role == 'wounded' and action == 'launcher_aim': wounded(pose, time)
    result = pose.solve()
    if yaw:
        around = turn(Y, yaw); result = {bone: (around @ r, around @ p) for bone, (r, p) in result.items()}
    return result


def carry(pose, action, time):
    """The medic has the case in the right hand, and the left one is free."""
    if action in ('pinned', 'crawl', 'prone_fire', 'prone_reload') or action == 'death' or action.startswith(('fall_', 'blown_')):
        pose.grip = pose.grip + (0, .07 if action[0] in 'pc' else .05 * smooth(.25, .95, time), 0); return
    if action == 'launcher_aim':
        # On one knee over the wounded soldier, with the case beside it.
        work = math.sin(math.tau * 2 * time); press = math.sin(math.tau * time)
        kneel(pose); pose.pelvis[2] += .02; pose.chest = rotation(.62 + .02 * press, .04 * press); pose.neck = rotation(.62); pose.head = rotation(.60, .10 * press)
        pose.hands = dict(left=np.array((.07 + .03 * work, .36 + .015 * press, .55)), right=np.array((-.09, .37 + .025 * work, .53 - .03 * press))); pose.elbows = dict(left=(1., -.3, -.2), right=(-1., -.3, -.2))
        pose.grip = np.array((.52, .285, .16)); pose.gun = rotation(0, .5); return
    if action == 'step_back':
        # Bent down, both hands at the straps of the soldier behind whom he walks. The case hangs at his back.
        lower(pose, (0, -.17, -.06)); pose.chest = rotation(.78, 0); pose.neck = rotation(.35); pose.head = rotation(.20)
        pose.hands = dict(left=np.array((.15, .47, .47)), right=np.array((-.15, .47, .47))); pose.elbows = dict(left=(1., .1, -.6), right=(-1., .1, -.6))
        pose.grip = pose.pelvis + (-.27, .06, -.16); pose.gun = rotation(-.35, .2); return
    low = action in ('cover', 'suppression', 'crouch_fire', 'crouch_reload', 'idle_kneel') and pose.pelvis[1] < .7; swing = 0.
    if action in GAITS: swing = math.sin(math.tau * time) * {'run': .22, 'sprint': .26, 'crouch_run': .16}.get(action, .10)
    shoulder = lambda side: pose.pelvis + pose.chest @ (JOINTS['upperarm_' + side] - JOINTS['pelvis'])
    if low:
        # The case stands on the ground beside the knee.
        pose.grip = np.array((-.36, .285, pose.pelvis[2] + .18)); pose.hands['right'] = pose.pelvis + (-.15, .06, .20)
    else: pose.grip = shoulder('right') + (-.10, -.50, .04 - .5 * swing)
    pose.gun = rotation(.5 * swing, .05); pose.elbows['right'] = (-1., -.2, -.8)
    if pose.hands['left'] is None or action.endswith('reload'):
        pose.hands['left'] = shoulder('left') + (np.array((.08, -.52, .10 + swing)) if action not in ('run', 'sprint', 'crouch_run') else np.array((.03, -.30, .28 + swing))) if not low else np.array((.16, .56, pose.pelvis[2] + .36))
        pose.elbows['left'] = (.5, -.5, -1.)


def build(pose, time):
    """These two have no launcher. They bend down for a load, lift it, set it down ahead and press it on, with the rifle on the back."""
    low = smooth(.86, 1, time) + 1 - smooth(.10, .34, time); up = smooth(.10, .34, time) * (1 - smooth(.50, .66, time)); ahead = 1 - low - up; press = ahead * math.sin(math.tau * 3 * time)
    lower(pose, (0, -.20 * low - .04 * up - .13 * ahead, -.12 * low - .02 * up - .02 * ahead)); pose.feet = dict(left=((.17, 0., .13), 0., .25), right=((-.17, 0., -.14), 0., -.35))
    pose.chest = rotation(.98 * low + .16 * up + .66 * ahead + .05 * press, .10 * low); pose.neck = rotation(.30 * low + .10 * up + .28 * ahead); pose.head = rotation(.14 * low + .10 * up + .22 * ahead)
    middle = low * np.array((0, .23, .42)) + up * np.array((0, 1.02, .40)) + ahead * np.array((0, .52 - .025 * press, .60))
    pose.hands = dict(left=middle + (.15, 0, 0), right=middle - (.15, 0, 0)); pose.elbows = dict(left=(1., -.2, -.7), right=(-1., -.2, -.7))
    turned = pose.chest @ turn(Z, .6) @ turn(X, 1.45); pose.gun = turned; pose.grip = pose.pelvis + pose.chest @ np.array((-.10, .22, -.27))


def wounded(pose, time):
    """Flat on the back with the rifle on the chest. The breath goes fast and the head turns."""
    breath = math.sin(math.tau * 2 * time); look = math.sin(math.tau * time)
    tumble(pose, 'back', 1., Pose(pose.weapon)); pose.chest = rotation(.02 * breath - .02) @ pose.chest; pose.head = pose.head @ rotation(0, .22 * look - .3)
    (x, y, z), lift, turned = pose.feet['left']; pose.feet['left'] = ((x, 0., .42), 0., .25); pose.knees['left'] = (.35, 1., .3)
    pose.grip = np.array((-.02, .43 + .006 * breath, -.30)); pose.gun = rotation(0, 2.75) @ turn(Z, 1.45)
    pose.hands = dict(left=np.array((.13, .37 + .006 * breath, -.18)), right=np.array((-.10, .42 + .006 * breath, -.30))); pose.elbows = dict(left=(1., .1, .2), right=(-1., .1, .2))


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
