"""Padded texture caches must never become the pixel frame of the editor."""
import sys
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET

import numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from _native_model import Model
from projectio import Project, _image_sources, _source_image


class SourceTests(unittest.TestCase):
    def setUp(self):
        self.doc=doc=Model.__new__(Model)
        doc.root=ET.fromstring("""
        <root>
          <CImageResource xs.id="raw" width="464" height="979">
            <file xs.n="imageFileBuf" path="layer.png"/>
          </CImageResource>
          <CImageResource xs.id="small" width="256" height="512">
            <file xs.n="imageFileBuf" path="cache.png"/>
          </CImageResource>
          <CModelImage>
            <CModelImageGuid xs.n="guid" uuid="g"/>
            <CImageResource xs.n="_filteredImage" xs.ref="raw"/>
            <CCachedImageManager xs.n="cachedImageManager">
              <CImageResource xs.n="rawImage" xs.ref="raw"/>
              <list xs.n="cachedImages">
                <CCachedImage>
                  <CImageResource xs.n="_cachedImageResource" xs.ref="small"/>
                  <i xs.n="reductionRatio">2</i>
                </CCachedImage>
              </list>
            </CCachedImageManager>
          </CModelImage>
          <CArtMeshSource>
            <drawable xs.n="super">
              <deformer xs.n="targetDeformerGuid" note="ROOT"/>
              <base xs.n="super">
                <grid xs.n="keyformGridSource"><list xs.n="keyformBindings"/></grid>
                <list xs.n="_extensions">
                  <CTextureInputExtension>
                    <CTextureInput_ModelImage xs.n="currentTextureInputData">
                      <CModelImageGuid xs.n="_modelImageGuid" uuid="g"/>
                    </CTextureInput_ModelImage>
                  </CTextureInputExtension>
                  <CEditableMeshExtension>
                    <edit xs.n="editableMesh" nextPointUid="4">
                      <edge xs.n="edge" count="10"/>
                      <uid xs.n="pointUid">0 1 2 3</uid>
                      <xy xs.n="point" count="8">100 200 564 200 564 1179 100 1179</xy>
                    </edit>
                  </CEditableMeshExtension>
                </list>
              </base>
            </drawable>
            <texture xs.n="texture">
              <CImageResource xs.n="srcImageResource" xs.ref="small"/>
              <CAffine xs.n="transformImageResource01toLogical01" m00=".90625" m11=".9560547"
                       m01="0" m10="0" m02="0" m12="0"/>
            </texture>
            <mode xs.n="textureState" v="MODEL_IMAGE"/>
            <uvs xs.n="uvs" count="8">0 0 .90625 0 .90625 .9560547 0 .9560547</uvs>
            <xy xs.n="positions" count="8">100 200 564 200 564 1179 100 1179</xy>
            <faces xs.n="indices" count="6">0 1 2 2 3 0</faces>
            <keys xs.n="keyforms"><key>
              <xy xs.n="positions" count="8">100 200 564 200 564 1179 100 1179</xy>
            </key></keys>
          </CArtMeshSource>
        </root>""")
        doc.refs={n.get("xs.id"):n for n in doc.root if n.get("xs.id")}
        self.m=doc.root.find("CArtMeshSource")
        self.base=doc.field(doc.field(self.m,"super"),"super")
        self.tex=doc.field(self.m,"texture")

    def test_padded_half_scale_and_round_trip(self):
        p=Project.__new__(Project)
        p._doc=self.doc
        p._files={"layer.png":(), "cache.png":()}
        p._sources=_image_sources(self.doc)
        item={"keys":1}
        e=dict(mesh=self.m,reason="")
        p._analyse(e,item,False,False)
        self.assertEqual(e["size"],(464,979))
        self.assertTrue(item["default"])
        self.assertTrue(e["cached"])
        np.testing.assert_allclose(e["affine"],[[1,0],[0,1],[100,200]])
        p._records={"part":e}
        cmd=p._replacement("part",[[0,0],[232,512],[464,0]],[[0,1,2]])
        np.testing.assert_allclose(cmd["points"],[[100,200],[332,712],[564,200]])
        np.testing.assert_allclose(cmd["uvs"][1],[.453125,.5],atol=1e-7)

    def test_legacy_resource_and_no_name_matching(self):
        a=_source_image(self.doc,({},{}),self.base,self.tex)
        self.assertIs(a,self.doc.refs["small"])
        indexed=_image_sources(self.doc)
        b=_source_image(self.doc,({},indexed[1]),self.base,self.tex)
        self.assertIs(b,self.doc.refs["raw"])
        self.tex[0].set("xs.ref","raw")
        self.assertIs(_source_image(self.doc,indexed,self.base,self.tex),b)

    def test_ambiguous_cache_and_missing_active_link(self):
        sources=_image_sources(self.doc)
        raw=self.doc.refs["raw"]
        choices=sources[1][self.doc.refs["small"]]
        choices.add(ET.Element("another"))
        self.assertIs(_source_image(self.doc,sources,self.base,self.tex),raw)
        with self.assertRaisesRegex(ValueError,"Ambiguous"):
            _source_image(self.doc,({},sources[1]),self.base,self.tex)
