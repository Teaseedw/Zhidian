from pathlib import Path
import hashlib
import sys
import unittest
from unittest.mock import patch
import numpy as np
from PIL import Image,ImageDraw

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import symmetry


class ImagePair:
    def __init__(self):
        a=Image.new('RGBA',(130,113),(2,1,3,0))
        g=ImageDraw.Draw(a)
        g.polygon([(9,12),(109,12),(109,52),(68,91),(27,66)],(108,55,70,255))
        g.rectangle((24,24,62,39),(235,167,23,233))
        b=Image.new('RGBA',(168,139),(0,3,0,0))
        b.paste(a.crop((9,12,110,92)).transpose(Image.Transpose.FLIP_LEFT_RIGHT),(17,31))
        self.images={'a':a,'b':b}
        self.lookup={k:{'id':k,'path':name,'safe':True} for k,name in [('a','左发尾'),('b','右侧部件')]}
        self.items=list(self.lookup.values())
        self._records={k:{'affine':np.array([[1.,0],[0,1],[1613*j+262,539]])}
                       for j,k in enumerate(self.images)}
    def image(self,key):
        return self.images[key]


class MirrorTests(unittest.TestCase):
    def setUp(self):
        self.p=ImagePair()

    def test_large_crop_keeps_both_fingerprints_and_transparent_rgb(self):
        rng=np.random.default_rng(811)
        pixels=rng.integers(0,256,(533,571,4),dtype=np.uint8)
        pixels[[0,-1],:,3]=255
        pixels[487,37]=[37,98,32,0]
        image=Image.new('RGBA',(600,580))
        image.paste(Image.fromarray(pixels),(7,15))
        desc=symmetry.describe(image,'hair')
        self.assertEqual(desc['box'],[7,15,578,548])
        self.assertEqual(image.getpixel((44,502)),(37,98,32,0))
        pixels[pixels[:,:,3]==0]=0
        for side,expected in [('normal',pixels),('reverse',pixels[:,::-1])]:
            self.assertEqual(desc[side],hashlib.blake2b(expected.tobytes(),digest_size=24).hexdigest())

    def test_cropped_pair_tied_even_in_reverse_order(self):
        p=self.p
        plan=symmetry.load(p,None)
        self.assertEqual(plan['a']['partner'],'b')
        second,_=symmetry.generate(p,p.lookup,plan,'b',p.image('b'),{})
        first,_=symmetry.generate(p,p.lookup,plan,'a',p.image('a'),{})
        np.testing.assert_array_equal(first[0][:,0]+second[0][:,0],127)
        np.testing.assert_array_equal(second[0][:,1]-first[0][:,1],19)
        np.testing.assert_array_equal(first[1],second[1][:,[0,2,1]])
        np.testing.assert_array_equal(first[2],second[2])
        np.testing.assert_array_equal(first[3],second[3])

    def test_batch_reuses_only_identical_checked_mirrors(self):
        p=self.p
        plan=symmetry.load(p,None)
        for different in (False,True):
            opts={'density':.9 if different else .5}
            expected,stats=symmetry.generate(p,p.lookup,plan,'a',p.image('a'),opts)
            pending=dict.fromkeys('ab')
            with patch.object(symmetry.weave,'build',wraps=symmetry.weave.build) as build:
                symmetry.generate(p,p.lookup,plan,'b',p.image('b'),{'density':.5},pending)
                actual,result=symmetry.generate(p,p.lookup,plan,'a',p.image('a'),opts,pending)
            self.assertEqual(build.call_count,2 if different else 1)
            self.assertFalse(pending)
            self.assertEqual(stats,result)
            for before,after in zip(expected,actual):
                np.testing.assert_array_equal(before,after)

    def test_single_visible_channel_change_breaks_pair(self):
        p=self.p
        r,g,b,a=p.image('a').getpixel((31,30))
        p.image('a').putpixel((31,30),(r-1,g,b,a))
        self.assertFalse(symmetry.load(p,None))

    def test_alpha_and_self_texture(self):
        p=self.p
        p.image('a').putpixel((31,30),(235,167,23,234))
        self.assertFalse(symmetry.load(p,None))
        disk=Image.new('RGBA',(111,120))
        ImageDraw.Draw(disk).ellipse((2,6,98,102),fill='#c86f53')
        s=symmetry.describe(disk,'脸底')
        self.assertEqual(s['box'],[2,6,99,103])
        self.assertEqual(s['axis'],'xy')
        disk.putpixel((33,35),(100,35,0,255))
        self.assertEqual(symmetry.describe(disk,'脸底')['axis'],'')

    def test_pairs_also_preserve_self_symmetry(self):
        for axis in ('y','x','xy'):
            with self.subTest(axis=axis):
                p=ImagePair()
                crop=Image.new('RGBA',(109,97),(158,25,13,255))
                mark=ImageDraw.Draw(crop)
                x=41 if 'x' in axis else 11
                y=35 if 'y' in axis else 7
                mark.rectangle((x,y,x+26,y+26),(16,180,30,255))
                for k,size,offset in [('a',(124,141),(10,8)),('b',(166,125),(23,12))]:
                    p.images[k]=Image.new('RGBA',size)
                    p.images[k].paste(crop if k=='a' else crop.transpose(Image.Transpose.FLIP_LEFT_RIGHT),offset)
                plan=symmetry.load(p,None)
                self.assertEqual(plan['a']['axis'],axis)
                self.assertEqual(plan['a']['partner'],'b')
                a,b=[symmetry.generate(p,p.lookup,plan,k,p.image(k),{})[0] for k in 'ab']
                np.testing.assert_array_equal(a[0][:,0]+b[0][:,0],142)
                np.testing.assert_array_equal(b[0][:,1]-a[0][:,1],4)
                np.testing.assert_array_equal(a[1],b[1][:,[0,2,1]])
                from scipy.spatial import cKDTree
                for dim in axis:
                    q,t=a[:2]
                    mirrored=q.copy()
                    i=int(dim=='y')
                    mirrored[:,i]=[129,113][i]-q[:,i]
                    dist,j=cKDTree(q).query(mirrored)
                    self.assertEqual(dist.max(),0)
                    self.assertEqual({tuple(sorted(f)) for f in t},{tuple(sorted(f)) for f in j[t]})
