let qualityProgressLogOpen=false;
function qualityCleanProgress(line){return line.replace(/\b\d{4}\s*-\s*/g,'').replace(/\s*-\s*candidate-\d+-[a-f0-9]{16,32}/gi,'')}
let qualityGeneration=0,qualityLoading=false,qualityDecoding=new Map(),qualityAbort=null;
let comparisonDialog=null,comparisonJob=null,qualityTimer=null,qualityAudio=null,qualitySources=[],qualityGains=[],qualityBuffers=[],qualityLoadedLanes=[],qualityStart=0,qualityPosition=0,qualityPlaying=false,qualitySelected=0,qualityUrls=[];
let qualityStandby=new Set(),qualityLoopStart=null,qualityLoopEnd=null,qualityLoopEnabled=false,qualitySpectrumUrls=[];
let qualityDetailsTab='matrix',qualityOpenEventKey=null,qualityZoom=1,qualityPan=0;

function qualityRequest(url,body){return authorizedFetch(url,{headers:{'X-Groove-Token':token,...(body?{'Content-Type':'application/json'}:{})},...(body?{method:'POST',body:JSON.stringify(body)}:{})}).then(responseJson)}
function qualityFmtTime(sec){const s=Math.max(0,Number(sec)||0);return `${Math.floor(s/60)}:${(s%60).toFixed(1).padStart(4,'0')}`}
function qualityFmtShort(sec){const s=Math.max(0,Number(sec)||0);return `${Math.floor(s/60)}:${String(Math.floor(s%60)).padStart(2,'0')}`}
function qualityCleanName(path){const base=(path||'').split(/[\\/]/).pop()||'';return base.replace(/^\d{4}\s*-\s*/,'').replace(/\s*-\s*candidate-\d+-[a-f0-9]{16,32}(?=\.[^.]+$|$)/i,'')}
function qualityDuplicateOf(i){const ls=comparisonJob?.lanes||[],m=ls[i]?.metrics;if(!m?.pcmMd5)return null;const L=k=>String.fromCharCode(65+k);
  for(let k=0;k<i;k++){const o=ls[k]?.metrics;if(o?.pcmMd5===m.pcmMd5)return{text:`= ${L(k)}`,cls:'warn',tip:`Bit-identical decoded audio to ${L(k)}: a duplicate, only tags or container differ.`}}
  for(let k=0;k<ls.length;k++){if(k===i)continue;const o=ls[k]?.metrics;if(o?.pcm16Md5&&o.pcm16Md5===m.pcm16Md5&&(o.bitDepth||16)>(m.bitDepth||16))return{text:`≈ ${L(k)} 16-bit`,cls:'warn',tip:`Same audio as ${L(k)}, truncated to 16 bits.`}}
  for(let k=0;k<ls.length;k++){if(k===i)continue;const o=ls[k]?.metrics;if(o?.pcm16Md5&&o.pcm16Md5===m.pcm16Md5&&(o.bitDepth||16)<(m.bitDepth||16))return{text:`⊃ ${L(k)}`,cls:'good',tip:`Higher-resolution source of ${L(k)} (${L(k)} is this audio truncated to 16 bits).`}}
  return null}
function qualityRefDuration(){return comparisonJob?.lanes?.[0]?.metrics?.duration||comparisonJob?.lanes?.find(l=>l.metrics)?.metrics?.duration||1}
function qualityActiveIndices(){return (comparisonJob?.lanes||[]).map((_,i)=>i).filter(i=>!qualityStandby.has(i))}

function qualityStop(){
  if(qualityPlaying&&qualityAudio)qualityPosition=Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart);
  qualityPlaying=false;
  for(const s of qualitySources)try{s.stop()}catch{}
  for(const g of qualityGains)try{g?.disconnect()}catch{}
  qualitySources=[];qualityGains=[];qualityLaneSrc=[];qualityLoadUi();
  const btn=$('qualityPlay');if(btn)btn.textContent='▶';
  const hub=comparisonDialog?.querySelector('.radial-hub');if(hub)hub.classList.remove('playing');
  const hs=$('qualityHubState');if(hs)hs.textContent='▶';
}

function qualitySyncUrl(id){
  const url=new URL(location.href);
  if(id)url.searchParams.set('compare',id);
  else url.searchParams.delete('compare');
  const next=url.pathname+url.search+url.hash;
  if(next!==location.pathname+location.search+location.hash)window.history.replaceState(null,'',next);
}

let qualityTracklistStale=false;
function qualityClose(){
  if(qualityTracklistStale){qualityTracklistStale=false;if(typeof drawRuns==='function')drawRuns();if(current&&typeof render==='function')render(current)}
  qualityGeneration++;qualityLoading=false;qualityAbort?.abort();qualityAbort=null;qualityDecoding.clear();clearTimeout(qualityTimer);qualityStop();
  qualityAudio?.close();qualityAudio=null;qualityBuffers=[];qualityLoadedLanes=[];qualityWindows=[];qualityLoad=[];qualityWinFetch.clear();
  for(const url of qualityUrls)URL.revokeObjectURL(url);
  qualityUrls=[];qualitySpectrumUrls=[];comparisonJob=null;qualityStandby.clear();
  qualityLoopStart=null;qualityLoopEnd=null;qualityLoopEnabled=false;
  qualitySyncUrl(null);
}

let qualityKeyBound=false;let qualityFromKey=null;
function qualityRowTarget(r,resolved){if(resolved)return r.querySelector('.cmp-pill:not(:disabled):not(.busy)');return r.classList.contains('is-review')?r.querySelector('.status-pill.review')||r.querySelector('.cmp-pill:not(:disabled):not(.warn):not(.busy)'):null}
function qualityNextReview(resolved){const rows=[...document.querySelectorAll('details.card.recording')];const at=rows.findIndex(r=>r.dataset.detailKey===qualityFromKey);const order=[...rows.slice(at+1),...rows.slice(0,Math.max(at,0))];return order.find(r=>qualityRowTarget(r,resolved))||null}
function qualityGoNext(resolved){resolved=resolved===true;if(qualityTracklistStale){qualityTracklistStale=false;if(typeof drawRuns==='function')drawRuns();if(current&&typeof render==='function')render(current)}const row=qualityNextReview(resolved);if(!row){const o=document.getElementById('qualityOutcome');if(o)o.textContent=resolved?'No other tracks with candidates.':'No more tracks to review.';return}if(comparisonDialog?.open){qualityGeneration++;qualityStop();qualityAbort?.abort();qualityAbort=null;qualityDecoding.clear();qualityLoading=false;qualityAudio?.resume?.().catch(()=>{});const o=document.getElementById('qualityOutcome');if(o)o.textContent='Loading next…'}row.scrollIntoView({block:'center'});qualityRowTarget(row,resolved).click()}
function qualityAutoplayOn(){try{return localStorage.getItem('qualityAutoplay')==='1'}catch{return false}}
function qualityShell(trackTitle,outcome,extraButtons=[],progressMode=false){
  if(!comparisonDialog){
    comparisonDialog=el('dialog');comparisonDialog.id='qualityDialog';document.body.append(comparisonDialog);
    comparisonDialog.addEventListener('close',qualityClose);
  }
  comparisonDialog.classList.toggle('is-progress',Boolean(progressMode));
  if(!qualityKeyBound){
    qualityKeyBound=true;
    window.addEventListener('keydown',e=>{
      if(!comparisonDialog?.open||!comparisonJob)return;
      if(/INPUT|TEXTAREA|SELECT/.test(e.target?.tagName||'')||e.target?.isContentEditable)return;
      if(e.code==='Space'){
        e.preventDefault();e.stopPropagation();
        if(document.activeElement?.tagName==='BUTTON')document.activeElement.blur();
        qualityToggle();
        return;
      }
      if(e.key==='n'||e.key==='N'){e.preventDefault();qualityGoNext(e.shiftKey);return}
      if(e.key==='w'||e.key==='W'){e.preventDefault();qualitySetWinner(qualitySelected);return}
      if(/^[1-9]$/.test(e.key)){
        const active=qualityActiveIndices();
        const target=active[Number(e.key)-1];
        if(target!=null&&comparisonJob.lanes[target]?.metrics)qualitySelectLane(target);
      }
    },true);
  }
  comparisonDialog.replaceChildren();
  const top=el('div',null,'q-topbar');
  top.append(el('h2','Compare & listen'));
  if(trackTitle)top.append(el('span',trackTitle,'q-track-name'));
  if(comparisonJob?.lanes?.length&&!progressMode)top.append(el('span',`${comparisonJob.lanes.filter(l=>!l.original).length} candidates${comparisonJob.lanes.some(l=>l.original)?' + original':''}`,'q-copy-count'));
  const o=el('span',outcome||'','q-outcome');o.id='qualityOutcome';if(outcome)o.title=outcome;top.append(o);
  const winSlot=el('span','','q-winner-slot');winSlot.id='qualityWinnerSlot';top.append(winSlot);
  for(const b of extraButtons)top.append(b);
  const ap=el('label',null,'q-autoplay');ap.title='Start playback when a comparison opens';const apBox=el('input');apBox.type='checkbox';apBox.checked=qualityAutoplayOn();apBox.onchange=()=>{try{localStorage.setItem('qualityAutoplay',apBox.checked?'1':'0')}catch{}};ap.append(apBox,document.createTextNode(' Autoplay'));top.append(ap);
  const closeBtn=button('×',()=>comparisonDialog.close());
  closeBtn.className='q-btn q-close-btn';
  closeBtn.title='Close (Esc)';
  closeBtn.setAttribute('aria-label','Close');
  top.append(closeBtn);
  comparisonDialog.append(top);
  if(!comparisonDialog.open)comparisonDialog.showModal();
}

async function openQuality(report){
  try{
    if(!activeSession)throw Error('Open a saved session first.');
    const reference=report.referencePath||report.path;
    const files=[];
    const collect=list=>{
      for(const item of list||[]){
        const r=item.input||item;
        if(r.path&&r.status==='downloaded-unverified'&&(r.referencePath===reference||(r.artist===report.artist&&r.title===report.title)))files.push(r.path);
        for(const d of item.downloads||[])if(d.path&&(d.referencePath===reference||(d.artist===report.artist&&d.title===report.title)))files.push(d.path);
      }
    };
    for(const run of activeSession.runs)collect(run.value?.results);
    if(current?.results)collect(current.results);
    if(report.status==='downloaded-unverified'&&report.path)files.push(report.path);
    const candidates=[...new Set(files)].filter(x=>x!==reference).slice(0,20);
    if(!candidates.length&&reference)candidates.push(reference);
    const trackTitle=[report.artist,report.title].filter(Boolean).join(' — ')||(reference||'').split(/[\\/]/).pop()||'Track';
    qualityShell(trackTitle,`Starting (${candidates.length} ${candidates.length===1?'copy':'copies'})…`,[],true);
    const body=el('div',null,'q-progress-body');
    body.append(el('div','Preparing audio analysis…','q-prog-head'));
    const bar=el('div',null,'q-prog-bar');bar.append(el('div','','q-prog-fill'));body.append(bar);
    comparisonDialog.append(body);
    comparisonJob=await qualityRequest('/api/comparisons',{sessionId:activeSession.id,original:report.referencePath||(!report.status?report.path:null),candidates});
    let qRun=[...activeSession.runs].reverse().find(r=>r.step==='Quality');
    if(!qRun){qRun={step:'Quality',time:Date.now(),value:{results:[]},log:'Full-track quality comparisons.'};activeSession.runs.push(qRun);}
    if(!Array.isArray(qRun.value?.results))qRun.value={results:[]};
    const existingEntry=qRun.value.results.find(x=>x.comparisonId===comparisonJob.id);
    if(existingEntry){
      existingEntry.qualityState=comparisonJob.state;existingEntry.qualityProgress=comparisonJob.progress;existingEntry.winner=comparisonJob.winner??null;
    }else{
      qRun.value.results.push({input:report,comparisonId:comparisonJob.id,qualityState:comparisonJob.state,qualityProgress:comparisonJob.progress,winner:comparisonJob.winner??null});
    }
    qRun.time=Date.now();
    saveSession().catch(()=>{});
    if(typeof drawRuns==='function')drawRuns();
    if(current&&typeof render==='function')render(current);
    await qualityPoll(comparisonJob.id);
  }catch(e){
    if(comparisonDialog?.open){
      const body=el('div',null,'q-progress-body');
      body.append(el('p',e.message,'small'));
      comparisonDialog.querySelector('.q-progress-body')?.replaceWith(body);
    }else $('resultSubtitle').textContent=e.message;
  }
}

async function qualityHistory(parent){
  const jobs=await qualityRequest('/api/comparisons?sessionId='+activeSession.id);
  if(jobs.length){
    const box=el('details');box.append(el('summary','Previous comparisons'));
    for(const job of jobs.reverse())box.append(button(`${job.lanes[0]?.path.split(/[\\/]/).pop()} · ${job.state}`,()=>qualityPoll(job.id)));
    parent.append(box);
  }
}

async function qualityPoll(id){
  clearTimeout(qualityTimer);
  qualitySyncUrl(id);
  const wasOpen=Boolean(comparisonDialog?.open);
  comparisonJob=await qualityRequest('/api/comparisons/'+id);
  const running=['running','queued'].includes(comparisonJob.state);
  if(!wasOpen){if(comparisonDialog?.open)return;if(running)qualityShell('','',[],true)}
  else if(!comparisonDialog.open)return;
  if(['running','queued'].includes(comparisonJob.state)){
    const total=comparisonJob.lanes?.length||1;
    const done=(comparisonJob.lanes||[]).filter(l=>l.metrics||l.error).length;
    const pct=Math.max(4,Math.min(98,Math.round((done/total)*100)));
    const keepScroll=[comparisonDialog,...comparisonDialog.querySelectorAll('*')].filter(n=>n.scrollTop>0).map(n=>[n===comparisonDialog?null:n.className,n.scrollTop]);
    qualityShell(comparisonJob.lanes?.[0]?.path?.split(/[\\/]/).pop()||'',`${done}/${total} copies`,[],true);
    const body=el('div',null,'q-progress-body');
    const head=el('div',null,'q-prog-head');
    head.append(el('span',comparisonJob.progress||'Analyzing…'),el('span',`${pct}%`,'small'));
    const bar=el('div',null,'q-prog-bar');const fill=el('div','','q-prog-fill');fill.style.width=`${pct}%`;bar.append(fill);
    body.append(head,bar);
    if(comparisonJob.log?.length){const logs=el('details',null,'q-progress-log-details');logs.open=qualityProgressLogOpen;logs.append(el('summary','Activity log'),el('pre',comparisonJob.log.slice(-12).map(line=>qualityCleanProgress(line)).join('\n'),'q-prog-log'));logs.addEventListener('toggle',()=>{qualityProgressLogOpen=logs.open});body.append(logs);}
    const foot=el('div',null,'q-prog-foot');
    foot.append(button('Cancel',()=>qualityRequest(`/api/comparisons/${id}/cancel`,{}),'q-btn'));
    body.append(foot);
    comparisonDialog.append(body);
    for(const [cls,top] of keepScroll){const n=cls==null?comparisonDialog:comparisonDialog.querySelector('.'+String(cls).trim().split(/\s+/).join('.'));if(n)n.scrollTop=top}
    qualityTimer=setTimeout(()=>qualityPoll(id).catch(e=>comparisonDialog.append(el('p',e.message))),1200);
  }else{
    syncQualityWinnerToSession(comparisonJob.id,comparisonJob.winner??null);
    await renderQuality(comparisonJob);
    if(qualityAutoplayOn()&&navigator.userActivation?.hasBeenActive!==false&&comparisonDialog.open&&comparisonJob?.id===id&&!qualityPlaying)qualityToggle().catch(()=>{});
  }
}

// Listening starts from short decoded windows of each lane (the server cuts them at the playhead), chained one after another,
// while each lane's full preview downloads and decodes in the background with its progress shown; once a full preview is
// in, the lane moves to it sample-accurately. So switching to a lane that is still loading plays at once.
let qualityWindows=[],qualityLaneSrc=[],qualityLoad=[],qualityWinFetch=new Map();
const QUALITY_WIN_FIRST=12,QUALITY_WIN_NEXT=30,QUALITY_WIN_AHEAD=8;

function qualityLaneMap(i){
  const lane=comparisonJob.lanes[i],map=lane.alignment;
  const trusted=map&&map.confidence>=.65&&map.residualMs<15;
  return{rate:trusted?map.rate:1,offset:(trusted?map.offsetSeconds:0)+lane.offsetMs/1000};
}
// the lane's own time (seconds into its preview) at an AudioContext time
function qualityLaneTimeAt(i,ctxTime){
  const{rate,offset}=qualityLaneMap(i);
  return offset+Math.max(0,qualityPosition+ctxTime-qualityStart)*rate;
}
// the AudioContext time at which the lane reaches a lane time
function qualityCtxTimeFor(i,laneTime){
  const{rate,offset}=qualityLaneMap(i);
  return qualityStart+(laneTime-offset)/rate-qualityPosition;
}

function qualityLimiter(){
  if(qualityAudio._limiter)return qualityAudio._limiter;
  const c=qualityAudio.createDynamicsCompressor();
  c.threshold.value=-1.5;c.knee.value=0;c.ratio.value=20;c.attack.value=0.002;c.release.value=0.1;
  c.connect(qualityAudio.destination);qualityAudio._limiter=c;return c;
}
function qualityGainFor(i){
  if(!qualityGains[i]){const g=qualityAudio.createGain();g.gain.value=0;g.connect(qualityLimiter());qualityGains[i]=g;qualityMix();}
  return qualityGains[i];
}

// plays buf (which starts at lane time bufStart) on lane i from AudioContext time `when`
function qualityStartSource(i,buf,bufStart,when,kind){
  const{rate}=qualityLaneMap(i);
  const source=qualityAudio.createBufferSource();
  source.buffer=buf;source.playbackRate.value=rate;
  source.connect(qualityGainFor(i));
  let at=qualityLaneTimeAt(i,when)-bufStart,startAt=when;
  // the lane begins later than the reference (a negative lane time): wait for it
  if(qualityPosition+when-qualityStart<0||at<0){const wait=Math.max(0,-at/rate);startAt=when+wait;at=0;}
  if(at>=buf.duration)return null;
  source.start(startAt,at);
  source._lane=i;source._kind=kind;
  qualitySources.push(source);
  qualityLaneSrc[i]={source,kind,end:bufStart+buf.duration,pending:false};
  return source;
}

async function qualityFetchWindow(i,start,length,generation){
  const key=`${i}:${start.toFixed(3)}`;
  if(qualityWinFetch.has(key))return qualityWinFetch.get(key);
  const jobId=comparisonJob?.id;
  if(!qualityAbort)qualityAbort=new AbortController();
  const p=(async()=>{
    try{
      const r=await authorizedFetch(`/api/comparisons/${jobId}/${i}/window.wav?start=${start.toFixed(3)}&length=${length}`,{headers:{'X-Groove-Token':token},signal:qualityAbort.signal});
      if(!r.ok)return null;
      const data=await r.arrayBuffer();
      if(generation!==qualityGeneration||!qualityAudio||comparisonJob?.id!==jobId)return null;
      const buf=await qualityAudio.decodeAudioData(data);
      if(generation!==qualityGeneration)return null;
      const w={buf,start,end:start+buf.duration};
      qualityWindows[i]=w;
      return w;
    }finally{qualityWinFetch.delete(key);}
  })();
  qualityWinFetch.set(key,p);
  return p;
}

// starts lane i on the playing transport: its full preview when it is in, else a window at the playhead
async function qualityAttachLane(i,generation){
  if(generation!==qualityGeneration||!qualityPlaying||!qualityAudio||!comparisonJob?.lanes[i]?.metrics||qualityLaneSrc[i])return;
  const now=qualityAudio.currentTime,when=Math.max(now+0.02,qualityStart);
  if(qualityBuffers[i]){qualityStartSource(i,qualityBuffers[i],0,when,'full');return}
  const wait={source:null,kind:'wait',end:0,pending:true};qualityLaneSrc[i]=wait;qualityLoadUi();
  const laneT=Math.max(0,qualityLaneTimeAt(i,when));
  let w=qualityWindows[i];
  if(!(w&&w.start<=laneT&&w.end-laneT>2))w=await qualityFetchWindow(i,laneT,QUALITY_WIN_FIRST,generation).catch(()=>null);
  // a seek meanwhile restarted the lane: this window is for the old position
  if(generation!==qualityGeneration||!qualityPlaying||qualityLaneSrc[i]!==wait)return;
  qualityLaneSrc[i]=null;
  if(qualityBuffers[i]){qualityStartSource(i,qualityBuffers[i],0,Math.max(qualityAudio.currentTime+0.02,qualityStart),'full')}
  else if(w)qualityStartSource(i,w.buf,w.start,Math.max(qualityAudio.currentTime+0.02,qualityStart),'win');
  qualityLoadUi();
}

// a lane playing from windows gets its next window before the current one runs out, scheduled right at its end
function qualityChainWindows(generation){
  if(!qualityPlaying||!qualityAudio)return;
  const now=qualityAudio.currentTime;
  qualityLaneSrc.forEach((s,i)=>{
    if(!s||s.kind!=='win'||s.pending)return;
    const left=s.end-qualityLaneTimeAt(i,now);
    if(left>QUALITY_WIN_AHEAD)return;
    const dur=comparisonJob.lanes[i]?.metrics?.duration;
    if(dur&&s.end>=dur-0.05)return;
    s.pending=true;
    const from=s.end;
    qualityFetchWindow(i,from,QUALITY_WIN_NEXT,generation).then(w=>{
      if(!w||generation!==qualityGeneration||!qualityPlaying||qualityLaneSrc[i]!==s)return;
      if(qualityBuffers[i])return;// the full preview took over meanwhile
      qualityStartSource(i,w.buf,w.start,Math.max(qualityAudio.currentTime+0.01,qualityCtxTimeFor(i,from)),'win');
    }).catch(()=>{s.pending=false});
  });
}

// the full preview is in: a lane on windows moves to it at a scheduled moment, so nothing is heard
function qualityOnFull(i,generation){
  if(generation!==qualityGeneration||!qualityPlaying||!qualityAudio)return;
  const s=qualityLaneSrc[i];
  if(!s){qualityAttachLane(i,generation);return}
  if(s.kind!=='win')return;
  const when=qualityAudio.currentTime+0.06;
  const next=qualityStartSource(i,qualityBuffers[i],0,when,'full');
  if(next)qualitySources.forEach(x=>{if(x!==next&&x._lane===i&&x._kind==='win')try{x.stop(when)}catch{}});
}

function qualityEnsureLane(i,generation){
  if(qualityBuffers[i])return Promise.resolve(qualityBuffers[i]);
  if(qualityDecoding.has(i))return qualityDecoding.get(i);
  const jobId=comparisonJob?.id;
  if(!qualityAbort)qualityAbort=new AbortController();
  const signal=qualityAbort.signal;
  const p=(async()=>{
    try{
      qualityLoad[i]={phase:'download',p:0};qualityLoadUi();
      const response=await authorizedFetch(`/api/comparisons/${jobId}/${i}/preview.wav`,{headers:{'X-Groove-Token':token},signal});
      if(!response.ok)throw Error('Preview unavailable');
      const total=Number(response.headers.get('Content-Length'))||0;
      let data;
      if(total&&response.body){
        const out=new Uint8Array(total),reader=response.body.getReader();let got=0,last=0;
        for(;;){
          const{done,value}=await reader.read();if(done)break;
          if(got+value.length>out.length)throw Error('Preview size changed');
          out.set(value,got);got+=value.length;
          if(got-last>total/100){last=got;qualityLoad[i]={phase:'download',p:got/total};qualityLoadUi();}
        }
        data=out.buffer.slice(0,got);
      }else data=await response.arrayBuffer();
      if(generation!==qualityGeneration||!qualityAudio||comparisonJob?.id!==jobId)return null;
      qualityLoad[i]={phase:'decode',p:1};qualityLoadUi();
      const buf=await qualityAudio.decodeAudioData(data);
      if(generation!==qualityGeneration||comparisonJob?.id!==jobId)return null;
      qualityBuffers[i]=buf;qualityLoad[i]={phase:'done',p:1};
      if(!qualityLoadedLanes.includes(i))qualityLoadedLanes.push(i);
      return buf;
    }catch(e){if(generation===qualityGeneration)qualityLoad[i]={phase:'error',p:0};throw e}
    finally{qualityDecoding.delete(i);qualityLoadUi();}
  })();
  qualityDecoding.set(i,p);
  return p;
}

async function qualityPreloadAll(generation){
  const all=qualityActiveIndices().filter(i=>comparisonJob?.lanes?.[i]?.metrics&&!qualityBuffers[i]);
  if(!all.length)return;
  // the lane being heard first, then the others, two at a time
  const order=[...all.filter(i=>i===qualitySelected),...all.filter(i=>i!==qualitySelected)];
  for(const i of order)if(!qualityDecoding.has(i))qualityLoad[i]={phase:'queued',p:0};
  qualityLoadUi();
  let idx=0;
  const worker=async()=>{
    while(idx<order.length){
      if(generation!==qualityGeneration)return;
      const i=order[idx++];
      try{
        const buf=await qualityEnsureLane(i,generation);
        if(buf)qualityOnFull(i,generation);
      }catch{}
    }
  };
  for(let k=0;k<Math.min(2,order.length);k++)worker();
}

// each copy's row shows its full preview's loading, and whether it plays from a window meanwhile
function qualityLoadUi(){
  if(!comparisonDialog)return;
  for(const tr of comparisonDialog.querySelectorAll('.q-table tbody tr[data-copy-index]')){
    const i=Number(tr.dataset.copyIndex),l=qualityLoad[i],td=tr.firstElementChild;if(!td)continue;
    let tag=td.querySelector('.q-load');
    const busy=l&&(l.phase==='download'||l.phase==='decode'||l.phase==='queued'),failed=l?.phase==='error';
    if(!tag){tag=el('span',null,'q-load');tag.append(el('span',null,'q-load-text'),el('span',null,'q-load-bar'));td.append(tag);}
    tag.classList.toggle('is-idle',!busy&&!failed);if(!busy&&!failed){tag.title='';continue}
    const s=qualityLaneSrc[i];
    const live=s?.kind==='win'?'streaming · ':s?.kind==='wait'?'buffering · ':'';
    tag.querySelector('.q-load-text').textContent=failed?'load failed':live+(l.phase==='decode'?'decoding':l.phase==='queued'?'queued':`${Math.round(l.p*100)}%`);
    tag.style.setProperty('--p',`${Math.round((l.p||0)*100)}%`);
    tag.classList.toggle('is-failed',failed);
    tag.title=failed?'The full preview did not load; windows still play':tag.querySelector('.q-load-text').textContent+' — the full preview loads in the background; until then this copy plays from short windows';
  }
}

function qualityMix(){
  if(!comparisonJob)return;
  const matched=$('qualityMatched')?.checked!==false;
  const metrics=comparisonJob.lanes.map(l=>l.metrics?{...l.metrics,lufs:l.matchedLufs??l.metrics.lufs}:null);
  // a common streaming level; a limiter on the output catches peaks the gain pushes past full scale
  const target=-14;
  if(qualityAudio){
    qualityGains.forEach((g,i)=>{
      if(!g)return;
      const m=metrics[i];
      const gain=matched&&m?.lufs!=null?Math.pow(10,(target-m.lufs)/20):1;
      g.gain.setTargetAtTime(i===qualitySelected?gain:0,qualityAudio.currentTime,0.008);
    });
  }
  if(!comparisonDialog)return;
  for(const w of comparisonDialog.querySelectorAll('.radial-wedge')){
    const isSel=Number(w.dataset.copyIndex)===qualitySelected;
    w.classList.toggle('active',isSel);
    w.setAttribute('aria-pressed',String(isSel));
  }
  for(const sub of comparisonDialog.querySelectorAll('.radial-sub')){
    sub.classList.toggle('for-active',Number(sub.dataset.copyIndex)===qualitySelected);
  }
  const hl=$('qualityHubLetter');if(hl)hl.textContent=String.fromCharCode(65+qualitySelected);
  for(const tr of comparisonDialog.querySelectorAll('.q-table tbody tr')){
    tr.classList.toggle('active',Number(tr.dataset.copyIndex)===qualitySelected);
  }
  for(const card of comparisonDialog.querySelectorAll('.plot-card')){
    card.classList.toggle('active',Number(card.dataset.visualLane)===qualitySelected);
  }
  for(const cell of comparisonDialog.querySelectorAll('[data-matrix-lane]')){
    cell.classList.toggle('is-active',Number(cell.dataset.matrixLane)===qualitySelected);
  }
  qualityLoadUi();
}

async function qualitySelectLane(i,scrollVisual=false){
  if(!comparisonJob||!comparisonJob.lanes[i]?.metrics||qualityStandby.has(i))return;
  qualitySelected=i;
  qualityMix();qualityBuildSide();
  if(qualityFullPlot&&qualityFullPlot.lane!==i){qualityFullPlot={...qualityFullPlot,lane:i};qualityPlaceFull()}
  if(scrollVisual&&comparisonDialog){
    const plot=comparisonDialog.querySelector(`.plot-card[data-visual-lane="${i}"][data-visual-kind="wave"]`)||comparisonDialog.querySelector(`.plot-card[data-visual-lane="${i}"]`);
  }
  // the chosen copy's full preview loads next, ahead of the queue
  const gen=qualityGeneration;
  if(qualityPlaying&&!qualityLaneSrc[i])qualityAttachLane(i,gen);
  if(qualityAudio&&!qualityBuffers[i])qualityEnsureLane(i,gen).then(buf=>{if(buf)qualityOnFull(i,gen)}).catch(()=>{});
}

async function qualityToggle(){
  if(qualityLoading||!comparisonJob)return;
  const generation=qualityGeneration;
  if(qualityPlaying){qualityStop();return}
  const btn=$('qualityPlay');
  try{
    qualityLoading=true;
    if(btn)btn.disabled=true;
    if(!qualityAudio)qualityAudio=new AudioContext();
    await Promise.race([qualityAudio.resume(),new Promise(r=>setTimeout(r,800))]);if(qualityAudio.state!=='running'){const m=$('qualityMessage');if(m)m.textContent='Browser blocked audio — click play to start.';return}    if(!qualityBuffers.length)qualityBuffers=new Array(comparisonJob.lanes.length).fill(null);
    if(!qualityBuffers[qualitySelected]&&comparisonJob.lanes[qualitySelected]?.metrics){
      if(btn)btn.textContent='…';
      const{rate,offset}=qualityLaneMap(qualitySelected);
      const laneT=Math.max(0,offset+qualityPosition*rate),w=qualityWindows[qualitySelected];
      if(!(w&&w.start<=laneT&&w.end-laneT>2))await qualityFetchWindow(qualitySelected,laneT,QUALITY_WIN_FIRST,generation).catch(()=>null);
    }
    if(generation!==qualityGeneration)return;
    qualityStart=qualityAudio.currentTime+0.05;
    qualitySources=[];qualityGains=[];qualityLaneSrc=[];
    qualityPlaying=true;
    qualityAttachLane(qualitySelected,generation);
    for(const i of qualityActiveIndices())if(i!==qualitySelected)qualityAttachLane(i,generation);
    if(btn)btn.textContent='❚❚';
    const hub=comparisonDialog?.querySelector('.radial-hub');if(hub)hub.classList.add('playing');
    const hs=$('qualityHubState');if(hs)hs.textContent='❚❚';
    qualityMix();qualityTick();
    qualityPreloadAll(generation);
  }catch(e){
    qualityStop();qualityBuffers=[];qualityLoadedLanes=[];
    if($('qualityMessage'))$('qualityMessage').textContent=e.message;
  }finally{
    qualityLoading=false;if(btn)btn.disabled=false;
  }
}

function qualityTick(){
  if(!qualityPlaying||!comparisonDialog?.open)return;
  const position=Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart);
  updateGraphPlayheads(position);qualityFollowPlayhead(position);
  qualityChainWindows(qualityGeneration);
  if(qualityLoopEnabled&&qualityLoopStart!=null&&qualityLoopEnd!=null&&qualityLoopEnd>qualityLoopStart&&position>=qualityLoopEnd){
    qualityStop();qualityPosition=qualityLoopStart;qualityToggle();return;
  }
  if(position>=qualityRefDuration()){qualityStop();qualityPosition=0;updateGraphPlayheads(0);return}
  requestAnimationFrame(qualityTick);
}

function qualityMarkLoopAt(sec){
  const dur=qualityRefDuration();
  const t=Math.max(0,Math.min(dur,sec));
  if(qualityLoopStart===null||qualityLoopEnd!==null){
    qualityLoopStart=t;qualityLoopEnd=null;qualityLoopEnabled=false;
  }else{
    if(t<qualityLoopStart){qualityLoopEnd=qualityLoopStart;qualityLoopStart=t}
    else if(Math.abs(t-qualityLoopStart)<0.5){qualityLoopEnd=Math.min(dur,qualityLoopStart+5)}
    else{qualityLoopEnd=t}
    qualityLoopEnabled=true;
    const was=qualityPlaying;qualityStop();qualityPosition=qualityLoopStart;
    if(was)qualityToggle();
  }
  updateGraphPlayheads(qualityPlaying&&qualityAudio?Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart):qualityPosition);
}

function qualityToggleStandby(i){
  if(!comparisonJob)return;
  if(qualityStandby.has(i)){
    qualityStandby.delete(i);
  }else{
    const active=qualityActiveIndices();
    if(active.length<=1)return;
    qualityStandby.add(i);
    if(qualitySelected===i){
      const next=qualityActiveIndices();
      qualitySelected=next.find(idx=>comparisonJob.lanes[idx]?.metrics)??next[0];
    }
  }
  try{const k='groove-standby-'+comparisonJob.id;qualityStandby.size?localStorage.setItem(k,JSON.stringify([...qualityStandby])):localStorage.removeItem(k)}catch{}
  const wasPlaying=qualityPlaying;
  if(wasPlaying&&!qualityLaneSrc[qualitySelected])qualityAttachLane(qualitySelected,qualityGeneration);
  qualityUpdateWinnerUi();
  qualityRebuildInteractive();
  qualityMix();
  if(wasPlaying&&!qualityPlaying)qualityToggle();
}

async function syncQualityWinnerToSession(comparisonId,winner,replaced){
  let changed=false,found=false;
  const updateList=list=>{
    for(const item of list||[])if(item?.comparisonId===comparisonId){
      found=true;
      if(comparisonJob?.id===comparisonId){
        if(item.qualityState!==comparisonJob.state){item.qualityState=comparisonJob.state;changed=true}
        if(item.qualityProgress!==comparisonJob.progress){item.qualityProgress=comparisonJob.progress;changed=true}
      }
      if(winner!==undefined&&item.winner!==winner){item.winner=winner;delete item.collected;changed=true;if(!window.__autoSel&&item.winnerAuto){delete item.winnerAuto;delete item.winnerWhy}}
      if(replaced!==undefined&&Boolean(item.replaced)!==Boolean(replaced)){item.replaced=Boolean(replaced);changed=true}
    }
  };
  if(typeof activeSession!=='undefined'&&activeSession?.runs){
    for(const run of activeSession.runs)updateList(run.value?.results);
  }
  updateList(current?.results);
  if(!found&&typeof activeSession!=='undefined'&&activeSession?.runs&&comparisonJob?.id===comparisonId&&comparisonJob.lanes?.[0]?.path){
    let qRun=[...activeSession.runs].reverse().find(r=>r.step==='Quality');
    if(!qRun){qRun={step:'Quality',time:Date.now(),value:{results:[]},log:'Full-track quality comparisons.'};activeSession.runs.push(qRun);}
    if(!Array.isArray(qRun.value?.results))qRun.value={results:[]};
    qRun.value.results.push({input:{path:comparisonJob.lanes[0].path,referencePath:comparisonJob.lanes[0].path},comparisonId,qualityState:comparisonJob.state,qualityProgress:comparisonJob.progress,winner:winner??comparisonJob.winner??null,replaced:Boolean(replaced)});
    qRun.time=Date.now();
    changed=true;
  }
  const cs=typeof activeSession!=='undefined'?activeSession?.comparisonStates?.[comparisonId]:null;
  if(cs&&winner!==undefined&&cs.winner!==winner){cs.winner=winner;changed=true;if(!window.__autoSel&&cs.winnerAuto){delete cs.winnerAuto;delete cs.winnerWhy}}
  if(changed){
    if(comparisonDialog?.open)qualityTracklistStale=true;
    else{if(typeof drawRuns==='function')drawRuns();if(current&&typeof render==='function')render(current)}
    if(typeof saveSession==='function')await saveSession();
  }
}

function qualityApplyWinnerClasses(){
  if(!comparisonJob||!comparisonDialog)return;
  const w=comparisonJob.winner;
  qualityUpdateWinnerUi();
  qualityBuildRadial();
  qualityBuildTable();
  qualityBuildDetails();
  for(const card of comparisonDialog.querySelectorAll('.plot-card')){
    const idx=Number(card.dataset.visualLane),lane=comparisonJob.lanes[idx];
    if(!lane)continue;
    const isWin=w===idx;
    card.classList.toggle('winner',isWin);
    const tag=card.querySelector('.plot-tag');
    if(tag){
      const letter=String.fromCharCode(65+idx);
      const shortName=lane.original?'Original':qualityCleanName(lane.path);
      tag.textContent=`${isWin?qWinMark()+' ':''}${letter}`;
    }
  }
  qualityMix();
}

async function qualitySetWinner(i){
  if(!comparisonJob||!comparisonJob.lanes[i]?.metrics)return;
  const prevWinner=comparisonJob.winner??null;
  const prevOutcome=comparisonJob.outcome;
  const next=prevWinner===i?null:i;
  const letter=String.fromCharCode(65+i);
  const lane=comparisonJob.lanes[i];
  // Optimistic instant UI update (no canvas/spectrogram redraw, no network wait)
  comparisonJob.winner=next;comparisonJob.winnerAuto=false;comparisonJob.winnerWhy=null;
  if(next!=null){
    comparisonJob.outcome=lane.original?`Winner selected: ${letter} · Original retained`:`Winner selected: ${letter} · ${lane.path.split(/[\\/]/).pop()}`;
  }
  // cheap visual feedback first; heavy rebuilds after the browser paints
  if(comparisonDialog){for(const tr of comparisonDialog.querySelectorAll('#qualityTableBody tr'))tr.classList.toggle('winner',Number(tr.dataset.copyIndex)===next);for(const c of comparisonDialog.querySelectorAll('.plot-card'))c.classList.toggle('winner',Number(c.dataset.visualLane)===next);for(const w of comparisonDialog.querySelectorAll('.radial-wedge'))w.classList.toggle('winner',Number(w.dataset.copyIndex)===next)}
  const msg=$('qualityMessage');
  await new Promise(r=>requestAnimationFrame(()=>setTimeout(r,0)));
  if(comparisonJob?.winner===next)qualityApplyWinnerClasses();
  if(msg)msg.textContent=next!=null?`Selected ${letter} as winner (double-click again to clear).`:'Winner selection cleared.';

  const jobId=comparisonJob.id;
  syncQualityWinnerToSession(jobId,next);
  try{
    const res=await qualityRequest(`/api/comparisons/${jobId}/winner`,{winner:next});
    if((res.winner??null)!==next)syncQualityWinnerToSession(jobId,res.winner??null);
    if(!comparisonJob||comparisonJob.id!==jobId)return;
    comparisonJob.winner=res.winner??null;
    if(res.outcome)comparisonJob.outcome=res.outcome;
    qualityUpdateWinnerUi();
  }catch(e){
    syncQualityWinnerToSession(jobId,prevWinner);
    if(comparisonJob&&comparisonJob.id===jobId){
      comparisonJob.winner=prevWinner;comparisonJob.outcome=prevOutcome;
      qualityApplyWinnerClasses();
    }
    if(msg)msg.textContent=e.message;
  }
}

function qWinMark(){return comparisonJob?.winnerAuto?'✧':'★'}
function qualityUpdateWinnerUi(){
  if(!comparisonJob)return;
  const o=$('qualityOutcome');
  if(o){o.textContent=comparisonJob.outcome||'';o.title=comparisonJob.outcome||''}
  const slot=$('qualityWinnerSlot');if(!slot)return;
  slot.replaceChildren();
  if(comparisonJob.winner==null)return;
  const idx=comparisonJob.winner,lane=comparisonJob.lanes[idx];
  if(!lane)return;
  const letter=String.fromCharCode(65+idx);
  const auto=!!comparisonJob.winnerAuto;const badge=el('span',auto?`✧ Winner: ${letter} (auto)`:`★ Winner: ${letter}`,'q-winner-pill'+(auto?' auto':''));
  badge.title=`${letter} — ${lane.path}${auto&&comparisonJob.winnerWhy?' · '+comparisonJob.winnerWhy:''} (Double-click ${letter} to clear)`;
  slot.append(badge);
  if(idx>0&&comparisonJob.lanes[0]?.original){
    const rep=el('button','Backup & replace','q-btn primary');rep.type='button';
    rep.onclick=async()=>{
      qualityStop();
      if(!confirm(`Replace the linked original with winner ${letter} (${lane.path.split(/[\\/]/).pop()})? A verified backup will be kept for Undo.`))return;
      const msg=$('qualityMessage');
      try{
        const result=await qualityRequest(`/api/comparisons/${comparisonJob.id}/replace`,{candidate:idx,preserveMetadata:typeof appPreferences!=='undefined'?appPreferences.preserveMetadataByDefault:true});
        comparisonJob.winner=idx;
        comparisonJob.outcome='Replaced with '+lane.path.split(/[\\/]/).pop()+'; verified backup available.';
        qualityUpdateWinnerUi();
        await syncQualityWinnerToSession(comparisonJob.id,idx,true);
        if(msg)msg.textContent='Replacement '+result.state+'; backup: '+result.backup;
      }catch(e){if(msg)msg.textContent=e.message}
    };
    slot.append(rep);
  }
}

function qualityBuildRadial(){
  const svg=$('qualityRadialSvg');if(!svg||!comparisonJob)return;
  svg.innerHTML='';
  const active=qualityActiveIndices();
  const n=active.length,rOuter=59,rInner=25,startOffset=-Math.PI/2-Math.PI/Math.max(1,n);
  const ns='http://www.w3.org/2000/svg';
  const polar=(r,a)=>[Math.cos(a)*r,Math.sin(a)*r];

  active.forEach((laneIdx,pos)=>{
    const lane=comparisonJob.lanes[laneIdx];
    const letter=String.fromCharCode(65+laneIdx);
    const g=document.createElementNS(ns,'g');
    const path=document.createElementNS(ns,'path');
    if(n===1){
      path.setAttribute('d',`M 0 ${-rOuter} A ${rOuter} ${rOuter} 0 1 1 0 ${rOuter} A ${rOuter} ${rOuter} 0 1 1 0 ${-rOuter} Z M 0 ${-rInner} A ${rInner} ${rInner} 0 1 0 0 ${rInner} A ${rInner} ${rInner} 0 1 0 0 ${-rInner} Z`);
      path.setAttribute('fill-rule','evenodd');
    }else{
      const a0=startOffset+(pos*2*Math.PI)/n,a1=startOffset+((pos+1)*2*Math.PI)/n;
      const [x0,y0]=polar(rOuter,a0),[x1,y1]=polar(rOuter,a1),[x2,y2]=polar(rInner,a1),[x3,y3]=polar(rInner,a0);
      const largeArc=(a1-a0)>Math.PI?1:0;
      path.setAttribute('d',`M ${x0.toFixed(2)} ${y0.toFixed(2)} A ${rOuter} ${rOuter} 0 ${largeArc} 1 ${x1.toFixed(2)} ${y1.toFixed(2)} L ${x2.toFixed(2)} ${y2.toFixed(2)} A ${rInner} ${rInner} 0 ${largeArc} 0 ${x3.toFixed(2)} ${y3.toFixed(2)} Z`);
    }
    const disabled=!lane.metrics;
    const isWinner=comparisonJob.winner===laneIdx;
    path.setAttribute('class','radial-wedge'+(laneIdx===qualitySelected?' active':'')+(isWinner?' winner':'')+(disabled?' disabled':''));
    path.dataset.copyIndex=laneIdx;
    path.setAttribute('aria-pressed',String(laneIdx===qualitySelected));
    if(!disabled){
      path.addEventListener('click',()=>qualitySelectLane(laneIdx,true));
      path.addEventListener('dblclick',e=>{e.preventDefault();qualitySetWinner(laneIdx)});
      path.addEventListener('mouseenter',()=>{
        if($('qualityHoverSwitch')?.checked&&!qualityLoading&&qualitySelected!==laneIdx)qualitySelectLane(laneIdx,true);
      });
    }
    path.addEventListener('contextmenu',e=>{e.preventDefault();qualityToggleStandby(laneIdx)});
    path.addEventListener('mousedown',e=>{if(e.button===1)e.preventDefault()});path.addEventListener('auxclick',e=>{if(e.button===1){e.preventDefault();qualityMarkMenu(e,laneIdx)}});

    const mid=n===1?-Math.PI/2:startOffset+((pos+0.5)*2*Math.PI)/n;
    const [lx,ly]=polar((rOuter+rInner)/2,mid);
    const txt=document.createElementNS(ns,'text');
    txt.setAttribute('x',lx.toFixed(2));txt.setAttribute('y',(ly-(lane.original||isWinner||lane.removed?3:0)).toFixed(2));
    txt.setAttribute('class','radial-label');txt.textContent=isWinner?`${qWinMark()}${letter}`:letter;
    g.append(path,txt);
    if(lane.removed&&!lane.original&&!isWinner){g.classList.add('removed');const sub=document.createElementNS(ns,'text');sub.setAttribute('x',lx.toFixed(2));sub.setAttribute('y',(ly+7.5).toFixed(2));sub.setAttribute('class','radial-sub radial-removed');sub.textContent='DEL';g.appendChild(sub)}
    if(lane.original||isWinner){
      const sub=document.createElementNS(ns,'text');
      sub.setAttribute('x',lx.toFixed(2));sub.setAttribute('y',(ly+7.5).toFixed(2));
      sub.setAttribute('class','radial-sub'+(laneIdx===qualitySelected?' for-active':'')+(isWinner?' is-winner':''));
      sub.dataset.copyIndex=laneIdx;sub.textContent=isWinner?(comparisonJob.winnerAuto?'AUTO':'WIN'):'ORIG';
      g.appendChild(sub);
    }
    svg.appendChild(g);
  });

  const hub=document.createElementNS(ns,'circle');
  hub.setAttribute('cx','0');hub.setAttribute('cy','0');hub.setAttribute('r',String(rInner-2));
  hub.setAttribute('class','radial-hub'+(qualityPlaying?' playing':''));
  hub.addEventListener('click',qualityToggle);

  const hl=document.createElementNS(ns,'text');
  hl.setAttribute('x','0');hl.setAttribute('y','-5');
  hl.setAttribute('class','radial-hub-letter');hl.id='qualityHubLetter';
  hl.textContent=String.fromCharCode(65+qualitySelected);

  const hs=document.createElementNS(ns,'text');
  hs.setAttribute('x','0');hs.setAttribute('y','9');
  hs.setAttribute('class','radial-hub-state');hs.id='qualityHubState';
  hs.textContent=qualityPlaying?'❚❚':'▶';

  svg.append(hub,hl,hs);
}

function qualityBuildStandby(){
  const tray=$('qualityStandbyTray');if(!tray||!comparisonJob)return;
  tray.replaceChildren();
  const parked=[...qualityStandby].filter(i=>i<comparisonJob.lanes.length).sort((a,b)=>a-b);
  if(!parked.length){
    return;
  }
  tray.append(el('span','Standby:','standby-label'));
  for(const i of parked){
    const lane=comparisonJob.lanes[i];
    const btn=el('button',String.fromCharCode(65+i),'standby-pill');
    btn.type='button';
    btn.title=`Restore ${String.fromCharCode(65+i)} — ${lane.path.split(/[\\/]/).pop()}`;
    btn.onclick=()=>qualityToggleStandby(i);
    btn.oncontextmenu=e=>{e.preventDefault();qualityToggleStandby(i)};
    tray.append(btn);
  }
}

let qualityDetailsOpen=null,qualityDetailsHostEl=null;
function qualityBuildTable(){
  const tbody=$('qualityTableBody');if(!tbody||!comparisonJob)return;
  tbody.replaceChildren();
  for(const i of qualityActiveIndices()){
    const lane=comparisonJob.lanes[i],m=lane.metrics,a=lane.alignment;
    const tr=el('tr');tr.dataset.copyIndex=i;
    const isWinner=comparisonJob.winner===i;
    tr.className=(i===qualitySelected?'active':'')+(isWinner?' winner':'');
    const firstTd=el('td');
    firstTd.append(el('span','','copy-dot'),document.createTextNode(String.fromCharCode(65+i)));
    const star=el('button',isWinner?qWinMark():'☆','q-win-btn'+(isWinner?' on':''));star.type='button';star.title=isWinner?'Clear winner (W)':'Choose as winner (W)';star.onclick=e=>{e.stopPropagation();if(lane.metrics)qualitySetWinner(i)};star.ondblclick=e=>e.stopPropagation();firstTd.prepend(star);
    if(isWinner)firstTd.append(el('span',comparisonJob.winnerAuto?'✧ Auto':'★ Winner','table-winner-badge'+(comparisonJob.winnerAuto?' auto':'')));
    tr.append(firstTd);
    const ext=(lane.path.split('.').pop()||'').toUpperCase();
    let kbps=m?.bitrateKbps||(m&&m.bytes&&m.duration>1?Math.round((m.bytes*8)/m.duration/1000):null);
    if(ext==='MP3'&&kbps&&kbps>320)kbps=320;
    const fmt=ext+(kbps?` ${kbps}`:'')+(m&&m.sampleRate&&m.sampleRate!==44100?` ${(m.sampleRate/1000).toFixed(1).replace(/\.0$/,'')}k`:'');
    tr.append(el('td',fmt||'—'));
    {const td=el('td',m?`${m.bitDepth?m.bitDepth+'-bit':(ext==='FLAC'||ext==='WAV'?'?':'lossy')} / ${(m.sampleRate/1000).toFixed(1).replace(/\.0$/,'')} kHz`:'—');
     const dup=qualityDuplicateOf(i);if(dup){const t=el('span',dup.text,'q-tag '+dup.cls);t.title=dup.tip;td.append(' ',t)}tr.append(td)}
    tr.append(el('td',m?.bytes?(m.bytes/1048576).toFixed(1)+' MB':'—'));
    const specTd=el('td');
    if(m){
      const sp=qualityFakeLossless(qualityShortSpectrum(m.spectrumVerdict,m.spectral,m.sampleRate),lane.path);
      const tag=el('span',sp.text,'q-tag '+sp.cls);
      tag.title=sp.tip;
      specTd.append(tag);
    }else specTd.textContent='—';
    tr.append(specTd);
    for(const text of [
      m?m.duration.toFixed(2)+' s':'Failed',
      m?.lufs??'—',
      m?.truePeakDb??'—',
      m?.loudnessRange??'—',
      m?m.crestDb.toFixed(1):'—',
      a?`${(a.confidence*100).toFixed(0)}% · ${a.offsetSeconds>=0?'+':'−'}${Math.abs(a.offsetSeconds).toFixed(1)} s${Math.round((a.rate-1)*1e6)?` · ${((a.rate-1)*1e6).toFixed(0)} ppm`:''}`:'reference'
    ])tr.append(el('td',text));
    if(m)tr.children[tr.children.length-2].title=`RMS ${m.rmsDb.toFixed(1)} dB · crest ${m.crestDb.toFixed(1)} dB`;
    if(a)tr.lastChild.title=`${(a.confidence*100).toFixed(1)}% · ${(a.offsetSeconds*1000).toFixed(0)} ms · ${((a.rate-1)*1e6).toFixed(0)} ppm`;
    {const notes=el('td',null,'q-notes');
     const h=m?.spectral?.humObservation&&qualityShortHum(m.spectral.humObservation);if(h&&h.cls==='warn'){const t=el('span',h.text.replace(' tone','').replace(/^(\d+ Hz)$/,'hum $1'),'q-tag warn');t.title=m.spectral.humObservation;notes.append(t,' ')}
     const floors=comparisonJob.lanes.map(qualityNoiseFloor).filter(v=>v!=null),mine=qualityNoiseFloor(lane);
     if(mine!=null&&floors.length>1){const d=mine-Math.min(...floors);if(d>=3){const t=el('span',`noisier +${d.toFixed(0)}`,'q-tag '+(d>=6?'bad':'warn'));t.title=`Quiet passages sit ${d.toFixed(1)} dB higher (loudness-matched) than the cleanest copy.`;notes.append(t,' ')}}
     tr.append(notes)}
    {const ref=comparisonJob.lanes[0]?.metrics?.duration,dt=tr.children[5];if(m&&ref&&i>0&&dt&&m.duration<ref-10){dt.textContent='';const t=el('span',`${m.duration.toFixed(1)} s · short`,'q-tag bad');t.title=`${(ref-m.duration).toFixed(0)} s shorter than the original: snippet or truncated file.`;dt.append(t)}}
    tr.onclick=()=>{if(lane.metrics)qualitySelectLane(i,true)};
    tr.ondblclick=e=>{e.preventDefault();if(lane.metrics)qualitySetWinner(i)};
    tr.oncontextmenu=e=>{e.preventDefault();qualityToggleStandby(i)};
    tr.onmousedown=e=>{if(e.button===1)e.preventDefault()};tr.onauxclick=e=>{if(e.button===1){e.preventDefault();qualityMarkMenu(e,i)}};for(const l of sampleLabels)if(sampleMarks[l].has(lane.path))tr.children[0]?.append(el('span',l,'q-tag bad sample-tag'))
    if(lane.removed&&i>0){tr.classList.add('removed');const t=el('span','removed','q-tag bad removed-tag');t.title='File deleted from disk (trimmed); metrics kept, cannot be filed as a sample.';tr.children[0]?.append(t)}
    tr.title=`${lane.removed?'[removed] ':''}${lane.path} (Click to listen · Double-click for winner · Right-click for standby · Middle-click to file as sample (vinyl/hum/other))`;
    tbody.append(tr);
  }
  qualityBuildSide();
}
function qualityBuildSide(){
  const box=document.getElementById('qualitySide');if(!box||!comparisonJob)return;box.replaceChildren();
  const i=qualitySelected,lane=comparisonJob.lanes[i],m=lane?.metrics;if(!lane)return;
  const row=document.querySelector(`#qualityTableBody tr[data-copy-index="${i}"]`),cell=k=>row?.children[k]?.cloneNode(true)?.childNodes||[];
  const head=el('div',null,'q-side-head');head.append(el('b',String.fromCharCode(65+i)),` · ${row?.children[1]?.textContent||''} · ${row?.children[2]?.firstChild?.textContent||''} · ${row?.children[3]?.textContent||''}`);box.append(head);
  const dl=el('dl');const add=(k,v)=>{if(v==null||v==='')return;const dd=el('dd');if(typeof v==='string')dd.textContent=v;else dd.append(...v);dd.title=dd.textContent;dl.append(el('dt',k),dd)};
  if(!m){add('Status','analysis failed');add('File',lane.path);box.append(dl);return}
  add('Spectrum',[...cell(4)]);add('Match',row?.children[10]?.textContent+(i>0?' vs A':''));
  add('Loudness',`${m.lufs??'—'} LUFS · TP ${m.truePeakDb??'—'} · LRA ${m.loudnessRange??'—'}`);
  add('RMS / crest',`${m.rmsDb.toFixed(1)} dB · ${m.crestDb.toFixed(1)}`);
  add('Stereo',`corr ${m.stereoCorrelation.toFixed(2)} · DC ${(m.channelDc||[]).map(d=>(d*100).toFixed(1)).join('/')}`);
  const nf=qualityNoiseFloor(lane);if(nf!=null)add('Noise floor',`${nf.toFixed(1)} dB`);
  if(m.spectral?.humObservation)add('Hum',m.spectral.humObservation);
  if(m.crackleRate!=null){const c=m.crackleRate;add('Vinyl crackle',`${c<40?'none':c<80?'light':c<150?'clear':'heavy'} · ${Math.round(c)} ticks/min`)}
  const ev=m.events||[];if(ev.length){const by={};for(const e of ev)by[e.kind]=(by[e.kind]||0)+1;add('Events',Object.entries(by).map(([k,n])=>`${n} ${k}`).join(' · '))}else add('Events','none');
  const notes=row?.lastElementChild;if(notes?.childNodes.length)add('Notes',[...notes.cloneNode(true).childNodes]);
  add('File',`${lane.path.split(/[\/]/).pop()} · ${(m.hash||'').slice(0,8)}`);dl.lastChild.title=lane.path;
  box.append(dl);
}

function qualityDrawWave(canvas){
  const env=canvas._env;if(!env||!env.length)return;
  const dpr=window.devicePixelRatio||1,cw=canvas.clientWidth,ch=canvas.clientHeight;
  if(!cw||!ch)return;
  const w=Math.round(cw*dpr),h=Math.round(ch*dpr);
  if(canvas.width!==w)canvas.width=w;if(canvas.height!==h)canvas.height=h;
  const ctx=canvas.getContext('2d'),n=env.length,mid=h/2,amp=h*0.45;
  ctx.fillStyle='#0e1410';ctx.fillRect(0,0,w,h);
  ctx.strokeStyle='rgba(150,180,155,0.14)';ctx.lineWidth=dpr;ctx.beginPath();ctx.moveTo(0,mid);ctx.lineTo(w,mid);ctx.stroke();
  const f0=qualityPan,span=1/qualityZoom,vals=new Float32Array(w+1);
  for(let x=0;x<=w;x++){
    const a=(f0+span*x/w)*n,b=(f0+span*(x+1)/w)*n;
    if(b-a>=1){let v=0;for(let j=Math.floor(a),e=Math.min(n,Math.ceil(b));j<e;j++)if(env[j]>v)v=env[j];vals[x]=v;}
    else{const p=Math.max(0,Math.min(n-1,a-0.5)),i=Math.floor(p),t=p-i;vals[x]=env[i]*(1-t)+env[Math.min(n-1,i+1)]*t;}
  }
  ctx.fillStyle='#c7ed92';ctx.beginPath();ctx.moveTo(0,mid-vals[0]*amp);
  for(let x=1;x<=w;x++)ctx.lineTo(x,mid-vals[x]*amp);
  for(let x=w;x>=0;x--)ctx.lineTo(x,mid+vals[x]*amp);
  ctx.closePath();ctx.fill();
  const fs=Math.round(9*dpr);ctx.font=`${fs}px ui-monospace,Consolas,monospace`;ctx.textBaseline='middle';
  ctx.strokeStyle='rgba(150,180,155,0.18)';ctx.lineWidth=dpr;
  for(const db of [0,-6,-12,-20]){
    const v=Math.pow(10,db/20);
    for(const y of db===0?[mid-v*amp,mid+v*amp]:[mid-v*amp,mid+v*amp]){ctx.setLineDash([2*dpr,4*dpr]);ctx.beginPath();ctx.moveTo(0,y);ctx.lineTo(w,y);ctx.stroke();}
    ctx.setLineDash([]);if(ch<160)continue;ctx.fillStyle='rgba(10,15,12,.75)';const t=`${db}`;const tw=ctx.measureText(t).width;
    const y=mid-v*amp;ctx.fillRect(2*dpr,y-fs/2,tw+4*dpr,fs);ctx.fillStyle='#9eb5a2';ctx.fillText(t,4*dpr,y);
  }
  if(ch>=160){ctx.fillStyle='#9eb5a2';ctx.fillText('dB',4*dpr,mid);}
  const dur=canvas._dur||0;
  if(dur>0){
    const t0=f0*dur,t1=(f0+span)*dur,vis=t1-t0;
    const steps=[0.01,0.02,0.05,0.1,0.2,0.5,1,2,5,10,15,30,60,120];
    let st=steps.find(x=>vis/x<=Math.max(2,cw/90))||300;
    ctx.textBaseline='bottom';ctx.strokeStyle='rgba(158,181,162,.6)';
    for(let t=Math.ceil(t0/st)*st;t<=t1;t+=st){
      const x=(t-t0)/vis*w;ctx.beginPath();ctx.moveTo(x,h);ctx.lineTo(x,h-4*dpr);ctx.stroke();
      const mm=Math.floor(t/60),ss=t-mm*60;
      const lab=st<1?`${mm}:${ss.toFixed(st<0.1?2:1).padStart(st<0.1?5:4,'0')}`:`${mm}:${String(Math.round(ss)).padStart(2,'0')}`;
      ctx.fillStyle='#9eb5a2';ctx.fillText(lab,x+2*dpr,h-1*dpr);
    }
  }
}
let qualityFollow=(()=>{try{return localStorage.getItem('gs.qualityFollow')==='1'}catch{return false}})();
// while zoomed in, pages the view along so the playhead stays visible
function qualityFollowPlayhead(position){
  if(!qualityFollow||qualityZoom<=1)return;const d=qualityRefDuration();if(!(d>0))return;
  const f=position/d,span=1/qualityZoom;
  if(f<qualityPan||f>qualityPan+span*.92){qualityPan=f-span*.08;qualityApplyZoom()}
}
function qualityFollowButton(){
  const b=el('button','⇥ Follow','q-zoom-badge q-follow');b.type='button';b.title='Keep the playhead in view while zoomed in';
  b.classList.toggle('on',qualityFollow);
  b.onclick=()=>{qualityFollow=!qualityFollow;try{localStorage.setItem('gs.qualityFollow',qualityFollow?'1':'0')}catch{}
    for(const x of comparisonDialog?.querySelectorAll('.q-follow')||[])x.classList.toggle('on',qualityFollow);
    if(qualityFollow&&!qualityPlaying)qualityFollowPlayhead(qualityPosition)};
  return b;
}
function qualityApplyZoom(){
  if(!comparisonDialog)return;
  const maxPan=Math.max(0,1-1/qualityZoom);
  qualityPan=Math.max(0,Math.min(maxPan,qualityPan));
  const widthPct=(qualityZoom*100).toFixed(2)+'%';
  const shiftPct=(-qualityPan*100).toFixed(4)+'%';
  for(const inner of comparisonDialog.querySelectorAll('.plot-inner')){
    inner.style.width=widthPct;
    inner.style.transform=`translateX(${shiftPct})`;
  }
  for(const c of comparisonDialog.querySelectorAll('canvas.quality-wave')){
    c.style.position='relative';c.style.left=(qualityPan*100).toFixed(4)+'%';c.style.width=(100/qualityZoom).toFixed(4)+'%';
    qualityDrawWave(c);
  }
  const badge=$('qualityZoomBadge');
  if(badge){
    badge.hidden=qualityZoom<=1.01;
    badge.textContent=`${qualityZoom.toFixed(1)}× · Reset`;
  }
}

let qualityFullPlot=null;
function qualityPlaceFull(){qualityPlaceFullCore();if(comparisonDialog)for(const c of comparisonDialog.querySelectorAll('canvas.quality-wave'))qualityDrawWave(c)}
function qualityPlaceFullCore(){
  if(!comparisonDialog)return;
  for(const c of comparisonDialog.querySelectorAll('.plot-card.is-full')){c.classList.remove('is-full');c.style.cssText=''}
  if(!qualityFullPlot)return;
  const kinds=qualityFullPlot.kind?[qualityFullPlot.kind]:['wave','spec'];
  const cards=kinds.map(k=>comparisonDialog.querySelector(`.plot-card[data-visual-lane="${qualityFullPlot.lane}"][data-visual-kind="${k}"]`));
  const body=comparisonDialog.querySelector('.q-body'),pane=comparisonDialog.querySelector('.q-right');
  if(cards.some(c=>!c)||!body){qualityFullPlot=null;return}
  const b=body.getBoundingClientRect(),p=pane?pane.getBoundingClientRect():b;
  const top=Math.max(b.top,p.top),bottom=Math.min(Math.max(b.bottom,p.bottom),window.innerHeight);
  const gap=cards.length>1?6:0,w=(b.width-gap)/cards.length;
  cards.forEach((card,n)=>{card.classList.add('is-full');
    Object.assign(card.style,{top:top+'px',left:(b.left+n*(w+gap))+'px',width:w+'px',height:Math.max(120,bottom-top)+'px'})});
}
// full-screen levels: none → both panes (when the two-pane toggle is on) → one pane; Esc and double-click go one level down
function qualityToggleFull(card){
  const lane=Number(card.dataset.visualLane),kind=card.dataset.visualKind;
  if(!qualityFullPlot)qualityFullPlot=qualityBothPanes?{lane,kind:null}:{lane,kind};
  else if(!qualityFullPlot.kind)qualityFullPlot={lane,kind,fromBoth:true};
  else qualityFullDown();
  qualityPlaceFull();
}
function qualityFullDown(){qualityFullPlot=qualityFullPlot?.kind&&qualityFullPlot.fromBoth?{lane:qualityFullPlot.lane,kind:null}:null}
let qualityBothPanes=(()=>{try{return localStorage.getItem('gs.qualityBothPanes')==='1'}catch{return false}})();
function qualityPanesButton(){
  const b=el('button','◫','q-zoom-badge q-panes');b.type='button';b.title='Double-click opens waveform and spectrogram full screen together';
  b.classList.toggle('on',qualityBothPanes);
  b.onclick=()=>{qualityBothPanes=!qualityBothPanes;try{localStorage.setItem('gs.qualityBothPanes',qualityBothPanes?'1':'0')}catch{}b.classList.toggle('on',qualityBothPanes)};
  return b;
}
window.addEventListener('resize',()=>qualityPlaceFull());
document.addEventListener('keydown',e=>{if(e.key==='Escape'&&qualityFullPlot&&comparisonDialog?.open){e.preventDefault();e.stopImmediatePropagation();qualityFullDown();qualityPlaceFull()}},true);
document.addEventListener('close',e=>{if(e.target===comparisonDialog){qualityFullPlot=null}},true);
function qualityHandlePlotWheel(e){
  if(!e.shiftKey&&Math.abs(e.deltaY)>=Math.abs(e.deltaX)){
    e.preventDefault();e.stopPropagation();
    const rect=e.currentTarget.getBoundingClientRect();
    const u=Math.max(0,Math.min(1,(e.clientX-rect.left)/rect.width));
    const anchor=qualityPan+u/qualityZoom;
    const factor=e.deltaY<0?1.25:0.8;
    qualityZoom=Math.max(1,Math.min(20,qualityZoom*factor));
    if(qualityZoom<1.05){qualityZoom=1;qualityPan=0}
    else qualityPan=anchor-u/qualityZoom;
    qualityApplyZoom();
    return;
  }
  if(qualityZoom>1&&(e.shiftKey||Math.abs(e.deltaX)>Math.abs(e.deltaY))){
    e.preventDefault();
    const delta=(e.shiftKey?e.deltaY:e.deltaX)/800/qualityZoom;
    qualityPan+=delta;
    qualityApplyZoom();
  }
}

function qualityBuildVisuals(){
  const waveCol=$('qualityWaveCol'),specCol=$('qualitySpecCol');
  if(!waveCol||!specCol||!comparisonJob)return;
  waveCol.replaceChildren();specCol.replaceChildren();
  const active=qualityActiveIndices();

  for(const i of active){
    const lane=comparisonJob.lanes[i],m=lane.metrics;
    const letter=String.fromCharCode(65+i);
    const isWinner=comparisonJob.winner===i;
    const shortName=lane.original?'Original':qualityCleanName(lane.path);
    const tagPrefix=isWinner?`${qWinMark()} ${letter}`:letter;

    const bindPlotPointer=(targetEl,isSpec,innerEl)=>{
      if(!m)return;
      const refPosFromEvent=event=>{
        const rect=innerEl.getBoundingClientRect();
        let fraction=(event.clientX-rect.left)/rect.width;
        if(isSpec)fraction=(fraction-.085)/.87;
        fraction=Math.max(0,Math.min(1,fraction));
        const map=lane.alignment,trusted=map&&map.confidence>=.65&&map.residualMs<15;
        const rate=trusted?map.rate:1,offset=(trusted?map.offsetSeconds:0)+lane.offsetMs/1000;
        return Math.max(0,Math.min(qualityRefDuration(),(fraction*m.duration-offset)/rate));
      };
      let down=false,dragging=false,startX=0,startPos=0,clickTimer=0,lastUp=0;
      targetEl.addEventListener('pointerdown',event=>{
        if(event.button!==0)return;
        event.preventDefault();
        down=true;dragging=false;startX=event.clientX;startPos=refPosFromEvent(event);
        try{targetEl.setPointerCapture(event.pointerId)}catch{}
      });
      targetEl.addEventListener('pointermove',event=>{
        if(!down)return;
        if(!dragging&&Math.abs(event.clientX-startX)<5)return;
        dragging=true;
        const curPos=refPosFromEvent(event);
        qualityLoopStart=Math.min(startPos,curPos);
        qualityLoopEnd=Math.max(startPos,curPos);
        qualityLoopEnabled=true;
        updateGraphPlayheads(qualityPlaying&&qualityAudio?Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart):qualityPosition);
      });
      const finish=event=>{
        if(!down)return;
        down=false;
        try{if(targetEl.hasPointerCapture(event.pointerId))targetEl.releasePointerCapture(event.pointerId)}catch{}
        if(dragging){
          dragging=false;
          const endPos=refPosFromEvent(event);
          const a=Math.min(startPos,endPos),b=Math.max(startPos,endPos);
          if(b-a>=0.15){
            qualityLoopStart=a;qualityLoopEnd=b;qualityLoopEnabled=true;
            const was=qualityPlaying;
            qualitySelectLane(i,false);
            qualityStop();qualityPosition=a;
            updateGraphPlayheads(qualityPosition);
            if(was)qualityToggle();
            return;
          }
          qualityLoopStart=null;qualityLoopEnd=null;qualityLoopEnabled=false;
        }
        clearTimeout(clickTimer);
        const now=performance.now();
        if(now-lastUp<350){lastUp=0;return}
        lastUp=now;
        const pos=startPos;
        clickTimer=setTimeout(()=>{
          const was=qualityPlaying;
          qualitySelectLane(i,false);
          qualityStop();qualityPosition=pos;
          updateGraphPlayheads(qualityPosition);
          if(was)qualityToggle();
        },300);
      };
      targetEl.addEventListener('pointerup',finish);
      targetEl.addEventListener('pointercancel',()=>{down=false;dragging=false});
      targetEl.addEventListener('contextmenu',event=>{event.preventDefault();qualityMarkLoopAt(refPosFromEvent(event))});
    };

    // Left column: Waveform
    const waveCard=el('div',null,'plot-card'+(i===qualitySelected?' active':'')+(isWinner?' winner':''));
    waveCard.dataset.visualLane=i;waveCard.dataset.visualKind='wave';
    waveCard.append(el('span',tagPrefix,'plot-tag'));
    const waveInner=el('div',null,'plot-inner');
    if(m){
      const canvas=el('canvas');canvas.width=1800;canvas.height=80;canvas.className='quality-wave';
      canvas._env=m.envelope;canvas._dur=m.duration;
      bindPlotPointer(canvas,false,waveInner);
      waveInner.append(canvas);
    }else waveInner.append(el('p',lane.error||'Analysis unavailable','small plot-empty'));
    const wLoop=el('span','','plot-loop-band');wLoop.hidden=true;
    const wHead=el('span','','plot-playhead');
    waveInner.append(wLoop,wHead);
    waveCard.append(waveInner);
    waveCard.addEventListener('wheel',qualityHandlePlotWheel,{passive:false});waveCard.addEventListener('dblclick',e=>{e.preventDefault();qualityToggleFull(waveCard)});
    waveCard.onmouseenter=()=>{if(m&&$('qualityHoverSwitch')?.checked&&qualityPlaying&&!qualityLoading&&qualitySelected!==i)qualitySelectLane(i,false)};
    waveCol.append(waveCard);

    // Right column: Spectrogram
    const specCard=el('div',null,'plot-card'+(i===qualitySelected?' active':'')+(isWinner?' winner':''));
    specCard.dataset.visualLane=i;specCard.dataset.visualKind='spec';
    specCard.append(el('span',tagPrefix,'plot-tag'));
    const specInner=el('div',null,'plot-inner');
    if(m){
      const img=el('img');img.alt='Full-track per-channel spectrogram, 0–24 kHz, 0 to -100 dBFS';img.className='quality-spectrum';img.draggable=false;
      if(qualitySpectrumUrls[i]){
        img.src=qualitySpectrumUrls[i];
      }else{
        const jobId=comparisonJob.id;
        if(!qualityAbort)qualityAbort=new AbortController();
        authorizedFetch(`/api/comparisons/${jobId}/${i}/spectrum.png`,{headers:{'X-Groove-Token':token},signal:qualityAbort.signal})
          .then(r=>r.blob()).then(b=>{
            if(!comparisonJob||comparisonJob.id!==jobId)return;
            const url=URL.createObjectURL(b);qualityUrls.push(url);qualitySpectrumUrls[i]=url;img.src=url;
          }).catch(()=>{});
      }
      bindPlotPointer(img,true,specInner);
      specInner.append(img);
    }else specInner.append(el('p',lane.error||'Spectrum unavailable','small plot-empty'));
    const sLoop=el('span','','plot-loop-band');sLoop.hidden=true;
    const sHead=el('span','','plot-playhead');
    specInner.append(sLoop,sHead);
    if(m){
      const sp=qualityFakeLossless(qualityShortSpectrum(m.spectrumVerdict,m.spectral,m.sampleRate),lane.path);
      const k=/~(\d+(?:\.\d+)?)\s*kHz/.exec(sp?.text||'');
      if(k){const f=Number(k[1]);for(const half of [0,50]){const ln=el('span','','spec-cutoff');ln.style.top=(half+(1-f/Math.min(24,(m.sampleRate||48000)/2000))*50).toFixed(3)+'%';ln.dataset.khz=`~${k[1]} kHz`;specInner.append(ln)}}
    }
    specCard.append(specInner);
    const maxKhz=Math.min(24,(m?.sampleRate||48000)/2000);
    const axis=el('div',null,'spec-axis');
    const nyq=Math.min(24,(m?.sampleRate||48000)/2000);axis.classList.add('abs');for(const half of [0,50])for(const k of [16,8]){const t=el("span",`${k}k`);t.style.top=(half+(1-k/nyq)*50)+'%';axis.append(t)}
    const freqBadge=el('span','','spec-freq-badge');freqBadge.hidden=true;
    specCard.append(axis,freqBadge);
    specCard.addEventListener('mousemove',e=>{
      if(!m)return;
      const r=specInner.getBoundingClientRect();
      const yFrac=Math.max(0,Math.min(1,(e.clientY-r.top)/r.height));
      const chFrac=yFrac<0.5?(1-yFrac/0.5):(1-(yFrac-0.5)/0.5);
      const khz=(chFrac*24).toFixed(1);
      let xFrac=(e.clientX-r.left)/r.width;
      xFrac=Math.max(0,Math.min(1,(xFrac-.085)/.87));
      freqBadge.textContent=`${khz} kHz · ${qualityFmtShort(xFrac*m.duration)}`;
      freqBadge.hidden=false;
    });
    specCard.addEventListener('mouseleave',()=>{freqBadge.hidden=true});
    specCard.addEventListener('wheel',qualityHandlePlotWheel,{passive:false});specCard.addEventListener('dblclick',e=>{e.preventDefault();qualityToggleFull(specCard)});
    specCard.onmouseenter=()=>{if(m&&$('qualityHoverSwitch')?.checked&&qualityPlaying&&!qualityLoading&&qualitySelected!==i)qualitySelectLane(i,false)};
    specCol.append(specCard);
  }
  qualityApplyZoom();qualityPlaceFull();
}

// Loudness-matched quiet-passage level: higher means more noise under the music.
function qualityNoiseFloor(lane){const m=lane?.metrics;if(!m||m.lufs==null)return null;const n=(m.notes||[]).find(x=>/quietest/i.test(x));const k=n&&/(-?\d+[.,]\d+)\s*dBFS/i.exec(n);return k?Number(k[1].replace(',','.'))-m.lufs:null}
function qualityFakeLossless(sp,path){const k=/~(\d+(?:\.\d+)?)\s*kHz/.exec(sp?.text||'');if(k&&Number(k[1])<19&&/\.(flac|wav|aiff?|alac|ape|wv|m4a)$/i.test(path||'')&&!/\.m4a$/i.test(path||''))return{text:`~${k[1]} kHz`,cls:'warn',tip:`Lossless file with a ~${k[1]} kHz cutoff: probably converted from a lossy MP3/AAC source.
`+(sp.tip||'')};return sp}
function qualityShortSpectrum(verdict,spectral,sampleRate){
  const bands=spectral?.bandDensityDb;
  const bandTip=Array.isArray(bands)&&bands.length>14
    ?'High-band dB: '+[14,16,18,20,21].filter(k=>k<bands.length).map(k=>`${k}k=${bands[k]} dB`).join(' · ')
    :'';
  const baseTip=[verdict||'',bandTip].filter(Boolean).join('\n');
  if(verdict&&/cutoff|lowpass|roll-?off|lossy|bandwidth limitation/i.test(verdict)&&!/no persistent/i.test(verdict)){
    const hz=/(\d{4,5})\s*Hz/i.exec(verdict);
    const khz=/(\d+(?:\.\d+)?)\s*kHz/i.exec(verdict);
    const label=khz?`Cutoff ~${khz[1]} kHz`:hz?`Cutoff ~${(Number(hz[1])/1000).toFixed(1).replace(/\.0$/,'')} kHz`:'Cutoff warning';
    return{text:label,cls:'warn',tip:baseTip};
  }
  if(Array.isArray(bands)&&bands.length>14){
    for(let k=14;k<Math.min(22,bands.length);k++){
      const drop=bands[k-1]-bands[k];
      if(bands[k-1]>-45&&drop>=14)return{text:`Cutoff ~${k} kHz`,cls:k<=19?'warn':'muted',tip:baseTip};
    }
    let bk=0,bd=0;for(let k=14;k<Math.min(22,bands.length);k++){const d=bands[k-1]-bands[k];if(bands[k-1]>-75&&d>bd){bd=d;bk=k}}
    const ch=spectral?.cutoffHz;const near=ch&&Math.abs(ch/1000-bk)<=1.5?(ch/1000).toFixed(1).replace(/\.0$/,''):bk;
    if(bd>=10)return{text:`~${near} kHz`,cls:bk<=19?'warn':'muted',tip:baseTip};
    let top=0;
    for(let k=bands.length-1;k>=1;k--)if(bands[k]>-85){top=k;break} // content edge, not loudness: dark masters roll off gently but still reach ~19 kHz
    if(top>0){
      const nyq=Math.round((sampleRate||44100)/2000);
      if(top>=Math.min(20,nyq-1))return{text:`${top}+ kHz`,cls:'good',tip:baseTip};
      return{text:`~${top+1} kHz`,cls:top<=16?'warn':'muted',tip:baseTip};
    }
  }
  if(!verdict)return{text:'—',cls:'muted',tip:''};
  if(/extend|full[- ]?band|above/i.test(verdict))return{text:'Full band',cls:'good',tip:baseTip};
  if(/inconclusive/i.test(verdict))return{text:'Inconclusive',cls:'muted',tip:baseTip};
  return{text:verdict.length>22?verdict.slice(0,20)+'…':verdict,cls:'muted',tip:baseTip};
}

function qualityShortHum(obs){
  if(!obs)return{text:'—',cls:'muted'};
  if(/no strong|none|clean/i.test(obs))return{text:'Clean',cls:'good'};
  const hz=/(50|60)\s*Hz/i.exec(obs);
  return{text:hz?`${hz[1]} Hz tone`:'Hum warning',cls:'warn'};
}

function qualityBuildDetails(){
  const host=qualityDetailsHostEl;if(!host||!comparisonJob)return;if(qualityDetailsOpen==null){host.replaceChildren();return}
  host.replaceChildren();
  const active=qualityActiveIndices();
  const panel=el('div',null,'q-details-panel');

  const bar=el('div',null,'q-details-head');
  bar.append(el('h3','Candidate details'));
  bar.append(el('span','Hover badges for detail · Click issue count to loop','q-details-sub'));
  const tabs=el('div',null,'q-tab-group');
  const tMat=el('button','Compare matrix','q-tab-btn'+(qualityDetailsTab==='matrix'?' active':''));tMat.type='button';
  tMat.onclick=()=>{qualityDetailsTab='matrix';qualityBuildDetails()};
  const tAct=el('button','Notes & actions','q-tab-btn'+(qualityDetailsTab==='notes'?' active':''));tAct.type='button';
  tAct.onclick=()=>{qualityDetailsTab='notes';qualityOpenEventKey=null;qualityBuildDetails()};
  tabs.append(tMat,tAct);
  const maximize=button(host.classList.contains('is-maximized')?'Restore':'Maximize',()=>{host.classList.toggle('is-maximized');qualityBuildDetails()});maximize.title='Maximize candidate details';bar.append(tabs,maximize);
  panel.append(bar);

  const wrap=el('div',null,'q-matrix-wrap');
  const tbl=el('table',null,'q-matrix');
  const thead=el('thead'),hr=el('tr');
  const firstH=el('th','Metric','metric-name');hr.append(firstH);
  for(const i of active){
    const lane=comparisonJob.lanes[i];
    const letter=String.fromCharCode(65+i);
    const isWin=comparisonJob.winner===i;
    const ext=(lane.path.split('.').pop()||'').toUpperCase();
    const th=el('th',null,'col-copy'+(i===qualitySelected?' is-active':'')+(isWin?' is-winner':''));
    th.dataset.matrixLane=i;th.title=lane.path;
    th.append(document.createTextNode(`${isWin?qWinMark()+' ':''}${letter}${lane.original?' · Orig':''} `),el('span',ext?`· ${ext}`:'','col-ext'));
    th.onclick=()=>{if(lane.metrics)qualitySelectLane(i)};
    th.ondblclick=e=>{e.preventDefault();if(lane.metrics)qualitySetWinner(i)};
    hr.append(th);
  }
  thead.append(hr);tbl.append(thead);

  const tbody=el('tbody');
  const addRow=(label,tip,renderCell)=>{
    const tr=el('tr');
    const lbl=el('td',label,'metric-name');if(tip)lbl.title=tip;
    tr.append(lbl);
    for(const i of active){
      const lane=comparisonJob.lanes[i];
      const td=el('td');td.dataset.matrixLane=i;
      if(i===qualitySelected)td.classList.add('is-active');
      if(comparisonJob.winner===i)td.classList.add('is-winner');
      renderCell(td,lane,i);
      tr.append(td);
    }
    tbody.append(tr);
  };

  const refLufs=comparisonJob.lanes[0]?.metrics?.lufs;
  if(qualityDetailsTab==='matrix'){
    addRow('Format & size','Sample rate, channels, file size',(td,lane)=>{
      const m=lane.metrics;
      td.textContent=m?`${(m.sampleRate/1000).toFixed(1).replace(/\.0$/,'')} kHz · ${m.channels}ch · ${(m.bytes/1048576).toFixed(1)} MB`:(lane.error||'Failed');
    });
    addRow('Fingerprint','Whole-track Chromaprint bit similarity vs original',(td,lane)=>{
      if(lane.original){td.append(el('span','Reference','q-tag muted'));return}
      const fp=lane.fingerprint;
      if(!fp){td.append(el('span','—','q-tag muted'));return}
      const pct=(fp.fingerprintBitSimilarity*100).toFixed(1);
      const cls=fp.fingerprintBitSimilarity>=0.85?'good':fp.fingerprintBitSimilarity>=0.65?'warn':'bad';
      const tag=el('span',`${pct}% (${fp.comparedFrames} fr)`,'q-tag '+cls);
      tag.title=`${pct}% full-track Chromaprint bit similarity across ${fp.comparedFrames} frames`;
      td.append(tag);
    });
    addRow('Shared LUFS / Δ','Shared-music gated loudness and difference vs original',(td,lane,i)=>{
      const m=lane.metrics;if(!m){td.textContent='—';return}
      const lufs=lane.matchedLufs!=null?lane.matchedLufs.toFixed(2):m.lufs!=null?m.lufs.toFixed(2):'—';
      const delta=i>0&&m.lufs!=null&&refLufs!=null?` (${m.lufs-refLufs>=0?'+':''}${(m.lufs-refLufs).toFixed(1)} LU)`:(lane.original?' (Ref)':'');
      td.textContent=`${lufs} LUFS${delta}`;
      if(lane.matchedLufs!=null)td.title=`Shared music ${lane.sharedStart.toFixed(1)}–${(lane.sharedStart+lane.sharedDuration).toFixed(1)} s`;
    });
    addRow('Channel RMS','Per-channel RMS in dBFS',(td,lane)=>{
      const m=lane.metrics;td.textContent=m?.channelRmsDb?.length?m.channelRmsDb.map(v=>Number(v).toFixed(1)).join(' / ')+' dB':'—';
    });
    addRow('DC · Stereo','Max channel DC offset and stereo correlation',(td,lane)=>{
      const m=lane.metrics;if(!m){td.textContent='—';return}
      const maxDc=m.channelDc?.length?Math.max(...m.channelDc.map(Math.abs)):0;
      td.textContent=`${maxDc.toFixed(5)} · ${m.stereoCorrelation.toFixed(3)}`;
      if(m.channelDc?.length)td.title='Channel DC: '+m.channelDc.map(x=>x.toFixed(6)).join(' / ');
    });
    addRow('Spectrum','High-frequency cutoff heuristic (hover for full note)',(td,lane)=>{
      const m=lane.metrics;if(!m){td.textContent='—';return}
      const s=qualityFakeLossless(qualityShortSpectrum(m.spectrumVerdict,m.spectral,m.sampleRate),lane.path);
      const tag=el('span',s.text,'q-tag '+s.cls);
      tag.title=s.tip;
      td.append(tag);
    });
    addRow('50/60 Hz hum','Narrow-band hum observation across sampled windows',(td,lane)=>{
      const m=lane.metrics;if(!m?.spectral){td.textContent='—';return}
      const h=qualityShortHum(m.spectral.humObservation);
      const tag=el('span',h.text,'q-tag '+h.cls);
      tag.title=`${m.spectral.humObservation} (${m.spectral.sampledWindows} windows)`;
      td.append(tag);
    });
    addRow('Quiet 10% env','Quietest 10% envelope threshold (not measured SNR)',(td,lane)=>{
      const m=lane.metrics;if(!m){td.textContent='—';return}
      const note=(m.notes||[]).find(n=>/quietest/i.test(n));
      const match=note&&/(-?\d+[.,]\d+\s*dBFS)/i.exec(note);
      td.textContent=match?match[1]:'—';
      if(note)td.title=note;
      const floors=(comparisonJob?.lanes||[]).map(qualityNoiseFloor).filter(v=>v!=null),mine=qualityNoiseFloor(lane);
      if(mine!=null&&floors.length>1){const d=mine-Math.min(...floors);if(d>=3){const t=el('span',`Noisier +${d.toFixed(1)} dB`,'q-tag '+(d>=6?'bad':'warn'));t.style.marginLeft='6px';t.title=`Quiet passages sit ${d.toFixed(1)} dB higher (loudness-matched) than the cleanest copy: audible hiss/noise floor likely.`;td.append(t)}}
    });
    addRow('Issues / regions','Grouped counts — click a chip to inspect timestamps and loop',(td,lane,i)=>{
      const m=lane.metrics;if(!m){td.textContent='—';return}
      const byKind=new Map();
      for(const ev of m.events||[]){
        if(!byKind.has(ev.kind))byKind.set(ev.kind,[]);
        byKind.get(ev.kind).push(ev);
      }
      if(!byKind.size){td.append(el('span','None','q-tag good'));return}
      const chips=el('div',null,'q-ev-chips');
      for(const [kind,list] of byKind){
        const key=`${i}:${kind}`;
        const warn=/clip|gap|drop|abrupt/i.test(kind);
        const chip=el('button',`${kind} ×${list.length}`,'q-ev-chip'+(warn?' warn':'')+(qualityOpenEventKey===key?' selected':''));
        chip.type='button';
        chip.onclick=()=>{qualityOpenEventKey=qualityOpenEventKey===key?null:key;qualityBuildDetails()};
        chips.append(chip);
      }
      td.append(chips);
    });
  }else{
    addRow('Timing nudge','Manual playback offset adjustment in milliseconds',(td,lane,i)=>{
      if(!lane.metrics){td.textContent='—';return}
      const rowBox=el('div',null,'q-nudge-row');
      const offset=el('input');offset.type='number';offset.step=1;offset.value=lane.offsetMs;offset.className='q-nudge-in';
      offset.setAttribute('aria-label','Timing nudge ms');
      offset.onchange=()=>{lane.offsetMs=Number(offset.value)||0};
      rowBox.append(offset,document.createTextNode(' ms'));
      td.append(rowBox);
    });
    addRow('Listening note','Saved per-lane note and nudge',(td,lane,i)=>{
      if(!lane.metrics){td.textContent='—';return}
      const rowBox=el('div',null,'q-nudge-row');
      const note=el('input');note.className='q-note-in';note.placeholder='Note…';note.value=lane.note||'';
      const saveBtn=el('button','Save','q-mini-btn');saveBtn.type='button';
      saveBtn.onclick=async()=>{
        qualityStop();lane.note=note.value;
        const msg=$('qualityMessage');
        try{await qualityRequest(`/api/comparisons/${comparisonJob.id}/notes`,{lane:i,offsetMs:lane.offsetMs,note:lane.note});if(msg)msg.textContent=`Saved timing & note for ${String.fromCharCode(65+i)}`}catch(e){if(msg)msg.textContent=e.message}
      };
      rowBox.append(note,saveBtn);
      td.append(rowBox);
    });
    if(comparisonJob.lanes.some(l=>l.original))addRow('Replace original','Verified backup + optional tag/artwork preservation',(td,lane,i)=>{
      if(!lane.metrics){td.textContent='—';return}
      if(lane.original||!comparisonJob.lanes[0]?.original){td.append(el('span',lane.original?'Original file':'No linked original','q-tag muted'));return}
      const rowBox=el('div',null,'q-nudge-row');
      const keep=el('input');keep.type='checkbox';keep.checked=true;keep.title='Keep original descriptive tags and artwork';
      const keepLbl=el('label',null,'q-keep-lbl');keepLbl.append(keep,document.createTextNode('Tags'));
      const rep=el('button',`Use ${String.fromCharCode(65+i)} — replace`,'q-mini-btn'+(comparisonJob.winner===i?' primary':''));rep.type='button';
      rep.onclick=async()=>{
        qualityStop();
        if(!confirm(`Replace the linked original with ${String.fromCharCode(65+i)} (${lane.path.split(/[\\/]/).pop()})? A verified backup will be kept for Undo.`))return;
        const msg=$('qualityMessage');
        try{
          const result=await qualityRequest(`/api/comparisons/${comparisonJob.id}/replace`,{candidate:i,preserveMetadata:keep.checked});
          comparisonJob.winner=i;comparisonJob.outcome='Replaced with '+lane.path.split(/[\\/]/).pop()+'; verified backup available.';
          qualityUpdateWinnerUi();await syncQualityWinnerToSession(comparisonJob.id,i,true);qualityRebuildInteractive();
          if(msg)msg.textContent='Replacement '+result.state+'; backup: '+result.backup;
        }catch(e){if(msg)msg.textContent=e.message}
      };
      rowBox.append(keepLbl,rep);
      td.append(rowBox);
    });
  }

  tbl.append(tbody);wrap.append(tbl);panel.append(wrap);

  // Filtered Events Drawer
  if(qualityDetailsTab==='matrix'&&qualityOpenEventKey){
    const [idxStr,kind]=qualityOpenEventKey.split(':');
    const laneIdx=Number(idxStr),lane=comparisonJob.lanes[laneIdx],m=lane?.metrics;
    const rawList=(m?.events||[]).filter(e=>e.kind===kind);
    const seen=new Set(),list=[];
    for(const ev of rawList){
      const bucket=`${ev.channel}:${Math.round(ev.start*2)}`;
      if(kind==='clipping'&&seen.has(bucket))continue;
      seen.add(bucket);
      list.push(ev);
    }
    if(list.length){
      const drawer=el('div',null,'q-events-drawer');
      const dh=el('div',null,'q-drawer-head');
      dh.append(el('span',`${String.fromCharCode(65+laneIdx)} — ${kind} (${list.length}) · click a timestamp to loop`));
      const closeD=el('button','Close','q-mini-btn');closeD.type='button';
      closeD.onclick=()=>{qualityOpenEventKey=null;qualityBuildDetails()};
      dh.append(closeD);
      const evList=el('div',null,'q-event-list');
      for(const event of list.slice(0,200)){
        const btn=el('button',`${event.start.toFixed(1)} s · ch${event.channel+1}`,'q-event-jump');btn.type='button';
        btn.title=event.detail;
        btn.onclick=()=>{
          qualityStop();
          const map=lane.alignment;
          const start=Math.max(0,(event.start-(map?.offsetSeconds||0)-lane.offsetMs/1000)/(map?.rate||1)-2);
          qualityLoopStart=start;
          qualityLoopEnd=Math.min(qualityRefDuration(),start+Math.max(5,event.end-event.start+4));
          qualityLoopEnabled=true;qualityPosition=start;
          qualitySelectLane(laneIdx);
          const msg=$('qualityMessage');if(msg)msg.textContent=event.detail;
          updateGraphPlayheads(qualityPosition);
          qualityToggle();
        };
        evList.append(btn);
      }
      if(list.length>200)evList.append(el('span',`+${list.length-200} more`,'small'));
      drawer.append(dh,evList);
      panel.append(drawer);
    }
  }

  // Footer: Undo + Comparison log + shared disclaimer
  const foot=el('div',null,'q-details-foot');
  const undoBtn=el('button','Undo replacement','q-mini-btn');undoBtn.type='button';
  undoBtn.onclick=async()=>{
    qualityStop();
    const msg=$('qualityMessage');
    try{await qualityRequest(`/api/comparisons/${comparisonJob.id}/undo`,{});await syncQualityWinnerToSession(comparisonJob.id,undefined,false);if(msg)msg.textContent='Original restored.'}catch(e){if(msg)msg.textContent=e.message}
  };
  const reanalyzeBtn=el('button','↻ Re-analyze','q-mini-btn');reanalyzeBtn.type='button';
  reanalyzeBtn.title='Re-run analysis on this comparison (preserves notes & winner)';
  reanalyzeBtn.onclick=async()=>{
    qualityStop();
    reanalyzeBtn.disabled=true;reanalyzeBtn.textContent='Re-analyzing…';
    const msg=$('qualityMessage');if(msg)msg.textContent='Starting re-analysis…';
    try{await qualityRequest(`/api/comparisons/${comparisonJob.id}/resume`,{});await qualityPoll(comparisonJob.id)}
    catch(e){reanalyzeBtn.disabled=false;reanalyzeBtn.textContent='↻ Re-analyze';if(msg)msg.textContent='Re-analyze failed: '+e.message}
  };
  const logDetails=el('details',null,'q-log-inline');
  logDetails.append(el('summary',`Comparison log (${comparisonJob.log.length})`),el('pre',comparisonJob.log.join('\n')));
  foot.append(reanalyzeBtn,undoBtn,logDetails);
  panel.append(foot);

  host.append(panel);
}

function qualityRebuildInteractive(){
  qualityBuildRadial();
  qualityBuildStandby();
  qualityBuildTable();
  qualityBuildVisuals();
  if(qualityZoom>1)qualityApplyZoom();
  qualityBuildDetails();
  updateGraphPlayheads(qualityPlaying&&qualityAudio?Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart):qualityPosition);
}

async function renderQuality(job){
  qualityGeneration++;qualityStop();qualityBuffers=[];qualityLoadedLanes=[];qualityWindows=[];qualityLoad=[];qualityWinFetch.clear();
  qualityPosition=0;qualitySelected=Math.max(0,job.lanes.findIndex(l=>l.metrics));
  qualityStandby.clear();try{for(const i of JSON.parse(localStorage.getItem('groove-standby-'+job.id)||'[]'))if(Number.isInteger(i)&&i<job.lanes.length)qualityStandby.add(i)}catch{}if(qualityStandby.size>=job.lanes.length)qualityStandby.clear();if(qualityStandby.has(qualitySelected))qualitySelected=job.lanes.findIndex((l,i)=>l.metrics&&!qualityStandby.has(i));if(qualitySelected<0)qualitySelected=0;qualityLoopStart=null;qualityLoopEnd=null;qualityLoopEnabled=false;
  qualityDetailsTab='matrix';qualityOpenEventKey=null;qualityFullPlot=null;if(qualityDetailsOpen!=null&&comparisonJob?.id!==job.id)qualityDetailsOpen=null;qualityZoom=1;qualityPan=0;
  for(const url of qualityUrls)URL.revokeObjectURL(url);
  qualityUrls=[];qualitySpectrumUrls=[];
  comparisonJob=job;

  const triggerReanalyze=async btn=>{
    qualityStop();
    const prev=btn.textContent;
    btn.disabled=true;btn.textContent='Re-analyzing…';
    const msg=$('qualityMessage');if(msg)msg.textContent='Starting re-analysis…';
    try{await qualityRequest(`/api/comparisons/${job.id}/resume`,{});await qualityPoll(job.id)}
    catch(e){btn.disabled=false;btn.textContent=prev;if(msg)msg.textContent='Re-analyze failed: '+e.message}
  };
  const extra=[];
  if(['cancelled','failed','partial'].includes(job.state)){
    const resumeBtn=button('Resume analysis',()=>triggerReanalyze(resumeBtn));
    resumeBtn.className='q-btn primary';extra.push(resumeBtn);
  }else if(job.lanes.some(l=>l.metrics&&(l.metrics.version||0)<5)){
    const reBtn=button('↻ Re-analyze',()=>triggerReanalyze(reBtn));
    reBtn.className='q-btn';reBtn.title='Re-run analysis with updated quality-v5 detectors (preserves notes & winner)';
    extra.push(reBtn);
  }
  const trackLabel=job.lanes[0]?.path?.split(/[\\/]/).pop()||'';
  qualityShell(trackLabel,job.outcome,extra);

  // Compact Deck: Left Radial Switcher + Standby | Right Playbar + Compact Table
  const deck=el('div',null,'q-deck');
  const radialWrap=el('div',null,'radial-wrap');
  const radialStage=el('div',null,'radial-stage');
  const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
  svg.addEventListener('wheel',event=>{if(!event.deltaY||qualityLoading)return;event.preventDefault();event.stopPropagation();const was=qualityPlaying;qualityStop();qualityPosition=Math.max(0,Math.min(qualityRefDuration(),qualityPosition-Math.sign(event.deltaY)*(event.shiftKey?.5:5)));updateGraphPlayheads(qualityPosition);if(was)qualityToggle();},{passive:false});svg.setAttribute('aria-label','Candidate switcher; mouse wheel seeks 5 seconds, Shift seeks half a second');
  svg.id='qualityRadialSvg';svg.setAttribute('class','radial-svg');svg.setAttribute('viewBox','-64 -64 128 128');
  svg.setAttribute('aria-label','Circular candidate switcher');

  const makeRadialIcon=(id,posClass,checked,title,svgPaths,onchange)=>{
    const lbl=el('label',null,`radial-icon-toggle ${posClass}`);lbl.title=title;lbl.setAttribute('aria-label',title);
    const inp=el('input');inp.type='checkbox';inp.checked=checked;inp.id=id;if(onchange)inp.onchange=onchange;
    const icon=document.createElementNS('http://www.w3.org/2000/svg','svg');
    icon.setAttribute('viewBox','0 0 16 16');icon.setAttribute('aria-hidden','true');
    icon.innerHTML=svgPaths;
    lbl.addEventListener('pointerdown',e=>{
      if(e.button!==0)return;
      e.preventDefault();
      inp.checked=!inp.checked;
      if(onchange)onchange();
    });
    lbl.addEventListener('click',e=>e.preventDefault());
    lbl.append(inp,icon);
    return lbl;
  };
  const matchedIcon=makeRadialIcon(
    'qualityMatched','pos-tl',true,'Match loudness (LUFS)',
    '<path d="M2.5 11.5V6.5M6 11.5V3.5M9.5 11.5V7.5M13 11.5V5M1.5 13.5h13" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"/>',
    qualityMix
  );
  const hoverIcon=makeRadialIcon(
    'qualityHoverSwitch','pos-tr',true,'Hover to switch candidate',
    '<path d="M3.5 2.5l9 5.2-4.1 1.1-1.5 4.2z" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/>',
    null
  );
  const nextBtn=el('button','○ ⏵','radial-next icon-next');nextBtn.type='button';nextBtn.title='Next unresolved track — no winner yet (N)';nextBtn.onclick=()=>qualityGoNext(false);if(!qualityNextReview(false)){nextBtn.classList.add('muted');nextBtn.title='No more tracks to review'}
  const nextResBtn=el('button','⏵','radial-next icon-next');nextResBtn.type='button';nextResBtn.title='Next track with candidates (Shift+N)';nextResBtn.onclick=()=>qualityGoNext(true);if(!qualityNextReview(true)){nextResBtn.classList.add('muted');nextResBtn.title='No other tracks with candidates'}
  const nextWrap=el('span',null,'next-wrap');nextWrap.append(nextBtn,nextResBtn);radialStage.append(svg,matchedIcon,hoverIcon,nextWrap);

  const standbyTray=el('div',null,'radial-standby');standbyTray.id='qualityStandbyTray';
  radialWrap.append(radialStage,standbyTray);

  const deckRight=el('div',null,'deck-right');
  const playbar=el('div',null,'playbar');
  const play=el('button','▶','play-circle');play.id='qualityPlay';play.type='button';
  play.title='Play / Pause (Space)';play.setAttribute('aria-label','Play or pause');
  play.onclick=qualityToggle;

  const scrubberWrap=el('div',null,'scrubber-wrap');
  const scrubber=el('div',null,'scrubber');scrubber.id='qualityScrubber';
  scrubber.setAttribute('role','slider');scrubber.setAttribute('tabindex','0');
  scrubber.setAttribute('aria-label','Playback position (right-click twice to set loop)');
  scrubber.title='Left-click/drag to seek · Right-click twice to mark loop start & end';
  const track=el('div',null,'scrubber-track');
  const scrubLoop=el('div',null,'scrubber-loop');scrubLoop.id='qualityScrubberLoop';scrubLoop.hidden=true;
  const scrubFill=el('div',null,'scrubber-fill');scrubFill.id='qualityScrubberFill';
  const scrubThumb=el('div',null,'scrubber-thumb');scrubThumb.id='qualityScrubberThumb';
  track.append(scrubLoop,scrubFill,scrubThumb);
  scrubber.append(track);

  let scrubbing=false,scrubWasPlaying=false;
  const timeFromScrubber=clientX=>{
    const rect=scrubber.getBoundingClientRect();
    return Math.max(0,Math.min(1,(clientX-rect.left)/rect.width))*qualityRefDuration();
  };
  scrubber.addEventListener('pointerdown',e=>{
    if(e.button!==0)return;
    scrubbing=true;scrubWasPlaying=qualityPlaying;
    if(scrubWasPlaying)qualityStop();
    scrubber.setPointerCapture(e.pointerId);
    qualityPosition=timeFromScrubber(e.clientX);
    updateGraphPlayheads(qualityPosition);
  });
  scrubber.addEventListener('pointermove',e=>{
    if(!scrubbing)return;
    qualityPosition=timeFromScrubber(e.clientX);
    updateGraphPlayheads(qualityPosition);
  });
  scrubber.addEventListener('pointerup',()=>{
    if(!scrubbing)return;
    scrubbing=false;
    if(scrubWasPlaying)qualityToggle();
  });
  scrubber.addEventListener('contextmenu',e=>{
    e.preventDefault();
    qualityMarkLoopAt(timeFromScrubber(e.clientX));
  });

  const time=el('span',`0:00.0 / ${qualityFmtTime(qualityRefDuration())}`,'time-readout');time.id='qualityTime';
  scrubberWrap.append(scrubber,time);

  const chips=el('div',null,'playbar-chips');
  const loopPill=el('div',null,'loop-pill');loopPill.id='qualityLoopPill';
  loopPill.title='Right-click on the progress bar twice to set loop start & end';
  const loopToggleBtn=el('button',null,'loop-toggle-btn');loopToggleBtn.type='button';
  const loopText=el('span','Loop (r-click bar)');loopText.id='qualityLoopText';
  loopToggleBtn.append(el('span','','chip-dot'),loopText);
  loopToggleBtn.onclick=()=>{
    if(qualityLoopStart!=null&&qualityLoopEnd!=null){
      qualityLoopEnabled=!qualityLoopEnabled;
      updateGraphPlayheads(qualityPlaying&&qualityAudio?Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart):qualityPosition);
    }
  };
  const loopClearBtn=el('button','×','loop-clear-btn');loopClearBtn.type='button';
  loopClearBtn.id='qualityLoopClearBtn';loopClearBtn.title='Clear loop';loopClearBtn.hidden=true;
  loopClearBtn.onclick=()=>{
    qualityLoopStart=null;qualityLoopEnd=null;qualityLoopEnabled=false;
    updateGraphPlayheads(qualityPlaying&&qualityAudio?Math.max(0,qualityPosition+qualityAudio.currentTime-qualityStart):qualityPosition);
  };
  loopPill.append(loopToggleBtn,loopClearBtn);

  chips.append(loopPill);
  playbar.append(play,scrubberWrap,chips);

  const tableScroll=el('div',null,'table-scroll');
  const table=el('table',null,'q-table'),thead=el('thead'),head=el('tr');
  for(const label of ['Copy','Fmt','Bits / rate','Size','Spectrum','Dur','LUFS','TP','LRA','Crest','Match','Notes'])head.append(el('th',label));
  thead.append(head);
  const tbody=el('tbody');tbody.id='qualityTableBody';
  table.append(thead,tbody);
  tableScroll.append(table);

  const message=el('p','','small q-message');message.id='qualityMessage';
  // Two-column layout: left = title, player, controls, wheel, winner; right = list + graphs
  const topbar=comparisonDialog.querySelector('.q-topbar');
  const left=el('div',null,'q-left');
  
  playbar.append(chips);left.append(playbar);
  const apLbl=makeRadialIcon('qualityAutoplayIcon','',qualityAutoplayOn(),'Autoplay when a comparison opens','<path d="M5 3.5v9l7-4.5z" fill="currentColor"/>',()=>{try{localStorage.setItem('qualityAutoplay',$('qualityAutoplayIcon').checked?'1':'0')}catch{}});
  const ctl=el('div',null,'q-ctl'),ctlL=el('span',null,'q-ctl-side'),ctlR=el('span',null,'q-ctl-side right');
  ctlL.append(apLbl,matchedIcon);ctlR.append(hoverIcon);ctl.append(ctlL,nextWrap,ctlR);
  left.append(ctl,radialWrap);
  const win=el('div',null,'q-left-win');
  if(topbar){for(const n of [...topbar.querySelectorAll('#qualityWinnerSlot,.q-btn:not(.q-close-btn)')])win.append(n);const o=topbar.querySelector('#qualityOutcome');if(o){o.hidden=true;win.append(o)}const c=topbar.querySelector('.q-close-btn');if(c){c.classList.add('q-left-close');win.append(c)}topbar.remove()}
  const side=el('div',null,'q-side');side.id='qualitySide';left.append(side,win);
  const right=el('div',null,'q-right');
  right.append(tableScroll,message);
  deck.append(left,right);
  comparisonDialog.append(deck);

  // Scrollable body: Dual-column visual stacks + per-lane details
  const qBody=el('div',null,'q-body');
  const visualCols=el('div',null,'visual-columns');
  const waveColWrap=el('div',null,'visual-col');
  const waveHead=el('div',null,'visual-col-head');
  const zoomBadge=el('button','','q-zoom-badge');zoomBadge.type='button';zoomBadge.id='qualityZoomBadge';zoomBadge.hidden=true;
  zoomBadge.title='Reset zoom to 1×';zoomBadge.onclick=()=>{qualityZoom=1;qualityPan=0;qualityApplyZoom()};
  waveHead.append(el('span','Waveforms'),zoomBadge,qualityFollowButton(),qualityPanesButton(),Object.assign(el('small','?','q-help'),{title:'Wheel zoom · Shift+wheel pan · double-click full screen · Esc back'}));
  const waveCol=el('div',null,'visual-col');waveCol.id='qualityWaveCol';
  waveColWrap.append(waveHead,waveCol);

  const specColWrap=el('div',null,'visual-col');
  const specHead=el('div',null,'visual-col-head');specHead.append(el('span','Spectrograms (0–24 kHz)'));
  const specCol=el('div',null,'visual-col');specCol.id='qualitySpecCol';
  specColWrap.append(specHead,specCol);

  visualCols.append(waveColWrap,specColWrap);
  if(window.ResizeObserver){let t=0;const ro=new ResizeObserver(()=>{clearTimeout(t);t=setTimeout(()=>{for(const c of visualCols.querySelectorAll('canvas.quality-wave'))qualityDrawWave(c)},60)});ro.observe(visualCols)}
  qBody.append(visualCols);

  const detailsHost=el('div',null,'q-details-host');detailsHost.id='qualityDetailsHost';qualityDetailsHostEl=detailsHost;
  right.append(qBody);

  qualityUpdateWinnerUi();
  qualityRebuildInteractive();
  try{
    if(!qualityAudio)qualityAudio=new AudioContext();
    if(!qualityBuffers.length)qualityBuffers=new Array(comparisonJob.lanes.length).fill(null);
    qualityPreloadAll(qualityGeneration);
  }catch{}
}

const bgQualityQueued=new Map();
function qualityTrackSignature(sessionId,reference,paths){return `${sessionId}|${reference||''}|${[...new Set(paths)].sort().join('\n')}`}
async function queueTrackQualityBackground(trackIndex,partialList){
  if(!activeSession||!(activeSession.options?.verify||activeSession.options?.spectrum))return;
  const view=typeof sessionTrackView==='function'?sessionTrackView(partialList?{results:partialList}:current):null;
  const track=view?.results?.[trackIndex];
  if(!track||track.replaced||track.winner!=null||!track.downloads?.length)return;
  const reference=track.recording?.path||track.downloads[0]?.referencePath||null;
  const paths=[...new Set(track.downloads.map(d=>d.path).filter(Boolean))].slice(0,20);
  if(!paths.length)return;
  const sig=qualityTrackSignature(activeSession.id,reference,paths);
  if(bgQualityQueued.has(sig))return;
  bgQualityQueued.set(sig,'pending');
  try{
    const job=await qualityRequest('/api/comparisons',{sessionId:activeSession.id,original:reference,candidates:paths,automatic:activeSession.options.automaticReplace||false,preserveMetadata:typeof appPreferences!=='undefined'?appPreferences.preserveMetadataByDefault:true});
    bgQualityQueued.set(sig,job.id);
    let qRun=[...activeSession.runs].reverse().find(r=>r.step==='Quality');
    if(!qRun){qRun={step:'Quality',time:Date.now(),value:{results:[]},log:'Full-track quality comparisons queued on server.'};activeSession.runs.push(qRun);}
    if(!Array.isArray(qRun.value?.results))qRun.value={results:[]};
    qRun.value.results.push({input:track.downloads[0],comparisonId:job.id,qualityState:job.state||'queued',qualityProgress:job.progress||'Queued',copies:paths.length,reason:'Quality analysis queued in background.'});
    qRun.time=Date.now();
    await saveSession();
    if(current){render(current);monitorQuality(current);}
  }catch{bgQualityQueued.delete(sig);}
}

async function queueMissingSessionQuality(){
  if(!activeSession||!(activeSession.options?.verify||activeSession.options?.spectrum))return;
  const view=typeof sessionTrackView==='function'?sessionTrackView(current||activeSession.runs.at(-1)?.value):null;
  const tracks=view?.results||[];
  for(let i=0;i<tracks.length;i++){
    const t=tracks[i];
    if(t.downloads?.length&&!t.comparisonId&&!t.replaced)await queueTrackQualityBackground(i);
  }
}

async function queueQuality(downloaded){
  const groups=new Map();
  for(const item of downloaded.results||[]){
    if(item.status!=='downloaded-unverified'||!item.path)continue;
    const key=item.referencePath||`${item.artist}\n${item.title}`;
    if(!groups.has(key))groups.set(key,[]);
    groups.get(key).push(item);
  }
  const queued=[];
  for(const items of groups.values()){
    const paths=[...new Set(items.map(x=>x.path))].slice(0,20);
    const sig=qualityTrackSignature(activeSession.id,items[0].referencePath||null,paths);
    const existingId=bgQualityQueued.get(sig);
    if(existingId&&existingId!=='pending'){continue;}
    const job=await qualityRequest('/api/comparisons',{sessionId:activeSession.id,original:items[0].referencePath||null,candidates:paths,automatic:activeSession.options.automaticReplace||false,preserveMetadata:typeof appPreferences!=='undefined'?appPreferences.preserveMetadataByDefault:true});
    bgQualityQueued.set(sig,job.id);
    queued.push({input:items[0],comparisonId:job.id,qualityState:job.state||'queued',qualityProgress:job.progress||'Queued',reason:'Quality analysis queued; continues on the server.'});
  }
  if(queued.length){
    let qRun=[...activeSession.runs].reverse().find(r=>r.step==='Quality');
    if(qRun&&Array.isArray(qRun.value?.results)){qRun.value.results.push(...queued);qRun.time=Date.now();}
    else activeSession.runs.push({step:'Quality',time:Date.now(),value:{results:queued},log:'Full-track quality comparisons queued on server.'});
    await saveSession();drawRuns();
    show(activeSession.runs.at(-1).value,'Quality comparisons','Analysis continues in the background.');
  }else if(current){monitorQuality(current);}
}

async function recoverQualityDownloads(){
  try{
    const value=await qualityRequest('/api/sessions/'+activeSession.id+'/recover-downloads');
    if(!value.results.length)throw Error('No completed downloads found in acquisition reports.');
    activeSession.runs.push({step:'Download',time:Date.now(),value,log:'Recovered completed downloads from saved acquisition reports.'});
    await saveSession();drawRuns();
    show(value,'Recovered downloads','Completed files recovered; originals unchanged.');
  }catch(e){$('resultSubtitle').textContent=e.message}
}

let qualityStatusTimer=null,qualityStatusBusy=false;
async function monitorQuality(value){
 clearTimeout(qualityStatusTimer);
 if(qualityStatusBusy)return;
 const session=activeSession;if(!session)return;
 qualityStatusBusy=true;let pending=false,changed=false;
 try{
  const states=await qualityRequest('/api/comparisons?sessionId='+session.id+'&summary=true');
  if(activeSession!==session)return;
  const byId=new Map(states.map(s=>[s.id,s]));
  session.comparisonCounts??={};
  // Live server state is separate from historical run snapshots.
  const liveStates=Object.fromEntries(states.map(s=>[s.id,s]));
  changed=JSON.stringify(session.comparisonStates)!==JSON.stringify(liveStates);
  session.comparisonStates=liveStates;
  for(const run of session.runs||[])for(const entry of run.value?.results||[]){
   const state=byId.get(entry.comparisonId);if(!state)continue;
   pending=pending||['queued','running'].includes(state.state);
   changed=changed||entry.qualityState!==state.state||entry.qualityProgress!==state.progress||entry.winner!==(state.winner??null)||entry.copies!==state.candidateCount;
   entry.qualityState=state.state;entry.qualityProgress=state.progress;entry.winner=state.winner??null;entry.copies=state.candidateCount;
   session.comparisonCounts[entry.comparisonId]=state.candidateCount;
  }
  if(changed){drawRuns();if(current)render(current);if(!pending)await saveSession();}
 }catch(e){reportClientError('Quality status refresh: '+e.message);pending=true;}
 finally{qualityStatusBusy=false;if(activeSession)qualityStatusTimer=setTimeout(()=>monitorQuality(current),1000);}
}

function updateGraphPlayheads(position){
  if(!comparisonJob||!comparisonDialog)return;
  const refDur=qualityRefDuration();
  const pctGlobal=Math.max(0,Math.min(100,(position/refDur)*100));
  const fill=$('qualityScrubberFill'),thumb=$('qualityScrubberThumb'),scrubber=$('qualityScrubber'),timeEl=$('qualityTime');
  if(fill)fill.style.width=pctGlobal+'%';
  if(thumb)thumb.style.left=pctGlobal+'%';
  if(scrubber)scrubber.setAttribute('aria-valuenow',position.toFixed(1));
  if(timeEl)timeEl.textContent=`${qualityFmtTime(position)} / ${qualityFmtTime(refDur)}`;

  const hasRange=qualityLoopStart!=null&&qualityLoopEnd!=null&&qualityLoopEnd>qualityLoopStart;
  const pendingEnd=qualityLoopStart!=null&&qualityLoopEnd==null;
  const pill=$('qualityLoopPill'),clearBtn=$('qualityLoopClearBtn'),loopText=$('qualityLoopText'),scrubLoop=$('qualityScrubberLoop');
  if(pill){pill.classList.toggle('active',hasRange&&qualityLoopEnabled);pill.classList.toggle('pending',pendingEnd)}
  if(clearBtn)clearBtn.hidden=qualityLoopStart==null;
  if(loopText)loopText.textContent=pendingEnd?`Loop ${qualityFmtShort(qualityLoopStart)}–…`:hasRange?`Loop ${qualityFmtShort(qualityLoopStart)}–${qualityFmtShort(qualityLoopEnd)}`:'Loop (r-click bar)';
  if(scrubLoop){
    scrubLoop.classList.toggle('pending-end',pendingEnd);
    scrubLoop.classList.toggle('inactive',hasRange&&!qualityLoopEnabled);
    if(pendingEnd){scrubLoop.hidden=false;scrubLoop.style.left=Math.max(0,Math.min(100,(qualityLoopStart/refDur)*100))+'%';scrubLoop.style.width='2px'}
    else if(hasRange){scrubLoop.hidden=false;scrubLoop.style.left=Math.max(0,Math.min(100,(qualityLoopStart/refDur)*100))+'%';scrubLoop.style.width=Math.max(0,Math.min(100,((qualityLoopEnd-qualityLoopStart)/refDur)*100))+'%'}
    else scrubLoop.hidden=true;
  }

  for(const visual of comparisonDialog.querySelectorAll('[data-visual-lane]')){
    const lane=comparisonJob.lanes[Number(visual.dataset.visualLane)],m=lane?.metrics;
    if(!m)continue;
    const map=lane.alignment,trusted=map&&map.confidence>=.65&&map.residualMs<15;
    const rate=trusted?map.rate:1,offset=(trusted?map.offsetSeconds:0)+lane.offsetMs/1000;
    const isSpec=visual.dataset.visualKind==='spec';
    const toPct=t=>{
      const frac=Math.max(0,Math.min(1,t/m.duration));
      return (isSpec?(0.085+frac*0.87):frac)*100;
    };
    const time=position*rate+offset;
    const line=visual.querySelector('.plot-playhead');
    if(line){line.style.left=toPct(time)+'%';line.hidden=time<0||time>m.duration}
    const band=visual.querySelector('.plot-loop-band');
    if(band){
      if(hasRange&&qualityLoopEnabled){
        const sPct=toPct(qualityLoopStart*rate+offset),ePct=toPct(qualityLoopEnd*rate+offset);
        band.hidden=false;band.style.left=sPct+'%';band.style.width=Math.max(0,ePct-sPct)+'%';
      }else if(pendingEnd){band.hidden=false;band.style.left=toPct(qualityLoopStart*rate+offset)+'%';band.style.width='2px'}
      else band.hidden=true;
    }
  }
}
function qualityRevealCurrent(){
  const results=document.getElementById('results');if(!results||!qualityFromKey)return;
  for(const x of results.querySelectorAll('.recording.cmp-current'))if(x.dataset.detailKey!==qualityFromKey)x.classList.remove('cmp-current');
  const card=[...results.querySelectorAll('details[data-detail-key]')].find(x=>x.dataset.detailKey===qualityFromKey);
  if(!card)return;card.classList.add('cmp-current');
  const head=card.querySelector('summary')||card;const r=head.getBoundingClientRect();
  const sc=(()=>{for(let p=card.parentElement;p;p=p.parentElement){const s=getComputedStyle(p);if(/(auto|scroll)/.test(s.overflowY)&&p.scrollHeight>p.clientHeight)return p}return null})();
  const top=sc?sc.getBoundingClientRect().top:0,bottom=sc?sc.getBoundingClientRect().bottom:innerHeight;
  if(r.top<top+40||r.bottom>bottom-40)head.scrollIntoView({block:'center'});
}
{let t=0;const obs=new MutationObserver(()=>{clearTimeout(t);t=setTimeout(qualityRevealCurrent,30)});const go=()=>{const r=document.getElementById('results');if(r)obs.observe(r,{childList:true})};if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',go);else go();}

const sampleLabels=['vinyl','hum','other'],sampleMarks={vinyl:new Set(),hum:new Set(),other:new Set()};
for(const l of sampleLabels)authorizedFetch('/api/labels/'+l,{headers:{'X-Groove-Token':token}}).then(r=>r.ok?r.json():[]).then(a=>{for(const p of a)sampleMarks[l].add(p);if(a.length&&comparisonJob)renderQuality(comparisonJob)}).catch(()=>{});
function qualityMarkMenu(e,i){const lane=comparisonJob?.lanes?.[i];if(!lane)return;document.getElementById('sampleMenu')?.remove();const m=document.createElement('div');m.id='sampleMenu';m.className='sample-menu';m.style.left=e.clientX+'px';m.style.top=e.clientY+'px';
  const h=document.createElement('div');h.className='sample-menu-head';h.textContent=`File ${String.fromCharCode(65+i)} into samples`;m.append(h);
  for(const l of sampleLabels){const b=document.createElement('button');const on=sampleMarks[l].has(lane.path);b.textContent=(on?'✓ ':'')+l;b.onclick=()=>{m.remove();qualitySetSample(i,l,!on)};m.append(b)}
  (comparisonDialog?.open?comparisonDialog:document.body).append(m);setTimeout(()=>document.addEventListener('pointerdown',ev=>{if(!m.contains(ev.target))m.remove()},{once:true}),0)}
async function qualitySetSample(i,label,on){const lane=comparisonJob?.lanes?.[i];if(!lane)return;try{const r=await responseJson(await authorizedFetch('/api/labels/'+label,{method:'POST',headers:{'Content-Type':'application/json','X-Groove-Token':token},body:JSON.stringify({path:lane.path,on})}));if(r.on)sampleMarks[label].add(lane.path);else sampleMarks[label].delete(lane.path);const m=$('qualityMessage');if(m)m.textContent=`${String.fromCharCode(65+i)} ${r.on?'copied to samples/'+label:'removed from samples/'+label} (${r.count} there).`;renderQuality(comparisonJob)}catch(e){alert('Sample filing failed: '+e.message)}}
