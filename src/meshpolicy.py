"""All automatic passes see the same alpha mask in source coordinates."""
import math
import numpy as np


def cutoff_value(value):
    if type(value) is not int or not 0 <= value <= 254:
        raise ValueError('Alpha 阈值须为 0 至 254 的整数')
    return value


def active_image(image, threshold):
    """Suppress faint pixels for meshing only. Retain the texture and its original UV frame."""
    if not cutoff_value(threshold):
        return image
    alpha=image.getchannel('A')
    if alpha.getextrema()[1] <= threshold:
        raise ValueError(f'整层 Alpha 均不超过 {threshold}，保留原网格')
    filtered=image.copy()
    filtered.putalpha(alpha.point([0 if i<=threshold else i for i in range(256)]))
    return filtered


def canvas_factor(image, affine, canvas, strength, size_contrast=1.):
    """Use visible source area projected onto the canvas, excluding padding."""
    if not strength and not size_contrast:
        return 1.
    width,height=canvas
    if min(width,height)<=0:
        raise ValueError('无法读取画布尺寸')
    area=np.count_nonzero(np.asarray(image.getchannel('A')))
    if affine is not None:
        area*=abs(float(np.linalg.det(affine[:2])))
    ratio=area/(width*height)
    if not math.isfinite(ratio) or ratio<=0:
        raise ValueError('无法计算有效图层面积')
    # Full density at 5% of the canvas. A continuous power curve avoids
    # visible jumps at size class boundaries. Limit reduction for tiny parts.
    low=max(.18,min(1.,(ratio/.05)**(1./3.)))
    adapt=1.-strength*.01*(1.-low)
    # Pivot at 1% coverage. Bound the log response for specks and backgrounds.
    contrast=math.exp(.35*size_contrast*math.tanh(math.log(.01/ratio)/3.))
    return adapt*contrast
