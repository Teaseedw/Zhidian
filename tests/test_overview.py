"""Regression checks for preview rasterization and hidden clipping layers."""
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
from overview import _ModelPreview


class OverviewTests(unittest.TestCase):
    def preview(self, masks=None):
        doc=SimpleNamespace(root=ET.Element('root'),field=lambda obj,key:None)
        with patch('document._raw_masks',return_value=masks or {}):
            return _ModelPreview(SimpleNamespace(_doc=doc),(900,720),1.)

    def test_large_faces_preserve_every_texel_and_offset(self):
        w,h=593,417
        pixels=np.random.default_rng(13).integers(0,256,(h,w,4),dtype=np.uint8)
        xy=np.array([[0.,0.],[w,0],[0,h],[w,h]])
        entry=dict(xy=xy,faces=np.array([[0,0,0],[0,1,2],[1,3,2]]))
        x,y,tile=self.preview().project(entry,Image.fromarray(pixels),xy+[-12,26])
        self.assertEqual((x,y),(-12,26))
        np.testing.assert_array_equal(np.asarray(tile),pixels)

    def test_overlapping_faces_keep_last_sample_across_batches(self):
        w,h=410,380
        face=np.array([[0.,0.],[w,0],[0,h]])
        entry=dict(xy=np.vstack((face,face+[w,0])),faces=np.arange(6).reshape(2,3))
        source=Image.new('RGBA',(2*w,h),'red')
        source.paste('blue',(w,0,2*w,h))
        _,_,tile=self.preview().project(entry,source,np.vstack((face,face)))
        for xy in ((0,0),(10,340),(300,25)):
            self.assertEqual(tile.getpixel(xy),(0,0,255,255))
        self.assertEqual(tile.getpixel((w-1,h-1)),(0,0,0,0))

    def test_hidden_source_still_clips_visible_artwork(self):
        for invert in (False,True):
            with self.subTest(invert=invert):
                preview=self.preview({'face':(('mask',),invert),'mask':((),False),'other':((),False)})
                preview.hidden={'hidden'}
                preview.pose=lambda entry:(None,1.)
                preview.form=lambda mesh:None
                preview.project=lambda entry,im,q:(entry['left'],0,im)
                for key in ('mask','other','face'):
                    hidden=key!='face'
                    row=dict(guid=key,folderIds=['hidden'] if hidden else [])
                    entry=dict(mesh=None,left=2 if hidden else 0)
                    art=Image.new('RGBA',(4,3),(75,100,25,128 if hidden else 255))
                    projected=preview.add(row,entry,art,[])
                    self.assertEqual(projected.tobytes(),art.tobytes())
                self.assertNotIn('other',preview.tiles)
                self.assertEqual(preview.tiles['mask'][-1].mode,'L')
                result=preview.render()
                self.assertEqual(result.getpixel((0,0))[3],255 if invert else 0)
                self.assertEqual(result.getpixel((2,0))[3],127 if invert else 128)
