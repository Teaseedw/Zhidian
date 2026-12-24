"""Local image registration and shared generation for exact left/right pairs."""
import hashlib
import json
from collections import defaultdict
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import maximum_filter
import weave
import symmetric_mesh
import profiles

def _strips(height,width):
    # Limit transient crop, comparison and reversed-row buffers on large PSDs.
    rows=max(1,262144//width)
    for top in range(0,height,rows):
        yield slice(top,min(top+rows,height))


def _ink(image,box):
    x,y,u,v=box
    pixels=np.empty((v-y,u-x,4),np.uint8)
    for rows in _strips(v-y,u-x):
        crop=image.crop((x,y+rows.start,u,y+rows.stop))
        block=pixels[rows]
        block[:]=np.asarray(crop if crop.mode=='RGBA' else crop.convert('RGBA'))
        # Alpha-zero RGB data cannot affect the artwork.
        block[block[:,:,3]==0]=0
    return pixels

def _fingerprint(a):
    if a.flags.c_contiguous:
        return hashlib.blake2b(a,digest_size=24).hexdigest()
    digest=hashlib.blake2b(digest_size=24)
    for rows in _strips(*a.shape[:2]):
        digest.update(np.ascontiguousarray(a[rows]))
    return digest.hexdigest()

def _same_pixels(a,b):
    return a.shape==b.shape and all(np.array_equal(a[rows],b[rows]) for rows in _strips(*a.shape[:2]))

def _colors_match(a,b):
    for rows in _strips(*a.shape[:2]):
        left,right=a[rows],b[rows]
        both=np.minimum(left[:,:,3],right[:,:,3])
        for j in range(3):
            if np.any(np.abs(left[:,:,j].astype(np.int32)-right[:,:,j])*both>510):
                return False
    return True

def _near_axis(a,path):
    """Allow antialiasing on a face contour, never a one-sided color feature."""
    h,w=a.shape[:2]
    face=any(s in path.lower() for s in ('脸','面皮','face','skin'))
    # A named face can have a one-pixel displacement along a long thin line.
    # Limit this allowance to an actual edge, not a shade inside a solid fill.
    for axis in ('x','y'):
        if axis=='y' and h<2 or axis=='x' and w<2:continue
        b=a[:,::-1] if axis=='x' else a[::-1]
        alpha=a[:,:,3]
        other=b[:,:,3]
        err=np.abs(alpha.astype(np.int16)-other)
        if err.max()>1:
            if axis!='x' or not face or min(h,w)<24:continue
            if err.sum()>.32*alpha.sum():continue
            if np.any((alpha>4)&(maximum_filter(other,7)==0)):continue
            if np.any((err>4)&(maximum_filter(255-alpha,5)==0)&(maximum_filter(255-other,5)==0)):continue
        if _colors_match(a,b):return axis
    return ''

def describe(im,path):
    box=im.getchannel('A').getbbox()
    if box is None:return None
    a=_ink(im,box)
    h,w=a.shape[:2]
    normal=_fingerprint(a)
    reverse=_fingerprint(a[:,::-1])
    x=w>=2 and normal==reverse
    y=h>=2 and _same_pixels(a,a[::-1])
    axis='xy' if x and y else 'x' if x else 'y' if y else ''
    return dict(box=list(box),normal=normal,reverse=reverse,
                axis=axis or _near_axis(a,path),exact=bool(axis))

def _group(rows,descs):
    groups=defaultdict(list)
    for r in rows:
        k=r['id']
        s=descs.get(k)
        if not s:continue
        x,y,u,v=s['box']
        groups[(u-x,v-y,s['normal'])].append(k)
    result={}
    for (w,h,normal),keys in groups.items():
        s=descs[keys[0]]
        twins=groups.get((w,h,s['reverse']),[]) if s['reverse']!=normal else []
        for index,k in enumerate(keys):
            a=descs[k]
            if len(keys)>1 and a['axis'].startswith('x') and a['exact']:
                # A symmetric crop is also its own reverse. Use one canonical
                # mesh even if the copies have different margins or categories.
                mate=index^1
                if mate>=len(keys):mate=index-1
                result[k]=dict(box=a['box'],partner=keys[mate],leader=min(keys),
                               flipped=bool(index%2),kind='水平镜像',axis=a['axis'])
            elif twins:
                other=twins[index%len(twins)]
                leader=min(keys+twins)
                result[k]=dict(box=a['box'],partner=other,leader=leader,
                               flipped=a['normal']!=descs[leader]['normal'],
                               kind='水平镜像',axis='y' if a['axis']=='y' and a['exact'] else '')
            elif a['axis']:
                result[k]=dict(box=a['box'],axis=a['axis'],exact=a['exact'],
                               kind={'xy':'双轴对称','y':'上下对称','x':'左右对称'}[a['axis']])
    return result

def _cache(project,folder):
    doc=getattr(project,'_doc',None)
    if doc is None:return None
    stamp=hashlib.sha256(doc.data).hexdigest()
    threshold=getattr(project,'clip_threshold',0)
    shared=[rec for rec in project._records.values() if rec.get('shared')]
    if any(rec.get('clipThreshold',threshold)!=threshold for rec in shared):return None
    if threshold and shared:
        stamp+='-alpha'+str(threshold)
    return Path(folder)/('symmetry-v4-'+stamp+'.json')

class Scan:
    def __init__(self):
        self.desc={}
    def add(self,row,rec,im):
        if (row.get('safe') or row.get('canUnlock')) and not rec.get('cutout'):
            self.desc[row['id']]=describe(im,row['path'])
    def finish(self,project,folder):
        plan=_group(project.items,self.desc)
        for row in project.items:
            info=plan.get(row['id'])
            if info:
                row.update(symmetry=info['kind'],mirrorOf=info.get('partner',''))
        cache=_cache(project,folder)
        if cache:
            try:
                cache.write_text(json.dumps(plan,ensure_ascii=False),encoding='utf-8')
            except OSError:
                pass
        return plan

def load(project,folder):
    cache=_cache(project,folder)
    if cache is not None and cache.is_file():
        try:
            plan=json.loads(cache.read_text(encoding='utf-8'))
            if isinstance(plan,dict):return plan
        except (OSError,ValueError):
            pass
    scan=Scan()
    for row in project.items:
        if not (row.get('safe') or row.get('canUnlock')):continue
        k=row['id']
        try: scan.add(row,project._records[k],project.image(k))
        except (ValueError,KeyError,OSError): continue
    return scan.finish(project,folder)

def _uv(record):
    if 'matrix' in record and 'shift' in record:return record['matrix'],record['shift']
    return None

def _outline_center(alpha):
    """Estimate a mirror axis in crop coordinates, at half-pixel precision."""
    h,w=alpha.shape
    if min(h,w)<16:return w*.5
    # A fringe on just one side moves the bounding box. Require agreement
    # across many scan lines and a better match of the full alpha channel.
    ink=alpha>=max(1,int(alpha.max())//4)
    rows=ink.any(axis=1)
    if rows.sum()<12:return w*.5
    delta=(ink.argmax(1)-ink[:,::-1].argmax(1))[rows]
    shift=int(np.rint(np.median(delta)))
    if not shift or abs(shift)>min(16,.1*w) or np.mean(abs(delta-shift)<=1)<.8:
        return w*.5
    a=alpha.astype(np.int16)
    old=np.abs(a-a[:,::-1]).sum()
    if not old:return w*.5
    aligned=np.pad(a,((0,0),(max(0,-shift),max(0,shift))))
    if np.abs(aligned-aligned[:,::-1]).sum()>=.65*old:return w*.5
    return (w+shift)*.5


def _self(m,im,affine,axis,box,uv,opts,category):
    fill=category=='stroke' or profiles.for_category(profiles.from_job(opts),category)['fillBlank']
    left,top,right,bottom=box
    alpha=np.asarray(im.getchannel('A').crop(box))
    if 'x' in axis:x=left+_outline_center(alpha)
    if 'y' in axis:y=top+_outline_center(alpha.T)
    if axis=='xy':
        return symmetric_mesh.symmetric_both(m,im,affine,x,y,uv_map=uv,fill_blank=fill)
    return symmetric_mesh.symmetric(m,im,affine,axis,x if axis=='x' else y,uv_map=uv,fill_blank=fill)

def _reflect(m,box,flip):
    q,t,e,k=m
    v=q.copy()
    if flip:
        v[:,0]=box[2]-box[0]-v[:,0]
        t=t[:,[0,2,1]]
    return v+box[:2],t,e,k

def _joint_faces(project,working,targets,axes=""):
    # A serialized UV can land on the opposite side of an exact pixel-center edge
    # after quantization. Remove unsupported faces from BOTH copies, or neither.
    q,t,edges,labels=working
    keep=np.ones(len(t),bool)
    for key,alpha,box,mirror in targets:
        rec=project._records[key]
        points,tri,*_=_reflect(working,box,mirror)
        points=weave.rounded(points,rec['affine'])
        _,peak=weave.raster(points,tri,alpha)
        keep &= peak>0
        if _uv(rec) is not None:
            matrix,shift=_uv(rec)
            uv=(points@matrix+shift).astype(np.float32).astype(float)
            local=(uv-shift)@np.linalg.inv(matrix)
            _,peak=weave.raster(local,tri,alpha,epsilon=1.e-10)
            keep &= peak>0
    if keep.all():return working
    if axes:
        # A triangle straddling the axis is its own mirror. Match by vertex
        # indices instead of assuming equally sized blocks of triangles.
        from scipy.spatial import cKDTree
        tree=cKDTree(q)
        faces={tuple(f):i for i,f in enumerate(np.sort(t,axis=1))}
        for name in axes:
            dim=int(name=='y')
            reflected=q.copy()
            reflected[:,dim]=q[:,dim].min()+q[:,dim].max()-q[:,dim]
            error,mate=tree.query(reflected)
            if error.max()>.002:raise ValueError('镜像配对精度不足')
            twins=[faces.get(tuple(f)) for f in np.sort(mate[t],axis=1)]
            if None in twins:raise ValueError('缺少对应的镜像面')
            keep &= keep[twins]
    if not keep.any():raise ValueError('无法保留有效镜像面')
    used,inv=np.unique(t[keep].reshape(-1),return_inverse=True)
    faces=inv.reshape(-1,3).astype(np.int32)
    tags={tuple(sorted(edge)):role for edge,role in zip(edges,labels)}
    links,counts=weave.edgelist(faces)
    retained={}
    for edge,n in zip(links,counts):
        label=tags.get(tuple(used[edge]))
        if label or n==1:retained[tuple(edge)]=label or 'outer'
    return q[used],faces,np.asarray(list(retained),np.int32).reshape(-1,2),np.array(list(retained.values()))


def _pair(project,lookup,plan,key,image,opts,pending_pairs):
    a=plan[key]
    peer=a['partner']
    b=plan[peer]
    if pending_pairs is not None:
        cached=pending_pairs.pop(key,None)
        if cached is not None and cached[0]==opts:
            return cached[1],cached[2]
    other=project.image(peer)
    cutoff=opts.get('alphaThreshold',0)
    if cutoff:
        from meshpolicy import active_image
        other=active_image(other,cutoff)
        a=dict(a,box=image.getchannel('A').getbbox())
        b=dict(b,box=other.getchannel('A').getbbox())
    pixels=_ink(image,a['box'])
    if not _same_pixels(pixels[:,::-1],_ink(other,b['box'])):
        raise ValueError('镜像层贴图发生变化，请重新打开工程')
    mirror=a['flipped']
    if mirror:pixels=pixels[:,::-1].copy()
    art=Image.fromarray(pixels)
    # Derive one topology even for independent previews, different offsets,
    # asymmetric transparent padding or names from different categories.
    path=lookup[a['leader']]['path']
    proto,details=weave.build(art,path,opts)
    axis=a['axis']
    if axis:
        proto,_=_self(proto,art,None,axis,(0,0,*art.size),None,opts,details['category'])
    # Quantize in the common local frame before adding either canvas offset.
    # Validate both recipients, including the float32 UV round trip.
    targets=((peer,np.asarray(other.getchannel('A')),b['box'],not mirror),
             (key,np.asarray(image.getchannel('A')),a['box'],mirror))
    # A face exactly on a half-pixel can be rounded to opposite sides in
    # two different cache formats. Retry on the same subpixel grid for both.
    offsets=[(0,0),(.005,.005),(-.005,-.005),(.005,-.005),(-.005,.005)]
    if axis=='y':offsets=[(0,0),(.005,0),(-.005,0)]
    if axis=='x':offsets=[(0,0),(0,.005),(0,-.005)]
    if axis=='xy':offsets=[(0,0)]
    for delta in offsets:
        q=np.round((proto[0]+delta)*1024)/1024
        working=(q,*proto[1:])
        try:
            working=_joint_faces(project,working,targets,axis)
            for target,alpha,box,flipped in targets:
                rec=project._records[target]
                gen=_reflect(working,box,flipped)
                actual,extra=weave.check(gen,alpha,rec['affine'],uv_map=_uv(rec))
                if np.max(abs(actual[0]-gen[0]))>.002:
                    raise ValueError('镜像坐标精度不足')
                if target==peer:
                    peer_mesh,peer_stats=gen,{**details,**extra}
            # Both recipients passed their own coverage and UV checks above.
            # One-to-many matches may use a different partner in reverse.
            if (pending_pairs is not None and peer in pending_pairs and b.get('partner')==key
                    and b['leader']==a['leader'] and b['axis']==axis and b['flipped']!=mirror):
                pending_pairs[peer]=(opts,peer_mesh,peer_stats)
            details.update(extra)
            return gen,details
        except ValueError:
            continue
    raise ValueError('镜像网格在写入精度下未通过覆盖校验，请调整密度')

def _forced(project,lookup,k,im,opts,mode):
    """Skip appearance classification but never skip export checks."""
    from PIL import Image
    rec=project._records[k]
    if rec.get('cutout'):
        raise ValueError('共享贴图裁切网格不能强制对称，请保留原边界')
    axis=('','x','y','xy')[mode]
    name=('','左右','上下','双轴')[mode]
    box=im.getchannel('A').getbbox()
    if box is None:raise ValueError('图层全透明')
    # Use real source coordinates for the axis, excluding transparent padding.
    # Try both original halves first. For slightly different outlines, fit
    # the contact on common paint, then verify against the *entire* original.
    def candidates():
        yield im,opts
        local=np.asarray(im.crop(box))
        common=local[:,:,3].copy()
        if 'x' in axis:common=np.minimum(common,common[:,::-1])
        if 'y' in axis:common=np.minimum(common,common[::-1])
        if common.any() and not np.array_equal(common,local[:,:,3]):
            adjusted=np.array(im)
            x,y,r,b=box
            adjusted[y:b,x:r,3]=common
            yield Image.fromarray(adjusted),opts
        yield im,dict(opts,densityScale=opts.get('densityScale',1.)*1.04)
    for art,cfg in candidates():
        try:
            proto,details=weave.build(art,lookup[k]['path'],cfg,rec['affine'])
            mesh,extra=_self(proto,im,rec['affine'],axis,box,_uv(rec),cfg,details['category'])
            details.update(extra)
            details['type']+=' · 强制'+name+'对称'
            return mesh,details
        except (ValueError,ArithmeticError,RuntimeError,IndexError) as reason:
            last=str(reason)
    raise ValueError('强制'+name+'对称未通过覆盖或几何检查。可调整方向或 Alpha 阈值。'+last)


def generate(project,lookup,plan,k,im,opts,pending_pairs=None):
    mode=opts.get('profile',{}).get('params',{}).get('symmetryMode',opts.get('symmetryMode',0))
    if type(mode)!=int or mode not in range(5):raise ValueError('不支持此对称模式')
    if 1<=mode<=3:return _forced(project,lookup,k,im,opts,mode)
    if mode==4:plan={}
    rec=project._records[k]
    affine=rec['affine']
    info=plan.get(k)
    if info and info.get('partner'):
        m,s=_pair(project,lookup,plan,k,im,opts,pending_pairs)
        s['type']+=' · 水平镜像'
        return m,s
    if mode==0 and opts.get('alphaThreshold') and not rec.get('cutout'):
        # Re-evaluate the axis after removing faint outliers. Cross-layer
        # matching is still based on the complete, unmodified RGBA images.
        desc=describe(im,lookup[k]['path'])
        info=_group([lookup[k]],{k:desc}).get(k)
    m,s=weave.build(im,lookup[k]['path'],opts,affine)
    if rec.get('cutout'):
        import layer_scope
        m,extra=layer_scope.refine(im,project.original(k),m,affine,rec.get('gluePins',()))
        s.update(extra)
        s['type']+=' · 保留裁切'
    elif info:
        try:
            m,extra=_self(m,im,affine,info['axis'],info['box'],_uv(rec),opts,s['category'])
        except ValueError:
            # A near-symmetric fringe can lose its last covered sample
            # after reflection. Retry the spacing, never break symmetry.
            retry=dict(opts,densityScale=opts.get('densityScale',1.)*1.04)
            m,s=weave.build(im,lookup[k]['path'],retry,affine)
            m,extra=_self(m,im,affine,info['axis'],info['box'],_uv(rec),retry,s['category'])
        s.update(extra)
        s['type']+=' · '+info['kind']
        return m,s
    if _uv(rec) is not None:
        m,extra=weave.check(m,np.asarray(im.getchannel('A')),affine,
                            trim_empty=True,uv_map=_uv(rec))
        s.update(extra)
    return m,s
