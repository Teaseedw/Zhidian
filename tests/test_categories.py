"""Shared regressions for the desktop classifiers, overrides and guard modes."""
from pathlib import Path
import json
import sys
import unittest

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src'))
import layer_scope
import profiles
import weave


class LayerCategoryTests(unittest.TestCase):
    def setUp(self):
        self.p = profiles.normalize(json.loads((profiles.PROFILE_DIR / 'chazi.json').read_text('utf-8-sig')))
        self.art = Image.new('RGBA', (120, 128))
        ImageDraw.Draw(self.art).arc((4,10,112,70), 15,170,fill='black',width=3)
        self.canvas = 1000, 1000
        self.rec = dict(affine=np.eye(3,2))

    def test_legacy_keeps_explicit_overrides(self):
        raw = dict(version=1, name='v1', params=dict(canvasAdapt=80, rows=3))
        old = profiles.normalize(raw)
        self.assertEqual(profiles.for_category(old, 'eyelash')['density'], .7)
        self.assertEqual(old['params']['outlineOnly'], 0)
        self.assertEqual(old['params']['canvasAdapt'], 80)
        raw.update(overrides={'eyelash': {'density': .95}})
        self.assertEqual(profiles.normalize(raw)['overrides']['eyelash']['density'], .95)
        self.assertFalse(profiles.normalize(dict(raw, params={'outlineOnly': 0}, overrides={}))['overrides'])

    def test_name_priority_and_override_isolation(self):
        self.p['overrides']['eyelash'].update(rows=3, alphaThreshold=8)
        for path in ('刘海/左上睫毛','まつ毛/右','UpperEyeLash_R','睫毛/03','속눈썹'):
            opts = layer_scope.resolve(self.art,path,None,self.canvas,dict(profile=self.p))
            self.assertEqual(opts['category'],'eyelash')
            self.assertEqual(opts['profile']['params']['alphaThreshold'],8)
            self.assertEqual(opts['profile']['params']['rows'],3)
        self.assertEqual(self.p['params']['alphaThreshold'],0)
        self.assertEqual(self.p['params']['rows'],2)
        self.assertEqual(layer_scope.identify(self.art,'头发/发结',None,self.canvas),'jewel')

    def test_only_detached_noise_removed(self):
        im = Image.new('RGBA',(18,18))
        im.putpixel((1,1),(0,0,0,255))
        im.putpixel((2,2),(0,0,0,2))
        im.putpixel((15,15),(0,0,0,2))
        clean = layer_scope.artwork(im)
        self.assertEqual(clean.getpixel((2,2))[-1],2)
        self.assertEqual(clean.getpixel((15,15))[-1],0)
        self.assertEqual(im.getpixel((15,15))[-1],2)

    def test_guard_modes_and_glue(self):
        opts = dict(profile=self.p, category='eyelash')
        for mode in (1,2):
            cfg = dict(profiles.for_category(self.p,'eyelash'), outlineOnly=mode)
            with self.assertRaisesRegex(ValueError,'glue'):
                layer_scope.outline(self.art,dict(self.rec,gluePins=[0]),opts,cfg,self.canvas)
            (q,t,_,_),stats = layer_scope.outline(self.art,self.rec,opts,cfg,self.canvas)
            edges,counts = weave.edgelist(t)
            interior = len(q)-len(np.unique(edges[counts==1]))
            self.assertEqual(stats['lost']+stats['empty'],0)
            self.assertEqual(interior==0,mode==1)
            other,_ = layer_scope.outline(self.art,self.rec,opts,dict(cfg,textureWeight=0,detail=3),self.canvas)
            np.testing.assert_array_equal(q,other[0])
            np.testing.assert_array_equal(t,other[1])
