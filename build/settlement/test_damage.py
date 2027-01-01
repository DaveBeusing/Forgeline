"""Focused source-geometry checks. Does not write assets; run explicitly in the coordinated authoring slot."""
import json
import unittest
from pathlib import Path
import numpy as np
import damage
import models


class DamageGeometryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.recipes = json.loads((Path(__file__).resolve().parents[2] /
                                 'assets/source/world/authoring/settlement.kit.json').read_text(encoding='utf-8'))['models']

    def resolved(self, name):
        recipe = self.recipes[name]
        return {**self.recipes[recipe['like']], **recipe} if 'like' in recipe else recipe

    def test_every_building_appearance_and_lod_derives_without_mutating_intact_geometry(self):
        checked = 0
        forms = set()
        for name in self.recipes:
            recipe = self.resolved(name)
            if recipe['form'] not in models.FOUNDED:
                continue
            forms.add(recipe['form'])
            sources = [models.build(recipe, detail) for detail in models.levels(recipe)]
            corners = np.vstack([mesh.positions for mesh in sources[-2:]])
            lo, hi = corners.min(0), corners.max(0)
            for source in sources:
                before = [np.asarray(value).copy() for value in (source.positions, source.normals, source.uvs, source.indices, source.parts)]
                fingerprints = []
                for state in damage.STATES:
                    result = damage.derive(source, recipe, state, lo, hi)
                    positions = np.asarray(result.positions)
                    self.assertGreater(len(result.indices), 0, (name, state))
                    self.assertTrue(np.isfinite(positions).all(), (name, state))
                    self.assertTrue(np.isfinite(result.normals).all(), (name, state))
                    self.assertEqual(len(result.indices) // 3, len(result.parts))
                    # Authoring uses the intact normalization bounds; no visible fragment may enlarge those bounds.
                    self.assertTrue((positions.min(0) >= lo - .001).all(), (name, state, positions.min(0), lo))
                    self.assertTrue((positions.max(0) <= hi + .001).all(), (name, state, positions.max(0), hi))
                    again = damage.derive(source, recipe, state, lo, hi)
                    np.testing.assert_array_equal(result.positions, again.positions)
                    np.testing.assert_array_equal(result.indices, again.indices)
                    fingerprints.append((positions.tobytes(), np.asarray(result.indices).tobytes()))
                    checked += 1
                self.assertEqual(3, len(set(fingerprints)), name)
                for expected, actual in zip(before, (source.positions, source.normals, source.uvs, source.indices, source.parts)):
                    np.testing.assert_array_equal(expected, actual)
                sections = damage.collapse_sections(source, recipe, lo, hi)
                large = max((hi - lo)[[0, 2]]) >= 20 or hi[1] - lo[1] >= 18
                self.assertEqual(4 if large else 0, len(sections), name)
                for section in sections:
                    self.assertGreater(len(section.indices), 0, name)
                    self.assertTrue(np.isfinite(section.positions).all(), name)
        self.assertEqual(set(models.FOUNDED), forms)
        self.assertEqual(110 * 3 * 3, checked)

    def test_platforms_of_an_open_frame_fall_with_it(self):
        def highest(mesh, kind):
            positions = np.asarray(mesh.positions)
            return max(positions[triangle][:, 1].min()
                       for triangle, part in zip(np.asarray(mesh.indices).reshape(-1, 3), mesh.parts) if part == kind)

        recipe = self.resolved('blast_furnace')
        source = models.build(recipe, 2)
        points = np.asarray(source.positions)
        lo, hi = points.min(0), points.max(0)
        self.assertGreater(highest(source, 1), 45)
        ruined = damage.derive(source, recipe, 'ruined', lo, hi)
        # A platform stays only next to a wall that still reaches it.
        self.assertLess(highest(ruined, 1), highest(ruined, 0))
        self.assertLess(highest(ruined, 1), 30)

    def test_low_rubble_and_tall_core_keep_the_original_ground(self):
        for name in ('house_cottage', 'barn_red', 'apartment_brick', 'office', 'water_tower', 'smokestack'):
            recipe = self.resolved(name)
            source = models.build(recipe, 0)
            points = np.asarray(source.positions)
            lo, hi = points.min(0), points.max(0)
            result = np.asarray(damage.derive(source, recipe, 'rubble', lo, hi).positions)
            self.assertAlmostEqual(lo[1], result[:, 1].min())
            if hi[1] - lo[1] < 18:
                self.assertLess(result[:, 1].max(), 2)
            else:
                self.assertLessEqual(result[:, 1].max(), lo[1] + (hi[1] - lo[1]) * .4 + .001)

    def test_towers_break_from_the_top_and_keep_everything_below(self):
        def area(mesh, height):
            """Outer surface up to a height. Inner faces and fallen pieces do not count."""
            total = 0
            positions, normals = np.asarray(mesh.positions), np.asarray(mesh.normals)
            for triangle in np.asarray(mesh.indices).reshape(-1, 3):
                points = positions[triangle]
                cross = np.cross(points[1] - points[0], points[2] - points[0])
                if points[:, 1].min() > -.01 and abs(normals[triangle[0]][1]) < .6 and points[:, 1].max() <= height and np.dot(cross, normals[triangle[0]]) > 0 and \
                        np.dot(normals[triangle[0]][[0, 2]], points.mean(0)[[0, 2]]) > 0:
                    total += np.linalg.norm(cross) / 2
            return total

        for name, damaged in (('water_tower', .99), ('smokestack', .95)):
            recipe = self.resolved(name)
            source = models.build(recipe, 1)
            points = np.asarray(source.positions)
            lo, hi = points.min(0), points.max(0)
            states = {state: damage.derive(source, recipe, state, lo, hi) for state in damage.STATES}
            tops = {state: (np.asarray(mesh.positions)[:, 1].max()) / hi[1] for state, mesh in states.items()}
            self.assertLess(tops['damaged'], damaged + .011, (name, tops))
            self.assertLess(tops['ruined'], .6, (name, tops))
            self.assertLess(tops['rubble'], .3, (name, tops))
            # The break is above a third of the height, so the wall below it is whole.
            self.assertGreater(area(source, hi[1] * .33), 0, name)
            self.assertGreaterEqual(area(states['ruined'], hi[1] * .33), area(source, hi[1] * .33) - .001, name)

    def test_damage_of_a_burnt_out_house_lowers_its_walls(self):
        recipe = self.resolved('house_shell')
        source = models.build(recipe, 1)
        points = np.asarray(source.positions)
        lo, hi = points.min(0), points.max(0)
        tops = []
        for state in ('damaged', 'ruined'):
            mesh = damage.derive(source, recipe, state, lo, hi)
            walls = np.unique(np.asarray(mesh.indices).reshape(-1, 3)[np.asarray(mesh.parts) == 0])
            tops.append(np.asarray(mesh.positions)[walls, 1].max() / hi[1])
        self.assertLess(tops[0], .9)
        self.assertLess(tops[1], tops[0])

    def test_floors_of_a_ruined_office_end_in_steps(self):
        for name in ('office', 'office_low', 'office_wide', 'office_tall'):
            recipe = self.resolved(name)
            source = models.build(recipe, 1)
            points = np.asarray(source.positions)
            lo, hi = points.min(0), points.max(0)
            ruined = damage.derive(source, recipe, 'ruined', lo, hi)
            corners = np.asarray(ruined.positions)[np.asarray(ruined.indices).reshape(-1, 3)[np.asarray(ruined.parts) == 1]]
            middles, heights = corners.mean(1), {}
            for middle in middles[np.ptp(corners[:, :, 1], axis=1) < .001]:
                bay = tuple(np.floor(np.clip(middle, lo + 1.5, hi - 1.5)[[0, 2]] / 6).astype(int))
                heights[bay] = max(heights.get(bay, 0), middle[1])
            # One level height everywhere would look like a smaller, whole building with a flat roof.
            self.assertGreaterEqual(len({round(height, 1) for height in heights.values()}), 2, (name, heights))
            floors = middles[middles[:, 1] > 1]
            self.assertLess(floors[:, 1].max(), hi[1] * .85, name)

    def test_large_section_contract_on_low_detail_office_and_water_tower(self):
        for name in ('office', 'water_tower'):
            recipe = self.resolved(name)
            source = models.build(recipe, 0)
            points = np.asarray(source.positions)
            lo, hi = points.min(0), points.max(0)
            sections = damage.collapse_sections(source, recipe, lo, hi)
            self.assertEqual(4, len(sections), name)
            for section in sections:
                vertices = np.asarray(section.positions)
                self.assertGreater(len(section.indices), 0, name)
                self.assertTrue(np.isfinite(vertices).all(), name)
                self.assertTrue((vertices.min(0) >= lo - .001).all(), name)
                self.assertTrue((vertices.max(0) <= hi + .001).all(), name)


if __name__ == '__main__':
    unittest.main()
