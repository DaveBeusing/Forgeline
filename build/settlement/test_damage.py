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
        self.assertEqual(105 * 3 * 3, checked)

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
