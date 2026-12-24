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

    def test_two_row_bend_pairs_each_fitted_chord_with_a_distinct_apex(self):
        # The rim gained a point in the bend after the outer row was sampled.
        # The intervening triangles used to share the same outer vertex.
        q=np.array([[10,43],[39,57],[60,79],[30,31],[47,38],[61,52]],float)
        t=np.array([[1,0,3],[1,3,4],[1,4,5],[1,5,2]],np.int32)
        e=np.array([[0,1],[1,2],[3,4],[4,5]],np.int32)
        c=np.array(['outer','outer','rim','rim'])
        alpha=np.full((86,80),255,np.uint8)
        out,faces,edges,tags=paintmesh._pair_outer_bends((q,t,e,c),alpha)
        self.assertEqual(len(out),7)
        np.testing.assert_array_equal(out[3:6],q[3:6])
        self.assertTrue((paintmesh.orient(out,faces)>0).all())
        tips=[]
        for i,j in edges[tags=='rim']:
            k,=[v for face in faces if i in face and j in face for v in face if v not in (i,j)]
            tips.append(k)
            base=out[j]-out[i]
            self.assertAlmostEqual(np.dot(out[k]-out[i],base)/np.dot(base,base),.5,delta=.02)
        self.assertNotEqual(*tips)
        self.assertIn(tuple(sorted(tips)),{tuple(sorted(edge)) for edge in edges[tags=='outer']})
        self.assertIn(set(tips)|{4},[set(face) for face in faces])
        # An empty new triangle is never a valid way to meet the count.
        empty=np.zeros_like(alpha)
        self.assertEqual(len(paintmesh._pair_outer_bends((q,t,e,c),empty)[0]),len(q))
    def test_dense_raster_matches_individual_faces(self):
        # Mix clipped and off-image faces, both windings, shared pixel
        # centres, subpixel slivers and boxes larger than the batch limit.
        rng=np.random.default_rng(741)
        alpha=rng.integers(0,256,(97,111),dtype=np.uint8)
        origins=rng.integers(-10,112,(640,1,2))+.5
        widths=np.resize([3,7,14,23,31,52],(640,1,1))
        points=origins+rng.random((640,3,2))*widths
        points[:3]=[[[.5,.5],[7.5,.5],[.5,7.5]],
                    [[7.5,7.5],[7.5,.5],[.5,7.5]],
                    [[4.49,1.5],[4.51,1.5],[4.5,8.5]]]
        points=points.reshape(-1,2)
        faces=np.arange(len(points)).reshape(-1,3)
        for eps in (1e-7,1e-10):
            cov,peaks=paintmesh.raster(points,faces,alpha,epsilon=eps)
            expected=np.zeros_like(alpha)
            for i,face in enumerate(faces):
                tile,peak=paintmesh.raster(points,face[None,:],alpha,epsilon=eps)
                expected|=tile
                self.assertEqual(peaks[i],peak[0])
            np.testing.assert_array_equal(cov,expected)

    def test_boundary_clearance_matches_euclidean_threshold(self):
        rng=np.random.default_rng(925)
        for shape in [(1,9),(33,29)]:
            for fraction in (0,.7,.99,1):
                mask=rng.random(shape)<fraction
                distances=paintmesh.pixel_distances(mask)
                for radius in (1.75,2.,np.sqrt(5),3.9,4.,8.5):
                    np.testing.assert_array_equal(paintmesh._clear_of_boundary(mask,radius),
                                                  distances>radius)

    def test_pixel_distances_match_scipy(self):
        # Include an all-painted layer and a very long narrow strip whose
        # squared diagonal exceeds the signed 32-bit integer range.
        from scipy.ndimage import distance_transform_edt
        rng=np.random.default_rng(743)
        for shape in ((53,61),(1,17),(47000,2)):
            for fraction in (0,.05,.8,1):
                with self.subTest(shape=shape,fraction=fraction):
                    mask=rng.random(shape)<fraction
                    expected=distance_transform_edt(mask)
                    np.testing.assert_array_equal(paintmesh.pixel_distances(mask),expected)
                    np.testing.assert_array_equal(paintmesh._distance32(mask),expected.astype(np.float32))

    def test_ridge_sampling_uses_neighbors_across_row_blocks(self):
        y,x=np.indices((307,513),dtype=np.float32)
        possible=(x%5)!=0
        ones=np.ones_like(y)
        contrast=paintmesh._ridge_contrast([y,x],possible,ones,np.zeros_like(y),ones,2.)
        expected=np.minimum(y+2,len(y)-1)-np.maximum(y-2,0)
        expected[~possible]=0
        np.testing.assert_array_equal(contrast,expected)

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

    def test_sparse_hair_contact_avoids_a_pileup_on_a_small_ink_bump(self):
        # A shallow change in ink width can trigger several subdivisions
        # between midpoint anchors even on a smooth opaque bend.
        x=np.arange(20.,361.)
        y=40.+.00075*(x-190)**2-2*np.exp(-((x-181)/6)**2)
        path=np.vstack((np.column_stack((x,y)),[360.,212.],[20.,212.],[x[0],y[0]]))
        arc=paintmesh._arc(path)
        anchors=arc[np.r_[np.arange(0,len(x),34),len(x),len(x)+1]]
        alpha=np.zeros((240,384),np.uint8)
        alpha[33:219,12:369]=255
        q=inkrail.chord_stations(path,arc,anchors,alpha.astype(float),.68,
                                 pitch=40.,alpha=alpha,aligned=True,balance_hair=True)
        zone=q[(q[:,0]>68)&(q[:,0]<305)&(q[:,1]<70)]
        self.assertGreaterEqual(len(zone),6)
        self.assertGreater(np.diff(zone[:,0]).min(),20.)
        self.assertFalse(inkrail.spill(alpha,q,np.roll(q,-1,0)).any())

    def test_sparse_hair_contact_keeps_a_real_transparent_notch(self):
        # Even a tiny notch is a hard constraint when the chord would
        # cross an empty pixel. It may not be removed to improve spacing.
        curve=np.array([[20.,40.5],[70.,40.5],[89.,40.5],[90.,41.7],[91.,41.7],
                        [92.,40.5],[110.,40.5],[155.,40.5],[155.,124.],[20.,124.],[20.,40.5]])
        arc=paintmesh._arc(curve)
        alpha=np.full((144,172),255,np.uint8)
        alpha[:41,90]=0
        q=inkrail.chord_stations(curve,arc,arc[[0,1,6,7,8,9]],alpha.astype(float),.68,
                                 pitch=40.,alpha=alpha,aligned=True,balance_hair=True)
        self.assertFalse(inkrail.spill(alpha,q,np.roll(q,-1,0)).any())
        self.assertTrue(np.any((q[:,0]>70)&(q[:,0]<110)&(q[:,1]>41)))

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
