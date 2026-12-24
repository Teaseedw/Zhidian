"""Command worker for Zhidian. No socket, credentials, cloud service or model."""
import os, sys, json, html
from pathlib import Path
from datetime import datetime
SCOPE_NAMES = {'global':'Global', 'single':'Custom', 'manual':'Manual', 'original':'Original', 'preserved':'Retained'}
for name in ('MKL_NUM_THREADS','OPENBLAS_NUM_THREADS','OMP_NUM_THREADS'):
    os.environ[name]='1'

def progress(done,total,message):
    print(json.dumps(dict(done=done,total=total,message=message),ensure_ascii=False),flush=True)


def layer_options(job, lookup):
    """Validate all settings, including those for temporarily unchecked layers."""
    import profiles

    def category(options):
        value=options.get('category','auto')
        if not isinstance(value,str) or (value!='auto' and value not in profiles.CATEGORIES):
            raise ValueError('Check layer type')
        return value

    common=dict(profile=job['profile'],category=category(job))
    settings=job.get('layerSettings',{})
    if not isinstance(settings,dict):
        raise ValueError('Supply overrides by layer  ID  ')
    per_layer={}
    for key,options in settings.items():
        if key not in lookup:
            raise ValueError(f'Override layer missing  {key}. Reopen the project.')
        if not isinstance(options,dict) or 'profile' not in options or set(options)-{'profile','category'}:
            raise ValueError(f'Layer  {key}  accepts only  profile  and optional  category')
        try:
            profile=profiles.normalize(options['profile'])
            # The limit applies once to the entire model, including unchanged
            # meshes. A saved layer preset cannot raise or lower this limit.
            for field in ('limit','minLayerSize','alphaThreshold','canvasAdapt','sizeContrast'):
                profile['params'][field]=common['profile']['params'][field]
            per_layer[key]=dict(profile=profile,category=category(options))
        except ValueError as exc:
            raise ValueError(f'Layer  {key}  has invalid settings.{exc}') from exc
    return common,per_layer


def audit_file(dst,source,rows,old,new,job,relations,warnings):
    esc=lambda v:html.escape(str(v))
    contents=[]
    for rec in rows:
        style='skipped' if rec.get('error') else 'look' if rec['thin'] else ''
        mode=SCOPE_NAMES[rec['scope']]
        vals=(rec['path'],rec['id'],mode,rec['type'],rec.get('alphaThreshold','—'),f"{rec['densityScale']:.0%}" if 'densityScale' in rec else '—',rec['before'],rec.get('points','—'),rec.get('faces','—'),
              '—' if rec['scope'] in ('manual','preserved') else rec.get('guides','—'),
              rec.get('thin','—'),rec.get('empty','—'),rec.get('lost','—'),
              'Kept original, '+rec['error'] if rec.get('error') else 'Saved. Review narrow faces' if rec.get('thin') else 'Saved')
        contents.append('<tr class="'+style+'">'+''.join('<td>'+esc(v)+'</td>' for v in vals)+'</tr>')
    done=sum('error' not in rec for rec in rows)
    doc='''<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Zhidian · Mesh report</title><style>
body{font:15px/1.7 "Microsoft YaHei UI",sans-serif;color:#303030;background:#f2f2f2;padding:2vw}
h1{font-size:27px}strong{color:#145ca5}section{padding:18px 24px;border-radius:6px;background:white;overflow:auto;margin:10px 0}
table{width:100%;border-collapse:collapse;font-size:14px}
td,th{border-bottom:1px solid #dbe4e4;padding:10px;text-align:right}
th{background:#dedede;white-space:nowrap}td:first-child,th:first-child,td:last-child{text-align:left}
tr.look{color:#925325}tr.skipped{color:#aa2751}small{color:#4c676c}
</style><h1>Zhidian · Mesh report</h1>'''
    doc+=f"<p>{esc(source.name)}　→　{esc(dst.name)}　<small>{datetime.now():%Y-%m-%d %H:%M}</small></p>"
    doc+=f"<section><strong>Model  {old:,} → {new:,}  vertices · {sum(bool(x['sources']) for x in relations)}  clipped layers</strong>"
    for msg in warnings:doc+='<p class="look">'+esc(msg)+'</p>'
    conf=job['profile']
    singles={rec['id']:job['layerSettings'][rec['id']] for rec in rows if rec['scope']=='single'}
    edited=sum(rec['scope']=='manual' for rec in rows)
    carried=sum(rec['scope']=='preserved' for rec in rows)
    doc+=f"<p>Profile “{esc(conf['name'])}”. Selected  {len(rows)}  layers,  {len(singles)}  custom, {edited}  manual, {carried}  retained. Saved  {done} , kept  {len(rows)-done}  original.</p>"
    doc+='<details><summary>Global and category settings</summary><pre>'+esc(json.dumps(conf,ensure_ascii=False,indent=2))+'</pre></details>'
    if singles:
        doc+='<details><summary>Layer overrides ID</summary><pre>'+esc(json.dumps(singles,ensure_ascii=False,indent=2))+'</pre></details>'
    doc+='<table><thead><tr>'+''.join('<th>'+k+'</th>' for k in ['Layer path','Mesh ID','Settings','Category','Alpha threshold','Scale','Original','Vertices','Faces','Detail edges','Narrow','Empty','Uncovered','Result'])+'</tr></thead>'
    doc+='<tbody>'+''.join(contents)+'</tbody></table>'
    doc+='<p>Narrow triangles have angles under  10°. Coverage is checked at pixel centers above the  Alpha  threshold. Textures are unchanged. Fainter pixels may fall outside the mesh. Detail edges follow color changes. Verify deformation in  Cubism .</p>'
    doc+='</section><section><strong>Clipping</strong><p>Clipped layers in this project.</p><table><tr><th>Layer</th><th>Mesh ID</th><th>Source</th><th>Mode</th></tr>'
    for r in relations:
        status='Inverted' if r['inverted'] else 'Clipped'
        doc+='<tr><td>'+esc(r['target'])+'</td><td>'+esc(r['id'])+'</td><td>'+('<br>'.join(esc(s) for s in r['sources']))+'</td><td>'+status+'</td></tr>'
    doc+='</table></section></html>'
    for suffix in range(1000):
        path=dst.with_name(dst.stem+'_Check'+('_'+str(suffix) if suffix else '')+'.html')
        try:
            with path.open('x',encoding='utf-8') as stream:stream.write(doc)
            return str(path)
        except FileExistsError:
            continue
    return ''

def _edge_roles(mesh):
    """Keep display-only labels separate from the editable mesh."""
    groups={}
    if len(mesh)>=4:
        for edge,role in zip(mesh[2],mesh[3]):
            groups.setdefault(str(role),[]).append(list(map(int,edge)))
    return groups


def run(job,folder,preview_cache=None):
    action=job.get('action')
    if preview_cache is not None and (action not in ('preview','identify') or job.get('interactivePreview') is not True):
        raise ValueError('This process only accepts interactive previews')
    if job.get('clipEdits'):
        raise ValueError('Existing clips are read-only')
    if action=='learn':
        from learning import learn
        return learn(job,folder,progress)
    from document import open_document, export_project, describe_masks
    if action not in ('identify','scan','preview','save','prepare','edit','validate'):raise ValueError('Unsupported action')
    src=Path(job['source']).resolve()
    if action=='save':
        dest=Path(job['dest']).resolve()
        if dest==src or dest.suffix.lower()!='.cmo3' or dest.exists():
            raise ValueError('Save to a new .cmo3 file. Originals are protected.')
        if not dest.parent.is_dir():raise ValueError('Folder missing')
    if action in ('preview','save','prepare','edit','validate'):
        import profiles
        job['profile']=profiles.from_job(job)
    opener=preview_cache.open if preview_cache is not None else open_document
    p,src,session,info=opener(job,folder,progress)
    lookup={item['id']:item for item in p.items}
    old=sum(row['points'] for row in p.items)
    if action=='identify':
        from overview import canvas_size
        import layer_scope
        key,=job['ids']
        code=layer_scope.identify(p.image(key),lookup[key]['path'],p._records[key]['affine'],canvas_size(p))
        return dict(detected=code)
    if action=='scan':
        from overview import build_overview
        view=build_overview(p,session,progress)
        if job.get('interactivePreview') is True:
            # Coordinates are in the full texture frame, even if the layer
            # browser uses a thumbnail. Read-only layers may have valid faces.
            import manual
            for item in p.items:
                record=p._records[item['id']]
                if 'xy' in record:
                    item['sourceMesh']=manual.pack((record['xy'],record['faces']),record['size'])
        return dict(items=p.items,total=old,message=f"Read {len(p.items)} layers, {info['masks']} clipped",**info,**view)
    if action=='save':relations=describe_masks(p)
    if not isinstance(job.get('ids'),list) or any(not isinstance(k,str) for k in job['ids']):
        raise ValueError('Select layer  ID s to mesh')
    ids=list(dict.fromkeys(job['ids']))
    if not ids or any(k not in lookup for k in ids):
        raise ValueError('Reselect layers')
    batch=action in ('prepare','save')
    unlocked=job.get('unlockedIds',[])
    if not isinstance(unlocked,list) or any(not isinstance(k,str) or k not in ids for k in unlocked):
        raise ValueError('Only selected layers can be unlocked')
    confirmed=job.get('confirmedGlueIds',[])
    if not isinstance(confirmed,list) or any(not isinstance(k,str) or k not in unlocked for k in confirmed):
        raise ValueError('Confirm selected, unlocked glue layers only')
    if unlocked:
        p.unlock(unlocked,confirmed)
    if not batch and len(ids)!=1:
        raise ValueError('Select one layer')
    edits=job.get('manualMeshes',{})
    if not isinstance(edits,dict) or any(k not in lookup for k in edits):
        raise ValueError('Use current layer  ID  ')
    if action!='validate' and any(isinstance(value,dict) and 'segments' in value for value in edits.values()):
        raise ValueError('Apply and validate mesh edits before saving')
    preserved=job.get('preservedIds',[])
    if not isinstance(preserved,list) or any(not isinstance(k,str) or k not in edits for k in preserved):
        raise ValueError('Missing staged mesh. Reopen the saved project.')
    preserved=set(preserved)
    remember=job.get('remember') is True
    if action=='validate' and ids[0] not in edits:
        raise ValueError('Missing manual mesh')
    if action=='edit' and type(job.get('editOriginal',False)) is not bool:
        raise ValueError('Choose original or generated mesh')
    common,settings=layer_options(job,lookup)
    job['layerSettings']=settings
    import manual, symmetry
    plan=preview_cache.plan if preview_cache is not None else None
    changes={}; stats=[]; new=old
    limit=job['profile']['params']['limit']
    if limit==-1:limit=len(lookup)*100
    from meshpolicy import active_image,cutoff_value,layer_options as canvas_layout
    from overview import canvas_size
    params=job['profile']['params']
    threshold=params['minLayerSize']
    # Decide whether a shared image is really cropped at this job's Alpha.
    # Previously saved/manual layers can carry a different Alpha setting.
    import layer_scope
    forced=job.get('forceIds',[])
    if not isinstance(forced,list) or any(action!='prepare' or key not in ids or key in edits for key in forced):
        raise ValueError('Only failed layers from this run can be retried')
    p.clip_threshold=0
    for rec in p._records.values():
        rec.pop('clipThreshold',None)
        rec.pop('cutout',None)
    for key in ids:
        if key in edits and action!='edit' and isinstance(edits[key],dict):
            p._records[key]['clipThreshold']=cutoff_value(edits[key].get('alphaThreshold',0))
    strength=params['canvasAdapt']
    canvas=canvas_size(p)
    import linked_mesh
    # Process the outline first even when the Parts palette lists the skin above it.
    ids.sort(key=lambda key: linked_mesh.is_skin(lookup[key]['path']))
    p.linked_meshes=changes
    # Only a later automatic layer in this batch can consume a mirror.
    pending_pairs={k:None for k in ids if k not in edits} if batch else None
    applied={}
    for i,k in enumerate(ids):
        item=lookup[k]
        if action=='edit' and job.get('editOriginal'):scope='original'
        elif k in edits and action!='edit':scope='preserved' if k in preserved else 'manual'
        else:scope='single' if k in settings else 'global'
        title={'manual':'Checking manual mesh','original':'Reading original mesh','preserved':'Keeping current mesh'}.get(scope,'Meshing')
        progress(i,len(ids)+1,f"{title}  {i+1}/{len(ids)}   {item['name']}")
        entry=dict(id=k,path=item['path'],before=item['points'],scope=scope)
        try:
            if not item['safe']:raise ValueError(item['reason'])
            raw=p.image(k)
            force=k in forced
            if scope in ('global','single'):
                rec=p._records[k]
                options=settings.get(k,common)
                scoped=layer_scope.resolve(raw,item['path'],rec['affine'],canvas,options)
                layer_cutoff=scoped['profile']['params']['alphaThreshold']
                if force:
                    if profiles.for_category(scoped['profile'],scoped['category'])['outlineOnly']:
                        raise ValueError('Force mesh is unavailable with Outline only')
                    layer_cutoff=0
                if layer_cutoff:
                    rec['clipThreshold']=layer_cutoff
                    rec.pop('cutout',None)
                    raw=p.image(k)
                raw=layer_scope.artwork(raw)
            elif scope=='preserved':
                raw=layer_scope.artwork(raw)
            if scope in ('manual','preserved'):
                cutoff=edits[k].get('alphaThreshold',0) if isinstance(edits[k],dict) else 0
            else:
                cutoff=0 if scope=='original' else layer_cutoff
            im=active_image(raw,cutoff)
            applied[k]=cutoff
            scale=1.
            if threshold and not force and scope in ('global','single'):
                from overview import paint_size
                size=paint_size(im)
                if size<=threshold:
                    raise ValueError(f'Small layer, long side  {size} px ≤ {threshold} px')
            affine=p._records[k]['affine']
            if scope in ('manual','preserved'):
                # For batch carry-over, the native writer already checks
                # intersections at final precision before publishing anything.
                m,s=manual.validate_carried(edits[k],im,affine,(lambda: p.original(k)) if scope=='preserved' and 'xy' in p._records[k] else None,
                                    check_crossings=scope!='preserved' or action!='save',
                                    glued_source=p.original(k) if item.get('glued') or (scope=='preserved' and p._records[k].get('cutout')) else None)
                if scope=='preserved':s.update(category='preserved',type='Retained')
            elif force:
                import weave, numpy as np
                q,t,_=layer_scope.force_split(im,p.original(k),affine)
                m=(q,t)
                s=weave.summary(q,t)
                _,peak=weave.raster(q,t,np.asarray(im.getchannel('A')))
                s.update(category=scoped['category'],type='Force mesh',lost=0,empty=int((peak==0).sum()),guides=0)
            elif scope=='original':
                m,s=manual.original(p.original(k))
            else:
                if plan is None:
                    plan=symmetry.load(p,session)
                    if preview_cache is not None and preview_cache.document is not None:
                        preview_cache.plan=plan
                # Both copies use the same reference scale even when one
                # source transform has a different magnification.
                anchor=plan.get(k,{}).get('leader',k)
                layout=canvas_layout(im,p._records[anchor]['affine'],canvas,strength,params['sizeContrast'])
                scale=layout['densityScale']
                args=dict(scoped,alphaThreshold=cutoff,**layout)
                m,s=layer_scope.generate(p,lookup,plan,k,im,args,canvas,pending_pairs)
            s.update(alphaThreshold=cutoff,densityScale=round(scale,5))
            if (item.get('canUnlock') or p._records[k].get('cutout')) and action!='edit':
                p.check_transfer(k,*m[:2])
        except (ValueError,IndexError,ArithmeticError,RuntimeError,OSError) as exc:
            if not batch or (scope in ('manual','preserved') and not item.get('glued')):
                raise ValueError(f"{item['path']}（{k}）　{exc}") from exc
            stats.append(dict(entry,error=str(exc),status='skipped',category='',type='—',points=item['points']))
            continue
        if action=='prepare':
            entry['edgeRoles']=_edge_roles(m)
        changes[k]=m[:2]
        entry.update(s,status={'edit':'editing','validate':'validated','preview':'previewed','prepare':'prepared','save':'saved'}[action])
        stats.append(entry)
        new+=s['points']-item['points']
        if not batch:
            note=f"  ·  Over limit {new-limit:,} pts" if limit and new>limit else ''
            if abs(scale-1)>.00005:note+=f'  ·  Scale {scale:.0%}'
            if cutoff:note+=f'  ·  Alpha > {cutoff}'
            mode=s['type'] if scope in ('manual','original','preserved') else SCOPE_NAMES[scope]+'  ·  '+s['type']
            result=dict(message=f"{mode}  ·  {item['points']} → {s['points']} pts  ·  {s['faces']} faces  ·  Narrow {s['thin']}  "+note,
                        total=new,stats=entry)
            if action=='preview' and job.get('interactivePreview') is True:
                result['edgeRoles']=_edge_roles(m)
                # Ordinary layers already have a full-resolution scan image.
                # Only send replacement art when necessary, never a raster grid.
                if job.get('needArtwork') or (max(raw.size)>1600 and not job.get('reuseArtwork')):
                    target=folder/'artwork.png'
                    raw.save(target,compress_level=1)
                    result['artwork']=str(target)
                if cutoff and cutoff!=job.get('reuseFilteredAlpha'):
                    target=folder/'filtered.png'
                    im.save(target,compress_level=1)
                    result['filtered']=str(target)
            elif action=='preview':
                from diagram import preview
                target=folder/'preview.png'
                preview(raw,item,p.original(k),m,s,target,masked=im)
                result['preview']=str(target)
            # Editing a preview must start with the exact mesh shown to the user.
            result['mesh']=manual.pack(m,im.size,cutoff)
            return result
    if not changes and action=='prepare' and job.get('reportSkipped') is True:
        return dict(total=old,message=f'Skipped {len(stats)} layers',records=stats,completedMeshes={})
    if not changes:
        reasons='\n'.join(dict.fromkeys(str(r['error']) for r in stats))
        raise ValueError(f'All  {len(stats)}  selected layers skipped. Nothing saved.\n'+reasons[:550])
    if limit and new>limit and new>old:
        raise ValueError(f"Projected total  {new:,}  pts exceeds  {limit:,}  by  {new-limit:,}  pts. Reduce body or clothing density and retry. Nothing saved.")
    if action=='prepare':
        msg=f"Meshed {len(changes)} · Skipped {len(ids)-len(changes)} · Not saved yet."
        return dict(total=new, message=msg, records=stats,
                    completedMeshes={k:manual.pack(m,p._records[k]['size'],applied[k]) for k,m in changes.items()})
    progress(len(ids),len(ids)+1,"Saving and checking copy")
    export_project(p,dest,changes)
    try:
        report=audit_file(dest,src,stats,old,new,job,relations,info['warnings'])
    except OSError:
        report=''
    count=len(changes); skipped=len(ids)-count
    msg=f"Layers saved {count} · Total {old:,} → {new:,} pts · Clipped {info['masks']}. "
    if skipped:msg+=f'{skipped}  original meshes kept. See report.'
    if not report:msg+='Saved project. Report unavailable.'
    progress(len(ids)+1,len(ids)+1,msg)
    result=dict(total=new,dest=str(dest),report=report,message=msg,records=stats,**info)
    if remember:
        result['completedMeshes']={k:manual.pack(m,p._records[k]['size'],applied[k]) for k,m in changes.items()}
    return result

def _respond(job, cache=None):
    try:
        request=json.loads(job.read_text('utf-8-sig'))
        response=dict(ok=True,error='',**run(request,job.parent,cache))
    except Exception as exc:
        response=dict(ok=False,errorCode=getattr(exc,'code',''),error=str(exc) or 'Check layers and file format.')
    result=job.with_name('result.json')
    result.write_text(json.dumps(response,ensure_ascii=False,default=int),'utf-8')
    return 0 if response['ok'] else 1


if __name__=='__main__':
    if len(sys.argv)!=2:raise SystemExit('Start from Zhidian .exe.')
    for stream in (sys.stdin,sys.stdout,sys.stderr):
        if stream is not None:stream.reconfigure(encoding='utf-8',errors='replace')
    if sys.argv[1]=='--preview-worker':
        sys.stdin.reconfigure(encoding='utf-8-sig')
        from document import PreviewCache
        cache=PreviewCache()
        for line in sys.stdin:
            _respond(Path(line.rstrip('\r\n')).resolve(),cache)
            print('preview-done',flush=True)
    else:
        raise SystemExit(_respond(Path(sys.argv[1]).resolve()))
