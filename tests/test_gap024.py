"""Small painted pockets missed by the regular blank-fill lattice."""
import json
from pathlib import Path
import sys
import unittest

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'src'))
import weave


class GapFill(unittest.TestCase):
    def setUp(self):
        # A stripe separates two blank regions narrower than the default
        # clothing lattice. No private project or image is needed.
        pixels = np.zeros((178, 168, 4), np.uint8)
        pixels[10:168, 6:160] = [150, 179, 240, 255]
        pixels[10:168, 75:92, :3] = [10, 30, 70]
        self.image = Image.fromarray(pixels)
        self.profile = json.loads((ROOT/'profiles/chazi.json').read_text('utf-8-sig'))

    def build(self, enabled=1, spacing=None):
        self.profile['params']['fillBlank'] = enabled
        if spacing is not None:
            self.profile['overrides']['body']['fillSpacing'] = spacing
        (q, _, edges, kinds), stats = weave.build(self.image, '衣领', dict(profile=self.profile))
        self.assertEqual(stats['category'], 'body')
        self.assertEqual((stats['lost'], stats['empty']), (0, 0))
        protected = {(kind, *sorted((tuple(q[a]), tuple(q[b]))))
                     for (a, b), kind in zip(edges, kinds)}
        return protected, np.delete(q, np.unique(edges), axis=0)

    def test_fill_both_sides_without_changing_guides_or_rails(self):
        bare, off = self.build(enabled=0)
        filled, points = self.build()
        self.assertEqual(len(off), 0)
        self.assertTrue(any(kind == 'guide' for kind, *_ in bare))
        self.assertEqual(bare, filled)
        self.assertTrue(np.any(points[:, 0] < 65))
        self.assertTrue(np.any(points[:, 0] > 102))
        self.assertTrue(np.all(np.asarray(self.image)[points[:, 1].astype(int),
                                                      points[:, 0].astype(int), 3] > 0))
        self.assertGreater(len(self.build(spacing=.6)[1]), len(points))
        self.assertLess(len(self.build(spacing=5)[1]), len(points))

    def test_flat_small_layer_can_get_a_support_without_a_guide(self):
        self.image = Image.new('RGBA', (72, 72), (160, 175, 240, 255))
        bare, off = self.build(enabled=0)
        filled, points = self.build()
        self.assertEqual(len(off), 0)
        self.assertEqual(bare, filled)
        self.assertEqual(len(points), 1)
        np.testing.assert_allclose(points[0], [36, 36], atol=5)


if __name__ == '__main__':
    unittest.main()
