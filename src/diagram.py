"""ArtMesh inspector. All three plots share a single source-to-screen map."""
from pathlib import Path
from functools import lru_cache
import os
import numpy as np
from PIL import Image, ImageDraw,ImageFont
from paintmesh import edgelist

dark='#2C2C2C'
emphasis='#333333'
muted='#525252'
paper='#F2F2F2'
roles={'outer':'#126597','rim':'#D77D22','inner':'#007E6D','axis':'#007E6D','guide':'#B93265'}

@lru_cache(maxsize=32)
def font(size,bold=False):
    folder=Path(os.environ.get('WINDIR',r'C:\Windows'))/'Fonts'
    for name in (('msyhbd.ttc' if bold else 'msyh.ttc'),'simhei.ttf','simsun.ttc','segoeuib.ttf' if bold else 'segoeui.ttf','arial.ttf'):
        try:return ImageFont.truetype(str(folder/name),size)
        except OSError:pass
    return ImageFont.load_default()

def text(draw,x,y,label,size,bold=False,color=dark,width=None):
    f=font(size,bold)
    if width and draw.textlength(label,font=f)>width:
        while len(label)>3 and draw.textlength('…'+label,font=f)>width:
            label=label[1:]
        label='…'+label
    draw.text((x,y),label,fill=color,font=f,anchor='lt')

def cell(image,box,size,mesh=None,enhance=True,radius=2.5,scaleup=2):
    W,H=size
    S=scaleup;w,h=W*S,H*S
    x0,y0,x1,y1=box
    k=min(w/(x1-x0),h/(y1-y0))
    offset=np.array([(w-k*(x1+x0))*.5,(h-k*(y1+y0))*.5])
    bg=Image.new('RGBA',(w,h),'#DEDEDE')
    region=image.transform((w,h),Image.Transform.AFFINE,(1/k,0,-offset[0]/k,0,1/k,-offset[1]/k),
                           Image.Resampling.BICUBIC)
    bg.alpha_composite(region)
    # Blend overlays into the opaque preview. Drawing straight onto RGBA
    # would replace the artwork under the mesh when exporting to RGB.
    bg=bg.convert('RGB')
    if mesh is not None:
        q,t,*tags=mesh
        pts=q*k+offset
        d=ImageDraw.Draw(bg,'RGBA')
        edges=edgelist(t)[0]
        colors={}
        if enhance and tags:
            colors={tuple(sorted(pair)):roles.get(str(kind)) for pair,kind in zip(*tags)}
        # Draw high-priority real constraint edges last.
        for flag in (False,True):
            for i,j in edges:
                c=colors.get((i,j))
                if bool(c)!=flag:continue
                a,b=pts[i],pts[j]
                if min(a[0],b[0])>w or min(a[1],b[1])>h or max(a[0],b[0])<0 or max(a[1],b[1])<0:continue
                if c:
                    d.line((tuple(a),tuple(b)),c+'C0',width=S)
                else:
                    d.line((tuple(a),tuple(b)),'#47596490',width=S)
        rad=radius*S
        for x,y in pts:
            if -rad<x<w+rad and -rad<y<h+rad:
                d.ellipse((x-rad,y-rad,x+rad,y+rad),fill='#FAFFFBA0',outline='#102631C8',width=S)
    return bg.resize(size,Image.Resampling.LANCZOS) if S!=1 else bg

def legend(draw,right,y,sz,tags,stroke):
    # The same rim marker denotes a central spine only on stroke meshes.
    keys=set(tags)
    if 'axis' in keys:keys.add('inner')
    entries=[('Outer','outer'),('Spine' if stroke else 'Inset','rim'),
             ('Support','inner'),('Detail','guide')]
    entries=[(label,key) for label,key in entries if key in keys]
    x=right-sum(int((len(label)*.61+2.6)*sz) for label,key in entries)
    for label,key in entries:
        draw.rounded_rectangle((x,y+sz*.27,x+sz*1.07,y+sz*.54),radius=3,fill=roles[key])
        text(draw,x+sz*1.36,y,label,sz,False,muted)
        x+=int((len(label)*.61+2.6)*sz)

def preview(im, item, before, after, stats, dest, masked=None):
    w=1040;gap=20;h=int(np.clip(w*im.height/max(im.width,1),650,1850))
    W=3*w+gap*4;H=h+233
    page=Image.new('RGB',(W,H),paper);draw=ImageDraw.Draw(page)
    text(draw,gap,21,item['path'],40,True,dark,W-1330)
    manual=stats.get('category') in ('manual','preserved')
    if not manual and len(after)>=4:
        legend(draw,W-gap,25,34,after[3],stats.get('category')=='stroke')
    pts=after[0]
    box=(*np.minimum([0,0],pts.min(0)), *np.maximum(im.size,pts.max(0)))
    space=max(1,.038*max(box[2]-box[0],box[3]-box[1]))
    box=tuple(np.array(box)+np.array([-1,-1,1,1])*space)
    title=stats['type'] if manual else 'Zhidian'
    for j,(label,m) in enumerate([('Artwork',None),('Original  ·  '+str(len(before[0]))+' pts',before),
                                  (title+'  ·  '+str(len(pts))+' pts',after)]):
        x=gap+j*(w+gap)
        text(draw,x,92,label,37,True,emphasis if j==2 else dark)
        picture=masked if j==2 and masked is not None else im
        page.paste(cell(picture,box,(w,h),m,radius=2.0 if m is not None and len(m[0])>400 else 2.5,scaleup=2),(x,150))
    guides='' if manual else f"    ·    Detail edges {stats['guides']}  "
    text(draw,gap,H-60,f"{stats['type']}    ·    {stats['faces']} faces    ·    Angles below 10°   {stats['thin']}  {guides}    ·    Empty {stats['empty']}      ·    Uncovered pixels {stats['lost']}  ",34,False,muted)
    page.save(dest,compress_level=2)
