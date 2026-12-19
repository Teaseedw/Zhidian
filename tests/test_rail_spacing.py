"""Synthetic regression fixtures for soft edges and competing contour rows."""
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import inkrail
import paintmesh
import weave


class RailSpacing(unittest.TestCase):
    def build_mesh(self, pixels, category, rows=3, density=1.):
        opts=dict(rows=rows,density=density,category=category)
        mesh,stats=weave.build(Image.fromarray(pixels),'',opts)
        self.assertEqual((stats['lost'],stats['empty']), (0,0))
        q,t,e,c=mesh
        self.assertTrue((paintmesh.orient(q,t)>0).all())
        inkrail.check_rails(mesh,pixels[:,:,3])
        return mesh

    def test_local_fade_does_not_cut_across_strand(self):
        y,x=np.mgrid[:270,:90]
        mid=44.+9*np.sin(y/64.)
        off=abs(x+.5-mid)
        rgba=np.zeros((*y.shape,4),np.uint8)
        rgba[off<20]=[39,37,35,255]
        rgba[off<17]=[228,214,207,255]
        rgba[:,:,3]=np.where(off<20,np.clip(354-1.15*y,48,255),0)
        for rows in (2,3):
            q,_,e,c=self.build_mesh(rgba,'hair',rows)
            rim=q[np.unique(e[c=='rim'])]
            low=rim[(rim[:,1]>220)&(rim[:,1]<257)]
            self.assertGreaterEqual(len(low),5)
            dx=low[:,0]-44.-9*np.sin((low[:,1]-.5)/64.)
            self.assertTrue((np.abs(dx)>14.).all())
            self.assertTrue((np.abs(dx)<17.8).all())

    def test_weak_wash_stays_near_outline(self):
        y,x=np.mgrid[:216,:72]
        a=np.zeros((*y.shape,4),np.uint8)
        a[:,12:59]=[221,221,221,255]
        a[:,12:15,:3]=64
        a[68:148,54:59,:3]=195
        q,_,e,c=self.build_mesh(a,'hair')
        p=q[np.unique(e[c=='rim'])]
        right=p[(p[:,0]>45)&(p[:,1]>35)&(p[:,1]<180)]
        self.assertGreater(len(right),8)
        self.assertLess(np.ptp(right[:,0]),1.7)

    def test_serrated_edge_has_no_pixel_sized_fans(self):
        y,x=np.mgrid[:328,:540]
        a=np.zeros((*y.shape,4),np.uint8)
        edge=280+14*np.sin(x/37.)+12*np.maximum(0,1-abs(x%21-10)/4.)
        a[(y<edge)&(y>18)&(x>12)&(x<526)]=[208,196,159,255]
        for rows in (2,3):
            q,t,e,c=self.build_mesh(a,'body',rows,.76)
            rim=e[c=='rim']
            self.assertGreater(len(rim),20)
            self.assertLess(len(rim),140)
            lengths=np.linalg.norm(q[rim[:,0]]-q[rim[:,1]],axis=1)
            self.assertGreater(np.percentile(lengths,5),3.)
            self.assertLess(weave.summary(q,t)['thin'],12)

    def test_staggered_narrow_tip_uses_one_spine(self):
        q=np.array([(23.,3.),(24.,12.),(24.,22.),(24.,32.),
                    (24.,42.),(20.,53.),(8.,58.),(3.,55.),
                    (2.,37.),(6.,27.),(18.,26.),(19.,21.),
                    (22.8,18.),(22.8,9.)])
        alpha=np.full((64,40),255,np.uint8)
        g=paintmesh._Graph()
        remaining=paintmesh._shared_tips(q.copy(),9.,alpha,g)
        self.assertLess(len(remaining),len(q))
        self.assertGreaterEqual(len(g.edges),2)
        self.assertTrue(all(tag==2 for tag in g.edges.values()))

    def test_stroke_and_faint_island_survive_float_uv(self):
        a=np.zeros((154,85,4),np.uint8)
        for j in range(149):
            x=int(4+j*.42)
            a[j,x:x+3]=[80,60,60,255]
        a[151,12:14]=[80,60,60,1]
        mesh=self.build_mesh(a,'body')
        matrix=np.diag([1./1024,1./2048])
        _,s=weave.check(mesh,a[:,:,3],None,trim_empty=True,
                        uv_map=(matrix,np.array([.14,.36])))
        self.assertEqual((s['lost'],s['empty']),(0,0))


if __name__=='__main__':
    unittest.main()
