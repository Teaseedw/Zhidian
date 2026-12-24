"""Force a mesh axis independently of texture, and retain legacy defaults."""
from pathlib import Path
import json
import sys
import unittest
from types import SimpleNamespace

import numpy as np
from PIL import Image
from scipy.spatial import cKDTree

root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(root/'src'))
import profiles
import symmetry
import weave


class ProfileControls(unittest.TestCase):
    def setUp(self):
        y, x = np.mgrid[:256, :212]
        dist = np.hypot(x - 99, y - 124)
        pixels = np.zeros((256, 212, 4), np.uint8)
        pixels[dist < 90] = [130, 50, 64, 255]
        pixels[dist < 87] = [246, 203, 168, 255]
        pixels[(dist < 86) & (x < 78), :3] = [128, 145, 197]
        self.img = Image.fromarray(pixels)
        self.project = SimpleNamespace(_records={'A': dict(affine=np.array(
            [[1., 0.], [0., 1.], [1200., 900.]]))})
        self.base = json.loads((root/'profiles/chazi.json').read_text('utf-8-sig'))

    def test_legacy(self):
        expected = dict(symmetryMode=0, textureWeight=2.5, contactOffset=1,
                        outerDistance=0, innerDistance=0)
        for field in expected:
            self.base['params'].pop(field, None)
        params = profiles.normalize(self.base)['params']
        self.assertEqual({k: params[k] for k in expected}, expected)
        for key, val in dict(symmetryMode=5, outerDistance=-1, textureWeight=7).items():
            with self.subTest(key=key), self.assertRaises(ValueError):
                profiles.normalize(dict(self.base, params={key: val}))

    def test_axes(self):
        box = self.img.getchannel('A').getbbox()
        for mode in (1, 2, 3, 4):
            with self.subTest(mode=mode):
                self.base['params']['symmetryMode'] = mode
                opts = dict(profile=profiles.normalize(self.base))
                mesh, stats = symmetry.generate(self.project, {'A': {'path': '面部'}},
                                                {}, 'A', self.img, opts)
                self.assertEqual('Forced' in stats['type'], mode < 4)
                if mode == 4:
                    continue
                q, t, *_ = mesh
                for d in ((0, 1) if mode == 3 else (mode - 1,)):
                    mirrored = q.copy()
                    mirrored[:, d] = box[d] + box[d+2] - mirrored[:, d]
                    diff, idx = cKDTree(q).query(mirrored)
                    self.assertLess(np.max(diff), .001)
                    self.assertEqual(set(map(tuple, np.sort(t, axis=1))),
                                     set(map(tuple, np.sort(idx[t], axis=1))))

    def test_texture(self):
        guides = [weave.build(self.img, '刘海', dict(textureWeight=weight))[1]['guides']
                  for weight in (0, 1, 3)]
        self.assertEqual(guides[0], 0)
        self.assertGreater(guides[1], 0)
        self.assertGreater(guides[2], guides[1])
