"""Verify reflections of actual triangles, not only symmetry of vertices."""
from pathlib import Path
import sys
import unittest

import numpy as np
from PIL import Image, ImageDraw
from scipy.spatial import cKDTree

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
import weave
from symmetric_mesh import symmetric, symmetric_both


class SymmetricMeshTests(unittest.TestCase):
    transform=np.array([[1.,0.],[0.,1.],[2041.,1210.]])

    def check_axis(self,mesh,axis,center):
        q,t,e,k=mesh
        mirrored=q.copy()
        mirrored[:,axis]=2*center-mirrored[:,axis]
        error,pairs=cKDTree(q).query(mirrored)
        self.assertLess(float(error.max()),1.e-7)
        self.assertEqual(len(np.unique(pairs)),len(q))
        self.assertEqual(set(map(tuple,np.sort(t,axis=1))),
                         set(map(tuple,np.sort(pairs[t],axis=1))))
        self.assertEqual({(tuple(sorted(a)),b) for a,b in zip(e,k)},
                         {(tuple(sorted(a)),b) for a,b in zip(pairs[e],k)})

    def generate(self,im,name,axes):
        original,_=weave.build(im,name,{},self.transform)
        box=im.getbbox()
        centers=[(box[a]+box[a+2])/2 for a in range(2)]
        uv_map=(np.diag([1/256,1/256]),np.zeros(2))
        if len(axes)==2:
            mesh,stats=symmetric_both(original,im,self.transform,*centers,uv_map=uv_map)
        else:
            mesh,stats=symmetric(original,im,self.transform,'xy'[axes[0]],centers[axes[0]],uv_map=uv_map)
        self.assertEqual((stats['lost'],stats['empty']),(0,0))
        self.assertTrue(np.all(weave.orient(*mesh[:2])>0))
        for axis in axes:
            self.check_axis(mesh,axis,centers[axis])
        return mesh,stats

    def test_double_axes_even_odd_and_padding(self):
        for w in (44,91):
            with self.subTest(width=w):
                im=Image.new('RGBA',(w+27,w+13))
                ImageDraw.Draw(im).ellipse((3,5,w+2,w+4),fill='white')
                self.generate(im,'圆形饰件',[0,1])

    def test_face_line_and_skin(self):
        for name in ('脸线','脸底'):
            with self.subTest(name=name):
                im=Image.new('RGBA',(159,190))
                d=ImageDraw.Draw(im)
                if name=='脸线':
                    d.arc((5,8,147,178),0,180,fill='black',width=4)
                else:
                    d.ellipse((5,8,147,178),fill='#F7E9E3')
                self.generate(im,name,[0])

    def test_symmetric_rail_straddles_axis(self):
        from symmetric_mesh import _join_axis
        q=np.array([[0.,0.],[5.,0.],[10.,0.],[5.,6.],[5.,-6.]])
        t=np.array([[0,1,3],[1,2,3],[1,0,4],[2,1,4]],np.int32)
        for role in ('outer','rim','inner'):
            links={(0,1):role,(1,2):role}
            faces=t[:2] if role=='outer' else t
            pts,tris,tags=_join_axis(q,faces,links,0,5.)
            self.assertEqual(len(tris)*2,len(faces))
            self.assertEqual(tags,{(0,1):role})
            self.assertTrue(np.all(weave.orient(pts,tris)>0))
            self.assertTrue(np.all(pts[tris[:,2],0]==5.))
        # A texture crossing or a sharp painted tip must stay on the axis.
        for links,dy in [({(0,1):'rim',(1,2):'rim',(1,3):'guide'},0.),
                         ({(0,1):'rim',(1,2):'rim'},1.)]:
            altered=q.copy()
            altered[1,1]+=dy
            self.assertEqual(len(_join_axis(altered,t,links,0,5.)[0]),5)

    def test_faint_fringe_does_not_shift_face(self):
        from types import SimpleNamespace
        import symmetry
        im=Image.new('RGBA',(310,370))
        d=ImageDraw.Draw(im)
        d.ellipse((10,12,286,352),fill='#F7E9E3')
        d.line((287,180,289,180),fill=(238,205,180,7))
        p=SimpleNamespace(_records={'A':dict(affine=self.transform)})
        info=symmetry.describe(im,'脸底')
        self.assertEqual(info['axis'],'x')
        plan={'A':dict(info,kind='左右对称')}
        for mode in (0,1):
            m,s=symmetry.generate(p,{'A':dict(path='脸底')},plan,'A',im,{'symmetryMode':mode})
            self.check_axis(m,0,148.5)
            self.assertEqual((s['lost'],s['empty']),(0,0))

    def test_horizontal_axis(self):
        im=Image.new('RGBA',(179,102))
        ImageDraw.Draw(im).ellipse((11,3,175,91),fill='black')
        self.generate(im,'饰品',[1])

    def test_guide_crosses_center(self):
        p=np.array([[0.,0.],[0.,10.],[0.,20.],[30.,0.],[30.,10.],[30.,20.]])
        t=np.array([[0,3,1],[1,3,4],[1,4,2],[2,4,5]],dtype=np.int32)
        im=Image.new('RGBA',(30,20),'white')
        source=(p,t,np.array([[1,4]],dtype=np.int32),np.array(['guide']))
        m,s=symmetric(source,im,self.transform,'x',15)
        self.assertEqual(s['guides'],2)
        self.check_axis(m,0,15)

    def test_disconnected_islands(self):
        im=Image.new('RGBA',(150,96))
        d=ImageDraw.Draw(im)
        d.ellipse((9,20,44,67),fill='white')
        d.ellipse((105,20,140,67),fill='white')
        mesh,_=self.generate(im,'饰件',[0])
        x=mesh[0][mesh[1]][:,:,0]
        self.assertFalse(np.any((x.min(1)<75)&(x.max(1)>75)))


if __name__=='__main__':
    unittest.main()
