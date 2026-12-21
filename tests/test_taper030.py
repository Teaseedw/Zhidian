"""Small regression cases for scaled interiors and tapered endings."""
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import meshpolicy
import paintmesh
import weave


class TaperAndScale(unittest.TestCase):
    def test_eased_tip_intervals(self):
        y,x=np.mgrid[:96,:350]
        u=(x-15)/320
        depth=7.8*np.maximum(0,np.sin(np.pi*u))**.65-abs(y-25-127*(u-.5)**2)
        im=Image.new('RGBA',(350,96),(64,35,24,255))
        im.putalpha(Image.fromarray(np.uint8(255*np.clip(depth+.5,0,1)*((u>=0)&(u<=1)))))
        for rows in (2,3):
            (q,t,e,c),stats=weave.build(im,'眉毛',dict(density=.64,rows=rows))
            self.assertEqual(stats['category'],'stroke')
            self.assertEqual((stats['lost'],stats['empty'],stats['thin']),(0,0,0))
            # Sort by x so the assertion is independent of tracing direction.
            mids=q[np.unique(e[c=='rim'])]
            mids=mids[np.argsort(mids[:,0])]
            self.assertIn(len(q)-3*len(mids),(0,2,4))
            edges,degree=paintmesh.edgelist(t)
            ring=edges[degree==1]
            self.assertEqual(set(map(tuple,np.sort(e[c=='outer'],axis=1))),set(map(tuple,ring)))
            self.assertTrue((np.unique(ring,return_counts=True)[1]==2).all())
            spacing=np.linalg.norm(np.diff(mids,axis=0),axis=1)
            self.assertTrue((np.diff(spacing[:4])>0).all())
            self.assertTrue((np.diff(spacing[-4:])<0).all())
            self.assertGreater(spacing.min(),.5*np.median(spacing))
            # Both outside banks must lead to a shared tip at either end.
            outside=q[np.unique(e[c=='outer'])]
            for sign in (-1,1):
                seq=outside[np.argsort(sign*outside[:,0])]
                pairs=seq[1:7].reshape(3,2,2)
                gaps=np.linalg.norm(pairs[:,0]-pairs[:,1],axis=1)
                self.assertTrue((np.diff(gaps)>0).all())
                self.assertGreater(np.linalg.norm(seq[1]-seq[0]),.22*np.median(spacing))

    def test_large_part_keeps_rails(self):
        im=Image.new('RGBA',(390,600))
        d=ImageDraw.Draw(im)
        d.rounded_rectangle((12,10,377,589),46,fill=(200,91,40,255))
        for x in range(80,360,85):
            d.line((x,65,x-20,540),width=18,fill=(90,22,28,255))
        for rows in (2,3):
            def measure(contrast):
                options=meshpolicy.layer_options(im,None,(950,1200),0,contrast)
                (q,t,e,c),stats=weave.build(im,'外套',dict(options,rows=rows))
                rails={role:set(map(tuple,q[np.unique(e[c==role])])) for role in ('outer','rim','inner')}
                return len(q),rails
            before,rails=measure(0)
            after,others=measure(3)
            self.assertEqual(rails,others)
            self.assertLess(after,before)

    def test_long_back_hair(self):
        im=Image.new('RGBA',(260,1350))
        ImageDraw.Draw(im).ellipse((15,8,245,1340),fill=(200,91,40,255))
        def measure(path):
            q,t,e,c=paintmesh.generate(im,path,span=.46,density=.5)
            return len(q),len(np.unique(e[c=='outer']))
        for x,y in zip(measure('长后发/侧'),measure('长前发/侧')):
            self.assertLess(x,y)
        self.assertEqual(measure('短后发/侧'),measure('短发/侧'))

    def test_length_and_category(self):
        for path,span,typ in [('前发/侧',.36,'longHair'),('短后发/右',.34,'hair'),
                              ('长发后发/小发片',.105,'hair'),('长发后发/侧2',.46,'longHair'),
                              ('长前发/前',.28,'longHair'),('前发/刘海',.15,'hair')]:
            self.assertEqual(paintmesh.classify(path,'auto',span),typ)
        self.assertEqual(paintmesh.classify('长发后发','hair',.5),'hair')


if __name__=='__main__':
    unittest.main()
