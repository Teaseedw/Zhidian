"""All automatic passes see the same alpha mask in source coordinates."""
import math
import numpy as np


def cutoff_value(value):
    if type(value) is not int or not 0 <= value <= 254:
        raise ValueError('Alpha  threshold must be  0  to  254  (integer)')
    return value


def active_image(image, threshold):
    """Suppress faint pixels for meshing only. Retain the texture and its original UV frame."""
    if not cutoff_value(threshold):
        return image
    alpha=image.getchannel('A')
    if alpha.getextrema()[1] <= threshold:
        raise ValueError(f'Layer  Alpha  at most  {threshold}. Keeping original.')
    filtered=image.copy()
    filtered.putalpha(alpha.point([0 if i<=threshold else i for i in range(256)]))
    return filtered


def layer_options(image, affine, canvas, strength, size_contrast=1.):
    """Measure painted area and length in the model's canvas frame."""
    width,height=canvas
    if min(width,height)<=0:
        raise ValueError('Invalid canvas size')
    alpha=image.getchannel('A')
    transform=np.eye(2) if affine is None else affine[:2]
    area=np.count_nonzero(np.asarray(alpha))*abs(float(np.linalg.det(transform)))
    ratio=area/(width*height)
    if not math.isfinite(ratio) or ratio<=0:
        raise ValueError('Invalid layer area')
    x,y,u,v=alpha.getbbox()
    span=max(np.array([u-x,v-y])*np.linalg.norm(transform,axis=1))/max(width,height)
    low=max(.18,min(1.,(ratio/.05)**(1./3.)))
    adapt=1.-strength*.01*(1.-low)
    # Keep the original small-component response. Above one percent of
    # the canvas, thin the interior without pushing the protection rows apart.
    log=math.log(.01/ratio)
    response=.35*math.tanh(log/3.) if log>=0 else .55*math.tanh(log/2.35)
    contrast=math.exp(size_contrast*response)
    return dict(densityScale=adapt*contrast,edgeScale=adapt*max(1.,contrast),
                paintedSpan=float(span))


def canvas_factor(image, affine, canvas, strength, size_contrast=1.):
    if not strength and not size_contrast:return 1.
    return layer_options(image,affine,canvas,strength,size_contrast)['densityScale']
