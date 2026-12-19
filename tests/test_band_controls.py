"""Verify control units against known ink edges and measured triangle phases."""
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import paintmesh
import weave


class BandControls(unittest.TestCase):
    def setUp(self):
        self.pixels=np.zeros((375,312,4),np.uint8)
        self.pixels[20:-20,30:-30]=[32,35,40,255]
        self.pixels[23:-23,33:-33]=[228,228,236,255]

    def mesh(self,rows=3,**settings):
        image=Image.fromarray(self.pixels)
        m=paintmesh.generate(image,'头发',rows,category='hair',**settings)
        verified,stats=weave.candidate(m,self.pixels[:,:,3],None)
        self.assertEqual((stats['lost'],stats['empty']),(0,0))
        return verified

    def side(self,mesh,tag):
        q,_,edges,c=mesh
        p=q[np.unique(edges[c==tag])]
        return p[(p[:,1]>72)&(p[:,1]<291)&(p[:,0]<146)]

    def test_two_rows_use_both_edges_of_ink(self):
        m=self.mesh(2,contact_offset=3.,outer_distance=12.,inner_distance=40.)
        self.assertAlmostEqual(np.median(self.side(m,'outer')[:,0]),30.-12.,delta=.5)
        self.assertAlmostEqual(np.median(self.side(m,'rim')[:,0]),33.+3.,delta=.5)
        self.assertFalse('inner' in m[3])

    def test_three_rows_use_independent_contact_gaps(self):
        m=self.mesh(3,contact_offset=2.,outer_distance=14.,inner_distance=8.)
        left=np.median(self.side(m,'outer')[:,0])
        mid=np.median(self.side(m,'rim')[:,0])
        right=np.median(self.side(m,'inner')[:,0])
        self.assertAlmostEqual(mid,33.+2.,delta=.5)
        self.assertAlmostEqual(mid-left,14.,delta=.5)
        self.assertAlmostEqual(right-mid,8.,delta=.5)

    def test_straight_rails_hit_opposite_midpoints(self):
        for rows in (2,3):
            m=self.mesh(rows)
            y=np.sort(self.side(m,'rim')[:,1])
            self.assertGreater(len(y),7)
            for tag in (['outer','inner'] if rows==3 else ['outer']):
                side=self.side(m,tag)[:,1]
                mids=.5*(y[1:]+y[:-1])
                err=np.min(abs(mids[:,None]-side[None,:]),axis=1)/np.diff(y)
                self.assertLess(np.percentile(err,75),.12)

    def test_texture_weight_changes_only_interior_guides(self):
        self.pixels[65:302,78:247,:3]=[115,116,122]
        self.pixels[80:235,98:222,:3]=[181,172,162]
        meshes=[self.mesh(texture_weight=w) for w in (0.,.5,1.,2.)]
        counts=[np.count_nonzero(m[3]=='guide') for m in meshes]
        self.assertEqual(counts[0],0)
        self.assertTrue(np.all(np.diff(counts)>0))
        for m in meshes[1:]:
            np.testing.assert_allclose(self.side(m,'rim'),self.side(meshes[0],'rim'))


if __name__=='__main__':
    unittest.main()
