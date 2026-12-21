"""Offline regression tests. No private artwork or model files are needed."""
import sys
import unittest
from unittest.mock import patch
from pathlib import Path
from tempfile import TemporaryDirectory
import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
from _native_mesh import _source_weights
from projectio import Project
from overview import paint_size
import mesh
import profiles


class TransferTests(unittest.TestCase):
    def test_transfer_inside_and_outside(self):
        src=[(0.,0.),(12.,0.),(12.,10.),(0.,10.)]
        triangles=[(0,1,2),(0,2,3)]
        dest=[(0.,0.),(3.,2.),(6.,5.),(10.,10.),(13.,9.),(0.,-2.),(-1.,11.)]
        weights=_source_weights(src,triangles,dest)
        affine=np.array([[.004,.003],[-.001,.01],[.13,.005]])
        def transform(points):
            return np.c_[points,np.ones(len(points))]@affine
        after=[np.asarray(w)@transform(src)[ids,:] for ids,w in weights]
        np.testing.assert_allclose(after,transform(dest),atol=1e-10)

    def test_shared_edge_and_non_affine_key(self):
        src=[(0.,0.),(10.,0.),(10.,10.),(0.,10.)]
        tri=[(0,1,2),(0,2,3)]
        key=np.array([[0,0],[5,1],[16,10],[1,8]])
        pts=[(5.,5.),(1.,8.),(10.,0.)]
        after=[np.asarray(w)@key[ids,:] for ids,w in _source_weights(src,tri,pts)]
        np.testing.assert_allclose(after,[[8.,5.],[2.3,6.6],[5.,1.]],atol=1e-9)

    def setUp(self):
        self.tmp=TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.folder=Path(self.tmp.name)
        p=self.p=Project.__new__(Project)
        p.items=[dict(id=k,path=k,name=k,points=4,clips=[],canUnlock=k in ('rig','glue'),
                      safe=False,reason='胶水' if k=='glue' else '保护',glued=k=='glue') for k in ['rig','glue','readonly']]
        p._records={k:dict(reason='保护',size=(40,40),affine=None) for k in ['rig','glue','readonly']}
        self.im=Image.new('RGBA',(40,40))
        self.im.paste((255,255,255,255),(5,4,11,34))
        p.image=lambda k:self.im
        p.check_transfer=lambda *args:None

    def test_only_selected_migratable_layers(self):
        self.p.unlock(['glue','readonly'])
        self.assertFalse(any(i['safe'] for i in self.p.items))
        self.p.unlock(['rig'])
        self.assertEqual([i['safe'] for i in self.p.items],[True,False,False])
        self.assertTrue(self.p._records['glue']['reason'])
        with self.assertRaises(ValueError):
            self.p.unlock(['unknown'])

    def run_job(self,**opts):
        job=dict(action='prepare',source='example.cmo3',ids=['rig','glue'],unlockedIds=['rig','glue'])
        job.update(opts)
        with patch('document.open_document',return_value=(self.p,Path('example.cmo3'),self.folder,{})),patch('mesh.progress'),patch('overview.canvas_size',return_value=(500,500)):
            return mesh.run(job,self.folder)

    def test_explicit_glue_confirmation(self):
        self.p.unlock(['glue'])
        self.assertFalse(self.p.items[1]['safe'])
        self.p.unlock(['glue'],['glue'])
        self.assertTrue(self.p.items[1]['safe'])

    def test_automatic_threshold_inclusive_and_padding(self):
        self.assertEqual(paint_size(self.im),30)
        self.assertEqual(paint_size(Image.new('RGBA',(512,512))),0)
        with self.assertRaisesRegex(ValueError,'小图层'):
            self.run_job(minLayerSize=30)
        result=self.run_job(minLayerSize=29)
        self.assertEqual(list(result['completedMeshes']),['rig'])
        self.assertEqual(result['records'][1]['status'],'skipped')
        self.assertFalse(list(self.folder.iterdir()))

    def test_manual_and_staged_survive_threshold(self):
        generated=self.run_job(minLayerSize=0)['completedMeshes']
        for preserved in ([],['rig']):
            result=self.run_job(action='validate',ids=['rig'],unlockedIds=['rig'],
                                minLayerSize=100,manualMeshes=generated,preservedIds=preserved)
            self.assertEqual(result['mesh']['triangles'],generated['rig']['triangles'])

    def test_shared_texture_does_not_expand_into_sibling(self):
        import weave
        from paintmesh import raster
        mask=Image.new("RGBA",(40,40))
        mask.paste((255,255,255,255),(0,0,20,20))
        q=np.array([(0.,0.),(20.,0.),(20.,20.),(0.,20.)])
        t=np.array([(0,1,2),(0,2,3)])
        # One point in each face, a point on their seam, and a sibling.
        generated=(np.array([(14.,6.),(6.,14.),(7.,7.),(30.,22.)]),)
        m,_=weave.refine_cutout(mask,(q,t),generated,None)
        # The old diagonal is no longer a constraint. An interior candidate
        # on it is valid, while the sibling must still be excluded.
        self.assertEqual(set(map(tuple,m[0])),set(map(tuple,q)) | {(14.,6.),(6.,14.),(7.,7.)})
        sparse=(np.array([(10.,10.)]),)
        reworked,_=weave.refine_cutout(mask,m[:2],sparse,None)
        direct,_=weave.refine_cutout(mask,(q,t),sparse,None)
        self.assertEqual(len(reworked[0]),5)
        for i in (0,1):np.testing.assert_array_equal(reworked[i],direct[i])
        alpha=np.full((40,40),255,np.uint8)
        old,_=raster(q,t,alpha)
        new,_=raster(m[0],m[1],alpha)
        np.testing.assert_array_equal(old>0,new>0)

    def test_cutout_preserves_hole_and_glue_pin(self):
        import weave
        q=np.array([(0,0),(80,0),(80,80),(0,80),(25,25),(55,25),(55,55),(25,55)],float)
        t=np.array([(0,1,4),(1,5,4),(1,2,5),(2,6,5),(2,3,6),(3,7,6),(3,0,7),(0,4,7)])
        mask=Image.new("RGBA",(80,80),"white")
        mask.paste((0,0,0,0),(25,25,55,55))
        m,_=weave.refine_cutout(mask,(q,t),(np.array([(40.,40.),(40.,12.),(40.,68.)]),),None)
        pin=list(map(tuple,m[0])).index((40.,12.))
        out,_=weave.refine_cutout(mask,m[:2],(np.array([(40.,40.),(12.,40.)]),),None,[pin])
        self.assertEqual(set(map(tuple,out[0])),set(map(tuple,q)) | {(40.,12.),(12.,40.)})
        cover,_=weave.raster(*out[:2],np.ones((80,80),np.uint8))
        np.testing.assert_array_equal(cover>0,np.asarray(mask.getchannel('A'))>0)

    def test_unselected_unlock_rejected(self):
        with self.assertRaisesRegex(ValueError,'本次选中'):
            self.run_job(ids=['rig'],unlockedIds=['glue'])
        with self.assertRaisesRegex(ValueError,'保护'):
            self.run_job(unlockedIds=[])

    def test_existing_profiles_and_validation(self):
        old=dict(version=1,name='旧配置',params={})
        self.assertEqual(profiles.normalize(old)['params']['minLayerSize'],0)
        for value in [True,-1,1.2,65536]:
            with self.assertRaises(ValueError):
                profiles.from_job(dict(minLayerSize=value))
        with self.assertRaises(ValueError):
            profiles.normalize(dict(old,overrides={'hair':{'minLayerSize':20}}))
