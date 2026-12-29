"""Checks how a retained master is replaced."""
import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from retained_candidate import preserve


class RetainedCandidateTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name) / 'qualified'
        self.target = Path(folder.name) / 'retained'
        self.root.mkdir()
        self.target.mkdir()
        (self.target / 'old.blend').write_bytes(b'old')
        (self.target / 'lineage.json').write_text(json.dumps({'exports': [], 'masters': [
            {'path': 'old.blend', 'sha256': hashlib.sha256(b'old').hexdigest()}]}), encoding='utf-8')

    def test_an_existing_candidate_needs_the_refresh_switch(self):
        with self.assertRaises(ValueError):
            preserve(self.target, self.root, False)

    def test_a_refresh_keeps_a_copy_of_the_previous_candidate(self):
        preserve(self.target, self.root, True)
        self.assertEqual(b'old', (self.root / 'previous-retained-candidate/old.blend').read_bytes())

    def test_a_changed_or_unknown_file_stops_the_refresh(self):
        (self.target / 'note.txt').write_text('mine', encoding='utf-8')
        with self.assertRaises(ValueError):
            preserve(self.target, self.root, True)
        (self.target / 'note.txt').unlink()
        (self.target / 'old.blend').write_bytes(b'edited')
        with self.assertRaises(ValueError):
            preserve(self.target, self.root, True)


if __name__ == '__main__':
    unittest.main()
