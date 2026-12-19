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
    if roots:
        note='原始图层合成预览'
        try:
            merged=_render(roots,project,dims,scale)
            if merged.getbbox() is None:merged=None
        except (OSError,ValueError,KeyError,OverflowError,Image.DecompressionBombError):
            merged=None
    fallback=merged is None
    if fallback:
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
            if key in known and _highlight(im,stencil):
                row['highlight']=str(stencil)
            if fallback and visible:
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
