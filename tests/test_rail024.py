"""Measure the final mesh triangles against the actual preceding rail."""
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import inkrail
import paintmesh
import weave


class RailBisectors(unittest.TestCase):
    def assert_centered(self, mesh, base, apex):
        q,t,edges,labels=mesh
        bases=edges[labels==base]
        self.assertGreater(len(bases),30)
        nodes=set(edges[labels==apex].ravel())
        # Every edge must have a triangle with the opposite vertex on
        # the next rail. Merely finding a nearby point would miss flips.
        triangles={}
        for face in t:
            for i,j,k in (face,np.roll(face,1),np.roll(face,2)):
                if k in nodes:
                    triangles[tuple(sorted((i,j)))]=k
        tips=np.array([triangles[tuple(sorted(pair))] for pair in bases])
        self.assertEqual(len(np.unique(tips)),len(bases))
        a,b=q[bases.T]
        v=b-a
        phase=np.sum((q[tips]-a)*v,axis=1)/np.sum(v*v,axis=1)
        np.testing.assert_allclose(phase,.5,atol=.001)

    def test_nearby_banks_share_only_painted_spans(self):
        for hole in (False,True):
            g=paintmesh._Graph()
            for y in (9.5,11.5):
                g.line([(2.,y),(12.,y),(22.,y)],2,False)
            alpha=np.full((21,25),255,np.uint8)
            if hole:alpha[10,:]=0
            paintmesh._merge_close_banks(g,alpha,10.)
            self.assertEqual(len(g.points),6 if hole else 5)
            self.assertEqual(len(g.edges),4)

    def test_ellipse_two_and_three_rows(self):
        y,x=np.mgrid[:236,:358]
        d=np.hypot((x-179)*.7,y-118)
        rgba=np.zeros((*d.shape,4),np.uint8)
        rgba[d<112]=(72,55,50,255)
        rgba[d<109]=(252,238,235,255)
        image=Image.fromarray(rgba)
        for rows in (2,3):
            for settings in ({},dict(outer_distance=12.,inner_distance=8.)):
                with self.subTest(rows=rows,settings=settings):
                    m=paintmesh.generate(image,'hair',rows=rows,**settings)
                    m,stats=weave.candidate(m,rgba[:,:,3],None)
                    self.assertEqual((stats['lost'],stats['empty'],stats['thin']),(0,0,0))
                    inkrail.check_rails(m,rgba[:,:,3])
                    self.assert_centered(m,'outer','rim')
                    if rows==3:
                        self.assert_centered(m,'rim','inner')


if __name__=='__main__':
    unittest.main()
