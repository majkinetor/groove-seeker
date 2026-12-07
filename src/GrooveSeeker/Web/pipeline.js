let activeSession=null,pipelineBusy=false,activePartial=null;
const sessionsDialog=$('sessionsDialog');Object.defineProperty(sessionsDialog,'open',{get:()=>!sessionsDialog.hidden});sessionsDialog.showModal=()=>{if(typeof setActivityTab==='function')setActivityTab(false);sessionsDialog.hidden=false;$('resultsSection').hidden=true;window.scrollTo(0,0)};sessionsDialog.close=()=>{if(sessionsDialog.hidden)return;sessionsDialog.hidden=true;if($('activityTab')?.hidden!==false)$('resultsSection').hidden=false;sessionsDialog.dispatchEvent(new Event('close'))};
$('openSessions').addEventListener('click',()=>{if(sessionsDialog.open){sessionsDialog.close();return}sessionsDialog.showModal();$('openSessions').setAttribute('aria-expanded','true');listSessions()});
$('closeSessions').addEventListener('click',()=>sessionsDialog.close());
sessionsDialog.addEventListener('close',()=>{$('openSessions').setAttribute('aria-expanded','false')});
sessionsDialog.addEventListener('click',event=>{if(event.target!==sessionsDialog)return;const r=sessionsDialog.getBoundingClientRect();if(event.clientX<r.left||event.clientX>r.right||event.clientY<r.top||event.clientY>r.bottom)sessionsDialog.close()});

const sessionHeaders={'X-Groove-Token':token,'Content-Type':'application/json'};
function newId(){return Array.from(crypto.getRandomValues(new Uint8Array(16)),x=>x.toString(16).padStart(2,'0')).join('')}
function choices(){return {automaticReplace:$('automaticReplace').checked,distinctTarget:Math.min(20,Math.max(1,Number($('distinctTarget').value)||3)),search:$('stepSearch').checked,download:$('stepDownload').checked,verify:$('stepVerify').checked,spectrum:$('stepSpectrum').checked}}
function restoreChoices(c){$('automaticReplace').checked=c.automaticReplace||false;$('distinctTarget').value=c.distinctTarget||3;$('stepSearch').checked=c.search;$('stepDownload').checked=c.download;$('stepVerify').checked=c.verify;$('stepSpectrum').checked=c.spectrum??c.verify}
try{const saved=JSON.parse(localStorage.getItem('groove-pipeline')||'null');if(saved)restoreChoices(saved)}catch{}
function persistPipelineChoices(){try{localStorage.setItem('groove-pipeline',JSON.stringify(choices()))}catch{}if(activeSession&&!pipelineBusy){activeSession.options=choices();saveSession().catch(()=>{})}}
for(const id of ['stepSearch','stepDownload','stepVerify','stepSpectrum','distinctTarget','automaticReplace'])$(id).addEventListener('change',()=>queueMicrotask(persistPipelineChoices));
function stepCopies(delta){const el=$('distinctTarget');const next=Math.min(20,Math.max(1,(Number(el.value)||3)+delta));if(String(next)!==el.value){el.value=String(next);persistPipelineChoices()}}
$('copiesDec').addEventListener('pointerdown',e=>{if(e.button!==0)return;e.preventDefault();stepCopies(-1)});
$('copiesInc').addEventListener('pointerdown',e=>{if(e.button!==0)return;e.preventDefault();stepCopies(1)});
$('copiesDec').addEventListener('click',e=>e.preventDefault());
$('copiesInc').addEventListener('click',e=>e.preventDefault());
function rememberInput(value){let items=[];try{items=JSON.parse(localStorage.getItem('groove-inputs')||'[]')}catch{}items=[value,...items.filter(x=>x!==value)].slice(0,20);try{localStorage.setItem('groove-inputs',JSON.stringify(items))}catch{}drawRecent(items)}
function drawRecent(items){$('recentInputs').replaceChildren(...items.map(v=>{const o=el('option');o.value=v;return o}))}
try{drawRecent(JSON.parse(localStorage.getItem('groove-inputs')||'[]'))}catch{}
async function saveSession(){const response=await authorizedFetch('/api/sessions/'+activeSession.id,{method:'PUT',headers:sessionHeaders,body:JSON.stringify({json:JSON.stringify(activeSession)})});if(!response.ok)await responseJson(response);await listSessions()}
async function deleteSession(item,name){if(!confirm(`Delete session "${name}" along with its downloaded files, comparisons, and backups?\n\nYour music folder will not be touched.`))return;try{const response=await authorizedFetch('/api/sessions/'+item.id,{method:'DELETE',headers:{'X-Groove-Token':token}});if(!response.ok)await responseJson(response);if(activeSession?.id===item.id){sessionsDialog.close();clearSessionView();$('sessionInput').value=''}else await listSessions()}catch(e){alert('Delete failed: '+e.message)}}
function fmtBytes(n){return n>=1073741824?(n/1073741824).toFixed(2)+' GB':(n/1048576).toFixed(1)+' MB'}
async function trimSession(item,name,row){const open=row.nextElementSibling?.classList.contains('session-usage');if(open){row.nextElementSibling.remove();return}const box=el('div','Measuring…','session-usage small');row.after(box);const draw=async()=>{try{const u=await responseJson(await authorizedFetch(`/api/sessions/${item.id}/usage`,{headers:{'X-Groove-Token':token}}));box.replaceChildren();const line=(label,bytes,hint,part,warn)=>{const r=el('div',null,'usage-row');const lab=el('div',null,'usage-label');lab.append(el('span',label),el('small',hint));const bar=el('div',null,'usage-bar');const fill=el('span');fill.style.width=Math.max(bytes?0.5:0,100*bytes/Math.max(u.total,1)).toFixed(1)+'%';if(part)fill.className='trimmable';bar.append(fill);r.append(lab,el('span',fmtBytes(bytes),'usage-size'),bar);if(!(part&&bytes>0))r.append(el('span'));if(part&&bytes>0)r.append(button('Trim',async()=>{if(!confirm(`Trim ${label.toLowerCase()} of "${name}"?\n\nFrees ${fmtBytes(bytes)}.\n${warn}`))return;try{const res=await responseJson(await authorizedFetch(`/api/sessions/${item.id}/trim?part=${part}`,{method:'POST',headers:{'X-Groove-Token':token}}));alert(`Freed ${fmtBytes(res.bytes)} (${res.files} file(s)).`+(res.skipped?`\n${res.skipped} comparison(s) still running were skipped.`:''));await draw();listSessions();if(activeSession?.id===item.id&&part==='candidates')openSession(item.id,false)}catch(e){alert('Trim failed: '+e.message)}},'secondary'));box.append(r)};
 line('Unselected candidates',u.unselected,`${u.unselectedFiles} file(s) not chosen as winner`,'candidates','Only tracks with a selected winner are affected; winners and originals are kept.');
 line('Kept downloads',u.kept,'winners and tracks without a decision');
 line('Analysis previews',u.previews,'audio for listening in Quality','previews','Metrics and spectra are kept. Listening previews are rebuilt on demand when the lane file still exists (first play of a lane takes a few seconds); lanes whose candidate was trimmed can no longer be played.');
 line('Analysis data',u.analysis,'metrics, spectra, alignment');
 line('Backups',u.backups,'originals replaced by winners','backups','Replacements can no longer be undone.');
 if(u.other>0)line('Other',u.other,'session file, logs');
 const t=el('div',null,'usage-row usage-total');t.append(el('div','Total','usage-label'),el('span',fmtBytes(u.total),'usage-size'),el('span'),el('span'));box.append(t)}catch(e){box.textContent=e.message}};await draw()}
async function listSessions(){try{const response=await authorizedFetch('/api/sessions',{headers:{'X-Groove-Token':token}});const items=await responseJson(response),box=$('sessions');box.replaceChildren();if(!items.length){box.append(el('span','No sessions yet','small'));return}for(const item of items){let label=item.label||'Untitled session';const path=label.replace(/[\\/]+$/,'').split(/[\\/]/);const name=item.name||path.at(-1)||label;const row=el('div',null,'session-row');const b=button('',()=>openSession(item.id),'session-item'+(activeSession?.id===item.id?' active':''));b.title=label;const size=el('span',item.sizeBytes>=1073741824?(item.sizeBytes/1073741824).toFixed(2)+' GB':(item.sizeBytes/1048576).toFixed(1)+' MB','session-size');size.title='Session disk usage: downloads, analysis, reports and backups';b.append(el('span',name,'session-name'),size,el('span',new Date(item.updated).toLocaleDateString(undefined,{month:'short',day:'numeric',hour:'2-digit',minute:'2-digit'}),'session-date'));const trim=el('button','Size','session-trim');trim.type='button';trim.title='Show disk usage by component and trim parts';trim.onclick=e=>{e.stopPropagation();trimSession(item,name,row)};const del=el('button','×','session-del');del.type='button';del.title='Delete session and all its downloaded files';del.setAttribute('aria-label','Delete '+name);del.onclick=e=>{e.stopPropagation();deleteSession(item,name)};const ren=el('button','✎','session-trim');ren.type='button';ren.title='Rename session';ren.onclick=async e=>{e.stopPropagation();const v=prompt('Session name (empty restores default):',item.name||name);if(v===null)return;try{await responseJson(await authorizedFetch(`/api/sessions/${item.id}/rename`,{method:'POST',headers:{'Content-Type':'application/json','X-Groove-Token':token},body:JSON.stringify({name:v.trim()})}));if(activeSession?.id===item.id){if(v.trim())activeSession.name=v.trim();else delete activeSession.name;$('sessionTitle').textContent=activeSession.name||activeSession.label.replace(/[\/]+$/,'').split(/[\/]/).pop()||activeSession.label}listSessions()}catch(err){alert('Rename failed: '+err.message)}};row.append(b,ren,trim,del);box.append(row)}}catch(e){$('sessions').textContent=e.message}}
function updateExpandToggleLabel(){const b=$('expandToggleBtn');if(b)b.textContent=expandAllTracks?'▾ Collapse all':'▸ Expand all'}
function sessionPendingWinners(){
  if(!activeSession)return[];
  const replacedKeys=new Set();
  for(const run of activeSession.runs||[]){
    for(const item of run.value?.results||[]){
      if(item?.replaced){const r=item.recording||item.input||item;replacedKeys.add(trackBaseKey(r));}
    }
  }
  const byTrack=new Map();
  for(const run of activeSession.runs||[]){
    for(const item of run.value?.results||[]){
      if(item?.comparisonId&&item.winner!=null&&item.winner>0&&!item.replaced){
        const r=item.recording||item.input||item;
        const key=trackBaseKey(r);
        if(replacedKeys.has(key))continue;
        const name=[r.artist||r.artists?.join(', '),r.title].filter(Boolean).join(' — ')||r.path?.split(/[\\/]/).pop()||item.comparisonId;
        byTrack.set(key,{comparisonId:item.comparisonId,winner:item.winner,name});
      }
    }
  }
  return [...byTrack.values()];
}

function sessionAppliedReplacements(){
  if(!activeSession)return[];
  const byId=new Map();
  for(const run of activeSession.runs||[]){
    for(const item of run.value?.results||[]){
      if(item?.comparisonId&&item.replaced){
        const r=item.recording||item.input||item;
        const name=[r.artist||r.artists?.join(', '),r.title].filter(Boolean).join(' — ')||r.path?.split(/[\\/]/).pop()||item.comparisonId;
        byId.set(item.comparisonId,{comparisonId:item.comparisonId,name});
      }
    }
  }
  return [...byId.values()];
}

async function replaceAllWinners(btn){
  const targets=sessionPendingWinners();
  if(!targets.length)return;
  const preview=targets.map(t=>`• ${t.name} → ${String.fromCharCode(65+t.winner)}`).join('\n');
  if(!confirm(`Replace ${targets.length} original track(s) with their selected winners?\n\n${preview}\n\nVerified backups will be kept in .groove-backups for Undo (original tags & artwork preserved).`))return;
  const prevText=btn.textContent;
  btn.disabled=true;
  let ok=0;const failed=[];
  for(let i=0;i<targets.length;i++){
    const t=targets[i];
    btn.textContent=`Replacing ${i+1}/${targets.length}…`;
    try{
      await qualityRequest(`/api/comparisons/${t.comparisonId}/replace`,{candidate:t.winner,preserveMetadata:typeof appPreferences!=='undefined'?appPreferences.preserveMetadataByDefault:true});
      await syncQualityWinnerToSession(t.comparisonId,t.winner,true);
      ok++;
    }catch(e){
      failed.push(`${t.name}: ${e.message}`);
    }
  }
  btn.disabled=false;
  btn.textContent=prevText;
  drawRuns();
  const summary=`Replaced ${ok}/${targets.length} track(s) with winners.`+(failed.length?`\n\nSkipped/failed:\n${failed.join('\n')}`:' Verified backups saved in .groove-backups.');
  alert(summary);
  if(current&&typeof render==='function')render(current);
}

async function undoAllReplacements(btn){
  const targets=sessionAppliedReplacements();
  if(!targets.length)return;
  const preview=targets.map(t=>`• ${t.name}`).join('\n');
  if(!confirm(`Restore ${targets.length} original track(s) from verified backups?\n\n${preview}`))return;
  const prevText=btn.textContent;
  btn.disabled=true;
  let ok=0;const failed=[];
  for(let i=0;i<targets.length;i++){
    const t=targets[i];
    btn.textContent=`Restoring ${i+1}/${targets.length}…`;
    try{
      await qualityRequest(`/api/comparisons/${t.comparisonId}/undo`,{});
      await syncQualityWinnerToSession(t.comparisonId,undefined,false);
      ok++;
    }catch(e){
      failed.push(`${t.name}: ${e.message}`);
    }
  }
  btn.disabled=false;
  btn.textContent=prevText;
  drawRuns();
  const summary=`Restored ${ok}/${targets.length} original track(s).`+(failed.length?`\n\nSkipped/failed:\n${failed.join('\n')}`:'');
  alert(summary);
  if(current&&typeof render==='function')render(current);
}

function sessionMissingTracks(){
  if(!activeSession||!activeSession.runs?.length)return[];
  const latest=activeSession.runs.at(-1)?.value;
  const view=sessionTrackView(latest);
  const tracks=view?.results||[];
  return unresolvedTracks({results:tracks}).filter(t=>!(t.downloads?.length)&&!/^(FLAC|WAV|AIFF|ALAC|APE|WV)$/i.test(t.recording?.format||''));
}

async function retryMissingTracks(){
  if(pipelineBusy||!activeSession)return;
  const missing=sessionMissingTracks();
  if(!missing.length){alert('No unresolved tracks are missing downloads.');return}
  const options=choices();
  activeSession.options=options;
  pipelineBusy=true;$('startPipeline').disabled=true;
  try{
    if(!activeSession.downloadPath){
      const created=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));
      activeSession.downloadPath=created.path;await saveSession();
    }
    const subset={recordings:missing.map(t=>({...t.recording,trackNumber:t._resultIndex+1}))};
    const count=missing.length;
    const separator=activeSession.downloadPath.includes('\\')?'\\':'/';
    const checkpoint=activeSession.downloadPath+separator+'retry-'+newId().slice(0,12)+'.checkpoint.json';
    if(options.download){
      activeSession.pendingDownload={distinctTarget:options.distinctTarget||3,verify:options.verify,spectrum:options.spectrum,started:Date.now()};
      await saveSession();drawRuns();
      const combined=await executeStep('search-fetch-batch',[await stage(subset),String(count),checkpoint,activeSession.downloadPath,String(options.distinctTarget||3),...(options.verify?[]:['no-fingerprint'])],'Search & Download (retry)',missing.map(t=>t._resultIndex));
      activeSession.runs.push({step:'Search',time:Date.now(),value:combined.value.search,log:combined.log});
      activeSession.runs.push({step:'Download',time:Date.now(),value:combined.value.download,log:combined.log});
      activeSession.pendingDownload=null;
      await saveSession();drawRuns();show(combined.value.download,'Downloads',combined.log+'\n'+JSON.stringify(combined.value.download,null,2));
      if(options.verify||options.spectrum)await queueQuality(combined.value.download);
    }else{
      const searched=await executeStep('search-batch',[await stage(subset),String(count),checkpoint],'Search (retry)',missing.map(t=>t._resultIndex));
      activeSession.runs.push({step:'Search',time:Date.now(),...searched});
      await saveSession();drawRuns();show(searched.value,'Search results',searched.log+'\n'+JSON.stringify(searched.value,null,2));
    }
    $('progress').hidden=true;
  }catch(e){
    reportClientError('Retry missing: '+(e.stack||e.message));
    $('progress').hidden=false;$('status').textContent=e.message;
  }finally{
    pipelineBusy=false;$('startPipeline').disabled=false;drawRuns();
  }
}

function drawRuns(){
  const box=$('sessionRuns');box.replaceChildren();
  const logTabs=$('logRunTabs');if(logTabs){logTabs.replaceChildren();logTabs.hidden=true}
  if(!activeSession||(!activeSession.runs.length&&!activeSession.pendingSearch&&!activeSession.pendingDownload)){box.hidden=true;return}
  box.hidden=false;

  if(logTabs&&activeSession.runs.length){
    logTabs.hidden=false;
    for(let i=0;i<activeSession.runs.length;i++){
      const run=activeSession.runs[i];
      const tab=el('button',null,'run-tab'+(i===activeSession.runs.length-1?' active':''));tab.type='button';
      const tm=new Date(run.time).toLocaleTimeString([],{hour:'2-digit',minute:'2-digit'});
      tab.append(document.createTextNode(run.step+' '),el('time',tm));
      tab.onclick=()=>{
        for(const t of logTabs.querySelectorAll('.run-tab'))t.classList.remove('active');
        tab.classList.add('active');
        $('log').textContent=run.log||'No activity recorded for this step.';
        $('output').textContent=JSON.stringify(run.value,null,2);
      };
      logTabs.append(tab);
    }
  }

  const lastRun=activeSession.runs.at(-1);
  if(lastRun){
    const tm=new Date(lastRun.time).toLocaleTimeString([],{hour:'2-digit',minute:'2-digit'});
    box.append(el('span',`${lastRun.step} · ${tm}`,'zone-label'));
  }

  const right=el('div',null,'bar-right');
  const winners=sessionPendingWinners();
  if(winners.length){
    const applyBtn=el('button',`★ Replace winners (${winners.length})`,'act-btn sm winner-action');applyBtn.type='button';
    applyBtn.title='Backup originals and replace all tracks with a non-original winner selected';
    applyBtn.onclick=()=>replaceAllWinners(applyBtn);
    right.append(applyBtn);
  }
  const applied=sessionAppliedReplacements();
  if(applied.length){
    const undoAllBtn=el('button',`↺ Undo all (${applied.length})`,'act-btn sm');undoAllBtn.type='button';
    undoAllBtn.title='Restore all replaced original tracks from verified backups';
    undoAllBtn.onclick=()=>undoAllReplacements(undoAllBtn);
    right.append(undoAllBtn);
  }
  const isRunningHere=pipelineBusy||(opRunningSessionId&&activeSession.id===opRunningSessionId);
  if(activeSession.pendingSearch&&!isRunningHere){
    right.append(button('▶ Resume search',resumeSearch,'act-btn sm accent-outline'));
  }
  if(activeSession.pendingDownload&&!isRunningHere&&activeSession.runs.some(x=>x.step==='Search')){
    const rdlBtn=button('▶ Resume download',resumeDownload,'act-btn sm accent-outline');
    rdlBtn.title='Continue downloading from the exact track where it stopped (skips completed tracks and tops up partial ones)';
    right.append(rdlBtn);
  }
  const missing=sessionMissingTracks();
  if(!isRunningHere&&missing.length&&activeSession.runs.some(x=>x.step==='Search'||x.step==='Download')){
    const retryBtn=el('button',`↻ Retry missing (${missing.length})`,'act-btn sm accent-outline');retryBtn.type='button';
    retryBtn.title='Search & download unresolved tracks without downloads; preserves all winner choices, including the original';
    retryBtn.onclick=retryMissingTracks;
    right.append(retryBtn);
  }
  if(!isRunningHere&&activeSession.runs.length){
    right.append(button('↻ Run unresolved',runUnresolved,'act-btn sm'));
  }
  if(!isRunningHere&&activeSession.runs.some(x=>x.step==='Search')){
    const moreWrap=el('div',null,'more-wrap');
    const moreBtn=el('button','⋯ More ▾','act-btn sm');moreBtn.type='button';moreBtn.setAttribute('aria-expanded','false');
    const menu=el('div',null,'more-menu');menu.hidden=true;
    const dlAgain=el('button','↓ Download search results again','more-item');dlAgain.type='button';
    dlAgain.onclick=()=>{menu.hidden=true;redownload()};
    const recBtn=el('button','↺ Recover downloaded files','more-item');recBtn.type='button';
    recBtn.onclick=()=>{menu.hidden=true;recoverQualityDownloads()};
    menu.append(dlAgain,recBtn);
    moreBtn.onclick=e=>{e.stopPropagation();const open=menu.hidden;menu.hidden=!open;moreBtn.setAttribute('aria-expanded',String(open))};
    moreWrap.append(moreBtn,menu);
    right.append(moreWrap);
  }
  right.append(el('span','','deck-sep'));
  if(pinnedFilter)right.append(pinnedFilter);
  const expBtn=el('button',expandAllTracks?'▾ Collapse all':'▸ Expand all','act-btn sm ghost');
  expBtn.type='button';expBtn.id='expandToggleBtn';expBtn.title='Expand or collapse all track rows';
  expBtn.onclick=()=>{
    expandAllTracks=!expandAllTracks;
    for(const row of results.querySelectorAll('.recording'))row.open=expandAllTracks;
    updateExpandToggleLabel();
  };
  right.append(expBtn);
  box.append(right);
}
document.addEventListener('click',()=>{for(const m of document.querySelectorAll('.more-menu'))m.hidden=true});
async function autoRecoverPartialDownload(logText){
  if(!activeSession)return;
  try{
    const recovered=await responseJson(await authorizedFetch(`/api/sessions/${activeSession.id}/recover-downloads`,{headers:{'X-Groove-Token':token}}));
    if(recovered.results?.length||recovered.acquisition?.length){
      activeSession.runs.push({step:'Download',time:Date.now(),value:recovered,log:logText||'Recovered partial downloads after stop.'});
      await saveSession();drawRuns();
      show(recovered,'Downloads (paused)',(logText?logText+'\n':'')+JSON.stringify(recovered,null,2));
    }
  }catch{}
}
async function resumeDownload(){
  if(pipelineBusy||!activeSession)return;
  const searchRuns=activeSession.runs.filter(x=>x.step==='Search'&&Array.isArray(x.value?.results));
  if(!searchRuns.length)return;
  const searchByKey=new Map();
  for(const run of searchRuns)for(const item of run.value.results){const rec=item.recording||item.input||item;searchByKey.set(trackBaseKey(rec),item);}
  const view=sessionTrackView(activeSession.runs.at(-1)?.value);
  const tracks=view?.results||[];
  const options=choices();
  const target=Number(options.distinctTarget||activeSession.pendingDownload?.distinctTarget||activeSession.options?.distinctTarget||3);
  const remaining=[];
  for(const t of tracks){
    if(t.replaced||/^(FLAC|WAV|AIFF|ALAC|APE|WV)$/i.test(t.recording?.format||''))continue;
    const dlCount=t.downloads?.length||0;
    if(dlCount>=target)continue;
    if(dlCount===0&&(t.downloadStatus==='no-distinct-candidate'||t.downloadStatus==='not-found'||t.downloadStatus==='needs-review'))continue;
    const searchItem=searchByKey.get(trackBaseKey(t.recording));
    if(!searchItem)continue;
    remaining.push({
      ...searchItem,
      trackNumber:t._resultIndex+1,
      existingPaths:t.downloads.map(d=>d.path).filter(Boolean),
      existingPeers:t.downloads.map(d=>`${d.peer||''}|${d.remotePath||''}`).filter(x=>x!=='|')
    });
  }
  if(!remaining.length){
    activeSession.pendingDownload=null;await saveSession();drawRuns();
    $('resultSubtitle').textContent='All tracks are already downloaded.';
    return;
  }
  activeSession.options=options;
  activeSession.pendingDownload={distinctTarget:target,verify:options.verify,spectrum:options.spectrum,started:Date.now()};
  await saveSession();drawRuns();
  pipelineBusy=true;$('startPipeline').disabled=true;
  try{
    if(!activeSession.downloadPath){
      const created=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));
      activeSession.downloadPath=created.path;await saveSession();
    }
    const sub=await responseJson(await authorizedFetch('/api/folder',{method:'POST',headers:sessionHeaders,body:JSON.stringify({parent:activeSession.downloadPath,name:'resume-'+newId().slice(0,12)})}));
    const downloaded=await executeStep('fetch-batch',[await stage({results:remaining}),sub.path,String(target),...(options.verify?[]:['no-fingerprint'])],'Download (resumed)');
    activeSession.runs.push({step:'Download',time:Date.now(),...downloaded});
    activeSession.pendingDownload=null;
    await saveSession();drawRuns();
    show(downloaded.value,'Downloads',downloaded.log+'\n'+JSON.stringify(downloaded.value,null,2));
    if(options.verify||options.spectrum){
      const mergedView=sessionTrackView(downloaded.value);
      const allDownloads=(mergedView?.results||[]).flatMap(t=>t.downloads||[]);
      await queueQuality(allDownloads.length?{results:allDownloads}:downloaded.value);
    }
    $('progress').hidden=true;
  }catch(e){
    reportClientError('Resume download: '+(e.stack||e.message));
    $('progress').hidden=false;$('status').textContent=e.message;
  }finally{
    pipelineBusy=false;$('startPipeline').disabled=false;drawRuns();
  }
}
function resumeSkipArg(list,target){try{const view=sessionTrackView(activeSession.runs.at(-1)?.value);const done=new Set((view?.results||[]).filter(t=>t.replaced||t.winner||t.selected||(t.downloads?.length||0)>=target).map(t=>trackBaseKey(t.recording)));const nums=(Array.isArray(list)?list:list?.recordings||[]).map((r,i)=>done.has(trackBaseKey(r.recording||r))?i+1:0).filter(Boolean);return nums.length?['skip='+nums.join(',')]:[]}catch{return[]}}
async function resumeSearch(){if(pipelineBusy||!activeSession?.pendingSearch)return;const pending=activeSession.pendingSearch,imported=activeSession.runs[pending.inputRun];if(!imported){$('resultSubtitle').textContent='The imported recordings are missing.';return}pipelineBusy=true;$('startPipeline').disabled=true;try{const options=activeSession.options||{};if(options.download){if(!activeSession.downloadPath){const ds=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));activeSession.downloadPath=ds.path;await saveSession()}const combined=await executeStep('search-fetch-batch',[await stage(imported.value),String(pending.count),pending.checkpoint,activeSession.downloadPath,String(options.distinctTarget||3),...resumeSkipArg(imported.value,options.distinctTarget||3),...(options.verify?[]:['no-fingerprint'])],'Search & Download');const t=Date.now();activeSession.runs.push({step:'Search',time:t,value:combined.value.search,log:combined.log},{step:'Download',time:t,value:combined.value.download,log:combined.log});activeSession.pendingSearch=null;await saveSession();drawRuns();show(combined.value.download,'Downloads',combined.log);if(options.verify||options.spectrum)await queueQuality(combined.value.download);$('progress').hidden=true;return}const searched=await executeStep('search-batch',[await stage(imported.value),String(pending.count),pending.checkpoint],'Search');activeSession.runs.push({step:'Search',time:Date.now(),...searched});activeSession.pendingSearch=null;await saveSession();drawRuns();show(searched.value,'Search results',searched.log+'\n'+JSON.stringify(searched.value,null,2));if(options.download){activeSession.pendingDownload={distinctTarget:options.distinctTarget||3,verify:options.verify,spectrum:options.spectrum,started:Date.now()};await saveSession();drawRuns();const downloaded=await executeStep('fetch-batch',[await stage(searched.value),activeSession.downloadPath,String(options.distinctTarget||3),...(options.verify?[]:['no-fingerprint'])],'Download');activeSession.runs.push({step:'Download',time:Date.now(),...downloaded});activeSession.pendingDownload=null;await saveSession();drawRuns();show(downloaded.value,'Downloads',downloaded.log+'\n'+JSON.stringify(downloaded.value,null,2));if(options.verify||options.spectrum){await queueQuality(downloaded.value)}}$('progress').hidden=true}catch(e){reportClientError('Pipeline: '+(e.stack||e.message));$('progress').hidden=false;$('status').textContent=e.message}finally{pipelineBusy=false;$('startPipeline').disabled=false;drawRuns()}}
async function redownload(){if(pipelineBusy||!activeSession)return;const search=[...activeSession.runs].reverse().find(x=>x.step==='Search');if(!search)return;const view=sessionTrackView(activeSession.runs.at(-1)?.value);const idxByKey=new Map((view?.results||[]).map(t=>[trackBaseKey(t.recording),t._resultIndex+1]));const skipSet=new Set(view?.results?.filter(t=>t.replaced||t.downloads?.length).map(t=>trackIdentity(t.recording))||[]);const filteredResults=(search.value?.results||[]).filter(item=>!skipSet.has(trackIdentity(item.recording||item.input||item))).map(item=>({...item,trackNumber:idxByKey.get(trackBaseKey(item.recording||item.input||item))}));const targetSearch=filteredResults.length?{...search.value,results:filteredResults}:search.value;pipelineBusy=true;$('startPipeline').disabled=true;try{if(!activeSession.downloadPath){const created=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));activeSession.downloadPath=created.path;await saveSession()}activeSession.pendingDownload={distinctTarget:activeSession.options.distinctTarget||3,verify:activeSession.options.verify,spectrum:activeSession.options.spectrum,started:Date.now()};await saveSession();drawRuns();const response=await authorizedFetch('/api/folder',{method:'POST',headers:sessionHeaders,body:JSON.stringify({parent:activeSession.downloadPath,name:'retry-'+newId().slice(0,12)})});const session=await responseJson(response);const downloaded=await executeStep('fetch-batch',[await stage(targetSearch),session.path,String(activeSession.options.distinctTarget||3),...(activeSession.options.verify?[]:['no-fingerprint'])],'Download');activeSession.runs.push({step:'Download',time:Date.now(),...downloaded});activeSession.pendingDownload=null;await saveSession();drawRuns();show(downloaded.value,'Downloads',downloaded.log+'\n'+JSON.stringify(downloaded.value,null,2));$('status').textContent='Download complete';if(activeSession.options.verify||activeSession.options.spectrum)await queueQuality(downloaded.value)}catch(e){reportClientError('Pipeline: '+(e.stack||e.message));$('progress').hidden=false;$('status').textContent=e.message}finally{pipelineBusy=false;$('startPipeline').disabled=false;drawRuns()}}
async function openSession(id,navigate=true){if(pipelineBusy)return;try{activePartial=null;{const box=el('div','','empty session-loading');box.append(el('div','Loading session…'),el('div','','loading-bar'));results.replaceChildren(box)}activeSession=await responseJson(await authorizedFetch('/api/sessions/'+id,{headers:{'X-Groove-Token':token}}));if(navigate&&location.pathname!=='/sessions/'+id)window.history.pushState(null,'','/sessions/'+id);document.title=(activeSession.label.split(/[\\/]/).pop()||'Session')+' · Groove Seeker '+(document.querySelector('meta[name=groove-build]')?.content||'');sessionsDialog.close();if(typeof setActivityTab==='function')setActivityTab(false);$('sessionInput').value=activeSession.input;$('inputKind').value=activeSession.kind;restoreChoices(activeSession.options);$('sessionTitle').textContent=activeSession.name||activeSession.label.replace(/[\\\\/]+$/,'').split(/[\\\\/]/).pop()||activeSession.label;$('sessionTitle').title=activeSession.label;drawRuns();await listSessions();await hydrateSessionAssets();const latest=activeSession.runs.at(-1);if(latest)show(latest.value,latest.step,(latest.log||'')+'\n'+JSON.stringify(latest.value,null,2));else{$('results').replaceChildren(el('div','This session has no completed steps.','empty'))}if(typeof queueMissingSessionQuality==='function')queueMissingSessionQuality();restoreSessionScroll(id);}catch(e){$('resultSubtitle').textContent=e.message}}
function clearSessionView(){if(location.pathname!=='/')window.history.pushState(null,'','/');document.title='Groove Seeker '+(document.querySelector('meta[name=groove-build]')?.content||'');activeSession=null;activePartial=null;trackActivity.clear();current=null;currentLabel='';if(typeof setActivityTab==='function')setActivityTab(false);$('sessionTitle').textContent='Find better recordings';if(pinnedFilter)document.querySelector('.result-head')?.append(pinnedFilter);$('sessionRuns').replaceChildren();$('sessionRuns').hidden=true;if($('logRunTabs')){$('logRunTabs').replaceChildren();$('logRunTabs').hidden=true}$('resultTitle').textContent='Results';$('resultSubtitle').textContent='Choose an input to begin.';$('resultActions').replaceChildren();if($('filter')){$('filter').value='';$('filter').hidden=true}if($('filterToggle')){$('filterToggle').hidden=true;$('filterToggle').setAttribute('aria-expanded','false')}$('results').replaceChildren(el('div','Your recordings, candidates, and comparisons will appear here.','empty'));$('progress').hidden=true;$('log').textContent='No activity yet.';$('output').textContent='No output yet.';listSessions()}
$('newSession').addEventListener('click',()=>{sessionsDialog.close();if(pipelineBusy){window.location.assign('/');return}clearSessionView();$('sessionInput').value='';$('sessionInput').focus()});
$('brandHome')?.addEventListener('click',e=>{if(e.metaKey||e.ctrlKey||e.shiftKey||e.altKey||e.button!==0)return;e.preventDefault();sessionsDialog.close();if(typeof qualityDialog!=='undefined'&&qualityDialog?.open)qualityDialog.close();if(pipelineBusy){window.location.assign('/');return}clearSessionView();$('sessionInput').value=''});
$('sessionInput').addEventListener('input',()=>{if(!pipelineBusy&&activeSession&&$('sessionInput').value.trim()!==activeSession.input)clearSessionView()});
$('sessionInput').addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();startPipeline(false)}});
$('browseInput').addEventListener('click',()=>openBrowser($('sessionInput')));
$('inputKind').addEventListener('change',()=>{$('browseInput').hidden=$('inputKind').value!=='scan';if(!pipelineBusy&&activeSession&&$('inputKind').value!==activeSession.kind)clearSessionView()});
$('stepDownload').addEventListener('change',()=>{if($('stepDownload').checked)$('stepSearch').checked=true;else {$('stepVerify').checked=false;$('stepSpectrum').checked=false}});
$('stepVerify').addEventListener('change',()=>{if($('stepVerify').checked){$('stepDownload').checked=true;$('stepSearch').checked=true}});
$('stepSpectrum').addEventListener('change',()=>{if($('stepSpectrum').checked){$('stepDownload').checked=true;$('stepSearch').checked=true}});
$('stepSearch').addEventListener('change',()=>{if(!$('stepSearch').checked){$('stepDownload').checked=false;$('stepVerify').checked=false;$('stepSpectrum').checked=false}});
async function executeStep(command,args,label,rowIndices=null){const id=newId(),partialSearch=[],partialDl=[],partialAttempts=[],lines=[];let cursor=0,done=false;$('progress').hidden=false;$('status').textContent='Starting '+label+'…';$('log').textContent='';
 const partialPayload=()=>{activePartial={results:[...partialSearch.filter(Boolean),...partialDl],acquisition:partialAttempts,partial:true};return activePartial};
 async function poll(){try{const data=await responseJson(await authorizedFetch(`/api/progress/${id}?after=${cursor}`,{headers:{'X-Groove-Token':token}}));cursor=data.next;let dirty=false;for(const line of data.lines){if(line.startsWith('GROOVE_RESULT:')){try{const entry=JSON.parse(line.slice(14));if(entry.item&&Number.isInteger(entry.index)){partialSearch[entry.index]={...entry.item,_resultIndex:rowIndices?.[entry.index]??entry.index};trackActivity.delete(rowIndices?.[entry.index]??entry.index)}else{partialDl.push(entry);if(entry.number)trackActivity.delete(rowIndices?.[entry.number-1]??entry.number-1)}dirty=true}catch{}}else if(line.startsWith('GROOVE_ATTEMPT:')){try{partialAttempts.push(JSON.parse(line.slice(15)));dirty=true}catch{}}else{const mappedLine=rowIndices?line.replace(/^(Searching|Downloading|Track) (\d+)/,(_,action,n)=>`${action} ${(rowIndices[Number(n)-1]??Number(n)-1)+1}`):line;updateTrackActivity(mappedLine,partialPayload());lines.push(mappedLine);$('status').textContent=line||label+'…';$('log').textContent=lines.join('\n');$('log').scrollTop=$('log').scrollHeight}}if(dirty)render(partialPayload())}catch{}if(!done)setTimeout(poll,700)}
 if(rowIndices){activeSession.progressMapping={jobId:id,rowIndices};await saveSession();}poll();try{const response=await authorizedFetch('/api/run',{method:'POST',headers:{...sessionHeaders,'X-Groove-Job':id,'X-Groove-Session':activeSession?.id||''},body:JSON.stringify({command,arguments:args,outputPath:null})});const data=await responseJson(response);done=true;await poll();const message=(data.error||'').split('\n').filter(x=>x&&!x.startsWith('GROOVE_RESULT:')&&!x.startsWith('GROOVE_ATTEMPT:'));const allLines=message.length?message:lines;let value;try{value=JSON.parse(data.output)}catch{if(command==='fetch-batch'||command==='search-fetch-batch')await autoRecoverPartialDownload(allLines.join('\n'));throw Error(message.at(-1)||'Operation stopped; progress saved.')}if(Array.isArray(value.results))value.results.forEach((item,i)=>{const relevant=allLines.filter(x=>new RegExp(`^(Searching|Downloading) ${i+1}[: ]`).test(x));if(item.status)relevant.push(`Status: ${item.status}`);if(item.reason)relevant.push(item.reason);if(relevant.length)item.itemLog=relevant});if(data.exitCode!==0){activeSession.runs.push({step:label,time:Date.now(),value,log:allLines.join('\n')});await saveSession();show(value,label,allLines.join('\n')+'\n'+data.output);throw Error('Operation completed with errors; inspect the results and activity log.')}return {value,log:allLines.join('\n')}}finally{done=true;activePartial=null;trackActivity.clear()}}
async function startPipeline(repeat=false){if(pipelineBusy)return;const input=$('sessionInput').value.trim(),kind=$('inputKind').value,options=choices();if(!input){$('resultSubtitle').textContent='Choose an input first.';return}if(!repeat||!activeSession||activeSession.input!==input||activeSession.kind!==kind)activeSession={id:newId(),label:input,kind,input,options,runs:[],created:Date.now()};activeSession.options=options;if(location.pathname!=='/sessions/'+activeSession.id)window.history.pushState(null,'','/sessions/'+activeSession.id);rememberInput(input);$('sessionTitle').textContent=activeSession.name||activeSession.label.replace(/[\\\\/]+$/,'').split(/[\\\\/]/).pop()||activeSession.label;$('sessionTitle').title=activeSession.label;pipelineBusy=true;$('startPipeline').disabled=true;$('resultActions').replaceChildren();$('results').replaceChildren();$('filter').hidden=true;
 try{if(!activeSession.downloadPath){const session=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));activeSession.downloadPath=session.path}await saveSession();const extArg=kind==='scan'&&typeof getScanExtensionsText==='function'?getScanExtensionsText():'';let imported=await executeStep(kind,extArg?[input,extArg]:[input],'Import');activeSession.runs.push({step:'Import',time:Date.now(),...imported});await saveSession();drawRuns();show(imported.value,'Imported recordings',imported.log+'\n'+JSON.stringify(imported.value,null,2));if(options.search){const importedList=Array.isArray(imported.value)?imported.value:imported.value.recordings||[];const replacedKeys=new Set();for(const run of activeSession.runs)for(const item of run.value?.results||[])if(item?.replaced){const rec=item.recording||item.input||item;replacedKeys.add(trackBaseKey(rec));}const toSearch=repeat?importedList.filter(r=>!replacedKeys.has(trackBaseKey(r))&&!/^(FLAC|WAV|AIFF|ALAC|APE|WV)$/i.test(r.format||'')):importedList;if(!toSearch.length){$('progress').hidden=true;return}const searchInput=Array.isArray(imported.value)?toSearch:{...imported.value,recordings:toSearch};const count=Math.max(1,toSearch.length);const separator=activeSession.downloadPath.includes('\\')?'\\':'/';const checkpoint=activeSession.downloadPath+separator+'search-'+newId().slice(0,12)+'.checkpoint.json';activeSession.pendingSearch={checkpoint,count,inputRun:activeSession.runs.length-1};if(options.download){activeSession.pendingDownload={distinctTarget:options.distinctTarget||3,verify:options.verify,spectrum:options.spectrum,started:Date.now()};await saveSession();drawRuns();const combined=await executeStep('search-fetch-batch',[await stage(searchInput),String(count),checkpoint,activeSession.downloadPath,String(options.distinctTarget||3),...(options.verify?[]:['no-fingerprint'])],'Search & Download');activeSession.runs.push({step:'Search',time:Date.now(),value:combined.value.search,log:combined.log});activeSession.runs.push({step:'Download',time:Date.now(),value:combined.value.download,log:combined.log});activeSession.pendingSearch=null;activeSession.pendingDownload=null;await saveSession();drawRuns();show(combined.value.download,'Downloads',combined.log+'\n'+JSON.stringify(combined.value.download,null,2));if(options.verify||options.spectrum){await queueQuality(combined.value.download)}}else{await saveSession();drawRuns();const searched=await executeStep('search-batch',[await stage(searchInput),String(count),checkpoint],'Search');activeSession.runs.push({step:'Search',time:Date.now(),...searched});activeSession.pendingSearch=null;await saveSession();drawRuns();show(searched.value,'Search results',searched.log+'\n'+JSON.stringify(searched.value,null,2))}}$('progress').hidden=true;}catch(e){reportClientError('Pipeline: '+(e.stack||e.message));$('progress').hidden=false;$('status').textContent=e.message;$('log').textContent+=`\n${e.message}`}finally{pipelineBusy=false;$('startPipeline').disabled=false;drawRuns()}}
$('startPipeline').addEventListener('click',()=>startPipeline(false));
listSessions();

$('automaticReplace').addEventListener('change',()=>{if($('automaticReplace').checked){for(const id of ['stepSearch','stepDownload','stepVerify','stepSpectrum'])$(id).checked=true}});

const trackActivity=new Map();
function trackIdentity(r){return r.referencePath||r.path||[r.artist,r.title].join('\n')}
function trackBaseKey(r){const p=(r.referencePath||r.path||'').replace(/\.[^.\\/]+$/,'').toLowerCase();return p||[r.artist||r.artists?.join(', '),r.title].filter(Boolean).join('\n').toLowerCase()}
function sessionTrackView(value){
 if(!activeSession||!value||typeof value!=='object'||value.bands||value.fingerprintBitSimilarity!=null)return value;
 const runs=activeSession.runs||[], imported=[...runs].reverse().find(x=>x.step==='Import')?.value;
 const base=Array.isArray(imported)?imported:imported?.recordings;
 if(!base?.length)return value;
 const tracks=base.map(r=>({recording:r,downloads:[],trackOverview:[],itemLog:[],attemptOutcomes:new Map()}));
 const byId=new Map(),byKey=new Map(),byName=new Map();for(const t of tracks){const a=trackIdentity(t.recording),b=trackBaseKey(t.recording),c=t.recording.artist+'|'+t.recording.title;if(!byId.has(a))byId.set(a,t);if(!byKey.has(b))byKey.set(b,t);if(!byName.has(c))byName.set(c,t);t._key=b}
 function locate(r){return byId.get(trackIdentity(r))||byKey.get(trackBaseKey(r))||byName.get(r.artist+'|'+r.title)}
 const resets=activeSession.trackResets||{};const stale=(t,time)=>{const at=resets[t._key];return at&&!(time>at)};
 function merge(v,time){for(const item of v?.results||[]){const r=item.recording||item.input||item,t=locate(r);if(!t||stale(t,time))continue;if(item.candidates){const audioOnly=item.candidates.filter(c=>/\.(mp3|flac|ogg|oga|opus|wav|aif|aiff|m4a|m4b|aac|wma|ape|wv|alac)$/i.test(c.path||''));const enough320=new Set(audioOnly.filter(c=>c.matchScore>=.8&&c.bitrateKbps>=320&&/\.mp3$/i.test(c.path)).map(c=>c.user)).size>=3;t.candidates=enough320?audioOnly.filter(c=>!/\.mp3$/i.test(c.path)||c.bitrateKbps==null||c.bitrateKbps>=320):audioOnly;t.totalCandidates=t.candidates.length;t.searchStatus=item.status;t.previewOnly=item.previewOnly}if(r.status==='downloaded-unverified'&&r.path&&!t.downloads.some(d=>d.path===r.path))t.downloads.push(r);if(r.status&&r.status!=='searched'){t.downloadStatus=r.status;if(r.reason)t.reason=r.reason;}if(item.comparisonId){t.comparisonId=item.comparisonId;t.qualityState=item.qualityState||'queued';t.qualityProgress=item.qualityProgress;if(item.copies!=null)t.qualityCopies=item.copies;if(item.winner!==undefined)t.winner=item.winner;if(item.replaced)t.replaced=true;}t.itemLog.push(...(item.itemLog||r.itemLog||[]));}if(Array.isArray(v?.acquisition)){for(const a of v.acquisition){if(!a?.peer||!a?.remote)continue;const key=`${a.peer.toLowerCase()}|${a.remote.toLowerCase()}`;const isDup=!a.error&&Array.isArray(a.reviewFiles)&&a.reviewFiles.some(rf=>/duplicate/i.test(rf?.reason||''));for(const t of tracks){if(stale(t,time))continue;if((a.referencePath&&trackIdentity(t.recording)===a.referencePath)||t.candidates?.some(c=>`${(c.user||'').toLowerCase()}|${(c.path||'').toLowerCase()}`===key)){t.attemptOutcomes.set(key,{outcome:a.outcome,error:a.error||null,duplicate:a.outcome==='duplicate'||isDup});const evidence=`${a.completed||''} ${a.outcome|| (a.error?'failed':isDup?'duplicate':'completed')} · ${a.peer} · ${a.remote}${a.error?' · '+a.error:''}`;if(!t.itemLog.includes(evidence))t.itemLog.push(evidence);break;}}}}}
 for(const run of runs)merge(run.value,run.time);
 for(const asset of activeSession.assets||[]){const t=locate(asset);if(t){const old=t.downloads.find(d=>d.path===asset.path);if(old)Object.assign(old,asset);else t.downloads.push(asset);}}
if(!runs.some(r=>r.value===value))merge(value);if(activePartial&&activePartial!==value)merge(activePartial);
 for(const t of tracks){const unique=new Map();for(const d of t.downloads){const key=d.path.replace(/\\/g,'/').toLowerCase();unique.set(key,{...(unique.get(key)||{}),...d})}t.downloads=[...unique.values()];}
 // Apply authoritative state AFTER every historical/current/partial snapshot has merged.
 for(const t of tracks){const state=activeSession.comparisonStates?.[t.comparisonId];if(state){t.qualityState=state.state;t.qualityProgress=state.progress;t.qualityCopies=state.candidateCount;t.winner=state.winner??null;}}
 for(let i=0;i<tracks.length;i++){const t=tracks[i],activity=trackActivity.get(i);t._resultIndex=i;t.trackAction=activity||(['queued','running'].includes(t.qualityState)?(t.qualityState==='queued'?'Queued':'Analyzing…'):null);const origExt=(t.recording?.format||(t.recording?.path?.split('.').pop()||'')).toUpperCase();let origBr=t.recording?.bitrateKbps??t.recording?.sourceMetadata?.bitrateKbps??(t.recording?.sizeBytes&&t.recording?.durationSeconds>1?Math.round((t.recording.sizeBytes*8)/t.recording.durationSeconds/1000):null);if(origExt==='MP3'&&origBr&&origBr>320)origBr=320;const origFmt=origExt&&origBr?`${origExt} ${Math.round(origBr)}`:origExt;t.trackColumns={format:origFmt||null,searchCount:t.searchStatus==='searched'?(t.totalCandidates??t.candidates?.length??0):null,dlCount:t.downloads.length,dlAttempted:Boolean(t.downloadStatus||t.downloads.length||t.qualityCopies),downloadStatus:t.downloadStatus||null,reason:t.reason||null,qualityCount:activeSession.comparisonCounts?.[t.comparisonId]??t.qualityCopies??0,qualityState:t.qualityState||null,qualityProgress:t.qualityProgress||null,canCompare:Boolean(t.comparisonId||t.downloads.length),winner:t.winner??null,replaced:Boolean(t.replaced),action:t.trackAction};}
 opTrackNames=tracks.map((t,i)=>{const r=t.recording||t.input||t;return `${i+1}. ${[r.artist||(r.artists||[]).join(', '),r.title].filter(Boolean).join(' — ')||r.path||''}`});opCmpTracks=Object.fromEntries(tracks.filter(t=>t.comparisonId).map(t=>[t.comparisonId,t._resultIndex]));
 return {...value,results:tracks,recordings:undefined};
}
function updateTrackActivity(line,partialObj){const hasPartial=Boolean(partialObj?.results?.length||partialObj?.acquisition?.length);const renderView=()=>{if(!replayingProgress)render(hasPartial?partialObj:current)};const doneMatch=/^Track (\d+):/.exec(line);if(doneMatch){const di=Number(doneMatch[1])-1;if(trackActivity.delete(di)&&(hasPartial||current))renderView();if(/^Track \d+: \d+\/\d+ distinct decoded-audio candidates;/.test(line)&&typeof queueTrackQualityBackground==='function')queueTrackQualityBackground(di,partialObj?.results);return}const m=/^(Searching|Downloading) (\d+)[: ]\s*(.*)$/.exec(line);if(!m)return;const i=Number(m[2])-1,detail=m[3]||'';const pct=/(\d+%)/.exec(detail),queued=/Queued/i.test(detail),conn=/Connecting/i.test(detail);const shortLabel=pct?`↓ ${pct[1]}`:queued?'Queued…':conn?'Connect…':m[1]+'…';let clearedOther=false;trackActivity.set(i,shortLabel);if(replayingProgress)return;if(clearedOther&&(hasPartial||current)){renderView();return}const cards=[...results.querySelectorAll('.recording')];const card=cards[i];if(card){const statusCell=card.querySelector('.col-status');if(statusCell){const s=el('span',shortLabel,'col-action');s.title=line;statusCell.replaceChildren(s);return}let action=card.querySelector('.track-action');if(!action){action=el('span','','track-action');card.querySelector('.rowOverview')?.prepend(action)}action.textContent=shortLabel;action.title=line;}}

const operationPanel=el('div',null,'operation-panel');operationPanel.hidden=true;const opCmd=el('strong',''),opAct=el('span','','operation-activity'),opStop=button('Stop',async()=>{if(!opRunningJobId)return;try{await responseJson(await authorizedFetch(`/api/operation/${opRunningJobId}/stop`,{method:'POST',headers:{'X-Groove-Token':token}}));await pollOperation()}catch(e){opAct.textContent=e.message}});let opRunningJobId=null,opRunningSessionId=null;operationPanel.append(opCmd,opAct,opStop);document.querySelector('header').after(operationPanel);const pinnedResultTitle=$('resultTitle');const pinnedFilter=document.querySelector('.filter-control');
let opTrackNames=[],opCmpTracks={};const opDetails=el('div',null,'operation-details');opDetails.hidden=true;operationPanel.after(opDetails);
function focusTrackRow(i){const card=[...results.querySelectorAll('.recording')][i];if(!card)return;opDetails.hidden=true;$('openTracks')?.click();card.open=true;card.scrollIntoView({block:'center',behavior:'smooth'});card.classList.add('focus-flash');setTimeout(()=>card.classList.remove('focus-flash'),1600)}
function drawOpDetails(){if(opDetails.hidden)return;opDetails.replaceChildren();const sec=(title,rows,stop)=>{const box=el('div',null,'op-section');const h=el('div',null,'op-head');h.append(el('strong',`${title} (${rows.length})`));if(stop)h.append(stop);box.append(h);if(!rows.length)box.append(el('div','None','small'));for(const [name,state,btn,idx] of rows){const line=el('div',null,'op-row');if(idx!=null){line.classList.add('op-link');line.title='Show in track list';line.addEventListener('click',e=>{if(e.target.closest('button'))return;focusTrackRow(idx)})}line.append(el('span',name,'op-name'),el('span',state,'op-state'),btn||el('span'));box.append(line)}opDetails.append(box)};
 const acts=[...trackActivity.entries()].sort((a,b)=>a[0]-b[0]);const isDl=a=>/↓|Queued|Connect|Download/i.test(a);const search=acts.filter(([,a])=>!isDl(a)),dl=acts.filter(([,a])=>isDl(a));const name=i=>opTrackNames[i]||`Track ${i+1}`;
 const stopAll=opRunningJobId?button('Stop search & downloads',()=>opStop.click(),'secondary'):null;
 sec('Searching',search.map(([i,a])=>[name(i),a,null,i]),stopAll);sec('Downloading',dl.map(([i,a])=>[name(i),a,null,i]));
 const cmps=Object.entries(activeSession?.comparisonStates||{}).filter(([,v])=>['queued','running'].includes(v.state)).sort((a,b)=>(a[1].state==='running'?0:1)-(b[1].state==='running'?0:1));
 const cancel=id=>authorizedFetch(`/api/comparisons/${id}/cancel`,{method:'POST',headers:{'X-Groove-Token':token}});
 const stopCmps=cmps.length?button('Stop all analyses',async()=>{for(const [id] of cmps)await cancel(id).catch(()=>{});drawOpDetails()},'secondary'):null;
 sec('Analysing',cmps.map(([id,v])=>[opCmpTracks[id]!=null?name(opCmpTracks[id]):id.slice(0,8),v.state==='running'?(v.progress||'Running'):'Queued',button('Stop',async()=>{await cancel(id).catch(()=>{});drawOpDetails()},'secondary'),opCmpTracks[id]]),stopCmps);
 if(opRunningJobId)opDetails.append(el('p','Searches and downloads run in one process, so they stop together.','small'))}
setInterval(drawOpDetails,1500);
operationPanel.addEventListener('click',async event=>{if(event.target.closest('button,input,.filter-control'))return;if(opRunningSessionId&&activeSession?.id!==opRunningSessionId)try{await openSession(opRunningSessionId)}catch(e){$('resultSubtitle').textContent=e.message}opDetails.hidden=!opDetails.hidden;drawOpDetails()});
async function pollOperation(){try{const state=await responseJson(await authorizedFetch('/api/operation',{headers:{'X-Groove-Token':token}}));const showLocal=!$('progress').hidden;const prevRunningSession=opRunningSessionId;operationPanel.hidden=!state.running&&!showLocal;if(operationPanel.hidden)opDetails.hidden=true;opRunningJobId=state.running?state.jobId:null;opRunningSessionId=state.running?state.sessionId:null;if(prevRunningSession!==opRunningSessionId&&activeSession){if(!state.running&&!pipelineBusy)activePartial=null;drawRuns();}if(state.running){const minutes=Math.floor((Date.now()-new Date(state.started))/60000);opCmd.hidden=false;opCmd.textContent=`${state.command} · ${minutes} min`;opAct.textContent=state.activity||'Starting…';opStop.hidden=false;await reconnectProgress(state);}else if(showLocal){opCmd.hidden=true;opAct.textContent=$('status').textContent;opStop.hidden=true;}}catch{}finally{setTimeout(pollOperation,1500)}}pollOperation();

async function sessionFromUrl(){const match=/^\/sessions\/([a-f0-9]{32})\/?$/.exec(location.pathname);const cmp=new URLSearchParams(location.search).get('compare');if(match){await openSession(match[1],false);if(cmp&&/^[a-f0-9]{32}$/.test(cmp)&&typeof qualityPoll==='function')qualityPoll(cmp);}else if(cmp&&/^[a-f0-9]{32}$/.test(cmp)&&typeof qualityPoll==='function'){qualityPoll(cmp);}else if(!pipelineBusy)clearSessionView();}
window.addEventListener('popstate',sessionFromUrl);
if(location.pathname.startsWith('/sessions/')||new URLSearchParams(location.search).has('compare'))sessionFromUrl();

let replayingProgress=false,reconnectedJob=null,reconnectedCursor=0,reconnectedSearch=[],reconnectedDl=[],reconnectedAttempts=[],reconnectedLines=[];
async function reconnectProgress(state){
 if(pipelineBusy||!activeSession||state.sessionId!==activeSession.id)return;
 if(reconnectedJob!==state.jobId){reconnectedJob=state.jobId;reconnectedCursor=0;reconnectedSearch=[];reconnectedDl=[];reconnectedAttempts=[];reconnectedLines=[];trackActivity.clear();}
 const mapping=activeSession.progressMapping?.jobId===state.jobId?activeSession.progressMapping.rowIndices:null;
 const data=await responseJson(await authorizedFetch(`/api/progress/${state.jobId}?after=${reconnectedCursor}`,{headers:{'X-Groove-Token':token}}));
 reconnectedCursor=data.next;
 const payload=()=>{activePartial={results:[...reconnectedSearch.filter(Boolean),...reconnectedDl],acquisition:reconnectedAttempts,partial:true};return activePartial};
 replayingProgress=data.lines.length>1;try{ for(const line of data.lines){if(line.startsWith('GROOVE_RESULT:')){try{const entry=JSON.parse(line.slice(14));if(entry.item&&Number.isInteger(entry.index)){reconnectedSearch[entry.index]={...entry.item,_resultIndex:entry.index};trackActivity.delete(mapping?.[entry.index]??entry.index)}else{reconnectedDl.push(entry);if(entry.number)trackActivity.delete(mapping?.[entry.number-1]??entry.number-1)}}catch{}}else if(line.startsWith('GROOVE_ATTEMPT:')){try{reconnectedAttempts.push(JSON.parse(line.slice(15)))}catch{}}else{reconnectedLines.push(line);updateTrackActivity(mapping?line.replace(/^(Searching|Downloading|Track) (\d+)/,(_,action,n)=>`${action} ${(mapping[Number(n)-1]??Number(n)-1)+1}`):line,payload());}}}finally{replayingProgress=false}
 $('status').textContent=state.activity||'Running…';$('progress').hidden=false;$('log').textContent=reconnectedLines.join('\n');
 if(data.lines.length){render(payload());$('resultTitle').textContent=state.command;}
}


let expandAllTracks=false;
results.addEventListener('toggle',event=>{if(event.target.matches('.recording')&&!event.target.open){expandAllTracks=false;updateExpandToggleLabel()}},true);

results.addEventListener('contextmenu',event=>{const row=event.target.closest('.recording');if(!row||event.target.closest('input,textarea,a,button'))return;event.preventDefault();const open=!row.open;expandAllTracks=open;for(const track of results.querySelectorAll('.recording'))track.open=open;updateExpandToggleLabel();});

function unresolvedTracks(view){return(view?.results||[]).filter(t=>!t.replaced&&t.winner==null);}
async function runUnresolved(){
 if(pipelineBusy||!activeSession)return;
 pipelineBusy=true;$('startPipeline').disabled=true;
 try{
  await autoRecoverPartialDownload('Recovered completed candidates before continuing unresolved tracks.');
  const view=sessionTrackView(activeSession.runs.at(-1)?.value),tracks=unresolvedTracks(view),options=choices();
  if(!tracks.length){$('status').textContent='All tracks are decided.';$('progress').hidden=false;return;}
  activeSession.options=options;await saveSession();
  const searches=new Map();for(const run of activeSession.runs)for(const item of run.step==='Search'?run.value?.results||[]:[])searches.set(trackBaseKey(item.recording||item),item);
  const target=options.distinctTarget||3;
  const needing=tracks.filter(t=>(t.downloads?.length||0)<target);
  let combinedDone=false;
  if(options.search&&options.download&&needing.length){
   const checkpoint=activeSession.downloadPath+'/unresolved-'+newId()+'.checkpoint.json';
   const input={recordings:needing.map(t=>({...t.recording,trackNumber:t._resultIndex+1,existingPaths:(t.downloads||[]).map(d=>d.path).filter(Boolean),existingPeers:(t.downloads||[]).map(d=>`${d.peer||''}|${d.remotePath||''}`)}))};
   activeSession.pendingDownload={distinctTarget:target,verify:options.verify,spectrum:options.spectrum,started:Date.now()};await saveSession();
   const combined=await executeStep('search-fetch-batch',[await stage(input),String(needing.length),checkpoint,activeSession.downloadPath,String(target),...(options.verify?[]:['no-fingerprint'])],'Search & download unresolved',needing.map(t=>t._resultIndex));
   activeSession.runs.push({step:'Search',time:Date.now(),value:combined.value.search,log:combined.log},{step:'Download',time:Date.now(),value:combined.value.download,log:combined.log});
   activeSession.pendingDownload=null;await saveSession();combinedDone=true;
  }
  if(options.search&&!combinedDone){
   // Search only incomplete tracks; preserve their original row numbers and existing assets.
   const checkpoint=activeSession.downloadPath+'/unresolved-'+newId()+'.checkpoint.json';
   const imported={recordings:needing.map(t=>t.recording)};
   if(needing.length){
    const searched=await executeStep('search-batch',[await stage(imported),String(needing.length),checkpoint],'Search unresolved',needing.map(t=>t._resultIndex));
    activeSession.runs.push({step:'Search',time:Date.now(),...searched});
    for(const item of searched.value.results||[])searches.set(trackBaseKey(item.recording||item),item);
    await saveSession();
   }
  }
  if(options.download&&needing.length&&!combinedDone){
   const remaining=needing.map(t=>{const item=searches.get(trackBaseKey(t.recording));return item?{...item,trackNumber:t._resultIndex+1,existingPaths:(t.downloads||[]).map(d=>d.path).filter(Boolean),existingPeers:(t.downloads||[]).map(d=>`${d.peer||''}|${d.remotePath||''}`)}:null}).filter(Boolean);
   if(remaining.length){
    activeSession.pendingDownload={distinctTarget:target,verify:options.verify,spectrum:options.spectrum,started:Date.now()};await saveSession();
    const downloaded=await executeStep('fetch-batch',[await stage({results:remaining}),activeSession.downloadPath,String(target),...(options.verify?[]:['no-fingerprint'])],'Download unresolved');
    activeSession.runs.push({step:'Download',time:Date.now(),...downloaded});activeSession.pendingDownload=null;await saveSession();
   }
  }
  const merged=sessionTrackView(activeSession.runs.at(-1)?.value);
  if(options.verify||options.spectrum){const copies=unresolvedTracks(merged).flatMap(t=>t.downloads||[]);if(copies.length)await queueQuality({results:copies});}
  await saveSession();drawRuns();show(activeSession.runs.at(-1)?.value,'Unresolved tracks','Continued using existing candidates and decisions.');$('progress').hidden=true;
 }catch(e){reportClientError('Run unresolved: '+(e.stack||e.message));$('status').textContent=e.message;$('progress').hidden=false;}
 finally{pipelineBusy=false;$('startPipeline').disabled=false;drawRuns();}
}

async function hydrateSessionAssets(){
 const session=activeSession;if(!session)return;
 try{
  const jobs=await responseJson(await authorizedFetch('/api/comparisons?sessionId='+session.id,{headers:{'X-Groove-Token':token}}));
  const assets=new Map();
  for(const job of jobs){const original=job.lanes.find(l=>l.original);if(!original)continue;for(const lane of job.lanes){if(lane.original||!lane.exists)continue;assets.set(lane.path,{...lane,path:lane.path,referencePath:original.path,status:'downloaded-unverified',format:lane.path.split('.').pop().toUpperCase()});}}
  if(activeSession===session){session.assets=[...assets.values()];session.comparisonCounts=Object.fromEntries(jobs.map(j=>[j.id,j.candidateCount??j.lanes.filter(l=>!l.original).length]));}
 }catch(e){reportClientError('Asset reconciliation: '+e.message);}
}

// Remember page scroll per session across reloads; content renders progressively, so retry until it is tall enough.
if('scrollRestoration' in history)history.scrollRestoration='manual';
let scrollSaveTimer=0,scrollRestoring=false;
addEventListener('scroll',()=>{if(scrollRestoring)return;clearTimeout(scrollSaveTimer);scrollSaveTimer=setTimeout(()=>{try{sessionStorage.setItem('groove-scroll:'+location.pathname,String(scrollY))}catch{}},200)},{passive:true});
function restoreSessionScroll(id){let y=0;try{y=Number(sessionStorage.getItem('groove-scroll:/sessions/'+id))||0}catch{}if(!y)return;scrollRestoring=true;const until=Date.now()+8000;const step=()=>{if(!scrollRestoring)return;if(location.pathname!=='/sessions/'+id){scrollRestoring=false;return}scrollTo(0,y);if(Math.abs(scrollY-y)<2||Date.now()>until){scrollRestoring=false;return}requestAnimationFrame(step)};const stop=()=>{scrollRestoring=false};addEventListener('wheel',stop,{once:true,passive:true});addEventListener('touchstart',stop,{once:true,passive:true});step()}

// Forget everything recorded for one track (search, downloads, comparison, verdict) and search+download it again.
async function redoTrack(track){
 if(pipelineBusy||!activeSession)return;
 const rec=track.recording,name=[rec.artist,rec.title].filter(Boolean).join(' - ')||rec.path||'this track';
 if(!confirm(`Run ${name} again? Its current search results, downloads, comparison and verdict will be discarded.`))return;
 const key=trackBaseKey(rec),options=activeSession.options||choices();
 activeSession.trackResets={...(activeSession.trackResets||{}),[key]:Date.now()};
 if(track.comparisonId&&activeSession.comparisonStates)delete activeSession.comparisonStates[track.comparisonId];
 pipelineBusy=true;$('startPipeline').disabled=true;
 try{
  await saveSession();drawRuns();render(activeSession.runs.at(-1)?.value);
  if(!activeSession.downloadPath){const created=await responseJson(await authorizedFetch('/api/download-session',{method:'POST',headers:sessionHeaders,body:JSON.stringify({label:activeSession.label||activeSession.input||''})}));activeSession.downloadPath=created.path;await saveSession()}
  const sep=activeSession.downloadPath.includes('\\')?'\\':'/';
  const folder=await responseJson(await authorizedFetch('/api/folder',{method:'POST',headers:sessionHeaders,body:JSON.stringify({parent:activeSession.downloadPath,name:'redo-'+newId().slice(0,12)})}));
  const checkpoint=folder.path+sep+'search.checkpoint.json',target=String(options.distinctTarget||3);
  const row=[...results.querySelectorAll('.recording')].findIndex(c=>{try{return trackBaseKey(JSON.parse(c.dataset.search||'{}'))===key}catch{return false}});
  const combined=await executeStep('search-fetch-batch',[await stage([rec]),'1',checkpoint,folder.path,target,...(options.verify?[]:['no-fingerprint'])],'Search & Download',row>=0?[row]:null);
  activeSession.runs.push({step:'Search',time:Date.now(),value:combined.value.search,log:combined.log});
  activeSession.runs.push({step:'Download',time:Date.now(),value:combined.value.download,log:combined.log});
  await saveSession();drawRuns();
  show(combined.value.download,'Downloads',combined.log+'\n'+JSON.stringify(combined.value.download,null,2));
  if(options.verify||options.spectrum)await queueQuality(combined.value.download);
  $('progress').hidden=true;
 }catch(e){reportClientError('Redo track: '+(e.stack||e.message));$('progress').hidden=false;$('status').textContent=e.message}
 finally{pipelineBusy=false;$('startPipeline').disabled=false;drawRuns()}
}

(()=>{const sync=()=>{const ses=!$('sessionsDialog').hidden,act=$('activityTab')&&!$('activityTab').hidden;$('openTracks').classList.toggle('current',!ses&&!act);$('openSessions').classList.toggle('current',ses);$('openLogs').classList.toggle('current',!!act)};$('openTracks').addEventListener('click',()=>{if(sessionsDialog.open)sessionsDialog.close();if($('activityTab')&&!$('activityTab').hidden)$('closeLogs')?.click();$('resultsSection').hidden=false;sync()});const mo=new MutationObserver(sync);for(const id of ['sessionsDialog','activityTab','resultsSection'])if($(id))mo.observe($(id),{attributes:true,attributeFilter:['hidden']});sync()})();
new ResizeObserver(()=>document.body.style.setProperty('--op-h',operationPanel.offsetHeight+'px')).observe(operationPanel);
