"""No project art is needed for these geometric and job parameter regressions."""
from pathlib import Path
import json
import sys
import unittest

import numpy as np
from PIL import Image,ImageDraw

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import mesh,manual,paintmesh,profiles,weave
from meshpolicy import active_image,canvas_factor


class Outline(unittest.TestCase):
    def test_outer_rail_before_discarding_unpainted_faces(self):
        # On a diagonal, the vertex can sit inside a painted pixel while the
        # triangular tip doesn't quite include a single pixel centre.
        xy=np.array([[1.,0.],[9.,0.],[5.1,4.4],[1.,7.],[9.,7.]])
        faces=np.array([[0,1,2],[0,2,3],[1,4,2],[2,4,3]])
        segments=np.array([[0,1],[2,3],[2,4]])
        alpha=np.zeros((8,10),np.uint8)
        alpha[4:,:]=255
        cov,peaks=paintmesh.raster(xy,faces,alpha)
        self.assertEqual(peaks.tolist(),[0,255,255,255])
        before=xy.copy()
        q,levels=paintmesh._support_rim(xy,faces,alpha,peaks,segments,np.array([1,2,2]))
        np.testing.assert_array_equal(q[[0,1,3,4]],before[[0,1,3,4]])
        self.assertLess(np.linalg.norm(q[2]-before[2]),1)
        self.assertTrue(np.all(levels))
        self.assertTrue(np.all(paintmesh.orient(q,faces)>0))
        self.assertFalse(np.any((cov>0)&(alpha>0)&(paintmesh.raster(q,faces,alpha)[0]==0)))

    def test_no_bridge_across_unrelated_islands(self):
        q=np.array([[1.,0.],[9.,0.],[5.1,4.4],[1.,7.],[9.,7.]])
        t=np.array([[0,1,2],[0,2,3],[1,4,2],[2,4,3]])
        alpha=np.zeros((8,10),np.uint8)
        alpha[4:]=255
        _,pk=paintmesh.raster(q,t,alpha)
        v,result=paintmesh._support_rim(q,t,alpha,pk,np.array([[0,3],[1,4],[2,3]]),np.array([1,1,2]))
        self.assertEqual(result[0],0)
        np.testing.assert_array_equal(q,v)


class Policy(unittest.TestCase):
    def setUp(self):
        self.im=Image.new('RGBA',(200,160))
        d=ImageDraw.Draw(self.im)
        d.ellipse([34,37,133,136],fill=(86,37,26,255))
        d.rectangle([184,10,194,21],fill=(35,41,57,12))

    def test_cutoff_is_inclusive_preserves_original_and_uv_frame(self):
        raw=self.im.tobytes()
        self.assertIs(active_image(self.im,0),self.im)
        self.assertEqual(active_image(self.im,11).getpixel((186,12))[3],12)
        clean=active_image(self.im,12)
        self.assertEqual(clean.getpixel((186,12))[3],0)
        self.assertEqual(clean.size,self.im.size)
        self.assertEqual(clean.getchannel('A').getbbox(),(34,37,134,137))
        self.assertEqual(raw,self.im.tobytes())
        with self.assertRaises(ValueError):
            active_image(self.im.crop((184,10,194,21)),12)
        for bad in (True,-1,255,6.5):
            with self.assertRaises(ValueError):active_image(self.im,bad)

    def test_effective_area_excludes_padding_and_respects_transform(self):
        im=active_image(self.im,12)
        a=np.array([[1.,0.],[0.,1.],[12.,100.]])
        canvas=(1024,1024)
        factor=canvas_factor(im,a,canvas,100,0)
        self.assertLess(factor,1.)
        self.assertEqual(1.,canvas_factor(im,a,canvas,0,0))
        self.assertEqual(1.,canvas_factor(im,a,im.size,100,0))
        self.assertAlmostEqual(factor,canvas_factor(im,a*2,(2048,2048),100,0))
        self.assertAlmostEqual(factor,canvas_factor(im.crop((34,37,134,137)),a,canvas,100,0))
        self.assertAlmostEqual((1+factor)*.5,canvas_factor(im,a,canvas,50,0))
        _,s=weave.build(im,'shadow',{})
        _,r=weave.build(im,'shadow',{'densityScale':factor})
        self.assertLess(r['points'],s['points'])
        self.assertEqual((r['lost'],r['empty']),(0,0))

    def test_size_contrast_changes_only_relative_density(self):
        small=Image.new('RGBA',(25,25),(0,0,0,255))
        large=Image.new('RGBA',(400,400),(0,0,0,255))
        canvas=(1000,1000)
        for im in (small,large):
            self.assertEqual(canvas_factor(im,None,canvas,0,0),1.)
        self.assertGreater(canvas_factor(small,None,canvas,0,1),1.)
        self.assertLess(canvas_factor(large,None,canvas,0,1),1.)
        self.assertLess(canvas_factor(large,None,canvas,0,2),canvas_factor(large,None,canvas,0,1))
        self.assertEqual(canvas_factor(Image.new('RGBA',(100,100),'white'),None,canvas,0,1),1.)

    def test_legacy_params_and_manual_carry(self):
        p=profiles.from_job({})
        self.assertEqual([p['params'][k] for k in ('alphaThreshold','canvasAdapt')],[0,0])
        self.assertEqual(profiles.schema(),json.loads((profiles.PROFILE_DIR/'profile.schema.json').read_text('utf-8-sig')))
        base=profiles.from_job({'alphaThreshold':12,'canvasAdapt':85})
        _,by_id=mesh.layer_options({'profile':base,'layerSettings':{'A':{'profile':p}}},{'A':{}})
        self.assertEqual(by_id['A']['profile']['params']['alphaThreshold'],12)
        self.assertEqual(by_id['A']['profile']['params']['canvasAdapt'],85)
        clean=active_image(self.im,12)
        m,_=weave.build(clean,'shadow',{})
        data=manual.pack(m,clean.size,12)
        self.assertEqual(data['alphaThreshold'],12)
        _,s=manual.validate(data,clean,None)
        self.assertEqual((s['empty'],s['lost']),(0,0))
        _,unfiltered=manual.validate(data,self.im,None)
        self.assertGreater(unfiltered['lost'],0)
        with self.assertRaisesRegex(ValueError,'未覆盖'):
            manual.validate(data,self.im,None,allow_partial=False)
