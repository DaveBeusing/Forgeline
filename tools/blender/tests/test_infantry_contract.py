"""Budgets, joints and poses of the soldiers. They are computed without Blender from the same functions that build the masters."""
from pathlib import Path
import sys
import unittest

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import infantry_poses as poses
import infantry_shapes as shapes

FIGURES = [(family, member, role, weapon) for family, squad in shapes.SQUADS.items() for member, (role, weapon) in enumerate(squad)]
# The weapon leaves the hands of the dead. The left hand fetches a new magazine or goes to the headset.
FALLS = tuple(action for action in poses.ACTIONS if action == 'death' or action.startswith(('fall_', 'blown_')))
FREE_HANDS = {(action, side) for action in (*FALLS, 'launcher_aim') for side in ('left', 'right')} | {(action, 'left') for action in ('reload', 'crouch_reload', 'prone_reload', 'idle_radio', 'signal')}
# The medic needs both hands, or has put the case on the ground.
CASE_DOWN = {('medic', action) for action in ('step_back', 'cover', 'suppression', 'crouch_fire', 'crouch_reload', 'idle_kneel')}


class InfantryTests(unittest.TestCase):
    def test_every_soldier_keeps_its_triangle_budget_at_every_level(self):
        for family, _, role, weapon in FIGURES:
            for detail, (least, most) in enumerate(((3000, 4500), (900, 1300), (250, 400))):
                parts = shapes.figure(role, weapon, detail, family == 'combat_engineer')
                triangles = len(shapes.Mesh().join(*parts.values()).finish()[4])
                with self.subTest(role=role, detail=detail):
                    self.assertTrue(least <= triangles <= most, triangles)

    def test_meshes_are_finite_and_follow_at_most_four_joints(self):
        for family, _, role, weapon in FIGURES:
            positions, normals, uv, weights, indices = shapes.Mesh().join(*shapes.figure(role, weapon, 0, family == 'combat_engineer').values()).finish()
            self.assertTrue(np.isfinite(positions).all() and np.isfinite(uv).all())
            np.testing.assert_allclose(np.linalg.norm(normals, axis=1), 1, atol=1e-5)
            np.testing.assert_allclose(weights.sum(1), 1, atol=1e-5)
            self.assertLessEqual((weights > 0).sum(1).max(), 4)
            self.assertTrue((uv >= 0).all() and (uv <= 1).all())
            self.assertLess(indices.max(), len(positions))

    def test_hands_hold_the_weapon_and_feet_stay_on_the_ground(self):
        for family, member, role, weapon in FIGURES:
            positions, normals, _, weights, _ = shapes.Mesh().join(*shapes.figure(role, weapon, 2, family == 'combat_engineer').values()).finish()
            for action in poses.ACTIONS:
                for time in np.linspace(0, 1, 5):
                    pose = poses.figure_pose(action, member, weapon, time, role)
                    with self.subTest(role=role, action=action, time=time):
                        for side in ('left', 'right'):
                            if (action, side) in FREE_HANDS or (role, action) in CASE_DOWN or role == 'medic' and side == 'left': continue
                            forearm = pose['hand_' + side][1] - pose['forearm_' + side][1]
                            palm = pose['hand_' + side][1] + forearm / np.linalg.norm(forearm) * poses.HAND_LENGTH
                            turned, origin = pose['weapon']
                            grip = origin + turned @ (np.array(shapes.GRIPS[weapon][0]) if side == 'left' else poses.RIGHT_GRIP)
                            self.assertLess(np.linalg.norm(palm - grip), .05)
                        if action not in FALLS:
                            self.assertGreater(poses.apply(pose, positions, normals, weights)[0][:, 1].min(), -.1)

    def test_a_standing_foot_stays_in_its_place_while_the_body_moves_on(self):
        directions = dict(step_left=(1, 0), step_right=(-1, 0), step_back=(0, -1)); times = np.linspace(0, 1, 49)
        for member, weapon in enumerate(('carbine', 'machine_gun', 'rifle', 'rifle')):
            for gait in (*poses.STRIDES, 'turn_left', 'turn_right'):
                cycle = [poses.figure_pose(gait, member, weapon, time) for time in times]
                for side in ('left', 'right'):
                    foot = 'foot_' + side; middle = np.array((shapes.JOINTS[foot][0], 0, 0)) - shapes.JOINTS[foot]
                    for edge in (poses.TOE, poses.HEEL):
                        self.check_sole(gait, member, times, np.array([pose[foot][1] + pose[foot][0] @ (middle + (0, 0, edge)) for pose in cycle]), directions.get(gait, (0, 1)))

    def check_sole(self, gait, member, times, places, direction):
        standing = places[:, 1] < .004; self.assertGreater(places[:, 1].min(), -.012, gait)
        if gait in poses.STRIDES:
            ahead, along = direction; places += np.outer(times * poses.STRIDES[gait], (ahead, 0, along))
        else:
            direction = 1 if gait == 'turn_left' else -1
            places = np.array([shapes.turn(poses.Y, direction * time * poses.TURN) @ place for time, place in zip(times, places)])
        if gait != 'crawl': self.assertGreater(standing.sum(), 4, gait)
        first = None
        for index, stands in enumerate(standing):
            if not stands: first = None; continue
            first = index if first is None else first
            with self.subTest(gait=gait, member=member, time=times[index]):
                self.assertLess(np.linalg.norm(places[index] - places[first]), .02)

    def test_the_fallen_lie_on_the_ground_in_the_direction_of_the_push(self):
        ways = dict(fall_ahead=(0, 1), fall_back=(0, -1), fall_left=(1, 0), fall_right=(-1, 0), blown_ahead=(0, 1), blown_back=(0, -1))
        for family, member, role, weapon in FIGURES:
            positions, normals, _, weights, _ = shapes.Mesh().join(*shapes.figure(role, weapon, 1, family == 'combat_engineer').values()).finish()
            for action in FALLS:
                for time in (.9, 1.):
                    pose = poses.figure_pose(action, member, weapon, time, role); body = poses.apply(pose, positions, normals, weights)[0]
                    with self.subTest(role=role, action=action, time=time):
                        self.assertTrue(-.10 < body[:, 1].min() < .02, body[:, 1].min()); self.assertLess(pose['head'][1][1], .45); self.assertLess(pose['pelvis'][1][1], .28)
                        if action in ways:
                            head = pose['head'][1]; self.assertGreater(head[[0, 2]] @ np.array(ways[action]), .5 if action.startswith('fall') else 1.2)

    def test_the_launcher_lies_on_the_shoulder_and_in_both_hands(self):
        pose = poses.figure_pose('launcher_aim', 3, 'rifle', .3); turned, origin = pose['launcher']; tube = turned @ shapes.SLUNG
        for side, grip in (('right', (0, -.145, .03)), ('left', (0, -.145, .23))):
            forearm = pose['hand_' + side][1] - pose['forearm_' + side][1]
            self.assertLess(np.linalg.norm(pose['hand_' + side][1] + forearm / np.linalg.norm(forearm) * poses.HAND_LENGTH - origin - tube @ grip), .05)
        self.assertGreater((tube @ poses.Z)[2], .95); self.assertLess(np.linalg.norm(pose['upperarm_right'][1] - origin), .25)

    def test_the_medic_reaches_the_wounded_soldier(self):
        # The places in which SquadMovement puts the second figure, seen from the medic.
        for action, ahead, turned in (('step_back', 1.1, 0.), ('launcher_aim', .55, np.pi / 2)):
            for time in np.linspace(0, 1, 7):
                medic, lying = poses.figure_pose(action, 0, 'medical_case', time, 'medic'), poses.figure_pose('launcher_aim', 1, 'rifle', time, 'wounded')
                around = shapes.turn(poses.Y, turned); body = [around @ lying[bone][1] + (0, 0, ahead) for bone in ('neck', 'spine', 'pelvis', 'upperarm_left', 'upperarm_right')]
                for side in ('left', 'right'):
                    with self.subTest(action=action, side=side, time=time):
                        self.assertLess(min(np.linalg.norm(medic['hand_' + side][1] - part) for part in body), .32)

    def test_quiet_actions_begin_and_end_in_the_quiet_stance(self):
        for member, weapon in enumerate(('carbine', 'machine_gun', 'rifle', 'rifle')):
            quiet = poses.figure_pose('idle', member, weapon, 0)
            for action in ('idle_check', 'idle_radio', 'idle_kneel'):
                for time in (0, 1):
                    pose = poses.figure_pose(action, member, weapon, time)
                    for bone in shapes.BONES: np.testing.assert_allclose(pose[bone][1], quiet[bone][1], atol=1e-6, err_msg=action)

    def test_repeating_actions_end_where_they_begin(self):
        for member, weapon in enumerate(('carbine', 'machine_gun', 'rifle', 'rifle')):
            for action in poses.LOOPS:
                first, last = (poses.figure_pose(action, member, weapon, time) for time in (0, 1))
                for bone in shapes.BONES: np.testing.assert_allclose(first[bone][1], last[bone][1], atol=1e-6, err_msg=action)


if __name__ == '__main__': unittest.main()
