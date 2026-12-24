"""Bit-exact pixel fields in the source tree and the Windows release."""
import sys
import unittest
from pathlib import Path

import numpy as np
from scipy import ndimage as nd

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import paintmesh


class DistanceFields(unittest.TestCase):
    def check_mask(self,mask):
        original=mask.copy()
        expected=nd.distance_transform_edt(mask)
        for dtype in (np.float32,np.float64):
            actual=paintmesh.pixel_distances(mask,dtype)
            self.assertEqual(actual.dtype,dtype)
            np.testing.assert_array_equal(actual,expected.astype(dtype))
        np.testing.assert_array_equal(mask,original)

    def test_sites_at_edges_and_missing_columns(self):
        for shape in ((1,1),(1,133),(273,1),(391,343),(2,46340)):
            mask=np.ones(shape,bool)
            self.check_mask(mask)
            mask[0,-1]=False
            self.check_mask(mask)
            mask[-1,0]=False
            self.check_mask(mask)
            self.check_mask(~mask)

    def test_random_and_strided(self):
        rng=np.random.default_rng(376)
        for density in (0.,.04,.49,.93,.999):
            mask=rng.random((265,183))<density
            self.check_mask(mask)
            self.check_mask(mask[::-1,::2])

    def test_parallel_filter_matches_full_field(self):
        rng=np.random.default_rng(542)
        a=rng.random((2053,2047),dtype=np.float32)
        for sigma in (.56,3.4):
            expected=nd.gaussian_filter(a,sigma)
            np.testing.assert_array_equal(paintmesh._smooth_field(a,sigma),expected)
            paintmesh._smooth_field(a,sigma,output=a)
            np.testing.assert_array_equal(a,expected)


if __name__=='__main__':
    if len(sys.argv)==2:
        paintmesh._distance_kernel=paintmesh._load_distance_kernel(Path(sys.argv.pop()).resolve())
        if paintmesh._distance_kernel is None:
            raise RuntimeError('Could not load compiled distance kernel')
    unittest.main()
