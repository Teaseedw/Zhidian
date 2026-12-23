"""Blank fill is independent of protected contours, guides and mirror seams."""
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import mesh
import profiles
import symmetry
import weave


def free_count(m):
    q, _, edges, _ = m
    return len(q) - len(np.unique(edges))


class BlankFill(unittest.TestCase):
    def setUp(self):
        self.pixels = np.zeros((320, 384, 4), np.uint8)
        self.pixels[10:-10, 10:-10] = [230, 160, 120, 255]

    def build(self, category='normal', **opts):
        image = Image.fromarray(self.pixels)
        m, stats = weave.build(image, '部件', dict(category=category, **opts))
        self.assertEqual((stats['lost'], stats['empty']), (0, 0))
        return m

    def test_legacy_default_and_spacing_range(self):
        self.assertEqual(profiles.from_job({})['params']['fillBlank'], 1)
        for bad in (dict(fillBlank=2), dict(fillBlank=.5), dict(fillBlank=False),
                    dict(fillSpacing=.59), dict(fillSpacing=5.01)):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                profiles.from_job(bad)
        with self.assertRaises(ValueError):
            profiles.normalize(dict(version=1, name='细线', params={},
                                    overrides={'stroke': dict(fillBlank=0)}))
        counts = [free_count(self.build(fillSpacing=s)) for s in (1, 2, 5)]
        self.assertGreater(counts[0], counts[1])
        self.assertGreater(counts[1], counts[2])
        self.assertGreater(counts[2], 0)
        self.assertEqual(free_count(self.build(fillBlank=0)), 0)

    def test_flat_fill_still_responds_to_interior_density(self):
        sparse = self.build(detail=.5)
        dense = self.build(detail=2)
        self.assertGreater(free_count(dense), free_count(sparse))
        self.assertEqual(set(map(tuple, sparse[0][np.unique(sparse[2])])),
                         set(map(tuple, dense[0][np.unique(dense[2])])))

    def test_disable_skin_ring_and_diffuse_supports(self):
        self.assertGreater(free_count(self.build('skin', fillSpacing=5)), 0)
        self.assertEqual(free_count(self.build('skin', fillBlank=0)), 0)
        self.pixels[10:-10, 10:-10, 3] = 8
        self.pixels[100:-100, 100:-100, 3] = 255
        self.assertGreater(free_count(self.build(textureWeight=0)), 0)
        self.assertEqual(free_count(self.build(textureWeight=0, fillBlank=0)), 0)

    def test_layer_and_category_control_leave_guides_intact(self):
        self.pixels[66:-66, 98:-98, :3] = [115, 105, 100]
        local = dict(version=1, name='单层', params=dict(fillBlank=0, fillSpacing=.6),
                     overrides={'hair': dict(fillBlank=1)})
        job = dict(profile=profiles.from_job(dict(fillBlank=1)),
                   layerSettings={'A': dict(profile=local, category='normal')})
        common, layers = mesh.layer_options(job, {'A': {}})
        filled = self.build(profile=common['profile'])
        bare = self.build(**layers['A'])
        self.assertGreater(free_count(filled), 0)
        self.assertEqual(free_count(bare), 0)
        self.assertIn('guide', bare[3])
        self.assertEqual(set(map(tuple, filled[0][np.unique(filled[2])])),
                         set(map(tuple, bare[0])))
        self.assertGreater(free_count(self.build('hair', profile=local)), 0)
        for a, b in zip(bare, self.build(fillBlank=0, fillSpacing=5)):
            np.testing.assert_array_equal(a, b)
        self.assertNotIn('guide', self.build(fillBlank=0, textureWeight=0)[3])

    def test_no_optional_points_on_mirror_seams(self):
        image = Image.fromarray(self.pixels)
        project = SimpleNamespace(_records={'A': dict(affine=np.array(
            [[1., 0.], [0., 1.], [300., 200.]]))})
        row = dict(id='A', path='部件')
        plan = symmetry._group([row], {'A': symmetry.describe(image, row['path'])})
        for mode in range(5):
            with self.subTest(mode=mode):
                profile = dict(version=1, name='分类', params=dict(symmetryMode=mode),
                               overrides={'normal': dict(fillBlank=0)})
                (q, *_), stats = symmetry.generate(project, {'A': row}, plan, 'A', image,
                                                    dict(category='normal', profile=profile))
                self.assertEqual((stats['lost'], stats['empty']), (0, 0))
                interior = q[((q > [50, 50]) & (q < [334, 270])).all(axis=1)]
                if mode in (0, 3):  # Four mirrored quadrants share a corner.
                    np.testing.assert_allclose(interior, [[192., 160.]])
                else:
                    self.assertEqual(len(interior), 0)


if __name__ == '__main__':
    unittest.main()
