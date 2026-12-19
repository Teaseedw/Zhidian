"""Check rail placement without redistributing project artwork."""
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import inkrail, profiles, weave


class RailPlacement(unittest.TestCase):
    def test_grid_crossing(self):
        # Both ends are painted. The third edge clips the corner of a
        # transparent pixel for far less than a typical sampling step.
        alpha = np.full((4, 5), 255, np.uint8)
        alpha[1, 2] = 0
        p = np.array([[.5, .5], [.5, 1.5], [1., .999], [1., 3.5]])
        q = np.array([[4.5, .5], [4.5, 1.5], [3., 2.999], [5., 3.5]])
        for start, end in ((p, q), (q, p)):
            self.assertEqual(inkrail.spill(alpha, start, end).tolist(),
                             [False, True, True, True])

    def _check(self, alpha, rows, d):
        rgba = np.zeros((*alpha.shape, 4), np.uint8)
        rgba[:,:,3] = alpha
        mesh, stats = weave.build(Image.fromarray(rgba), '侧刘海',
                                  dict(density=d, detail=d, rows=rows))
        q, _, edges, kinds = mesh
        rail = edges[kinds == 'rim']
        self.assertGreater(len(rail), 2)
        self.assertEqual((stats['lost'], stats['empty']), (0, 0))
        # Independent dense sampling of edges and vertices in image space.
        samples = np.linspace(q[rail[:,0]], q[rail[:,1]], 257).reshape(-1, 2)
        x, y = np.floor(samples).astype(int).T
        self.assertTrue(np.all((x>=0)&(x<alpha.shape[1])&(y>=0)&(y<alpha.shape[0])))
        self.assertTrue(np.all(alpha[y, x] > 0))
        return len(q)

    def test_bent_taper_on_translucent_paint(self):
        y, x = np.mgrid[:252, :173]
        centre = 86 + 51*np.sin(y/51.)
        width = 28 - 18*(y/252.)**2
        mask = (np.abs(x-centre)<width)&(y>=8)&(y<246)
        for rows in (2, 3):
            counts = [self._check(mask.astype(np.uint8)*112, rows, d)
                      for d in (.05, .4, 1., 5.)]
            self.assertLess(counts[0], counts[1])
            self.assertLess(counts[2], counts[3])

    def test_notched_bead(self):
        a = np.full((12,12), 255, np.uint8)
        a[:6,6:] = 0
        for rows in (2, 3):
            self._check(a, rows, .05)

    def test_dark_line_gets_one_contact_on_the_fill_side(self):
        # A solid pixel centre is not enough. Interpolate all edges and
        # verify they stay just past the visible ink-to-fill transition.
        y, x = np.mgrid[:246, :246]
        d = np.hypot(x+.5-123, y+.5-123)
        for width in (2, 4):
            rgba = np.zeros((246,246,4), np.uint8)
            rgba[d<116] = [35, 41, 49, 255]
            rgba[d<116-width] = [233, 210, 180, 255]
            for rows, density in ((2,.05), (3,.4), (3,5.)):
                mesh, _ = weave.build(Image.fromarray(rgba),'头发',dict(rows=rows,density=density))
                q, _, edges, kinds = mesh
                rail = edges[kinds=='rim']
                self.assertGreater(len(rail), 15)
                points = np.linspace(q[rail[:,0]], q[rail[:,1]], 31).reshape(-1, 2)
                depth = 116-width-np.linalg.norm(points-123,axis=1)
                self.assertGreater(np.min(depth), 0.)
                self.assertLess(np.percentile(depth,99), 2.2)

    def test_narrow_painted_lock_shares_the_spine(self):
        y,x = np.mgrid[:225, :86]
        distance = np.abs(x-42-27*np.sin(y/56.))
        rgba = np.zeros((225,86,4), np.uint8)
        rgba[distance<5] = [45,40,50,255]
        _, stroke = weave.build(Image.fromarray(rgba),'脸线',dict(rows=2))
        self.assertEqual(stroke['category'], 'stroke')
        rgba[distance<3] = [245,205,180,255]
        for rows in (2,3):
            for density in (.4,1.,5.):
                mesh, hair = weave.build(Image.fromarray(rgba),'侧刘海',dict(rows=rows,density=density))
                self.assertEqual(hair['category'], 'stroke')
                q, _, edges, kinds = mesh
                rail = edges[kinds=='rim']
                xy = q[np.unique(rail)]
                off = xy[:,0]-42.5-27*np.sin((xy[:,1]-.5)/56.)
                self.assertLess(np.abs(off).max(), 2.)
                self.assertEqual(np.sum(np.unique(rail,return_counts=True)[1]==1),2)
                self.assertTrue(np.all(np.unique(edges[kinds=='outer'],return_counts=True)[1]==2))

    def test_wider_filled_strand_keeps_both_banks(self):
        y,x = np.mgrid[:320, :110]
        distance = np.abs(x-51-31*np.sin(y/80.))
        rgba = np.zeros((320,110,4), np.uint8)
        rgba[distance<11] = [45,40,50,255]
        rgba[distance<8] = [245,205,180,255]
        mesh, hair = weave.build(Image.fromarray(rgba),'侧刘海',dict(rows=3))
        self.assertEqual(hair['category'], 'hair')
        q, _, edges, kinds = mesh
        xy = q[np.unique(edges[kinds=='rim'])]
        off = xy[:,0]-51.5-31*np.sin((xy[:,1]-.5)/80.)
        self.assertGreater(np.sum(off>5), 6)
        self.assertGreater(np.sum(off<-5), 6)

    def test_config_endpoints(self):
        for key in ('density', 'detail'):
            for value in (.05, 5.0):
                self.assertEqual(profiles.from_job({key:value})['params'][key], value)
            for invalid in (.049, 5.01):
                with self.assertRaises(ValueError):
                    profiles.from_job({key:invalid})


if __name__ == '__main__':
    unittest.main()
