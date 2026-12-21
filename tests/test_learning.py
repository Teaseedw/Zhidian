"""Unit tests with a synthetic, read-only project. No personal files needed."""
import copy
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace

import numpy as np
from PIL import Image

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import learning
import profiles


def grid(n, width=100):
    coords = np.linspace(0,width,n)
    q = np.array([(x,y) for y in coords for x in coords])
    faces = []
    for y in range(n-1):
        for x in range(n-1):
            i = y*n+x
            faces.extend([(i,i+1,i+n),(i+1,i+1+n,i+n)])
    return q,np.asarray(faces)


class Reference:
    def __init__(self,path):
        self.items = []
        self._records = {}
        self._files = {}
        self._doc = SimpleNamespace(data=bytes(range(20)))
        for idx in range(11):
            n = 2 if idx == 0 else 5
            # Even when default=False for a rigged four-point mesh it must be
            # excluded. The eligible reference layers are themselves locked.
            self.items.append(dict(width=100,height=100,id=idx,path='前发/头发',
                                   name='Private',safe=False,default=False))
            q,t = grid(n)
            self._records[idx] = dict(xy=q,faces=t,filename=idx,affine=np.eye(3,2))
            self._files[idx] = idx,1

    def original(self,idx):
        return self._records[idx]['xy'],self._records[idx]['faces']

    def image(self,idx):
        return Image.new('RGBA',(100,100),'#254471')


class Tests(unittest.TestCase):
    def test_portable_and_read_only(self):
        base = profiles.normalize(dict(version=1,name='baseline',params={'limit':110000},
                                       overrides={'hair':{'guideSensitivity':1.15},
                                                  'body':{'density':.76}}))
        old = copy.deepcopy(base)
        with tempfile.TemporaryDirectory() as folder:
            a,b = [Path(folder)/(s+'.cmo3') for s in ('Private','Copy')]
            for path in (a,b):
                path.write_bytes(b'preserve me')
            job = dict(profile=base,sources=[str(a),str(a),str(b)],name='离线预设')
            log = []
            with patch.object(learning,'Project',Reference), patch('overview.canvas_size', return_value=(1200,1600)), patch.object(
                    learning.weave, 'build', return_value=(grid(10),{'category':'hair'})):
                result = learning.learn(job,folder,lambda d,t,m:log.append(d))
            self.assertEqual(log,sorted(log))
            self.assertEqual(log[-1],100)
            self.assertEqual(result['projects'],1)
            self.assertEqual(result['samples'],10)
            self.assertTrue(result['warnings'])
            self.assertEqual(base,old)
            self.assertEqual(set(Path(folder).iterdir()),{a,b})
            for path in (a,b):
                self.assertEqual(path.read_bytes(),b'preserve me')
            portable = json.dumps(result['profile'],allow_nan=False)
            self.assertNotIn('Private',portable)
            self.assertNotIn('cmo3',portable)
            parsed = profiles.normalize(json.loads(portable))
            self.assertEqual(parsed,result['profile'])
            self.assertEqual(parsed['params'],base['params'])
            self.assertEqual(parsed['overrides']['body'],{'density':.76})
            self.assertEqual(parsed['overrides']['hair']['guideSensitivity'],1.15)
            self.assertLess(parsed['overrides']['hair']['density'],1)
            self.assertGreater(parsed['overrides']['hair']['edgeSpacing'],1)

    def test_equal_project_weight(self):
        # Two opposing projects, one with a hundred times more layers.
        a,b = (.5,.7,None,.6),(-.5,-.7,None,.6)
        base = profiles.from_job({})['params']
        self.assertFalse(learning._fit([[a]*100,[b]],'normal',base))
        self.assertFalse(learning._fit([[a]*100,[b]],'stroke',base))
        self.assertFalse(learning._fit([[(0.,0.,0.,.9)]*10],'face',base))
        fit = learning._fit([[a]*10],'hair',base)
        self.assertNotIn('detail',fit)
        self.assertGreater(learning._fit([[a]*8],'stroke',base)['strokeSpacing'],1)
        self.assertLess(learning._fit([[b]*8],'stroke',base)['strokeSpacing'],1)

    def test_geometry_and_scale(self):
        rim,core,fraction = learning._features(*grid(12))
        wide = learning._features(*grid(12,200))
        self.assertAlmostEqual(wide[0]/rim,2)
        self.assertAlmostEqual(wide[1]/core,2)
        self.assertEqual(wide[2],fraction)
        q,t = grid(8)
        q[0] = q[1]
        with self.assertRaises(ValueError):
            learning._features(q,t)
        with self.assertRaises(ValueError):
            learning._features(*grid(2))

    def test_no_data_or_bad_inputs(self):
        for bad in ([],['a.psd'],['missing.cmo3'],[''],None,'a.cmo3'):
            with self.assertRaises(ValueError):
                learning.learn(dict(sources=bad),None,lambda *a:None)
        with self.assertRaises(ValueError):
            learning.learn(dict(sources=['a.cmo3'],profile={'version':9}),None,lambda *a:None)
        with tempfile.TemporaryDirectory() as folder:
            fake = Path(folder)/'empty.cmo3'
            fake.write_bytes(b'not a project')
            with self.assertRaises(ValueError):
                learning.learn(dict(sources=[str(fake)]),folder,lambda *a:None)


if __name__ == '__main__':
    unittest.main()
