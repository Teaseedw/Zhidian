"""Recover the source illustration and registration of each drawable.

The source document is authoritative, even for hidden layers and for meshes
whose current key positions have already been moved by a deformer.
"""
from pathlib import Path
from collections import defaultdict
import io

import numpy as np
from PIL import Image, ImageChops, ImageFilter
from projectio import _attr, _text, _read

def _number(doc,node,name,default=0):
    try:return int(_text(doc.field(node,name)))
    except (ValueError,TypeError):return default

def canvas_size(project):
    doc=project._doc
    f=doc.field
    main=doc.root.find('./main/CModelSource')
    canvas=f(main,'canvas')
    W,H=(_number(doc,canvas,n) for n in ('pixelWidth','pixelHeight'))
    if min(W,H)<1:
        raise ValueError('无法读取画布尺寸')
    return W,H


def _folder_tree(project):
    doc=project._doc
    f=doc.field
    main=doc.root.find('./main/CModelSource')
    W,H=canvas_size(project)
    # A linked texture and its original CLayer share the same CImageResource.
    resources=defaultdict(list)
    for row in project.items:
        m=project._records[row['id']]['mesh']
        r=project._records[row['id']].get('imageResource',f(f(m,'texture'),'srcImageResource'))
        if r is not None:
            resources[r].append(row)
    known={}
    roots=[]
    seen=set()
    def visit(node,visible,depth):
        if node is None or node in seen or depth>256:return None
        seen.add(node)
        parent=f(node,'super')
        attr=f(parent,'super')
        here=_text(f(attr,'isVisible'))!='false'
        opacity=np.clip(_number(doc,attr,'opacity255',255),0,255)
        blend=getattr(f(attr,'blend'),'tag','CBlend_Normal')
        info=dict(visible=here,opacity=int(opacity),mode=blend,
                  clip=_text(f(attr,'isClipping'))=='true')
        if node.tag=='CLayerGroup':
            children=f(parent,'_children')
            info['layers']=[]
            if children is not None:
                for link in children:
                    item=visit(doc.resolve(link),visible and here,depth+1)
                    if item is not None:info['layers'].append(item)
        else:
            res=f(node,'imageResource')
            rect=f(node,'boundsOnImageDoc')
            bounds=[_number(doc,rect,n) for n in ('x','y','width','height')]
            if min(bounds[2:])<=0:return None
            info.update(bounds=bounds,reference=res)
            for r in resources.get(res,[]):
                known[r['id']]=(bounds,visible and here)
        return info
    for raw in doc.root.iter('CLayeredImage'):
        if not len(raw):continue
        node=visit(f(raw,'_rootLayer'),True,0)
        if node is not None:roots.append(node)
    return (W,H),roots,known


def paint_size(image):
    box=image.getchannel("A").getbbox()
    return max(box[2]-box[0],box[3]-box[1]) if box else 0


def _highlight(image,filename):
    # A bounded, lossless alpha stencil. Convert to a narrow outline plus a
    # translucent fill, keeping hairlines visible on a fit-to-window view.
    a=image.getchannel('A')
    a.thumbnail((560,780),Image.Resampling.LANCZOS,reducing_gap=2)
    if not a.getbbox():return False
    scale=255/max(1,a.getextrema()[1])
    flat=a.point([min(112,int((v*scale/255.)**.56*112)) for v in range(256)])
    edge=a.point([255 if v*scale>=24 else 0 for v in range(256)])
    outline=ImageChops.subtract(edge,edge.filter(ImageFilter.MinFilter(3)))
    img=Image.new('RGBA',a.size,(255,98,12,0))
    img.putalpha(ImageChops.lighter(outline,flat))
    img.save(filename,compress_level=2)
    return True


def _original(image, data, filename):
    # Reuse validated PNG/JPEG bytes at normal sizes. Never mutate the
    # source used to draw the separate highlight and the canvas overview.
    if max(image.size) <= 1600 and data.startswith((b'\x89PNG\r\n\x1a\n', b'\xff\xd8\xff')):
        if data.startswith(b'\xff\xd8\xff'):
            filename=filename.with_suffix('.jpg')
        filename.write_bytes(data)
    else:
        thumb=image.copy()
        thumb.thumbnail((1600,1600), Image.Resampling.LANCZOS, reducing_gap=2)
        thumb.save(filename,compress_level=2)
    return str(filename)


def _paste(base, layer, offset, mode):
    x,y=offset
    if mode in ('CBlend_Multiply','CBlend_Screen','CBlend_Add','CBlend_Additive'):
        bg=base.crop((x,y,x+layer.width,y+layer.height))
        rgb=layer.convert('RGB')
        op={'CBlend_Multiply':ImageChops.multiply,'CBlend_Screen':ImageChops.screen}.get(mode,ImageChops.add)
        mixed=Image.composite(op(rgb,bg.convert('RGB')),rgb,bg.getchannel('A'))
        mixed.putalpha(layer.getchannel('A'))
        layer=mixed
    base.alpha_composite(layer,dest=offset)


def _render(roots,project,size,scale):
    doc=project._doc
    def pixels(item):
        key=_attr(doc.field(item['reference'],'imageFileBuf'),'path')
        if key not in project._files:return None
        start,n=project._files[key]
        data=doc.data[start:start+n]
        if not data.startswith((b'\x89PNG',b'\xff\xd8')):data=data.translate(doc.table)
        with Image.open(io.BytesIO(data)) as f:
            return f.convert('RGBA')
    def group(info):
        base=Image.new('RGBA',size)
        clipping=None
        for item in reversed(info['layers']):
            if not item['visible'] or not item['opacity']:
                if not item['clip']:clipping=None
                continue
            if 'layers' in item:
                layer=group(item)
                region=layer.getbbox()
                if not region:
                    if not item['clip']:clipping=None
                    continue
                x,y=region[:2]
                layer=layer.crop(region)
            else:
                x,y,w,h=item['bounds']
                px,py=round(x*scale),round(y*scale)
                endx,endy=round((x+w)*scale),round((y+h)*scale)
                if endx<0 or endy<0 or px>=size[0] or py>=size[1]:
                    if not item['clip']:clipping=None
                    continue
                layer=pixels(item)
                if layer is None:
                    if not item['clip']:clipping=None
                    continue
                dims=(max(1,endx-px),max(1,endy-py))
                if max(dims)>max(size)*4:continue
                layer=layer.resize(dims,Image.Resampling.LANCZOS,reducing_gap=2)
                x,y=px,py
            a=layer.getchannel('A')
            if item['opacity']!=255:
                m=item['opacity']
                a=a.point([round(v*m/255) for v in range(256)])
                layer.putalpha(a)
            if item['clip']:
                if clipping is None:continue
                ox,oy,stencil=clipping
                r=stencil.crop((x-ox,y-oy,x-ox+layer.width,y-oy+layer.height))
                layer.putalpha(ImageChops.multiply(a,r))
            else:
                clipping=x,y,a
            _paste(base,layer,(x,y),item['mode'])
        return base
    merged=Image.new('RGBA',size)
    for r in roots:merged.alpha_composite(group(r))
    return merged


def _project_coords(pts,uv,shape):
    """Rasterize texture coordinates in face order, including oversized faces."""
    coords=np.full((2,*shape),-2.,np.float32)
    start=np.floor(pts.min(axis=1)).astype(int)
    span=np.ceil(pts.max(axis=1)).astype(int)-start
    sizes=span.prod(axis=1,dtype=np.int64)
    ends=np.cumsum(sizes)
    starts=ends-sizes
    a,b,c=pts.transpose(1,2,0)
    bx,by=b-a
    cx,cy=c-a
    det=bx*cy-by*cx
    det[abs(det)<1e-9]=np.nan
    origin=uv[:,0]
    du,dv=uv[:,1]-origin,uv[:,2]-origin
    # Limit the number of pixels, not the number of triangles. Even one
    # undeformed quad can span the entire preview twice.
    batch=131072
    total=int(ends[-1]) if len(ends) else 0
    for first in range(0,total,batch):
        pixels=np.arange(first,min(first+batch,total),dtype=np.int64)
        ids=np.searchsorted(ends,pixels,side='right')
        yy,xx=np.divmod(pixels-starts[ids],span[ids,0])
        xx+=start[ids,0]
        yy+=start[ids,1]
        dx,dy=xx+.5-a[0,ids],yy+.5-a[1,ids]
        v=(dx*cy[ids]-dy*cx[ids])/det[ids]
        z=(bx[ids]*dy-by[ids]*dx)/det[ids]
        ok=(v>=-1e-6)&(z>=-1e-6)&(v+z<=1.000001)
        faces=ids[ok]
        samples=origin[faces]+du[faces]*v[ok,None]+dv[faces]*z[ok,None]
        coords[:,yy[ok],xx[ok]]=samples[:,::-1].T
    return coords


class _ModelPreview:
    """Composite only ArtMeshes in the current part tree, across PSD revisions."""
    def __init__(self,project,size,scale):
        from document import _raw_masks
        doc=project._doc
        f=doc.field
        self.scale=scale
        self.size=size
        self.masks=_raw_masks(doc)
        self.mask_sources={ref for links,_ in self.masks.values() for ref in links}
        self.tiles={}
        self.hidden={_attr(f(part,'guid'),'uuid') for part in doc.root.iter('CPartSource')
                     if _text(f(f(part,'super'),'isVisible'))=='false'}
        self.f=f

        self.doc=doc
        self.forms={}
        self.grids={}
        self.missed=0
        self.defaults={f(n,'guid'):float(_text(f(n,'defaultValue')) or 0)
                       for n in doc.root.iter('CParameterSource') if len(n)}

    def form(self,mesh):
        if mesh in self.forms:return self.forms[mesh]
        f=self.f
        grid=f(f(f(mesh,'super'),'super'),'keyformGridSource')
        keys=f(grid,'keyformsOnGrid')
        def score(node):
            cost=0.
            for pair in f(f(node,'accessKey'),'_keyOnParameterList'):
                bind=f(pair,'binding')
                value=self.defaults.get(f(bind,'parameterGuid'),0.)
                vals=f(bind,'keys')
                actual=float(vals[_number(self.doc,pair,'keyIndex')].text)
                cost+=abs(actual-value)/max(.000001,float(vals[-1].text)-float(vals[0].text))
            return cost
        guid=f(min(keys,key=score),'keyformGuid') if keys is not None and len(keys) else None
        forms=[self.doc.resolve(n) for n in f(mesh,'keyforms')]
        form=next((k for k in forms if f(f(f(k,'super'),'super'),'guid') is guid),forms[0])
        self.forms[mesh]=form
        return form

    def pose(self,entry):
        f=self.f
        mesh=entry['mesh']
        form=self.form(mesh)
        q=_read(f(form,'positions'))
        opacity=float(_text(f(f(form,'super'),'opacity')) or 1)
        carry=None
        seen=set()
        while True:
            guid=_attr(f(f(mesh,'super'),'targetDeformerGuid'),'uuid')
            if guid not in self.doc.by_guid:break
            if guid in seen:raise ValueError('循环变形器')
            seen.add(guid)
            mesh=self.doc.by_guid[guid]
            k=self.form(mesh)
            opacity*=float(_text(f(f(k,'super'),'opacity')) or 1)
            if mesh.tag=='CWarpDeformerSource':
                cols,rows=(_number(self.doc,mesh,n) for n in ('col','row'))
                if min(cols,rows)<1:raise ValueError('变形器尺寸无效')
                if mesh not in self.grids:
                    self.grids[mesh]=_read(f(k,'positions')).reshape(rows+1,cols+1,2)
                grid=self.grids[mesh]
                uv=q*[cols,rows]
                ij=np.clip(np.floor(uv),0,[cols-1,rows-1]).astype(int)
                x,y=ij.T
                a,b=(uv-ij).T[:,:,None]
                q=(1-b)*((1-a)*grid[y,x]+a*grid[y,x+1])+b*((1-a)*grid[y+1,x]+a*grid[y+1,x+1])
            elif mesh.tag=='CRotationDeformerSource':
                if carry is not None:
                    q=q+carry
                    carry=None
                theta=np.deg2rad(float(k.get('angle'))+float(_text(f(mesh,'baseAngle')) or 0))
                c,s=np.cos(theta),np.sin(theta)
                signs=[-1 if k.get('isReflect'+v)=='true' else 1 for v in 'XY']
                carry=(q*signs)@np.array([[c,s],[-s,c]])*float(k.get('scale'))
                q=np.array([[float(k.get('originX')),float(k.get('originY'))]])
            else:raise ValueError('未知变形器')
        if carry is not None:q=q+carry
        if q.shape!=entry['xy'].shape or not np.isfinite(q).all() or abs(q).max()>1e7:raise ValueError('定位无效')
        return q,opacity

    def project(self,entry,im,q):
        # Rasterize in preview coordinates only. Source positions for editing stay untouched.
        q=q*self.scale
        lo=np.floor(q.min(0)).astype(int)
        w,h=np.maximum(1,np.ceil(q.max(0)).astype(int)-lo)
        if max(w,h)>2*max(self.size) or w*h>6000000:raise ValueError('超出定位范围')
        from scipy.ndimage import map_coordinates
        factor=min(1.,max(self.scale*1.5,w/im.width,h/im.height))
        thumb=im if factor==1. else im.resize((max(1,round(im.width*factor)),max(1,round(im.height*factor))),Image.Resampling.LANCZOS,reducing_gap=2)
        uv=entry['xy']*(np.array(thumb.size)/im.size)-.5
        triangles=entry['faces']
        coords=_project_coords(q[triangles]-lo,uv[triangles],(h,w))
        pixels=np.asarray(thumb)
        tile=np.empty((h,w,4),np.uint8)
        for k in range(4):
            map_coordinates(pixels[:,:,k],coords,output=tile[:,:,k],order=1,mode='grid-constant')
        return int(lo[0]),int(lo[1]),Image.fromarray(tile)

    def add(self,row,entry,im,bounds):
        f=self.f
        mesh=entry['mesh']
        visible=(_text(f(f(f(mesh,'super'),'super'),'isVisible'))!='false'
                 and self.hidden.isdisjoint(row['folderIds']))
        row['visible']=visible
        try:
            q,opacity=self.pose(entry)
            order=int(_text(f(f(self.form(mesh),'super'),'drawOrder')) or 500)
            a,b,tile=self.project(entry,im,q)
            box=tile.getbbox()
            if box:
                x,y,r,l=box
                a+=x;b+=y
                tile=tile.crop(box)
                row['bounds']=[round(v/self.scale) for v in (a,b,tile.width,tile.height)]
                row['approximate']=True
        except (ValueError,TypeError,AttributeError,KeyError,IndexError,ArithmeticError,np.linalg.LinAlgError):
            self.missed+=1
            x,y,w,h=bounds
            a,b=round(x*self.scale),round(y*self.scale)
            dims=(max(1,round(w*self.scale)),max(1,round(h*self.scale)))
            if max(dims)>max(self.size)*4:return
            tile=im.resize(dims,Image.Resampling.LANCZOS,reducing_gap=2)
            opacity,order=1.,500
        if opacity<1:tile.putalpha(tile.getchannel('A').point(lambda v:v*opacity))
        # The locator still needs the projected artwork for hidden layers.
        # Only their alpha can be needed later, as another layer's mask.
        key=row['guid']
        if visible:
            self.tiles[key]=(order,visible,a,b,tile)
        elif key in self.mask_sources:
            self.tiles[key]=(order,visible,a,b,tile.getchannel('A'))
        return tile

    def render(self):
        out=Image.new('RGBA',self.size)
        for key in sorted(reversed(self.tiles),key=lambda k:self.tiles[k][0]):
            order,visible,x,y,tile=self.tiles[key]
            if not visible:continue
            links,invert=self.masks[key]
            if links:
                mask=Image.new('L',tile.size)
                for ref in links:
                    if ref not in self.tiles:continue
                    _,_,a,b,source=self.tiles[ref]
                    alpha=source if source.mode=='L' else source.getchannel('A')
                    m=alpha.crop((x-a,y-b,x-a+tile.width,y-b+tile.height))
                    mask=ImageChops.screen(mask,m)
                if invert:mask=ImageChops.invert(mask)
                tile=tile.copy()
                tile.putalpha(ImageChops.multiply(tile.getchannel('A'),mask))
            out.alpha_composite(tile,(x,y))
        return out


def _fallback_bounds(project,entry):
    affine=entry.get('affine')
    if affine is not None:
        w,h=entry['size']
        points=np.array([[0,0],[w,0],[0,h],[w,h]])@affine[:2]+affine[2]
    else:
        points=_read(project._doc.field(entry['mesh'],'positions'))
    lo=np.floor(points.min(0)).astype(int);hi=np.ceil(points.max(0)).astype(int)
    return np.r_[lo,np.maximum(1,hi-lo)].tolist()


def build_overview(project,folder,progress):
    size,roots,known=_folder_tree(project)
    scale=min(1.,1700./max(size))
    dims=tuple(max(1,round(n*scale)) for n in size)
    folder=Path(folder)
    locator=folder/'loc'
    locator.mkdir(exist_ok=True)
    length=len(project.items)
    progress(0,length+2,'正在生成整幅立绘')
    merged=None
    active=_ModelPreview(project,dims,scale) if len(roots)!=1 or len(known)<length else None
    if roots and active is None:
        note='原始图层合成预览'
        try:
            merged=_render(roots,project,dims,scale)
            if merged.getbbox() is None:merged=None
        except (OSError,ValueError,KeyError,OverflowError,Image.DecompressionBombError):
            merged=None
    fallback=merged is None
    if fallback and active is None:
        merged=Image.new('RGBA',dims)
        note='工程贴图位置示意'
    unknown=0
    from symmetry import Scan
    mirror_scan=Scan()
    originals={}
    for i,row in enumerate(project.items):
        key=row['id']
        entry=project._records[key]
        if key in known:
            bounds,visible=known[key]
        else:
            unknown+=1
            try:bounds=_fallback_bounds(project,entry)
            except (ValueError,KeyError,IndexError):bounds=[0,0,0,0]
            base=project._doc.field(project._doc.field(entry['mesh'],'super'),'super')
            visible=_text(project._doc.field(base,'isVisible'))!='false'
        row.update(bounds=bounds,visible=visible,highlight='',original='',approximate=key not in known)
        if i%40==0:progress(i+1,length+2,f'正在定位图层 {i+1}/{length}')
        try:
            im,data=project.image_with_data(key)
            row['paintSize']=paint_size(im)
            row['peakAlpha']=im.getchannel('A').getextrema()[1]
            mirror_scan.add(row,entry,im)
            stencil=locator/f'{i:05d}.png'
            projected=active.add(row,entry,im,bounds) if active else None
            if (projected is not None or key in known) and _highlight(projected if projected is not None and projected.getbbox() else im,stencil):
                row['highlight']=str(stencil)
            if fallback and active is None and visible:
                x,y,w,h=[round(v*scale) for v in bounds]
                if min(w,h)>0 and max(w,h)<max(dims)*4:
                    merged.alpha_composite(im.resize((w,h)),(x,y))
            # Several meshes may reference one original texture resource.
            # Use numeric file names only. Layer names need not exist or be
            # unique and may contain characters not valid in a file path.
            resource=(entry['filename'],key if entry.get('cutout') else None)
            if resource not in originals:
                originals[resource]=_original(im,data,locator/f'layer-{i:05d}.png')
            row['original']=originals[resource]
        except (ValueError,KeyError,IndexError,OSError,Image.DecompressionBombError):
            continue
        finally:
            # Do not retain a decoded layer while opening the next texture.
            im=data=projected=None
    if active:
        merged=active.render()
        unknown=active.missed
        del active
        note='工程图层合成 · 默认姿态估算'
    mirror_scan.finish(project,folder)
    if unknown:note+=f' · {unknown} 层为估算位置'
    output=folder/'figure.png'
    bg=Image.new('RGB',merged.size,'white')
    bg.paste(merged,mask=merged.getchannel('A'))
    r=merged.getchannel('A').point([int(v>=9)*255 for v in range(256)]).getbbox()
    if not r or r==(0,0,*bg.size):
        diff=ImageChops.difference(bg, Image.new('RGB',bg.size,'white'))
        r=diff.convert('L').point([int(v>9)*255 for v in range(256)]).getbbox() or (0,0,*bg.size)
    art=[round(r[0]*size[0]/bg.width),round(r[1]*size[1]/bg.height),
         round((r[2]-r[0])*size[0]/bg.width),round((r[3]-r[1])*size[1]/bg.height)]
    bg.save(output,compress_level=3)
    progress(length+2,length+2,'整图定位完成')
    return dict(overview=str(output),overviewNote=note,canvasWidth=size[0],canvasHeight=size[1],artBounds=art)
