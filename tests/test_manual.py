"""Run with python tests/test_manual.py from PointStudio."""
from copy import deepcopy
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import numpy as np
from PIL import Image
import manual


class ManualTest(unittest.TestCase):
    def setUp(self):
        self.im = Image.new('RGBA', (20, 10), 'white')
        self.affine = np.array([[1., 0.], [0., 1.], [4096., 39.]])
        self.data = dict(width=20, height=10,
                         points=[[-1, -1], [21, -1], [21, 11], [-1, 11]],
                         triangles=[[0, 1, 2], [2, 3, 0]])

    def check(self, data=None, image=None):
        return manual.validate(data or self.data, image or self.im, self.affine)

    def reject(self, msg, **updates):
        with self.assertRaisesRegex(ValueError, msg):
            self.check({**self.data, **updates})

    def test_native_winding_and_guard_margin(self):
        (q, t, *_), stats = self.check()
        self.assertEqual(stats['category'], 'manual')
        self.assertEqual((stats['empty'], stats['lost']), (0, 0))
        source = q.copy(), t[:, [0, 2, 1]]
        before = source[1].copy()
        original, _ = manual.original(source)
        self.assertTrue(np.array_equal(before, source[1]))
        self.assertEqual(manual.pack(original, self.im.size), self.data)

    def test_insert_move_remove_flip_edge(self):
        edited = deepcopy(self.data)
        edited['points'].append([12.3, 6.7])
        edited['triangles'] = [[0, 1, 4], [1, 2, 4], [2, 3, 4], [3, 0, 4]]
        mesh, stats = self.check(edited)
        self.assertEqual((stats['points'], stats['faces']), (5, 4))
        pack = manual.pack(mesh,self.im.size)
        self.assertEqual(pack, manual.pack(self.check(pack)[0], self.im.size))
        edited['points'][-1] = [7, 3]
        self.assertEqual(self.check(edited)[1]['points'], 5)
        edited['points'].pop()
        edited['triangles'] = [[1,2,3], [3,0,1]]
        self.assertEqual(self.check(edited)[1]['points'], 4)

    def test_closed_outline_and_explicit_diagonal(self):
        outline = [[0,1],[1,2],[2,3],[3,0]]
        for added in ([], [[0,2]], [[1,3]]):
            data = dict(self.data, triangles=[], segments=outline+added)
            mesh, stats = self.check(data)
            self.assertEqual(stats['faces'], 2)
            edges = set(map(tuple,manual.weave.edgelist(mesh[1])[0]))
            self.assertTrue(all(tuple(sorted(e)) in edges for e in data['segments']))
            verified = manual.pack(mesh,self.im.size)
            self.assertNotIn('segments',verified)
            self.assertEqual(verified,manual.pack(self.check(verified)[0],self.im.size))

    def test_deleted_diagonal_is_not_recreated(self):
        outline = [[0,1],[1,2],[2,3],[3,0]]
        for erased, alternate in (([0,2], (1,3)), ([3,1], (0,2))):
            data = dict(self.data,triangles=[],segments=outline,removedSegments=[erased])
            mesh, _ = self.check(data)
            edges = set(map(tuple,manual.weave.edgelist(mesh[1])[0]))
            self.assertIn(alternate,edges)
            self.assertNotIn(tuple(sorted(erased)),edges)
            self.assertNotIn('removedSegments',manual.pack(mesh,self.im.size))
        self.reject('替代连线',triangles=[],segments=outline,removedSegments=[[0,2],[1,3]])
        self.reject('同时',triangles=[],segments=outline,removedSegments=[[1,0]])
        self.reject('无效',triangles=[],segments=outline,removedSegments=[[0,9]])
        self.reject('只适用于',removedSegments=[[0,1]])

    def test_free_point_and_split_edge(self):
        data = dict(self.data, triangles=[], points=self.data['points']+[[12,6],[10,-1]],
                    segments=[[0,5],[5,1],[1,2],[2,3],[3,0],[4,1],[4,2]])
        mesh, stats = self.check(data)
        self.assertEqual(stats['points'],6)
        self.assertEqual(set(mesh[1].flatten()),set(range(6)))
        self.assertTrue({(0,5),(1,5),(1,4),(2,4)} <= set(map(tuple,manual.weave.edgelist(mesh[1])[0])))

    def test_open_or_invalid_segments(self):
        outline = [[0,1],[1,2],[2,3],[3,0]]
        self.reject('闭合',triangles=[],segments=outline[:-1])
        self.reject('闭合',triangles=[],points=self.data['points']+[[5,5]],segments=outline)
        self.reject('交叉',triangles=[],segments=outline+[[0,2],[1,3]])
        self.reject('重叠',triangles=[],segments=outline+[[0,4],[4,2]],points=self.data['points']+[[10,-1]])
        self.reject('穿过',triangles=[],segments=outline+[[0,2],[1,4],[3,4]],points=self.data['points']+[[10,5]])
        for extra in ([[1,0]],[[1,1]],[[0,5]],[[False,1]],[[None,2]],[[1,2,3]]):
            with self.assertRaises(ValueError):
                self.check(dict(self.data,triangles=[],segments=outline+extra))
        self.reject('单独',segments=outline)

    def test_closed_extension_on_transparent_pixels_survives_revalidation(self):
        # A quadrilateral and a triangle hang from a single vertex below the artwork.
        image=Image.new('RGBA',self.im.size)
        image.paste('white',(2,1,18,5))
        points=[[2,1],[18,1],[18,5],[10,5],[2,5],[6,7],[7,9],[12,8],[11,9]]
        lines=[[0,1],[1,2],[2,3],[3,4],[4,0],[0,3],[1,3],
               [3,5],[5,6],[6,7],[7,3],[6,8],[8,7]]
        data=dict(self.data,points=points,triangles=[],segments=lines)
        with self.assertRaisesRegex(ValueError,'未闭合'):
            self.check(dict(data,segments=lines[:-1]),image)
        mesh,stats=self.check(data,image)
        self.assertEqual((stats['faces'],stats['empty'],stats['lost']),(6,3,0))
        edges=set(map(tuple,manual.weave.edgelist(mesh[1])[0]))
        self.assertTrue(all(tuple(sorted(e)) in edges for e in lines))
        saved=manual.pack(mesh,image.size)
        again,report=self.check(saved,image)
        self.assertEqual(saved,manual.pack(again,image.size))
        self.assertEqual(report['empty'],3)
        # Automatic generation must still reject those empty faces.
        with self.assertRaisesRegex(ValueError,'空面'):
            manual.weave.check(mesh,np.asarray(image.getchannel('A')),self.affine)

    def test_closed_support_outside_image_and_missing_coverage(self):
        lines=[[0,1],[1,2],[2,3],[3,0],[2,4],[4,3]]
        data=dict(self.data,points=self.data['points']+[[10,16]],triangles=[],segments=lines)
        mesh,stats=self.check(data)
        self.assertEqual((stats['empty'],stats['lost']),(1,0))
        self.assertIn({2,3,4},[set(face) for face in mesh[1]])
        data['points'][0]=[3,-1]
        partial,stats=self.check(data)
        self.assertGreater(stats['lost'],0)
        self.assertEqual(stats['empty'],1)
        self.assertIn({2,3,4},[set(face) for face in partial[1]])

    def test_disconnected_regions_and_transparent_hole(self):
        islands = Image.new('RGBA',(20,10))
        islands.paste('white',(0,0,6,10))
        islands.paste('white',(14,0,20,10))
        loops = [[0,1],[1,2],[2,3],[3,0],[4,5],[5,6],[6,7],[7,4]]
        data = dict(self.data,triangles=[],segments=loops,
                    points=[[0,0],[6,0],[6,10],[0,10],[14,0],[20,0],[20,10],[14,10]])
        mesh, _ = self.check(data,islands)
        self.assertEqual(len(mesh[1]),4)
        for face in mesh[1]:
            self.assertTrue(max(face)<4 or min(face)>=4)
        with self.assertRaisesRegex(ValueError,'连线'):
            self.check(dict(data,segments=loops+[[1,4]]),islands)
        ring = self.im.copy()
        ring.paste((0,0,0,0),(5,3,15,7))
        data['points'] = self.data['points']+[[5,3],[15,3],[15,7],[5,7]]
        mesh, _ = self.check(data,ring)
        self.assertEqual(len(mesh[1]),8)
        self.assertTrue(all(min(face)<4 for face in mesh[1]))

    def test_malformed(self):
        self.reject('尺寸', width=19)
        for i in (True, -1, 2.2, 9, '2', None):
            self.reject('索引', triangles=[[0,1,i],[2,3,0]])
        for x in (True, None, '1', 10**500, float('nan'), float('inf')):
            self.reject('顶点坐标', points=self.data['points']+[[x, 2]])
        self.reject('翻面', triangles=[[2,1,0],[2,3,0]])
        self.reject('重复', triangles=[[0,1,2],[2,3,0],[0,1,2]])
        self.reject('孤立', points=self.data['points']+[[4, 3]])
        self.reject('重合', points=self.data['points']+[[-1.00001,-1]])

    def test_crossing_contained_and_t_junction(self):
        outer=[[0,0],[20,0],[10,10]]
        for other in ([[0,9],[10,-2],[20,9]],
                      [[8,3],[12,3],[10,5]],
                      [[10,0],[9,-2],[11,-2]]):
            self.reject('交叉', points=outer+other,triangles=[[0,1,2],[3,4,5]])

    def test_pixel_coverage(self):
        data=dict(self.data,points=[[0,0],[19,0],[19,10],[0,10]])
        mesh,stats=self.check(data)
        self.assertEqual(stats['lost'],10)
        self.assertEqual(manual.pack(mesh,self.im.size),data)
        with self.assertRaisesRegex(ValueError,'未覆盖'):
            manual.weave.check(mesh,np.asarray(self.im.getchannel('A')),self.affine)
        self.reject('空面',points=[[30,0],[40,0],[40,10],[30,10]])
        with self.assertRaisesRegex(ValueError,'空面'):
            self.check(image=Image.new('RGBA',self.im.size))

    def test_partial_glued_edit_keeps_binding_checks(self):
        from linked_mesh import check_glued
        source=self.check()[0][:2]
        data=dict(self.data,points=[[0,0],[10,0],[10,10],[0,10]])
        mesh,stats=manual.validate(data,self.im,self.affine,glued_source=source)
        self.assertEqual(stats['lost'],100)
        with self.assertRaisesRegex(ValueError,'未覆盖'):
            check_glued(*mesh[:2],np.asarray(self.im.getchannel('A')),self.affine,source)
        extra=dict(data,points=data['points']+[[5,15]],triangles=data['triangles']+[[3,2,4]])
        with self.assertRaisesRegex(ValueError,'新的空面'):
            manual.validate(extra,self.im,self.affine,glued_source=source)


if __name__ == '__main__':
    unittest.main()
