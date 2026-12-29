"""Command worker for 织点. No socket, credentials, cloud service or model."""
import os, sys, json, html
from pathlib import Path
from datetime import datetime
SCOPE_NAMES = {'global':'统一', 'single':'单独', 'manual':'手工', 'original':'原始', 'preserved':'保留已布'}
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
            raise ValueError('请检查图层类型')
        return value

    common=dict(profile=job['profile'],category=category(job))
    settings=job.get('layerSettings',{})
    if not isinstance(settings,dict):
        raise ValueError('单层设置应按图层 ID 提供')
    per_layer={}
    for key,options in settings.items():
        if key not in lookup:
            raise ValueError(f'工程中找不到单独设置的图层 {key}，请重新打开工程')
        if not isinstance(options,dict) or 'profile' not in options or set(options)-{'profile','category'}:
            raise ValueError(f'图层 {key} 的单层设置只接受 profile 和可选的 category')
        try:
            profile=profiles.normalize(options['profile'])
            # The limit applies once to the entire model, including unchanged
            # meshes. A saved layer preset cannot raise or lower this limit.
            for field in ('limit','minLayerSize','alphaThreshold','canvasAdapt','sizeContrast'):
                profile['params'][field]=common['profile']['params'][field]
            per_layer[key]=dict(profile=profile,category=category(options))
        except ValueError as exc:
            raise ValueError(f'图层 {key} 的单层设置有误。{exc}') from exc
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
              '保留原网格，'+rec['error'] if rec.get('error') else '已写入，复看细长面' if rec.get('thin') else '已写入')
        contents.append('<tr class="'+style+'">'+''.join('<td>'+esc(v)+'</td>' for v in vals)+'</tr>')
    done=sum('error' not in rec for rec in rows)
    doc='''<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>织点 · 布点检查</title><style>
body{font:15px/1.7 "Microsoft YaHei UI",sans-serif;color:#303030;background:#f2f2f2;padding:2vw}
h1{font-size:27px}strong{color:#145ca5}section{padding:18px 24px;border-radius:6px;background:white;overflow:auto;margin:10px 0}
table{width:100%;border-collapse:collapse;font-size:14px}
td,th{border-bottom:1px solid #dbe4e4;padding:10px;text-align:right}
th{background:#dedede;white-space:nowrap}td:first-child,th:first-child,td:last-child{text-align:left}
tr.look{color:#925325}tr.skipped{color:#aa2751}small{color:#4c676c}
</style><h1>织点　·　布点检查</h1>'''
    doc+=f"<p>{esc(source.name)}　→　{esc(dst.name)}　<small>{datetime.now():%Y-%m-%d %H:%M}</small></p>"
    doc+=f"<section><strong>整模 {old:,} → {new:,} 点　｜　{sum(bool(x['sources']) for x in relations)} 个图层有剪贴蒙版</strong>"
    for msg in warnings:doc+='<p class="look">'+esc(msg)+'</p>'
    conf=job['profile']
    singles={rec['id']:job['layerSettings'][rec['id']] for rec in rows if rec['scope']=='single'}
    edited=sum(rec['scope']=='manual' for rec in rows)
    carried=sum(rec['scope']=='preserved' for rec in rows)
    doc+=f"<p>统一配置「{esc(conf['name'])}」。选中 {len(rows)} 件，其中 {len(singles)} 件使用单独设置，{edited} 件使用手工网格，{carried} 件保留已布结果。写入 {done} 件，保留 {len(rows)-done} 件原网格。</p>"
    doc+='<details><summary>查看统一参数与分类覆盖</summary><pre>'+esc(json.dumps(conf,ensure_ascii=False,indent=2))+'</pre></details>'
    if singles:
        doc+='<details><summary>查看单独设置及对应图层 ID</summary><pre>'+esc(json.dumps(singles,ensure_ascii=False,indent=2))+'</pre></details>'
    doc+='<table><thead><tr>'+''.join('<th>'+k+'</th>' for k in ['部件路径','网格 ID','参数','实际分类','Alpha 阈值','画布系数','原点数','结果点数','三角面','色界边','细长面','空面','漏覆盖','处理结果'])+'</tr></thead>'
    doc+='<tbody>'+''.join(contents)+'</tbody></table>'
    doc+='<p>细长面指最小角低于 10° 的三角形。漏覆盖和空面按每层 Alpha 阈值以上的有效像素中心检查。原始贴图不变，低于或等于阈值的内容可能不再被网格覆盖。色界边表示网格中的纹理引导边。请在 Cubism 中复核实际变形。</p>'
    doc+='</section><section><strong>剪贴关系</strong><p>下表列出工程中所有使用剪贴蒙版的目标层。</p><table><tr><th>目标图层</th><th>网格 ID</th><th>蒙版来源</th><th>关系</th></tr>'
    for r in relations:
        status='反向剪贴' if r['inverted'] else '剪贴'
        doc+='<tr><td>'+esc(r['target'])+'</td><td>'+esc(r['id'])+'</td><td>'+('<br>'.join(esc(s) for s in r['sources']))+'</td><td>'+status+'</td></tr>'
    doc+='</table></section></html>'
    for suffix in range(1000):
        path=dst.with_name(dst.stem+'_检查'+('_'+str(suffix) if suffix else '')+'.html')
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
        raise ValueError('实时预览进程仅接受交互式预览')
    if job.get('clipEdits'):
        raise ValueError('测试版只能查看已有剪贴关系')
    if action=='learn':
        from learning import learn
        return learn(job,folder,progress)
    from document import open_document, export_project, describe_masks
    if action not in ('identify','scan','preview','save','prepare','edit','validate'):raise ValueError('测试版不支持此操作')
    src=Path(job['source']).resolve()
    if action=='save':
        dest=Path(job['dest']).resolve()
        if dest==src or dest.suffix.lower()!='.cmo3' or dest.exists():
            raise ValueError('请另存到一个新的 .cmo3 文件，原工程和已有文件受保护')
        if not dest.parent.is_dir():raise ValueError('保存文件夹不存在')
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
        return dict(items=p.items,total=old,message=f"读取 {len(p.items)} 个图层，{info['masks']} 层有蒙版",**info,**view)
    if action=='save':relations=describe_masks(p)
    if not isinstance(job.get('ids'),list) or any(not isinstance(k,str) for k in job['ids']):
        raise ValueError('请按图层 ID 列表选择要布点的图层')
    ids=list(dict.fromkeys(job['ids']))
    if not ids or any(k not in lookup for k in ids):
        raise ValueError('请重新选择要布点的图层')
    batch=action in ('prepare','save')
    unlocked=job.get('unlockedIds',[])
    if not isinstance(unlocked,list) or any(not isinstance(k,str) or k not in ids for k in unlocked):
        raise ValueError('只可解除本次选中图层的保护')
    confirmed=job.get('confirmedGlueIds',[])
    if not isinstance(confirmed,list) or any(not isinstance(k,str) or k not in unlocked for k in confirmed):
        raise ValueError('胶水确认仅适用于本次已选且解除保护的图层')
    if unlocked:
        p.unlock(unlocked,confirmed)
    if not batch and len(ids)!=1:
        raise ValueError('编辑或预览时请选择一个图层')
    edits=job.get('manualMeshes',{})
    if not isinstance(edits,dict) or any(k not in lookup for k in edits):
        raise ValueError('手工网格应按当前工程的图层 ID 提供')
    if action!='validate' and any(isinstance(value,dict) and 'segments' in value for value in edits.values()):
        raise ValueError('请先保存修改并通过网格校验，再写入工程')
    preserved=job.get('preservedIds',[])
    if not isinstance(preserved,list) or any(not isinstance(k,str) or k not in edits for k in preserved):
        raise ValueError('找不到要保留的已布网格，请重新打开最近保存的工程')
    preserved=set(preserved)
    remember=job.get('remember') is True
    if action=='validate' and ids[0] not in edits:
        raise ValueError('缺少要验证的手工网格')
    if action=='edit' and type(job.get('editOriginal',False)) is not bool:
        raise ValueError('请选择从原网格或自动布点开始编辑')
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
        raise ValueError('只能重试本次未布点的图层')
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
        title={'manual':'校验手工网格','original':'读取原网格','preserved':'保留已布网格'}.get(scope,'正在布点')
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
                        raise ValueError('仅外轮廓不支持强行布点')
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
                    raise ValueError(f'小图层，可见长边 {size} px ≤ {threshold} px')
            affine=p._records[k]['affine']
            if scope=='manual' and isinstance(edits[k],dict) and 'restore' in edits[k]:
                rec=p._records[k]
                m,s=manual.restored(edits[k],p.original(k),im,
                                    not (item.get('canUnlock') or item.get('glued') or rec.get('cutout')))
                if action=='save':rec['restoreIntent']=edits[k]['restore']
            elif scope in ('manual','preserved'):
                # For batch carry-over, the native writer already checks
                # intersections at final precision before publishing anything.
                m,s=manual.validate_carried(edits[k],im,affine,(lambda: p.original(k)) if scope=='preserved' and 'xy' in p._records[k] else None,
                                    check_crossings=scope!='preserved' or action!='save',
                                    glued_source=p.original(k) if item.get('glued') or (scope=='preserved' and p._records[k].get('cutout')) else None)
                if scope=='preserved':s.update(category='preserved',type='保留已布')
            elif force:
                import weave, numpy as np
                q,t,_=layer_scope.force_split(im,p.original(k),affine)
                m=(q,t)
                s=weave.summary(q,t)
                _,peak=weave.raster(q,t,np.asarray(im.getchannel('A')))
                s.update(category=scoped['category'],type='强行布点',lost=0,empty=int((peak==0).sum()),guides=0)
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
            note=f"  ·  超出上限 {new-limit:,} 点" if limit and new>limit else ''
            if abs(scale-1)>.00005:note+=f'  ·  画布系数 {scale:.0%}'
            if cutoff:note+=f'  ·  Alpha > {cutoff}'
            mode=s['type'] if scope in ('manual','original','preserved') else SCOPE_NAMES[scope]+'  ·  '+s['type']
            result=dict(message=f"{mode}  ·  {item['points']} → {s['points']} 点  ·  {s['faces']} 面  ·  细长面 {s['thin']} 个"+note,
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
        return dict(total=old,message=f'已跳过 {len(stats)} 层',records=stats,completedMeshes={})
    if not changes:
        reasons='\n'.join(dict.fromkeys(str(r['error']) for r in stats))
        raise ValueError(f'所选 {len(stats)} 层均已跳过，未写入文件。\n'+reasons[:550])
    if limit and new>limit and new>old:
        raise ValueError(f"预计整模 {new:,} 点，超出上限 {limit:,} 点的限制，共超出 {new-limit:,} 点。未写入文件，请调低身体或衣物密度后再试。")
    if action=='prepare':
        msg=f"已布 {len(changes)} 层，跳过 {len(ids)-len(changes)} 层，结果尚未另存。"
        return dict(total=new, message=msg, records=stats,
                    completedMeshes={k:manual.pack(m,p._records[k]['size'],applied[k]) for k,m in changes.items()})
    progress(len(ids),len(ids)+1,"正在保存副本并读回核对")
    export_project(p,dest,changes)
    try:
        report=audit_file(dest,src,stats,old,new,job,relations,info['warnings'])
    except OSError:
        report=''
    count=len(changes); skipped=len(ids)-count
    msg=f"已写入 {count} 件，整模 {old:,} → {new:,} 点。{info['masks']} 层有蒙版。"
    if skipped:msg+=f'{skipped} 件保留原网格，请查看检查报告。'
    if not report:msg+='工程已保存，但检查报告未能写入。'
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
        response=dict(ok=False,errorCode=getattr(exc,'code',''),error=str(exc) or '工程处理失败，请检查图层和文件格式。')
    result=job.with_name('result.json')
    result.write_text(json.dumps(response,ensure_ascii=False,default=int),'utf-8')
    return 0 if response['ok'] else 1


if __name__=='__main__':
    if len(sys.argv)!=2:raise SystemExit('请从织点.exe启动。')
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
