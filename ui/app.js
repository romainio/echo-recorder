/* ============================== utilities ============================== */
const $=(s,r=document)=>r.querySelector(s), $$=(s,r=document)=>[...r.querySelectorAll(s)];
const api=()=> (window.pywebview && window.pywebview.api) || null;
let META=null, READY=false, CUR=null, ALL_CACHE=[], LANG='fr';
const initials=n=>{n=(n||'').trim();if(!n)return'·';const p=n.split(/[\s,]+/).filter(Boolean);return((p[0]?.[0]||'')+(p[1]?.[0]||'')).toUpperCase()||n[0].toUpperCase();};
const AVCOL=['linear-gradient(150deg,#1e5aa8,#0d2f4b)','linear-gradient(150deg,#7a5af5,#4530b3)','linear-gradient(150deg,#1f9d6b,#0d6b47)','linear-gradient(150deg,#d98410,#8a5205)','linear-gradient(150deg,#e5484d,#a11f24)','linear-gradient(150deg,#0ea5e9,#0b6ea8)'];
const avColor=name=>{let h=0;for(const c of (name||''))h=(h*31+c.charCodeAt(0))>>>0;return AVCOL[h%AVCOL.length];};
function t(key,...args){
  const tbl=I18N[LANG]||I18N.fr;
  let s=(key in tbl)?tbl[key]:(key in I18N.fr?I18N.fr[key]:key);
  if(args.length)s=String(s).replace(/\{(\d+)\}/g,(m,i)=>args[i]!==undefined?args[i]:m);
  return s;
}
/* FR/EN plural: singular or plural key depending on n (EN is often invariant, handled by the dictionary) */
const plu=(n,sg,pl)=>t(n>1?pl:sg);
/* total duration -> "Xh Ym" / "Ym" / "0 min" (recorded time, home page) */
function fmtDur(sec){sec=Math.max(0,Math.round(sec||0));const h=Math.floor(sec/3600),m=Math.round((sec%3600)/60);if(h>0)return m>0?`${h}h ${m}min`:`${h}h`;return `${m} min`;}
/* State label, escaped: an unknown value is shown as is. */
function stateLbl(k){const s=t('state_'+k);return esc(s==='state_'+k?(k||''):s);}
/* Capture thumbnail: only a base64 PNG or JPEG image. */
const isImgData=u=>typeof u==='string'&&/^data:image\/(?:png|jpeg);base64,[A-Za-z0-9+\/=]+$/.test(u);
/* Folder color, set in a style attribute: hexadecimal notation only. */
const flagCol=c=>/^#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$/.test(c||'')?c:'#0D2F4B';
/* static labels marked data-i18n / -html / -title / -ph / -aria */
function applyStaticI18n(root=document){
  $$('[data-i18n]',root).forEach(e=>e.textContent=t(e.dataset.i18n));
  $$('[data-i18n-html]',root).forEach(e=>e.innerHTML=t(e.dataset.i18nHtml));
  $$('[data-i18n-title]',root).forEach(e=>e.title=t(e.dataset.i18nTitle));
  $$('[data-i18n-ph]',root).forEach(e=>e.setAttribute('placeholder',t(e.dataset.i18nPh)));
  $$('[data-i18n-aria]',root).forEach(e=>e.setAttribute('aria-label',t(e.dataset.i18nAria)));
}
function setCrumb(arr){$('#crumb').innerHTML=arr.map((x,i,a)=>i<a.length-1?`<span>${esc(x)}</span><span class="sep">›</span>`:`<b>${esc(x)}</b>`).join('');}
function crumbFor(v){if(v==='all')return[t('nav_home'),t('nav_all')];if(v==='settings')return[t('nav_home'),t('settings_title')];return[t('nav_home')];}
/* Language switch: persists, reapplies the static labels and re-renders the active view
   (state, open meeting and tab, is preserved). No restart or reload. */
async function applyLang(v){
  LANG=(v==='en')?'en':'fr';
  document.documentElement.setAttribute('lang',LANG);
  applyStaticI18n();
  const active=$('.view.active');
  const page=active?active.dataset.page:'home';
  if(page==='meeting'&&CUR&&CUR.meta&&CUR.meta.path){
    const at=$('.tab.active'); const tab=at?at.dataset.tab:null;
    await openMeeting(CUR.meta.path);
    if(tab){const tb=$(`.tab[data-tab="${tab}"]`);if(tb)tb.click();}
  }else if(page==='all'){
    const first=$('#fMission option[value=""]'); if(first)first.textContent=t('all_folders');
    applyAllFilters();
  }else{
    setCrumb(crumbFor(page));
    if(page==='home')loadHome(); else if(page==='settings')renderSettings();
  }
}

/* toast(msg) = confirmation; toast(msg,'err') = failure (alert icon, stays longer). */
function toast(msg,kind){
  const h=$('#toastHost');const e=document.createElement('div');const err=kind==='err';
  e.className='toast'+(err?' err':'');e.setAttribute('role',err?'alert':'status');
  e.innerHTML=(err?'<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M12 8v5M12 16.5h.01"/><circle cx="12" cy="12" r="9"/></svg>'
                  :'<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M5 12l5 5 9-11"/></svg>')+esc(msg);
  h.appendChild(e);requestAnimationFrame(()=>e.classList.add('show'));
  setTimeout(()=>{e.classList.remove('show');setTimeout(()=>e.remove(),300);},err?4200:2400);
}
/* Message for a failed bridge call: the translated error code if known (err_<code>),
   otherwise the text returned by the bridge, otherwise the fallback key. */
function errText(r,fallbackKey){
  const c=r&&r.error_code;
  if(c&&('err_'+c) in I18N.fr)return t('err_'+c,(r&&r.provider)||'');
  return (r&&r.error)||t(fallbackKey);
}
/* set_setting returns false if the key is refused or the write failed. */
async function saveSetting(k,v){try{return (await api().set_setting(k,v))!==false;}catch(e){return false;}}
/* open_path returns false outside the recordings folder, for a missing file or an executable. */
async function openPath(p){let ok=false;try{ok=await api().open_path(p);}catch(e){}if(ok===false)toast(t('open_fail'),'err');}

/* ---------- in-page modals (no native prompt/confirm: WebView2 shows the page
   address as the title of those dialogs) ----------
   Keyboard: Escape = Cancel; Enter confirms only from a text field or the OK button
   (never when focus is on Cancel); Tab stays trapped in the modal; focus returns to
   the original element on close. "Danger" action: initial focus on Cancel. */
function modal({title,sub='',body='',okLabel=t('save'),cancelLabel=t('cancel'),danger=false,wide=false,onOpen,collect}){
  return new Promise(resolve=>{
    const host=$('#modalHost');
    const opener=document.activeElement;
    host.innerHTML=`<div class="modal${wide?' wide':''}" role="dialog" aria-modal="true" aria-labelledby="mTitle">
      <h3 id="mTitle">${esc(title)}</h3>${sub?`<p class="msub">${esc(sub)}</p>`:''}
      <div class="mbody">${body}</div>
      <div class="mfoot">
        ${cancelLabel!==null?`<button class="btn" data-m="cancel">${esc(cancelLabel)}</button>`:''}
        <button class="btn ${danger?'danger':'primary'}" data-m="ok">${esc(okLabel)}</button>
      </div>
    </div>`;
    host.classList.add('open');
    const okBtn=host.querySelector('[data-m="ok"]'),cb=host.querySelector('[data-m="cancel"]');
    const close=v=>{
      host.classList.remove('open');setTimeout(()=>{host.innerHTML='';},200);
      document.removeEventListener('keydown',onKey,true);
      try{if(opener&&opener.focus&&document.contains(opener))opener.focus();}catch(e){}
      resolve(v);
    };
    const ok=()=>close(collect?collect(host):true);
    okBtn.onclick=ok;
    if(cb)cb.onclick=()=>close(null);
    host.onmousedown=e=>{if(e.target===host)close(null);};
    const focusables=()=>$$('input,textarea,select,button,[tabindex]:not([tabindex="-1"])',host.querySelector('.modal')).filter(x=>!x.disabled&&x.offsetParent!==null);
    function onKey(e){
      if(e.key==='Escape'){e.preventDefault();e.stopPropagation();close(null);return;}
      if(e.key==='Enter'){
        const tg=e.target;
        const isField=tg&&tg.tagName==='INPUT'&&tg.type!=='button'&&tg.type!=='checkbox';
        if(isField||tg===okBtn){e.preventDefault();ok();}
        return;   // Cancel, textarea, other buttons: native behavior
      }
      if(e.key==='Tab'){
        const f=focusables();if(!f.length)return;
        const first=f[0],last=f[f.length-1];
        if(!host.contains(document.activeElement)){e.preventDefault();first.focus();}
        else if(e.shiftKey&&document.activeElement===first){e.preventDefault();last.focus();}
        else if(!e.shiftKey&&document.activeElement===last){e.preventDefault();first.focus();}
      }
    }
    document.addEventListener('keydown',onKey,true);
    if(onOpen)onOpen(host);
    setTimeout(()=>{
      if(danger&&cb){cb.focus();return;}
      const f=host.querySelector('input,textarea');
      if(f){f.focus();f.select&&f.select();}else okBtn.focus();
    },60);
  });
}
const askText=(title,{sub='',label='',value='',placeholder='',okLabel=t('save')}={})=>
  modal({title,sub,okLabel,body:`${label?`<label>${esc(label)}</label>`:''}<input type="text" id="mInput" value="${esc(value)}" placeholder="${esc(placeholder)}"/>`,
         collect:h=>h.querySelector('#mInput').value.trim()});
const askConfirm=(title,sub,okLabel=t('confirm'),danger=false)=>
  modal({title,sub,okLabel,danger,collect:()=>true});

/* ============================== routing ============================== */
let allFilter=null; // {flag:id,name} | {q:'text'} | null
let _omSeq=0;      // openMeeting sequence (see below)
function showView(v,crumbExtra){
  if(v!=='meeting')_omSeq++;
  $$('.view').forEach(el=>el.classList.toggle('active',el.dataset.page===v));
  $$('.nav-item[data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view===v));
  let c=crumbFor(v);
  if(v==='meeting'&&crumbExtra)c=[t('nav_home'),t('meetings_word'),crumbExtra];
  setCrumb(c);
  $('#viewport').scrollTop=0;
  if(v==='home'){allFilter=null;loadHome();}
  if(v==='all')loadAll();
  if(v==='settings'){renderSettings();labelSettings();}
}
document.addEventListener('click',e=>{const n=e.target.closest('[data-view]');if(n){if(n.dataset.view==='all')allFilter=null;showView(n.dataset.view);}});
/* Escape closes the share menu and returns focus to its button. */
document.addEventListener('keydown',e=>{if(e.key!=='Escape')return;const mn=document.getElementById('dMenu'),sb=document.getElementById('dShare');
  if(mn&&mn.classList.contains('open')){mn.classList.remove('open');if(sb){sb.setAttribute('aria-expanded','false');sb.focus();}e.stopPropagation();}});
document.addEventListener('click',e=>{const mn=document.getElementById('dMenu'),sb=document.getElementById('dShare');if(mn&&!mn.contains(e.target)&&sb&&!sb.contains(e.target))mn.classList.remove('open');});
/* Ctrl+K = go to the home page and focus the global search (above the recent meetings). */
document.addEventListener('keydown',e=>{if(e.ctrlKey&&e.key.toLowerCase()==='k'){e.preventDefault();showView('home');setTimeout(()=>{const i=$('#homeSearch');if(i)i.focus();},60);}});
/* Keyboard: Enter / Space activate non-<button> elements marked role="button" or
   role="switch" / "checkbox" (meeting cards, folders, templates, captures, switches, chips). */
document.addEventListener('keydown',e=>{
  if(e.key!=='Enter'&&e.key!==' ')return;
  const el=e.target;
  if(!el||el.tagName==='BUTTON'||el.tagName==='INPUT'||el.tagName==='TEXTAREA'||el.tagName==='SELECT')return;
  if(el.matches&&el.matches('[role="button"],[role="switch"],[role="checkbox"]')){e.preventDefault();el.click();}
});

/* ============================== window ============================== */
$('#winMin').onclick=()=>{if(api()){api().set_ui_visible('main',false);api().win_minimize();}};
$('#winMax').onclick=()=>api()&&api().win_maximize();
$('#winClose').onclick=()=>{if(api()){api().set_ui_visible('main',false);api().win_close();}};
$('#themeBtn').onclick=()=>{const r=document.documentElement;const cur=r.getAttribute('data-theme');const dark=cur==='dark'||(cur!=='light'&&matchMedia('(prefers-color-scheme: dark)').matches);setTheme(dark?'light':'dark');};
function setTheme(mode){const r=document.documentElement;if(mode==='system'){r.removeAttribute('data-theme');}else{r.setAttribute('data-theme',mode);}if(api())api().set_setting('ui_theme',mode==='system'?'':mode);if(META)META.settings.ui_theme=(mode==='system'?'':mode);const seg=$('.seg[data-theme-seg]');if(seg)$$('button',seg).forEach(b=>{b.classList.toggle('active',b.dataset.val===mode);b.setAttribute('aria-pressed',String(b.dataset.val===mode));});}
/* resize grip (frameless: no native border) */
(function(){
  // Smooth resize: coalesced to at most one update per animation frame (rAF),
  // with the latest target size.
  const g=$('#winGrip');let sx,sy,sw,sh,drag=false,raf=0,pend=null;
  g.addEventListener('pointerdown',e=>{drag=true;g.setPointerCapture(e.pointerId);sx=e.screenX;sy=e.screenY;sw=window.innerWidth;sh=window.innerHeight;e.preventDefault();});
  g.addEventListener('pointermove',e=>{if(!drag)return;pend=[Math.max(800,sw+(e.screenX-sx)),Math.max(560,sh+(e.screenY-sy))];if(!raf)raf=requestAnimationFrame(()=>{raf=0;if(pend&&api())api().win_resize(pend[0],pend[1]);});});
  g.addEventListener('pointerup',e=>{drag=false;g.releasePointerCapture(e.pointerId);if(pend&&api())api().win_resize(pend[0],pend[1]);});
})();

/* ============================== global actions ============================== */
$('#recordBtn').onclick=async()=>{const st=await api().get_state();if(st.recording){api().stop();toast(t('toast_stopping'));}else{api().start();toast(t('toast_starting'));}};
$('#rbStop').onclick=()=>{api().stop();toast(t('toast_stopping'));};
$('#rbWidget').onclick=async()=>{try{const ok=await api().widget_show();if(ok===false)toast(t('widget_during_rec'));}catch(e){}};
$('#importBtn').onclick=()=>api().import_teams();
$('#openRecDir').onclick=()=>api().open_folder();
async function newFolder(){
  const name=await askText(t('new_folder_title'),{sub:t('nf_sub'),label:t('nf_label'),placeholder:t('nf_ph'),okLabel:t('create')});
  if(!name)return;
  let ok=false;try{ok=await api().add_flag(name,'#1e5aa8');}catch(e){}
  if(!ok){toast(t('folder_create_fail'),'err');return;}
  await refreshMeta();loadHome();toast(t('folder_created'));
}
$('#newFolderBtn').onclick=newFolder;$('#newFolderBtn2').onclick=newFolder;

/* ============================== global search (home page) ============================== */
/* Full-text search across all meetings (titles, transcripts, .md minutes, notes, summaries),
   accent- and case-insensitive (the backend does the linguistic search).
   While a search is active, the results replace "Recent meetings / Folders". */
let _gsTimer=0,_gsSeq=0;
function gsKind(k){return t('kind_'+k)||k;}
function gsMark(sn){
  const s=Math.max(0,sn.s|0),l=Math.max(0,sn.l|0),txt=sn.text||'';
  if(!l||s>=txt.length)return esc(txt);
  return esc(txt.slice(0,s))+'<mark>'+esc(txt.slice(s,s+l))+'</mark>'+esc(txt.slice(s+l));
}
async function runGlobalSearch(q){
  const seq=++_gsSeq;
  const box=$('#searchResults'),std=$('#homeStd');
  let res=[];
  try{res=await api().search_all(q)||[];}catch(e){res=[];}
  if(seq!==_gsSeq)return;                     // a newer keystroke restarted the search
  std.style.display='none';box.style.display='';
  if(!res.length){box.innerHTML=`<div class="empty">${t('gsearch_none')}</div>`;return;}
  box.innerHTML=`<div class="gs-count">${t('gsearch_n').replace('{n}',res.length)}</div>`+res.map(r=>{
    const m=r.meta||{};
    const snips=(r.matches||[]).map(sn=>`<div class="gs-snip"><span class="gs-kind">${esc(gsKind(sn.kind))}</span>${gsMark(sn)}</div>`).join('');
    return `<div class="meet-card" role="button" tabindex="0" data-path="${esc(m.path)}">
      <div class="meet-ico"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg></div>
      <div class="meet-main"><h3>${esc(m.name||'')}</h3><div class="meet-meta"><span>${esc(m.sub||'')}</span></div>${snips}</div>
      <div><span class="badge ${esc(m.state||'')}"><span class="d"></span>${stateLbl(m.state)}</span></div>
    </div>`;}).join('');
  $$('.meet-card',box).forEach(c=>c.onclick=()=>openMeeting(c.dataset.path));
}
function clearGlobalSearch(){
  _gsSeq++;const box=$('#searchResults'),std=$('#homeStd');
  if(box){box.style.display='none';box.innerHTML='';}
  if(std)std.style.display='';
}
(function(){
  const i=$('#homeSearch');if(!i)return;
  i.addEventListener('input',()=>{
    const q=i.value.trim();
    clearTimeout(_gsTimer);
    if(q.length<2){clearGlobalSearch();return;}
    _gsTimer=setTimeout(()=>runGlobalSearch(q),250);
  });
  i.addEventListener('keydown',e=>{if(e.key==='Escape'){i.value='';clearGlobalSearch();i.blur();}});
})();

/* ============================== home ============================== */
/* Sidebar "All meetings" counter, reread after a deletion. */
async function refreshCount(){try{$('#allCount').textContent=await api().total_recents();}catch(e){}}
async function refreshMeta(){
  META=await api().get_meta();
  $('#allCount').textContent=await api().total_recents();
  const nm=(META.settings.user_name||'').trim();
  $('#userName').textContent=nm||t('user_default');
  $('#userAv').textContent=initials(nm||'Echo');
  const tree=$('#folderTree');
  tree.innerHTML=(META.flags||[]).map(f=>`<div class="folder-row" role="button" tabindex="0" data-flag="${esc(f.id)}" title="${esc(f.name)}"><span class="dot" style="background:${flagCol(f.color)}"></span><span class="nm">${esc(f.name)}</span></div>`).join('')
    ||`<div class="folder-empty">${t('no_folders_side')}</div>`;
  $$('.folder-row[data-flag]',tree).forEach(r=>r.onclick=()=>{const f=(META.flags||[]).find(x=>x.id===r.dataset.flag);allFilter={flag:r.dataset.flag,name:f?f.name:''};showView('all');});
}
async function loadHome(){
  const nm=(META?.settings.user_name||'').trim();
  $('#hello').textContent=nm?t('hello_name',nm.split(' ')[0]):t('hello');
  const recents=await api().recents(6);
  ALL_CACHE=await api().all_recents();
  $('#statTotal').textContent=ALL_CACHE.length;
  $('#statDone').textContent=ALL_CACHE.filter(x=>x.state==='done').length;
  $('#statTime').textContent=fmtDur(ALL_CACHE.reduce((a,x)=>a+(x.dur_s||0),0));
  renderList($('#recentList'),recents);
  const fg=$('#folderGrid');const flags=META?.flags||[];
  fg.innerHTML=flags.length?flags.map(f=>{
    const n=ALL_CACHE.filter(x=>x.flag===f.id).length;
    return `<div class="folder-card" role="button" tabindex="0" data-flag="${esc(f.id)}"><div class="fi" style="background:color-mix(in srgb, ${flagCol(f.color)} 14%, transparent);color:${flagCol(f.color)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7a2 2 0 0 1 2-2h3l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/></svg></div><h4>${esc(f.name)}</h4><span>${n} ${plu(n,'meeting_sg','meeting_pl')}</span></div>`;
  }).join(''):`<div class="empty" style="grid-column:1/-1">${t('no_folders_grid')}</div>`;
  $$('.folder-card[data-flag]',fg).forEach(c=>c.onclick=()=>{const f=flags.find(x=>x.id===c.dataset.flag);allFilter={flag:c.dataset.flag,name:f?f.name:''};showView('all');});
}
/* "Minutes missing" badge: transcript present but no minutes (and not being processed);
   a click starts the generation without opening the meeting. */
function crChip(m){
  return (m.has_tr&&!m.has_cr&&m.state!=='running'&&m.state!=='waiting')
    ?`<button class="chip-warn" data-gen title="${t('cr_missing_tip')}">${t('cr_missing')}</button>`:'';
}
async function genFromChip(path,card){
  let ok=false;try{ok=await api().generate(path);}catch(e){}
  if(!ok){toast(t('gen_cr_fail'),'err');return;}
  toast(t('cr_gen_started'));
  const b=card&&card.querySelector('[data-gen]');if(b)b.remove();
}
function renderList(box,items){
  if(!items||!items.length){box.innerHTML=`<div class="empty"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M12 2a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V5a3 3 0 0 1 3-3z"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4"/></svg><br/>${t('no_recordings')}</div>`;return;}
  box.innerHTML=items.map(m=>{
    const fl=(META?.flags||[]).find(f=>f.id===m.flag);
    return `<div class="meet-card" role="button" tabindex="0" data-path="${esc(m.path)}">
      <div class="meet-ico"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 2a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V5a3 3 0 0 1 3-3z"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4"/></svg></div>
      <div class="meet-main"><h3>${esc(m.name)}</h3><div class="meet-meta"><span>${esc(m.sub||'')}</span>${fl?`<span class="chip-flag" style="background:color-mix(in srgb, ${flagCol(fl.color)} 15%, transparent);color:${flagCol(fl.color)}">${esc(fl.name)}</span>`:''}</div></div>
      <div style="display:flex;align-items:center;gap:8px">${crChip(m)}<span class="badge ${esc(m.state)}"><span class="d"></span>${stateLbl(m.state)}</span></div>
    </div>`;}).join('');
  $$('.meet-card',box).forEach(c=>c.onclick=e=>{
    if(e.target.closest('[data-gen]')){e.stopPropagation();genFromChip(c.dataset.path,c);return;}
    openMeeting(c.dataset.path);
  });
}
let selMode=false; const selSet=new Set();
async function loadAll(){
  const all=ALL_CACHE.length?ALL_CACHE:await api().all_recents();
  ALL_CACHE=all;
  // "Folder" options + prefill from the sidebar navigation.
  const prevMi=$('#fMission').value;
  $('#fMission').innerHTML=`<option value="">${t('all_folders')}</option>`+
    (META.flags||[]).map(f=>`<option value="${esc(f.id)}">${esc(f.name)}</option>`).join('');
  $('#fMission').value=allFilter&&allFilter.flag?allFilter.flag:(allFilter?'':prevMi);
  if(!$('#fMission').value)$('#fMission').value='';
  if(allFilter&&allFilter.q){$('#fSearch').value=allFilter.q;}
  allFilter=null;
  applyAllFilters();
}
function applyAllFilters(){
  const q=($('#fSearch').value||'').trim().toLowerCase();
  const mi=$('#fMission').value, st=$('#fStatus').value, dd=$('#fDate').value;
  $('#fRenFolder').style.display=$('#fDelFolder').style.display=mi?'':'none';
  let items=ALL_CACHE.slice();
  if(mi)items=items.filter(x=>x.flag===mi);
  if(st)items=items.filter(x=>x.state===st);
  if(q)items=items.filter(x=>(x.name||'').toLowerCase().includes(q));
  if(dd){const days=parseInt(dd,10),now=Date.now();
    items=items.filter(x=>{if(!x.date)return false;const t=Date.parse(x.date+'T00:00:00');return !isNaN(t)&&(now-t)<=days*86400000;});}
  $('#allSub').textContent=`${items.length} ${plu(items.length,'meeting_sg','meeting_pl')}`;
  renderMeetings($('#allList'),items,true);
  updateSelBar();
}
function renderMeetings(box,items,withTools){
  if(!items||!items.length){box.innerHTML=`<div class="empty"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M12 2a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V5a3 3 0 0 1 3-3z"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4"/></svg><br/>${t('no_meetings')}</div>`;return;}
  box.innerHTML=items.map(m=>{
    const fl=(META?.flags||[]).find(f=>f.id===m.flag);
    const sel=selSet.has(m.path);
    return `<div class="meet-card${sel?' sel':''}" role="button" tabindex="0" data-path="${esc(m.path)}">
      ${withTools?`<span class="mc-check"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"><path d="M5 12l5 5 9-11"/></svg></span>`:''}
      <div class="meet-ico"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 2a3 3 0 0 1 3 3v6a3 3 0 0 1-6 0V5a3 3 0 0 1 3-3z"/><path d="M6 11a6 6 0 0 0 12 0M12 17v4"/></svg></div>
      <div class="meet-main"><h3>${esc(m.name)}</h3><div class="meet-meta"><span>${esc(m.sub||'')}</span>${fl?`<span class="chip-flag" style="background:color-mix(in srgb, ${flagCol(fl.color)} 15%, transparent);color:${flagCol(fl.color)}">${esc(fl.name)}</span>`:''}</div></div>
      <div style="display:flex;align-items:center;gap:8px">${crChip(m)}<span class="badge ${esc(m.state)}"><span class="d"></span>${stateLbl(m.state)}</span></div>
      ${withTools?`<button class="meet-del" title="${t('del_title')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M9 7V5h6v2M6 7l1 13h10l1-13"/></svg></button>`:''}
    </div>`;}).join('');
  $$('.meet-card',box).forEach(c=>{
    const path=c.dataset.path;
    c.onclick=e=>{
      if(e.target.closest('.meet-del')){e.stopPropagation();delMeeting(path);return;}
      if(e.target.closest('[data-gen]')){e.stopPropagation();genFromChip(path,c);return;}
      if(selMode){toggleSel(path,c);return;}
      openMeeting(path);
    };
  });
}
function toggleSel(path,card){
  if(selSet.has(path)){selSet.delete(path);card&&card.classList.remove('sel');}
  else{selSet.add(path);card&&card.classList.add('sel');}
  updateSelBar();
}
function updateSelBar(){
  const n=selSet.size;
  $('#selCount').textContent=n?`${n} ${plu(n,'sel_sg','sel_pl')}`:t('select_none');
  $('#selBar').classList.toggle('on',selMode);
  document.body.classList.toggle('sel-mode',selMode);
  $('#fSelBtn').textContent=selMode?t('select_exit'):t('select_btn');
}
function setSelMode(on){selMode=on;if(!on)selSet.clear();applyAllFilters();}
async function delMeeting(path){
  const ok=await askConfirm(t('del_meeting_title'),t('del_meeting_sub'),t('delete'),true);
  if(!ok)return;
  const r=await api().delete_session(path);
  if(r&&r.ok){selSet.delete(path);ALL_CACHE=ALL_CACHE.filter(x=>x.path!==path);toast(t('del_meeting_toast'));applyAllFilters();refreshCount();}
  else toast(errText(r,'del_fail'),'err');
}
/* filters + selection bar: wired once (static elements) */
$('#fSearch').oninput=()=>applyAllFilters();
['fMission','fStatus','fDate'].forEach(id=>{$('#'+id).onchange=()=>applyAllFilters();});
$('#fSelBtn').onclick=()=>setSelMode(!selMode);
/* Rename / delete the folder selected in the filter. Meetings of a deleted folder stay
   in the list, without a folder. */
$('#fRenFolder').onclick=async()=>{
  const id=$('#fMission').value;const f=(META.flags||[]).find(x=>x.id===id);if(!f)return;
  const name=await askText(t('folder_rename'),{label:t('nf_label'),value:f.name,okLabel:t('rename')});
  if(!name||name===f.name)return;
  let ok=false;try{ok=await api().rename_flag(id,name);}catch(e){}
  if(!ok){toast(t('folder_change_fail'),'err');return;}
  await refreshMeta();allFilter={flag:id,name};loadAll();toast(t('folder_renamed'));
};
$('#fDelFolder').onclick=async()=>{
  const id=$('#fMission').value;const f=(META.flags||[]).find(x=>x.id===id);if(!f)return;
  const ok=await askConfirm(t('del_folder_title'),t('del_folder_sub',f.name),t('delete'),true);if(!ok)return;
  let done=false;try{done=await api().delete_flag(id);}catch(e){}
  if(!done){toast(t('folder_change_fail'),'err');return;}
  await refreshMeta();allFilter={q:''};loadAll();toast(t('folder_deleted'));
};
$('#selCancel').onclick=()=>setSelMode(false);
$('#selAll').onclick=()=>{const cards=$$('#allList .meet-card');const allSel=cards.length&&[...cards].every(c=>selSet.has(c.dataset.path));cards.forEach(c=>{if(allSel){selSet.delete(c.dataset.path);c.classList.remove('sel');}else{selSet.add(c.dataset.path);c.classList.add('sel');}});updateSelBar();};
$('#selGen').onclick=async()=>{if(!selSet.size){toast(t('sel_at_least'));return;}const paths=[...selSet];let started=0;for(const p of paths){try{if(await api().retranscribe(p))started++;}catch(e){}}if(started)toast(t('tr_started',started+' '+plu(started,'meeting_sg','meeting_pl')));if(started<paths.length)toast(t('tr_some_fail',paths.length-started),'err');setSelMode(false);};
$('#selDel').onclick=async()=>{if(!selSet.size){toast(t('sel_at_least'));return;}const n=selSet.size;const ok=await askConfirm(t('del_n_title',n+' '+plu(n,'meeting_sg','meeting_pl')),t('del_n_sub'),t('delete'),true);if(!ok)return;const paths=[...selSet];let done=0,lastErr=null;for(const p of paths){let r=null;try{r=await api().delete_session(p);}catch(e){}if(r&&r.ok){done++;ALL_CACHE=ALL_CACHE.filter(x=>x.path!==p);selSet.delete(p);}else lastErr=r||{};}toast(`${done} ${plu(done,'meeting_sg','meeting_pl')} ${plu(done,'deleted_sg','deleted_pl')}`);if(lastErr)toast(t('del_some_fail',paths.length-done)+' '+errText(lastErr,'del_fail'),'err');refreshCount();setSelMode(false);};

/* ============================== meeting detail ============================== */
/* After "Generate": reloads the open meeting once processing is over (state other
   than running / waiting), as long as the user stays on it; 30 minutes at most. */
async function watchMeeting(path,tab){
  const seq=_omSeq,end=Date.now()+30*60000,sleep=ms=>new Promise(r=>setTimeout(r,ms));
  let seen=false;const t0=Date.now();
  while(Date.now()<end){
    await sleep(seen?4000:1500);
    if(seq!==_omSeq||!CUR||!CUR.meta||CUR.meta.path!==path)return;
    let d=null;try{d=await api().session_detail(path);}catch(e){}
    if(seq!==_omSeq)return;
    const st=d&&d.meta?d.meta.state:'';
    if(st==='running'||st==='waiting'){seen=true;continue;}
    if(!seen&&Date.now()-t0<20000)continue;   // the run may not have started yet
    ALL_CACHE=[];await openMeeting(path);
    if(tab){const tb=$(`.tab[data-tab="${tab}"]`);if(tb)tb.click();}
    return;
  }
}
/* Sequence number (like the global search): a late session_detail response does not
   reopen the view if the user has moved elsewhere, and does not overwrite another meeting
   opened meanwhile. showView() to another page also invalidates the sequence. */
async function openMeeting(path){
  const seq=++_omSeq;
  showView('meeting');
  const p=$('#detailPage');p.innerHTML=`<div class="empty">${t('loading')}</div>`;
  let d=null;
  try{d=await api().session_detail(path);}catch(e){d=null;}
  if(seq!==_omSeq)return;
  if(!d||d.error){p.innerHTML=`<div class="empty">${t('meeting_not_found')}</div>`;return;}
  CUR=d;
  const m=d.meta;showView('meeting',m.name);
  const att=d.attendees||[];
  const avs=att.slice(0,5).map((a,i)=>`<span class="avatar" style="background:${avColor(a)}">${esc(initials(a))}</span>`).join('')+(att.length>5?`<span class="avatar" style="background:var(--bg-sunken);color:var(--ink-soft)">+${att.length-5}</span>`:'');
  const caps=d.captures||[];
  const trParsed=parseTranscript(d.transcript);
  p.innerHTML=`
    <div class="detail-head">
      <button class="back-btn" data-view="all" title="${t('back')}" aria-label="${t('back')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="m15 6-6 6 6 6"/></svg></button>
      <div class="detail-title">
        <div class="dt-line">
          <h1>${esc(m.name)}</h1>
          <button class="icon-btn" id="dRename" title="${t('rename_meeting_title')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg></button>
          <button class="icon-btn" id="dFolder" title="${t('open_meeting_folder')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7a2 2 0 0 1 2-2h3l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/></svg></button>
          <button class="icon-btn" id="dRefresh" title="${t('refresh')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M20 12a8 8 0 1 1-2.34-5.66"/><path d="M20 4v4h-4"/></svg></button>
        </div>
        <div class="info-row">
          ${m.sub?`<span class="i"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="4" y="5" width="16" height="16" rx="2"/><path d="M4 10h16M8 3v4M16 3v4"/></svg>${esc(m.sub)}</span>`:''}
          ${att.length?`<span class="i"><span class="stackers">${avs}</span> ${att.length} ${plu(att.length,'participant_sg','participant_pl')}</span>`:''}
          <span class="badge ${esc(m.state)}"><span class="d"></span>${stateLbl(m.state)}</span>
          <span class="i"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7a2 2 0 0 1 2-2h3l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/></svg>
            <select class="select" id="dMission" style="height:30px;min-width:130px;font-size:12.5px;padding:0 8px">
              <option value="">${t('no_dossier')}</option>
              ${(META.flags||[]).map(f=>`<option value="${esc(f.id)}" ${f.id===m.flag?'selected':''}>${esc(f.name)}</option>`).join('')}
            </select>
          </span>
        </div>
      </div>
    </div>
    <div class="action-bar">
      <button class="btn primary" id="dGen"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 6h16M4 12h16M4 18h10"/></svg>${t('gen_cr')}</button>
      ${m.has_audio===false
        /* audio deleted by retention: nothing to transcribe again (a disabled button does not
           always show its tooltip, hence the title on the wrapper) */
        ?`<span class="dis-tip" title="${esc(t('no_audio_tip'))}"><button class="btn" id="dRetry" disabled aria-describedby="dRetryWhy"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 12a8 8 0 1 1 2.5 5.8M4 20v-4h4"/></svg>${t('rerun_tr')}</button><span id="dRetryWhy" class="sr-only">${t('no_audio_tip')}</span></span>`
        :`<button class="btn" id="dRetry"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 12a8 8 0 1 1 2.5 5.8M4 20v-4h4"/></svg>${t('rerun_tr')}</button>`}
      <div class="spacer"></div>
      <div class="pop-wrap"><button class="btn" id="dShare" aria-haspopup="menu"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 12v7a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-7"/><path d="M12 15V3m0 0L8 7m4-4 4 4"/></svg>${t('share_export')}</button>
        <div class="menu" id="dMenu">
          <div class="menu-label">${t('menu_open')}</div>
          <button class="menu-item" data-open="${esc(m.path)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7a2 2 0 0 1 2-2h3l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z"/></svg><span class="mn">${t('meeting_folder')}</span></button>
          ${(d.cr_files||[]).map(f=>`<button class="menu-item" data-open="${esc(f.path)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 13l2 2 4-4"/></svg><span class="mn">${esc(f.name)}</span></button>`).join('')}
          ${(d.audio||[]).length?`<div class="menu-sep"></div><div class="menu-label">${t('menu_audio')}</div>`:''}
          ${(d.audio||[]).map(f=>`<button class="menu-item" data-open="${esc(f.path)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 12h1M8 8v8M12 5v14M16 8v8M19 12h1"/></svg><span class="mn">${esc(f.name)}</span></button>`).join('')}
          <div class="menu-sep"></div><div class="menu-label">${t('menu_for_claude')}</div>
          <button class="menu-item" id="dClaude"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 12h6M9 16h4"/></svg><span class="mn">${t('create_claude_dir')}</span></button>
        </div>
      </div>
    </div>
    <div class="tabs-wrap"><div class="tabs" id="tabs">
      <button class="tab active" data-tab="resume"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M5 4h14v16l-7-3-7 3z"/></svg>${t('tab_resume')}</button>
      <button class="tab" data-tab="transcript"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 6h16M4 10h16M4 14h12M4 18h8"/></svg>${t('tab_transcript')}${trParsed.turns.length?`<span class="pill">${trParsed.turns.length}</span>`:''}</button>
      <button class="tab" data-tab="cr"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 13l2 2 4-4"/></svg>${t('tab_cr')}<span class="pill">${(d.cr_files||[]).length}</span></button>
      <button class="tab" data-tab="captures"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="3" y="6" width="18" height="13" rx="2"/><circle cx="12" cy="12.5" r="3"/></svg>${t('tab_captures')}<span class="pill">${caps.length}</span></button>
      <button class="tab" data-tab="participants"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="9" cy="8" r="3"/><path d="M3 20a6 6 0 0 1 12 0"/><path d="M16 5a3 3 0 0 1 0 6M21 20a6 6 0 0 0-4-5.6"/></svg>${t('tab_participants')}<span class="pill">${att.length}</span></button>
      <button class="tab" data-tab="notes"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 4h12v16l-3-2-3 2-3-2-3 2z"/></svg>${t('tab_notes')}</button>
      <div class="tab-underline" id="tabU"></div>
    </div></div>

    <div class="panel active" data-panel="resume">
      <div class="section-title"><h2>${t('resume_heading')}</h2>${d.summary?`<button type="button" class="link-btn" id="dResumeRegen">${t('regenerate')}</button>`:''}</div>
      <div id="resumeBox">${d.summary?renderMarkdown(d.summary):(d.has_transcript?`<div class="empty">${t('no_summary_yet')}<br/><button class="btn primary" id="dResumeGen" style="margin-top:12px"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M18.4 5.6l-2.1 2.1M7.7 16.3l-2.1 2.1"/></svg>${t('gen_summary')}</button></div>`:`<div class="empty">${t('summary_after_tr')}</div>`)}</div>
    </div>

    <div class="panel" data-panel="transcript" id="trPanel"></div>

    <div class="panel" data-panel="cr">
      <div class="section-title"><h2>${t('cr_model_heading')}</h2><button type="button" class="link-btn" data-goto-settings="cr">${t('manage_templates')}</button></div>
      <div class="tpl-grid" id="tplGrid"></div>
      <div class="cr-gen-row">
        <label class="cr-lang" title="${t('cr_lang_title')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c2.6 2.7 2.6 15.3 0 18M12 3c-2.6 2.7-2.6 15.3 0 18"/></svg>
          <select class="select" id="crLang">
            <option value="auto">${t('lang_meeting')}</option>
            <option value="fr">${t('lang_fr')}</option>
            <option value="en">${t('lang_en')}</option>
            <option value="es">${t('lang_es')}</option>
            <option value="de">${t('lang_de')}</option>
          </select></label>
        <button class="btn primary" id="dGen2"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M18.4 5.6l-2.1 2.1M7.7 16.3l-2.1 2.1"/></svg>${t('gen_cr2')}</button>
      </div>
      <div class="cr-preview" id="crPreview"><div class="cr-empty"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 12h6M9 16h4"/></svg><div>${t('cr_loading')}</div></div></div>
      ${(d.cr_files||[]).length?`<div class="section-title" style="margin-top:18px"><h2>${t('files_generated')}</h2></div>${d.cr_files.map(f=>`<div class="file-row"><div class="fico"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 13l2 2 4-4"/></svg></div><div class="fn">${esc(f.name)}</div><button class="btn sm" data-open="${esc(f.path)}">${t('open')}</button></div>`).join('')}`:''}
    </div>

    <div class="panel" data-panel="captures">${caps.length?`<div class="cap-grid">${caps.map(c=>`<div class="cap" role="button" tabindex="0" data-open="${esc(c.path)}">${isImgData(c.dataurl)?`<img src="${esc(c.dataurl)}" alt="" loading="lazy">`:`<div style="aspect-ratio:16/9;display:grid;place-items:center;color:var(--ink-faint)">${t('preview_unavailable')}</div>`}<div class="ct">${esc(c.name)}</div><button class="cap-note" data-cap="${esc(c.name)}" title="${t('cap_note_title')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg></button></div>`).join('')}</div>`:`<div class="empty">${t('no_captures')}</div>`}</div>

    <div class="panel" data-panel="participants">
      ${att.length?`<div class="part-list">${att.map(a=>{
        const em=(d.emails&&Object.hasOwn(d.emails,a)&&d.emails[a])||'';
        return `<div class="part"><span class="avatar" style="background:${avColor(a)}">${esc(initials(a))}</span><div class="pinfo"><b>${esc(a)}</b><span class="${em?'':'none'}">${em?esc(em):t('email_none')}</span></div><button class="btn sm part-mail" data-name="${esc(a)}">${em?t('email_edit_btn'):t('email_add_btn')}</button></div>`;
      }).join('')}</div>
      <div class="callout" style="margin-top:14px"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="9"/><path d="M12 8v5M12 16h.01"/></svg><span>${t('participants_callout')}</span></div>`
      :`<div class="empty">${t('no_participants')}</div>`}
    </div>

    <div class="panel" data-panel="notes">
      <div class="section-title"><h2>${t('notes_heading')}</h2><button type="button" class="link-btn" id="notesSave" style="display:none">${t('save')}</button></div>
      <div id="notesView"></div>
      <textarea class="notes-editor" id="notesEdit" style="display:none" spellcheck="false"></textarea>
      <button class="btn" id="notesEditBtn" style="margin-top:12px"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg>${t('edit')}</button>
      <div style="margin-top:10px;font-size:12px;color:var(--ink-faint)">${t('notes_hint')}</div>
    </div>`;
  wireDetail(d,trParsed);
}

/* ---------- transcript: parsing + rendering by speaker ---------- */
function parseTranscript(txt){
  const turns=[];const lines=(txt||'').split(/\r?\n/);
  // Timestamp M:SS, MM:SS, MMM:SS (beyond 99 min) or H:MM:SS (long transcript format).
  const re=/^\[(\d{1,3}:\d{2}(?::\d{2})?)\]\s*(.+?)\s*:\s*$/;
  let cur=null;
  for(const ln of lines){
    const m=ln.match(re);
    if(m){cur={ts:m[1],spk:m[2],tx:''};turns.push(cur);}
    else if(cur&&ln.trim()){cur.tx+=(cur.tx?'\n':'')+ln.trim();}
  }
  return {turns:turns.filter(t=>t.tx)};
}
/* Unidentified diarized speaker: "Participant N" or "Participant speaker_N" (older
   transcripts). Shown as "Speaker N" with the identify button. */
const prettySpeaker=s=>{const m=(s||'').match(/^Participant speaker[_ ]?(\d+)$/i)||(s||'').match(/^Participant (\d+)$/);if(m)return{label:t('speaker_n',m[1]),unknown:true};if((s||'').toLowerCase()==='unknown')return{label:t('speaker_unknown'),unknown:true};return{label:s,unknown:false};};
function tsToSec(ts){const p=(ts||'').split(':').map(x=>parseInt(x,10)||0);if(p.length===3)return p[0]*3600+p[1]*60+p[2];if(p.length===2)return p[0]*60+p[1];return 0;}
function renderTranscriptPanel(d,parsed){
  const box=$('#trPanel');
  if(!d.has_transcript){box.innerHTML=`<div class="empty">${t('no_transcript_yet')}</div>`;return;}
  if(parsed.turns.length<2){box.innerHTML=`<div class="transcript-raw">${esc(d.transcript)}</div>`;return;}
  const speakers=[...new Set(parsed.turns.map(x=>x.spk))];
  const T_IDENTIFY=t('identify_speaker_title'), T_LISTEN=t('listen_passage');
  box.innerHTML=`
    <div class="transcript-tools">
      <span>${t('tab_transcript')} · ${parsed.turns.length} ${t('turns')} · ${speakers.length} ${plu(speakers.length,'speaker_sg','speaker_pl')}</span>
      <div class="spacer"></div>
      <label class="tsearch"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg><input id="trSearch" type="text" placeholder="${t('tr_search_ph')}"/></label>
      <button class="btn sm" id="trCopy"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V5a2 2 0 0 1 2-2h10"/></svg>${t('copy')}</button>
    </div>
    ${d.audio_url?`<div class="tr-player"><audio id="trFull" controls preload="metadata" src="${esc(d.audio_url)}"></audio><span class="tr-player-hint">${t('player_hint')}</span></div>`:''}
    <div class="transcript" id="trList">${parsed.turns.map(x=>{
      const sp=prettySpeaker(x.spk);
      return `<div class="tline" data-search="${esc((x.spk+' '+x.tx).toLowerCase())}">
        <div class="ts">${esc(x.ts)}</div>
        <div class="spk${sp.unknown?' unknown':''}"><span class="avatar" style="background:${sp.unknown?'var(--bg-sunken)':avColor(x.spk)};${sp.unknown?'color:var(--ink-faint)':''}">${sp.unknown?'?':esc(initials(x.spk))}</span><span class="nm">${esc(sp.label)}</span>${sp.unknown?`<button class="spk-id" data-spk="${esc(x.spk)}" title="${esc(T_IDENTIFY)}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg></button>`:''}</div>
        <div class="txt">${esc(x.tx)}</div>
        <button class="tline-play" data-sec="${tsToSec(x.ts)}" title="${esc(T_LISTEN)}"><svg viewBox="0 0 24 24" fill="none"><path d="M7 5v14l12-7z" fill="currentColor"/></svg></button>
      </div>`;}).join('')}</div>`;
  const trPath=d.meta.path;
  $('#trSearch').addEventListener('input',function(){
    const q=this.value.trim().toLowerCase();
    $$('#trList .tline').forEach(l=>l.style.display=(!q||l.dataset.search.includes(q))?'':'none');
  });
  $('#trCopy').onclick=async()=>{
    const txt=parsed.turns.map(x=>`[${x.ts}] ${x.spk} : ${x.tx}`).join('\n');
    try{await navigator.clipboard.writeText(txt);toast(t('transcript_copied'));}
    catch(e){const ta=document.createElement('textarea');ta.value=txt;document.body.appendChild(ta);ta.select();document.execCommand('copy');ta.remove();toast(t('transcript_copied'));}
  };
  // Identify an unknown speaker: renames all of their turns.
  $$('#trList .spk-id').forEach(b=>b.onclick=async(e)=>{
    e.stopPropagation();
    const old=b.dataset.spk;
    const name=await askText(t('identify_speaker_modal_title'),{sub:t('identify_speaker_sub'),label:t('speaker_name_label'),placeholder:t('speaker_name_ph'),okLabel:t('rename')});
    if(!name)return;
    const r=await api().rename_speaker(trPath,old,name);
    if(r&&r.ok){toast(t('speaker_identified'));openMeeting(trPath);}else toast(errText(r,'identify_fail'),'err');
  });
  // Listen to the passage: seeks the full-track player ~2 s before the turn (context);
  // without a mixdown, plays a short clip extracted by ffmpeg.
  const full=$('#trFull');
  $$('#trList .tline-play').forEach(b=>b.onclick=async()=>{
    const sec=parseFloat(b.dataset.sec)||0;
    $$('#trList .tline-play.playing').forEach(x=>x.classList.remove('playing'));
    if(full){
      b.classList.add('playing');
      try{full.currentTime=Math.max(0,sec-2);await full.play();}catch(e){}
      full.onended=full.onpause=()=>b.classList.remove('playing');
      return;
    }
    const au=$('#trAudio');
    b.classList.add('playing');
    try{
      const r=await api().audio_clip(trPath,sec);
      if(r&&r.ok&&r.dataurl){au.src=r.dataurl;au.onended=()=>b.classList.remove('playing');await au.play();}
      else{b.classList.remove('playing');toast(errText(r,'audio_unavailable'),'err');}
    }catch(e){b.classList.remove('playing');}
  });
  // Clicking a turn's timestamp seeks to that moment in the full track.
  if(full)$$('#trList .ts').forEach(el=>{
    el.style.cursor='pointer';el.title=t('seek_here');el.setAttribute('role','button');el.tabIndex=0;
    el.onclick=()=>{const b=el.parentElement.querySelector('.tline-play');const sec=b?parseFloat(b.dataset.sec)||0:0;
      try{full.currentTime=Math.max(0,sec-2);full.play();}catch(e){}};
  });
}

/* ---------- light markdown rendering (summary + .md minutes) ---------- */
/* Stack-based emphasis (not regex): LLM summaries nest bold and italic ("**… *word***"),
   which a simple \*\*([^*]+)\*\* regex cannot close, leaving raw "**" on screen. Each
   run of * first closes what is open (italic, then bold), then opens the rest; a run
   followed by whitespace stays literal; anything still open at the end of the line is
   closed cleanly. */
function inlineMd(s){
  s=esc(s);let out='',st=[];
  for(let i=0;i<s.length;){
    if(s[i]!=='*'){out+=s[i++];continue;}
    const rs=i;let n=0;while(s[i+n]==='*')n++;i+=n;
    while(n>0){
      const top=st[st.length-1];
      if(top==='i'&&n>=1){out+='</i>';st.pop();n--;}
      else if(top==='b'&&n>=2){out+='</b>';st.pop();n-=2;}
      else if(s[i]===undefined||/\s/.test(s[i])){
        // nothing open and whitespace follows: glued to a word = stray LLM emphasis (dropped);
        // between two whitespaces = intended asterisk (literal).
        if(!(rs>0&&!/\s/.test(s[rs-1])))out+='*'.repeat(n);
        n=0;
      }
      else if(n>=2){out+='<b>';st.push('b');n-=2;}
      else{out+='<i>';st.push('i');n--;}
    }
  }
  while(st.length)out+=st.pop()==='i'?'</i>':'</b>';
  return out;
}
function renderMarkdown(md){
  // .rich li is a flex container (::before bullet + content): the content of each
  // bullet MUST be wrapped in ONE <span class="li-t">, otherwise each <b>/<i>/text
  // becomes a separate flex item (columns + large gaps).
  const lines=(md||'').split(/\r?\n/);let html='',list=null;
  const flush=()=>{if(list){html+='<ul>'+list.map(x=>`<li${x.sub?' class="sub"':''}><span class="li-t">${x.t}</span></li>`).join('')+'</ul>';list=null;}};
  for(const raw of lines){
    const ln=raw.trim();
    if(!ln){flush();continue;}
    let m;
    if((m=ln.match(/^#{1,2}\s+(.*)/))){flush();html+=`<h3>${inlineMd(m[1])}</h3>`;}
    else if((m=ln.match(/^#{3,}\s+(.*)/))){flush();html+=`<h4>${inlineMd(m[1])}</h4>`;}
    else if((m=raw.match(/^(\s*)[-•*]\s+(.*)/))){(list=list||[]).push({t:inlineMd(m[2].trim()),sub:m[1].length>=2});}
    else if((m=raw.match(/^(\s*)\d+[.)]\s+(.*)/))){(list=list||[]).push({t:inlineMd(m[2].trim()),sub:m[1].length>=2});}
    else{flush();html+=`<p>${inlineMd(ln)}</p>`;}
  }
  flush();
  return `<div class="rich">${html}</div>`;
}

/* ---------- detail wiring ---------- */
function wireDetail(d,trParsed){
  const path=d.meta.path;
  function mvU(btn){const u=$('#tabU');if(!u||!btn)return;u.style.width=btn.offsetWidth+'px';u.style.transform=`translateX(${btn.offsetLeft}px)`;}
  function goTab(name){$$('.tab').forEach(t=>{t.classList.toggle('active',t.dataset.tab===name);t.setAttribute('aria-selected',String(t.dataset.tab===name));});$$('.panel').forEach(pp=>pp.classList.toggle('active',pp.dataset.panel===name));mvU($(`.tab[data-tab="${name}"]`));}
  $$('#tabs .tab').forEach(t=>t.onclick=()=>goTab(t.dataset.tab));
  $('#tabs').setAttribute('role','tablist');
  $$('#tabs .tab').forEach(b=>{b.setAttribute('role','tab');b.setAttribute('aria-selected',String(b.classList.contains('active')));});
  setTimeout(()=>mvU($('.tab.active')),30);

  renderTranscriptPanel(d,trParsed);

  /* minutes: text content */
  (async()=>{
    const pv=$('#crPreview');if(!pv)return;
    try{
      const cr=await api().read_cr_text(path);
      if(!cr||!cr.text){pv.innerHTML=`<div class="cr-empty"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/><path d="M9 12h6M9 16h4"/></svg><div>${t('no_cr_yet')}</div></div>`;return;}
      const top=`<div class="cr-top"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 3h9l4 4v14H6z"/></svg>${esc(cr.name)}<div class="spacer"></div><span class="badge done"><span class="d"></span>${t('ready')}</span></div>`;
      if(cr.kind==='md'){pv.innerHTML=top+`<div class="cr-body">${renderMarkdown(cr.text)}</div>`;}
      else if(cr.kind==='html'){
        pv.innerHTML=top+'<iframe class="cr-frame" sandbox=""></iframe>';
        pv.querySelector('iframe').srcdoc=cr.text;
      }else{pv.innerHTML=top+`<div class="cr-body"><pre style="white-space:pre-wrap;font:inherit;margin:0">${esc(cr.text)}</pre></div>`;}
    }catch(e){pv.innerHTML=`<div class="cr-empty">${t('cr_unreadable')}</div>`;}
  })();

  /* templates */
  const tg=$('#tplGrid');const tpls=META?.templates||[];let selT=META?.default_template||(tpls[0]&&tpls[0].id);
  const TIC={detailed:'<path d="M6 3h9l4 4v14H6z"/><path d="M9 12h6M9 16h4"/>',general:'<path d="M6 4h12v16l-3-2-3 2-3-2-3 2z"/>'};
  function drawT(){tg.innerHTML=tpls.map(tp=>`<div class="tpl ${tp.id===selT?'sel':''}" role="button" tabindex="0" aria-pressed="${tp.id===selT}" data-t="${esc(tp.id)}"><div class="ti"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round">${TIC[tp.base]||TIC.detailed}</svg></div><div class="tbody"><h4>${esc(tp.name)}</h4><p>${tp.base==='general'?t('tpl_general'):t('tpl_detailed')}${tp.instructions?t('tpl_custom_instr'):''}</p></div><div class="check"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"><path d="M5 12l5 5 9-10"/></svg></div></div>`).join('');$$('.tpl',tg).forEach(x=>x.onclick=()=>{selT=x.dataset.t;drawT();});}
  drawT();
  const clSel=$('#crLang');
  if(clSel){clSel.value=(META&&META.settings&&META.settings.cr_out_lang)||'auto';
    let clPrev=clSel.value;
    clSel.onchange=async()=>{const v=clSel.value;
      if(await saveSetting('cr_out_lang',v)){clPrev=v;if(META&&META.settings)META.settings.cr_out_lang=v;}
      else{clSel.value=clPrev;toast(t('setting_save_fail'),'err');}};}
  async function gen(){const cl=$('#crLang');const lang=cl?cl.value:'auto';
    let ok=false;try{ok=await api().generate(path,selT,lang);}catch(e){}
    toast(ok?t('gen_cr_toast'):t('gen_cr_fail'),ok?undefined:'err');
    if(ok)watchMeeting(path,'cr');}
  $('#dGen').onclick=()=>{goTab('cr');gen();};
  $('#dGen2').onclick=gen;
  const dr=$('#dRetry');
  if(dr&&!dr.disabled)dr.onclick=async()=>{let ok=false;try{ok=await api().retranscribe(path);}catch(e){}
    toast(ok?t('rerun_tr_toast'):t('rerun_tr_fail'),ok?undefined:'err');};
  const gts=$('[data-goto-settings]');if(gts)gts.onclick=()=>{showView('settings');setTimeout(()=>{const c=$('#set-cr');if(c)c.scrollIntoView({behavior:'smooth'});},80);};

  /* share */
  const sb=$('#dShare'),mn=$('#dMenu');
  sb.onclick=e=>{e.stopPropagation();mn.classList.toggle('open');sb.setAttribute('aria-expanded',String(mn.classList.contains('open')));};
  $$('[data-open]',$('#detailPage')).forEach(b=>b.onclick=e=>{e.stopPropagation();openPath(b.dataset.open);});
  // note linked to a capture (Captures tab)
  $$('.cap-note',$('#detailPage')).forEach(b=>b.onclick=async(e)=>{
    e.stopPropagation();
    const name=b.dataset.cap;
    const txt=await askText(t('cap_note_modal_title'),{sub:name,label:t('note_label'),placeholder:t('note_ph'),okLabel:t('add')});
    if(!txt)return;
    let ok=false;try{ok=await api().add_capture_note(path,name,txt);}catch(e){}
    toast(ok?t('cap_note_added'):t('add_fail'),ok?undefined:'err');
  });
  const dc=$('#dClaude');
  if(dc)dc.onclick=async()=>{mn.classList.remove('open');toast(t('claude_creating'));
    const r=await api().export_claude(path);
    if(r&&r.ok){toast(t('claude_created'));openPath(r.folder);}else toast(errText(r,'export_fail'),'err');};

  /* rename + folder */
  $('#dRename').onclick=async()=>{
    const nn=await askText(t('rename_meeting_title'),{label:t('title_label'),value:d.meta.name,okLabel:t('rename')});
    if(!nn||nn===d.meta.name)return;
    let ok=false;try{ok=await api().rename_session(path,nn);}catch(e){}
    if(!ok){toast(t('rename_fail'),'err');return;}
    toast(t('meeting_renamed'));ALL_CACHE=[];openMeeting(path);
  };
  const fb=$('#dFolder');if(fb)fb.onclick=()=>openPath(path);
  const rf=$('#dRefresh');if(rf)rf.onclick=()=>{ALL_CACHE=[];openMeeting(path);};
  const ms=$('#dMission');
  if(ms){let msPrev=ms.value;ms.onchange=async()=>{let ok=false;try{ok=await api().set_session_flag(path,ms.value);}catch(e){}
    if(!ok){ms.value=msPrev;toast(t('folder_update_fail'),'err');return;}
    msPrev=ms.value;toast(t('folder_updated'));ALL_CACHE=[];};}

  /* summary */
  async function genResume(){
    const box=$('#resumeBox');
    if(box)box.innerHTML=`<div class="empty"><span class="spinner dark"></span>&nbsp; ${t('gen_summary_toast')}</div>`;
    let r=null;try{r=await api().generate_summary(path);}catch(e){r={ok:false,error:String(e&&e.message||e)};}
    if(r&&r.ok){toast(t('summary_generated'));openMeeting(path);}
    else{const msg=errText(r,'summary_fail');toast(msg,'err');if(box)box.innerHTML=`<div class="empty">${esc(msg)}<br/><button class="btn" id="dResumeGen" style="margin-top:12px">${t('retry')}</button></div>`;const rr=$('#dResumeGen');if(rr)rr.onclick=genResume;}
  }
  const rgBtn=$('#dResumeGen');if(rgBtn)rgBtn.onclick=genResume;
  const rgLink=$('#dResumeRegen');if(rgLink)rgLink.onclick=genResume;

  /* participant e-mails (global address book) */
  $$('.part-mail').forEach(b=>b.onclick=async()=>{
    const nm=b.dataset.name;const cur=(d.emails&&Object.hasOwn(d.emails,nm)&&d.emails[nm])||'';
    const em=await modal({title:t('email_modal_title',nm),sub:t('email_modal_sub'),okLabel:t('save'),
      body:`<label>${t('email_label')}</label><input type="email" id="mInput" value="${esc(cur)}" placeholder="${t('email_ph')}"/>`,
      collect:h=>h.querySelector('#mInput').value.trim()});
    if(em===null)return;
    let ok=false;try{ok=await api().set_attendee_email(path,nm,em);}catch(e){}
    if(!ok){toast(t('email_save_fail'),'err');return;}
    toast(em?t('email_saved'):t('email_removed'));
    openMeeting(path);
  });

  /* notes */
  renderNotes(d.notes);
  const ed=$('#notesEdit'),vw=$('#notesView'),eb=$('#notesEditBtn'),sv=$('#notesSave');
  eb.onclick=()=>{
    const on=ed.style.display==='none';
    ed.style.display=on?'block':'none';vw.style.display=on?'none':'block';sv.style.display=on?'':'none';
    if(on){ed.value=d.notes||'';ed.focus();}
    eb.innerHTML=on?`<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M5 12l5 5 9-11"/></svg>${t('preview')}`:`<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg>${t('edit')}`;
  };
  sv.onclick=async()=>{
    if(ed.style.display==='none')return;
    let ok=false;try{ok=await api().write_notes(path,ed.value);}catch(e){}
    if(!ok){toast(t('notes_save_fail'),'err');return;}   // the text stays in the editor: nothing is lost
    d.notes=ed.value;renderNotes(d.notes);toast(t('notes_saved'));
  };
}
function renderNotes(md){
  const view=$('#notesView');if(!view)return;
  const lines=(md||'').split('\n').filter(l=>l.trim().startsWith('-'));
  if(!lines.length){view.innerHTML=`<div class="empty">${t('no_notes')}</div>`;return;}
  view.innerHTML='<div class="moments">'+lines.map(l=>{
    let t=l.replace(/^\s*-\s*/,'');let ts='';const mt=t.match(/^\[([^\]]*)\]\s*/);if(mt){ts=mt[1];t=t.slice(mt[0].length);}
    const flag=t.startsWith('⚑');if(flag)t=t.replace(/^⚑\s*/,'');
    return `<div class="moment${flag?' flag':''}"><div class="m-ts">${flag?'⚑ ':''}${esc(ts)}</div><div class="m-body">${esc(t)}</div></div>`;
  }).join('')+'</div>';
}

/* ============================== settings ============================== */
/* Bounds also checked on the native side (Bridge.cs, SettingRules): the page never sends
   a value the bridge would refuse. */
const RET_MIN={audio_retention_days:1,failed_audio_retention_days:7}, RET_MAX=3650;
const SET_SECTIONS=[
  {k:'compte',t:'set_sec_compte',ic:'<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>'},
  {k:'enreg',t:'set_sec_enreg',ic:'<path d="M12 2a4 4 0 0 1 4 4v5a4 4 0 0 1-8 0V6a4 4 0 0 1 4-4z"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/>'},
  {k:'transc',t:'set_sec_transc',ic:'<path d="M4 6h16M4 12h16M4 18h10"/>'},
  {k:'vocab',t:'set_sec_vocab',ic:'<path d="M4 5a2 2 0 0 1 2-2h13v16H6a2 2 0 0 0-2 2z"/><path d="M8 7h7M8 11h5"/>'},
  {k:'cr',t:'set_sec_cr',ic:'<path d="M6 3h9l4 4v14H6z"/><path d="M9 13l2 2 4-4"/>'},
  {k:'integ',t:'set_sec_integ',ic:'<path d="M9 15l6-6M10 6l1-1a4 4 0 0 1 6 6M14 18l-1 1a4 4 0 0 1-6-6"/>'},
  {k:'stock',t:'set_sec_stock',ic:'<ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v6c0 1.7 3.6 3 8 3s8-1.3 8-3V6"/><path d="M4 12v6c0 1.7 3.6 3 8 3s8-1.3 8-3v-6"/>'},
  {k:'gen',t:'set_sec_gen',ic:'<circle cx="12" cy="12" r="3"/><path d="M12 3v3M12 18v3M3 12h3M18 12h3"/>'},
];
/* Each settings field gets its row label as accessible name. */
function labelSettings(){
  $$('#settingsBody .set-item, .set-item').forEach(it=>{
    const lb=it.querySelector('.lbl b');if(!lb)return;
    it.querySelectorAll('input,select,textarea').forEach(f=>{if(!f.hasAttribute('aria-label')&&!f.labels?.length)f.setAttribute('aria-label',lb.textContent.trim());});
  });
}
function renderSettings(){
  const nav=$('#setNav');
  nav.innerHTML=SET_SECTIONS.map((s,i)=>`<button class="${i===0?'active':''}" data-sec="${s.k}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round">${s.ic}</svg>${t(s.t)}</button>`).join('');
  $$('#setNav button').forEach(b=>b.onclick=()=>{$$('#setNav button').forEach(x=>x.classList.remove('active'));b.classList.add('active');const c=$('#set-'+b.dataset.sec);if(c)c.scrollIntoView({behavior:'smooth',block:'start'});});
  const s=META.settings;const c=$('#setContent');
  /* accessible switch: role="switch", focusable, Enter/Space (global handler);
     its aria-label is taken from the row label in wireSettings() */
  const sw=(on,attrs)=>`<span class="toggle ${on?'on':''}" role="switch" tabindex="0" aria-checked="${!!on}" ${attrs}></span>`;
  const tog=(k,on)=>sw(on,`data-set="${k}"`);
  const seg=(k,val,opts)=>`<div class="seg" data-seg="${k}">${opts.map(o=>`<button class="${val===o[0]?'active':''}" aria-pressed="${val===o[0]}" data-val="${o[0]}">${o[1]}</button>`).join('')}</div>`;
  /* per-task model picker: <select> filled later by loadModelLists() from list_models(provider);
     "Other…" reveals a free-text field; kind = 'transcribe' | 'chat' (chat models get probed on change) */
  const modelSel=(prov,key,cur,kind)=>`<div class="model-pick" data-prov="${prov}" data-key="${key}" data-kind="${kind}" data-cur="${esc(cur)}"><span class="model-free" data-model-freetag ${isFreeModel(prov,cur)?'':'style="display:none"'}>Free</span><select class="select" data-model-sel><option value="${esc(cur)}" selected>${esc(cur)}</option><option value="__other">${t('model_other')}</option></select><div class="field" data-model-freebox style="display:none"><input data-model-free maxlength="200" spellcheck="false" value="${esc(cur)}" placeholder="${t('model_free_ph')}"></div><span class="model-ind" data-model-ind>${t('model_loading')}</span></div>`;
  const themeVal=(s.ui_theme==='dark')?'dark':(s.ui_theme==='light')?'light':'system';
  const fmts=Array.isArray(s.cr_formats)&&s.cr_formats.length?s.cr_formats:['eml'];
  const showModels=modelDetailsOn();
  c.innerHTML=`
  <div class="set-card" id="set-compte"><h3>${t('card_account')}</h3>
    <div class="set-item"><div class="lbl"><b>${t('set_name')}</b><span>${t('set_name_sub')}</span></div><div class="field" style="max-width:260px;flex:1"><input id="setUserName" maxlength="200" value="${esc(s.user_name||'')}" placeholder="${t('name_ph')}"></div></div>
  </div>
  <div class="set-card" id="set-enreg"><h3>${t('card_recording')}</h3>
    <div class="set-item"><div class="lbl"><b>${t('set_detect')}</b><span>${t('set_detect_sub')}</span></div>${tog('auto_detect',s.auto_detect)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_autorecord')}</b><span>${t('set_autorecord_sub')}</span></div>${sw(s.auto_record,'id="autoRecTog"')}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_autoshot')}</b><span>${t('set_autoshot_sub')}</span></div>${tog('auto_screenshot',s.auto_screenshot)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_teamsnames')}</b><span id="teamsNamesStatus">${META.teams_names_ready?t('set_teamsnames_on'):t('set_teamsnames_off')}</span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_capture_area')}</b><span>${t('set_capture_area_sub')}</span></div>${seg('capture_area',s.capture_area||'teams',[['teams',t('caparea_teams')],['screen',t('caparea_screen')]])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_hotkey')}</b><span>${t('set_hotkey_sub')}</span></div><div style="display:flex;align-items:center;gap:10px">${tog('hotkey_enabled',s.hotkey_enabled!==false)}<div class="field" style="max-width:150px"><input id="hotkeyInput" value="${esc(s.hotkey||'Ctrl+Alt+R')}" readonly style="text-align:center;cursor:pointer"></div></div></div>
  </div>
  <div class="set-card" id="set-transc"><h3>${t('card_transc')}</h3>
    <div class="set-item"><div class="lbl"><b>${t('set_transc_prov')}</b><span class="prov-sum" id="trProvSum">${provSummary('transcribe')}</span></div><button class="btn sm" data-goto="integ">${t('configure')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('set_trlang')}</b><span>${t('set_trlang_sub')}</span></div>${seg('transcription_lang',s.transcription_lang||'auto',[['auto',t('seg_auto')],['fr','Français'],['en','English']])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_autotr')}</b><span>${t('set_autotr_sub')}</span></div>${tog('auto_transcribe',s.auto_transcribe)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_llm')}</b><span>${t('set_llm_sub')}</span></div>${tog('postprocess_llm',s.postprocess_llm)}</div>
  </div>
  <div class="set-card" id="set-vocab"><h3>${t('card_vocab')}</h3>
    <div class="set-item" style="display:block">
      <div class="lbl"><b>${t('set_vocab')}</b><span>${t('set_vocab_sub')}<code style="font-family:var(--font-m);font-size:11px;background:var(--bg-sunken);padding:1px 5px;border-radius:5px">stirco|stir co=&gt;SteerCo</code></span></div>
      <div style="display:flex;align-items:center;gap:10px;margin-top:12px;flex-wrap:wrap">
        <label for="vocabMission" style="font-size:13px;font-weight:500">${t('vocab_scope')}</label>
        <select class="select" id="vocabMission"><option value="">${t('vocab_scope_all')}</option>${(META.flags||[]).map(f=>`<option value="${esc(f.id)}">${esc(f.name)}</option>`).join('')}</select>
      </div>
      <span style="display:block;margin-top:6px;font-size:12px;color:var(--ink-faint)">${t('vocab_scope_hint')}</span>
      <textarea class="notes-editor" id="vocabText" spellcheck="false" style="min-height:180px;margin-top:12px" placeholder="${t('loading')}"></textarea>
      <div style="display:flex;gap:10px;margin-top:12px;flex-wrap:wrap">
        <button class="btn primary" id="vocabSave"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M5 4h11l3 3v13H5z"/><path d="M8 4v5h7"/></svg>${t('save')}</button>
        <button class="btn" id="vocabImport"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v12m0 0-4-4m4 4 4-4M4 21h16"/></svg>${t('import_file')}</button>
        <button class="btn" id="vocabPrompt"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>${t('vocab_prompt_btn')}</button>
      </div>
    </div>
  </div>
  <div class="set-card" id="set-cr"><h3>${t('card_cr')}</h3>
    <div class="set-item"><div class="lbl"><b>${t('set_cr_prov')}</b><span class="prov-sum" id="crProvSum">${provSummary('cr')}</span></div><button class="btn sm" data-goto="integ">${t('configure')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('set_autocr')}</b><span>${t('set_autocr_sub')}</span></div>${tog('auto_minutes',s.auto_minutes)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_crlang')}</b><span>${t('set_crlang_sub')}</span></div>${seg('cr_out_lang',s.cr_out_lang||'auto',[['auto',t('seg_auto')],['fr','FR'],['en','EN'],['es','ES'],['de','DE']])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_formats')}</b><span>${t('set_formats_sub')}</span></div>
      <div class="checks" id="fmtChecks">${['eml','md','docx'].map(f=>`<span class="checkchip ${fmts.includes(f)?'on':''}" role="checkbox" tabindex="0" aria-checked="${fmts.includes(f)}" data-fmt="${f}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"><path d="M5 12l5 5 9-10"/></svg>.${f}</span>`).join('')}</div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_deftpl')}</b><span>${t('set_deftpl_sub')}</span></div><select class="select" id="setDefTpl">${(META.templates||[]).map(tp=>`<option value="${esc(tp.id)}" ${tp.id===META.default_template?'selected':''}>${esc(tp.name)}</option>`).join('')}</select></div>
    <div id="tplManager"></div>
    <div class="set-item"><div class="lbl"><b>${t('set_newtpl')}</b><span>${t('set_newtpl_sub')}</span></div><button class="btn" id="addTplBtn"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>${t('create_tpl')}</button></div>
  </div>
  <div class="set-card${showModels?'':' models-hidden'}" id="set-integ"><h3>${t('card_prov')}</h3>
    <div class="set-item"><div class="lbl"><span style="margin-top:0">${t('prov_intro')}</span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_model_details')}</b><span>${t('set_model_details_sub')}</span></div>${sw(showModels,'id="modelDetailsTog"')}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_transc_prov')}</b><span>${t('set_transc_prov_sub')}</span></div>${seg('transcription_provider',s.transcription_provider||'mistral',[['mistral',t('prov_voxtral')],['gemini',t('prov_gemini')],['cloudflare',t('prov_cloudflare')]])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_cr_prov')}</b><span>${t('set_cr_prov_sub')}</span></div>${seg('cr_provider',s.cr_provider||'mistral',[['mistral',t('prov_mistral')],['gemini',t('prov_gemini')],['cloudflare',t('prov_cloudflare')],['openrouter',t('prov_openrouter')]])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_autofb')}</b><span>${t('set_autofb_sub')}</span></div>${tog('auto_fallback_provider',s.auto_fallback_provider===true)}</div>
    <div class="prov-head"><div class="plogo" style="background:#ff7000">M</div><div><b>${t('prov_head_mistral')}</b><span>${t('prov_head_mistral_sub')}</span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_key')}</b><span id="keyStatus">${META.key_present?t('key_set'):t('key_absent')}</span></div><div class="field" style="max-width:340px;flex:1"><input id="keyInput" type="password" placeholder="${t('key_ph')}"><button class="btn primary" id="saveKey">${t('save')}</button></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_testkey')}</b><span>${t('set_testkey_sub')}</span><span class="prov-status" id="keyTestStatus">${t('key_test_pending')}</span></div><button class="btn" id="testKey">${t('test')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('model_transc')}</b><span>${t('model_transc_sub')}</span></div>${modelSel('mistral','mistral_transcribe_model',s.mistral_transcribe_model||'voxtral-mini-2602','transcribe')}</div>
    <div class="set-item"><div class="lbl"><b>${t('model_cr')}</b><span>${t('model_cr_sub')}</span></div>${modelSel('mistral','mistral_cr_model',s.mistral_cr_model||'ministral-8b-latest','chat')}</div>
    <div class="set-item"><div class="lbl"><b>${t('model_pp')}</b><span>${t('model_pp_sub')}</span></div>${modelSel('mistral','postprocess_model',s.postprocess_model||'ministral-8b-latest','chat')}</div>
    <div class="prov-head"><div class="plogo" style="background:#4285f4">G</div><div><b>${t('prov_head_gemini')}</b><span>${t('prov_head_gemini_sub')}</span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_gkey')}</b><span id="gkeyStatus">${META.google_key_present?t('key_set'):t('key_absent')}</span></div><div class="field" style="max-width:340px;flex:1"><input id="gkeyInput" type="password" placeholder="${t('gkey_ph')}"><button class="btn primary" id="saveGkey">${t('save')}</button></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_gtestkey')}</b><span>${t('set_gtestkey_sub')}</span><span class="prov-status" id="gkeyTestStatus">${t('key_test_pending')}</span></div><button class="btn" id="testGkey">${t('test')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('gmodel_transc')}</b><span>${t('gmodel_transc_sub')}</span></div>${modelSel('gemini','gemini_transcribe_model',s.gemini_transcribe_model||'gemini-3.6-flash','transcribe')}</div>
    <div class="set-item"><div class="lbl"><b>${t('gmodel_cr')}</b><span>${t('gmodel_cr_sub')}</span></div>${modelSel('gemini','gemini_cr_model',s.gemini_cr_model||'gemini-3.6-flash','chat')}</div>
    <div class="prov-head"><div class="plogo" style="background:#f6821f">C</div><div><b>${t('prov_head_cloudflare')}</b><span>${t('prov_head_cloudflare_sub')}</span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_cacct')}</b><span>${t('set_cacct_sub')}</span></div><div class="field" style="max-width:340px;flex:1"><input id="cfAcctInput" maxlength="64" value="${esc(s.cloudflare_account_id||'')}" placeholder="${t('cacct_ph')}" spellcheck="false"></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_ckey')}</b><span id="ckeyStatus">${META.cloudflare_key_present?t('key_set'):t('key_absent')}</span></div><div class="field" style="max-width:340px;flex:1"><input id="ckeyInput" type="password" placeholder="${t('ckey_ph')}"><button class="btn primary" id="saveCkey">${t('save')}</button></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_ctestkey')}</b><span>${t('set_ctestkey_sub')}</span><span class="prov-status" id="ckeyTestStatus">${t('key_test_pending')}</span></div><button class="btn" id="testCkey">${t('test')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('cmodel_transc')}</b><span>${t('cmodel_transc_sub')}</span></div>${modelSel('cloudflare','cloudflare_transcribe_model',s.cloudflare_transcribe_model||'@cf/openai/whisper-large-v3-turbo','transcribe')}</div>
    <div class="set-item"><div class="lbl"><b>${t('cmodel_cr')}</b><span>${t('cmodel_cr_sub')}</span></div>${modelSel('cloudflare','cloudflare_cr_model',s.cloudflare_cr_model||'@cf/meta/llama-3.3-70b-instruct-fp8-fast','chat')}</div>
    <div class="prov-head"><div class="plogo" style="background:#6467f2">O</div><div><b>${t('prov_head_openrouter')}</b><span>${t('prov_head_openrouter_sub')} <a href="https://openrouter.ai/keys" target="_blank" rel="noopener" style="color:var(--accent)">openrouter.ai/keys</a></span></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_okey')}</b><span id="okeyStatus">${META.openrouter_key_present?t('key_set'):t('key_absent')}</span></div><div class="field" style="max-width:340px;flex:1"><input id="okeyInput" type="password" placeholder="${t('okey_ph')}"><button class="btn primary" id="saveOkey">${t('save')}</button></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_otestkey')}</b><span>${t('set_otestkey_sub')}</span><span class="prov-status" id="okeyTestStatus">${t('key_test_pending')}</span></div><button class="btn" id="testOkey">${t('test')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('omodel_cr')}</b><span>${t('omodel_cr_sub')}</span></div>${modelSel('openrouter','openrouter_cr_model',s.openrouter_cr_model||'google/gemma-4-31b-it:free','chat')}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_ornodc')}</b><span>${t('set_ornodc_sub')}</span></div>${tog('openrouter_deny_data_collection',s.openrouter_deny_data_collection===true)}</div>
    <div class="integ" style="border-top:1px solid var(--line)"><div class="ilogo" style="background:#6264a7">T</div><div class="iinfo"><b>Microsoft Teams</b><span>${t('integ_teams_sub')}</span></div><button class="btn sm" id="importTeams2">${t('import_transcript')}</button></div>
  </div>
  <div class="set-card" id="set-stock"><h3>${t('card_stock')}</h3>
    <div class="set-item"><div class="lbl"><span style="margin-top:0">${t('stock_intro')}</span></div></div>
    <div class="set-item" style="display:block"><div id="stockUse" class="stock-use">${t('loading')}</div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_retention')}</b><span>${t('set_retention_sub')}</span></div><div class="field" style="max-width:110px"><input id="retDays" type="number" min="0" step="1" value="${parseInt(s.audio_retention_days,10)||0}"></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_failret')}</b><span>${t('set_failret_sub')}</span></div><div class="field" style="max-width:110px"><input id="failRetDays" type="number" min="0" step="1" value="${Number.isFinite(parseInt(s.failed_audio_retention_days,10))?parseInt(s.failed_audio_retention_days,10):30}"></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_keepwav')}</b><span>${t('set_keepwav_sub')}</span></div>${tog('keep_original_wav',s.keep_original_wav)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_sweep')}</b><span id="sweepStatus">${t('set_sweep_sub')}</span></div><button class="btn" id="sweepBtn">${t('sweep_now')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('set_recdir')}</b><span id="recDirPath2">${esc(META.rec_dir||'')}</span></div><div style="display:flex;gap:8px"><button class="btn sm" id="openRec3">${t('open')}</button></div></div>
  </div>
  <div class="set-card" id="set-gen"><h3>${t('card_gen')}</h3>
    <div class="set-item"><div class="lbl"><b>${t('set_theme')}</b><span>${t('set_theme_sub')}</span></div><div class="seg" data-theme-seg>${[['light',t('theme_light')],['dark',t('theme_dark')],['system',t('theme_system')]].map(o=>`<button class="${themeVal===o[0]?'active':''}" aria-pressed="${themeVal===o[0]}" data-val="${o[0]}">${o[1]}</button>`).join('')}</div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_applang')}</b><span>${t('set_applang_sub')}</span></div>${seg('app_lang',s.app_lang,[['fr','Français'],['en','English']])}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_autostart')}</b><span>${t('set_autostart_sub')}</span></div>${sw(META.autostart,'id="autostartTog"')}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_recdir')}</b><span id="recDirPath">${esc(META.rec_dir||'')}</span></div><div style="display:flex;gap:8px"><button class="btn sm" id="changeRec">${t('change')}</button><button class="btn sm" id="openRec2">${t('open')}</button></div></div>
    <div class="set-item"><div class="lbl"><b>${t('set_autocheck')}</b><span>${t('set_autocheck_sub')}</span></div>${tog('update_auto',s.update_auto!==false)}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_checknow')}</b><span id="updStatus"></span></div><button class="btn sm" id="checkUpd">${t('check')}</button>${META.has_backup?`<button class="btn sm" id="rollbackBtn">${t('prev_version')}</button>`:''}</div>
    <div class="set-item"><div class="lbl"><b>${t('set_help')}</b><span>${t('set_help_sub')}</span></div><button class="btn sm" id="helpBtn">${t('open_help')}</button></div>
    <div class="set-item"><div class="lbl"><b>${t('set_version')}</b><span>Echo</span></div><span style="font-weight:600">${esc(META.version)}</span></div>
  </div>`;
  renderTplManager();
  wireSettings();
  loadModelLists();
}
/* ── Which engine does what, shown where the setting is NOT ─────────────────
   The provider is chosen in one place only (the Providers & models card). The
   Transcription and Minutes cards just state what is in force, engine AND model,
   and link back to it. */
/* "Show model details" switch of the Providers card: a UI preference only (this browser
   profile), off by default. Storage can be missing or blocked, hence the try/catch. */
const MODEL_DETAILS_KEY='echo.showModelDetails';
function modelDetailsOn(){try{return localStorage.getItem(MODEL_DETAILS_KEY)==='1';}catch(e){return false;}}
function setModelDetails(on){try{localStorage.setItem(MODEL_DETAILS_KEY,on?'1':'0');}catch(e){}}
function provName(id){return {mistral:'Mistral',gemini:'Gemini',cloudflare:'Cloudflare',openrouter:'OpenRouter'}[id]||'Mistral';}
function provSummary(kind){
  const s=META.settings||{};
  const id=(kind==='cr'?s.cr_provider:s.transcription_provider)||'mistral';
  const model=kind==='cr'
    ? (id==='gemini'?s.gemini_cr_model:id==='cloudflare'?s.cloudflare_cr_model:id==='openrouter'?s.openrouter_cr_model:s.mistral_cr_model)
    : (id==='gemini'?s.gemini_transcribe_model:id==='cloudflare'?s.cloudflare_transcribe_model:s.mistral_transcribe_model);
  return esc(provName(id))+(model?' · '+esc(model):'');
}
function refreshProvSummaries(){
  const a=$('#trProvSum');if(a)a.innerHTML=provSummary('transcribe');
  const b=$('#crProvSum');if(b)b.innerHTML=provSummary('cr');
}
/* Short "✓ saved" next to a control that just wrote a setting: a silent save is
   indistinguishable from a save that did not happen. */
function flashSaved(el){
  if(!el)return;
  let tag=el.parentElement&&el.parentElement.querySelector('.saved-tag');
  if(!tag){tag=document.createElement('span');tag.className='saved-tag';(el.parentElement||el).appendChild(tag);}
  tag.textContent='✓ '+t('saved');tag.style.opacity='1';
  clearTimeout(tag._t);tag._t=setTimeout(()=>{tag.style.opacity='0';},2200);
}

/* ── Storage page ──────────────────────────────────────────────────────────── */
function human(b){
  b=Number(b)||0;
  const u=LANG==='en'?['GB','MB','KB','B']:['Go','Mo','Ko','o'];
  if(b>=1073741824)return (b/1073741824).toFixed(b>=10737418240?0:1)+' '+u[0];
  if(b>=1048576)return Math.round(b/1048576)+' '+u[1];
  if(b>=1024)return Math.round(b/1024)+' '+u[2];
  return b+' '+u[3];
}
async function loadStorage(){
  const box=$('#stockUse');if(!box)return;
  let r=null;
  try{r=await api().storage_stats();}catch(e){box.textContent=String(e);return;}
  if(!r){box.textContent='';return;}
  const bar=(label,val,cls)=>r.total>0&&val>0
    ? `<div class="stock-row"><span class="stock-dot ${cls}"></span><span class="stock-lab">${label}</span><span class="stock-val">${human(val)}</span></div>` : '';
  const rows=(r.heaviest||[]).map(h=>
    `<div class="stock-sess"><span class="stock-name" title="${esc(h.name)}">${esc(h.name)}</span>`
    +`${h.has_tr?'':`<span class="chip-warn sm">${t('stock_notr')}</span>`}`
    +`<span class="stock-val">${human(h.bytes)}</span></div>`).join('');
  box.innerHTML=
     `<div class="stock-total">${human(r.total)}<span>${t('stock_total').replace('{n}',r.sessions)}</span></div>`
    +`<div class="stock-bars">${bar(t('stock_raw'),r.raw,'raw')}${bar(t('stock_arch'),r.archive,'arch')}${bar(t('stock_mix'),r.mixdown,'mix')}${bar(t('stock_other'),r.other,'other')}</div>`
    +(r.untranscribed>0?`<div class="stock-note">${t('stock_untr').replace('{n}',r.untranscribed).replace('{size}',human(r.untranscribed_bytes))}</div>`:'')
    +(r.reclaimable>0?`<div class="stock-note ok">${t('stock_recl').replace('{size}',human(r.reclaimable))}</div>`:'')
    +(rows?`<div class="stock-list"><b>${t('stock_heaviest')}</b>${rows}</div>`:'');
  const st=$('#sweepStatus');
  if(st&&r.reclaimable<=0)st.textContent=t('sweep_nothing');
}

/* Models usable on the providers' free plans. Mistral: on a free key, mistral-small/medium
   answer 429 (0 req/min allowance). Cloudflare: within the
   daily free Workers AI allocation. Gemini: the flash family is in the Google AI Studio free
   quota. OpenRouter: the catalogue itself says which models cost nothing (list_models "free",
   remembered per provider in FREE_LISTED). Shown as a "Free" tag in the pickers. */
const FREE_MODELS={
  mistral:['ministral-8b-latest','ministral-3b-latest','open-mistral-nemo','voxtral-mini-latest','voxtral-mini-2602'],
  cloudflare:['@cf/openai/whisper-large-v3-turbo','@cf/meta/llama-3.3-70b-instruct-fp8-fast'],
};
const FREE_LISTED={};
function isFreeModel(prov,id){
  if(prov==='gemini')return /flash/i.test(id||'');
  return (FREE_MODELS[prov]||[]).includes(id)||!!(FREE_LISTED[prov]&&FREE_LISTED[prov].has(id));
}
function showFreeTag(p,id){const tg=$('[data-model-freetag]',p);if(tg)tg.style.display=isFreeModel(p.dataset.prov,id)?'':'none';}
/* ── Providers & models: fill the per-task <select>s from list_models(provider) ──
   On failure (no key, network) the picker degrades to a free-text field with a hint. */
async function loadModelLists(onlyProv){
  const picks=$$('.model-pick').filter(p=>!onlyProv||p.dataset.prov===onlyProv);
  const provs=[...new Set(picks.map(p=>p.dataset.prov))];
  for(const prov of provs){
    let r=null;
    try{r=await api().list_models(prov);}catch(e){r={ok:false,models:[],msg:String(e)};}
    picks.filter(p=>p.dataset.prov===prov).forEach(p=>fillModelPick(p,r));
  }
}
function fillModelPick(p,r){
  const sel=$('[data-model-sel]',p),box=$('[data-model-freebox]',p),inp=$('[data-model-free]',p),ind=$('[data-model-ind]',p);
  const cur=p.dataset.cur||'';
  if(!r||!r.ok){
    sel.style.display='none';box.style.display='';inp.value=cur;
    ind.className='model-ind';ind.textContent=(r&&r.msg)||t('model_nolist');
    return;
  }
  const kind=p.dataset.kind,prov=p.dataset.prov;
  FREE_LISTED[prov]=new Set((r.models||[]).filter(m=>m.free).map(m=>m.id));
  const ids=(r.models||[]).filter(m=>kind==='transcribe'?m.transcribe:m.chat).map(m=>m.id);
  if(cur&&!ids.includes(cur))ids.unshift(cur);          // current value always selectable
  ids.sort((a,b)=>isFreeModel(prov,b)-isFreeModel(prov,a));   // free models first (stable sort)
  sel.innerHTML=ids.map(id=>`<option value="${esc(id)}" ${id===cur?'selected':''}>${isFreeModel(prov,id)?'Free · ':''}${esc(id)}</option>`).join('')+`<option value="__other">${t('model_other')}</option>`;
  showFreeTag(p,cur);
  sel.style.display='';box.style.display='none';
  ind.className='model-ind';ind.textContent='';
}
async function commitModel(p,value){
  const key=p.dataset.key,prov=p.dataset.prov,ind=$('[data-model-ind]',p);
  value=(value||'').trim();if(!value||value==='__other')return;
  if(!(await saveSetting(key,value))){
    const sel=$('[data-model-sel]',p);if(sel&&sel.style.display!=='none')sel.value=p.dataset.cur||'';   // back to the value in force
    ind.className='model-ind err';ind.textContent='✗ '+t('setting_save_fail');return;}
  p.dataset.cur=value;META.settings[key]=value;refreshProvSummaries();showFreeTag(p,value);
  ind.className='model-ind';ind.textContent=t('model_checking');
  let r=null;
  /* A transcription model is checked by actually sending it half a second of silence:
     Workers AI does not use one request format for all its Whisper models, and a wrong
     one would otherwise only show up as an HTTP 400 after the meeting is recorded. */
  try{r=p.dataset.kind==='chat'?await api().probe_model(prov,value):await api().probe_transcribe_model(prov,value);}
  catch(e){r={ok:false,status:0,msg:String(e)};}
  if(p.dataset.cur!==value)return;                       // user moved on meanwhile
  if(p.dataset.kind!=='chat'&&r&&r.ok&&!r.msg){ind.className='model-ind ok';ind.textContent='✓ '+t('model_saved');return;}
  ind.className='model-ind '+(r&&r.ok?'ok':'err');
  ind.textContent=(r&&r.ok?'✓ ':'✗ ')+((r&&r.msg)||'');
}
function wireModelPicks(){
  $$('.model-pick').forEach(p=>{
    const sel=$('[data-model-sel]',p),box=$('[data-model-freebox]',p),inp=$('[data-model-free]',p);
    sel.onchange=()=>{
      if(sel.value==='__other'){box.style.display='';inp.value=p.dataset.cur||'';inp.focus();return;}
      box.style.display='none';commitModel(p,sel.value);
    };
    inp.onchange=()=>commitModel(p,inp.value);
    inp.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();inp.blur();}};
  });
}
/* Key test result line (with tier for Mistral) under the Test button. */
function showKeyTest(id,r){
  const el=$(id);if(!el)return;
  el.className='prov-status '+(r&&r.ok?(r.cr_model_ok===false?'err':'ok'):'err');
  let txt=(r&&r.msg)||'';
  if(r&&r.ok&&r.tier==='free')txt=t('tier_free')+' · '+txt;
  else if(r&&r.ok&&r.tier==='paid')txt=t('tier_paid')+' · '+txt;
  el.textContent=txt;
}
function renderTplManager(){
  const box=$('#tplManager');if(!box)return;
  const TIC={detailed:'<path d="M6 3h9l4 4v14H6z"/><path d="M9 12h6M9 16h4"/>',general:'<path d="M6 4h12v16l-3-2-3 2-3-2-3 2z"/>'};
  box.innerHTML=(META.templates||[]).map(tp=>`
    <div class="tpl-row">
      <div class="ti"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round">${TIC[tp.base]||TIC.detailed}</svg></div>
      <div class="tinfo"><b>${esc(tp.name)} ${tp.id===META.default_template?`<span class="tag def">${t('tag_default')}</span>`:''}${tp.builtin?`<span class="tag">${t('tag_builtin')}</span>`:''}</b>
      <span>${tp.base==='general'?t('tpl_general'):t('tpl_detailed_short')}${tp.instructions?t('tpl_instr_suffix'):''}${tp.sample?t('tpl_sample_suffix'):''}</span></div>
      <div class="tact">
        <button class="icon-btn" data-tpl-edit="${esc(tp.id)}" title="${t('edit')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 20h4l10-10-4-4L4 16z"/></svg></button>
        ${tp.builtin?'':`<button class="icon-btn" data-tpl-del="${esc(tp.id)}" title="${t('delete')}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M9 7V5a2 2 0 0 1 2-2h2a2 2 0 0 1 2 2v2M6 7l1 13a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-13"/></svg></button>`}
      </div>
    </div>`).join('');
  $$('[data-tpl-edit]',box).forEach(b=>b.onclick=()=>editTemplate((META.templates||[]).find(x=>x.id===b.dataset.tplEdit)));
  $$('[data-tpl-del]',box).forEach(b=>b.onclick=async()=>{
    const tp=(META.templates||[]).find(x=>x.id===b.dataset.tplDel);
    const ok=await askConfirm(t('del_tpl_title'),t('del_tpl_sub',tp?tp.name:''),t('delete'),true);
    if(!ok)return;
    let done=false;try{done=await api().delete_template(b.dataset.tplDel);}catch(e){}
    if(!done){toast(t('tpl_delete_fail'),'err');return;}
    await refreshMeta();renderSettings();toast(t('tpl_deleted'));
  });
}
async function editTemplate(tpl){
  const isNew=!tpl;
  tpl=tpl||{name:'',base:'detailed',instructions:'',sample:''};
  const res=await modal({
    title:isNew?t('newtpl_title'):t('edittpl_title',tpl.name),
    sub:t('tpl_modal_sub'),
    okLabel:isNew?t('create'):t('save'),wide:true,
    body:`
      <label>${t('tpl_name_label')}</label><input type="text" id="tName" value="${esc(tpl.name)}" placeholder="${t('tpl_name_ph')}"/>
      <label>${t('tpl_base_label')}</label>
      <div class="seg" id="tBase">
        <button data-val="detailed" class="${tpl.base!=='general'?'active':''}">${t('tpl_detailed_short')}</button>
        <button data-val="general" class="${tpl.base==='general'?'active':''}">${t('tpl_general')}</button>
      </div>
      <label>${t('tpl_instr_label')}</label>
      <textarea id="tInstr" placeholder="${t('tpl_instr_ph')}">${esc(tpl.instructions||'')}</textarea>
      <label>${t('tpl_sample_label')}</label>
      <textarea id="tSample" placeholder="${t('tpl_sample_ph')}">${esc(tpl.sample||'')}</textarea>`,
    onOpen:h=>{$$('#tBase button',h).forEach(b=>b.onclick=()=>{$$('#tBase button',h).forEach(x=>x.classList.remove('active'));b.classList.add('active');});},
    collect:h=>({
      name:h.querySelector('#tName').value.trim(),
      base:(h.querySelector('#tBase .active')||{}).dataset?.val||'detailed',
      instructions:h.querySelector('#tInstr').value,
      sample:h.querySelector('#tSample').value,
    })
  });
  if(!res)return;
  if(!res.name){toast(t('tpl_name_required'));return;}
  let saved=false;try{saved=await api().save_template(isNew?res:{...res,id:tpl.id});}catch(e){}
  if(!saved){toast(t('tpl_save_fail'),'err');return;}
  await refreshMeta();renderSettings();
  toast(isNew?t('tpl_created'):t('tpl_saved'));
}
/* Ready-to-use prompt (copy-paste prompt button): has an AI assistant generate a
   vocabulary in Echo format from the user's mission documents, with the safety rules
   (never a real word as a variant). */
function vocabPromptText(){
  if(LANG==='en')return [
'You are an expert in automatic speech recognition (ASR). I transcribe my business meetings (mostly French, with English jargon) using a tool that accepts a business vocabulary, one entry per line, in two forms:',
'',
'Term                        -> steers the transcription toward this exact term (proper noun, acronym, product...)',
'variant1|variant2=>Term     -> automatically replaces these distortions with the exact spelling',
'',
'From the documents provided below, generate this vocabulary:',
'1. Pick out the terms an automatic transcription is likely to mangle: client and project names, people, acronyms, products, tools, business jargon. Ignore common French or English words that are always transcribed correctly.',
'2. Only use the => format for phonetically plausible distortions. A variant (left side) must NEVER be a real French or English word, nor a common first name: it would be blindly replaced everywhere in the text. When in doubt, output the bare term with no variant.',
'3. Variants: at least 4 characters, distinctive; separate multiple variants with |.',
'4. 80 lines maximum, most important first.',
'',
'Reply ONLY with the vocabulary lines: no commentary, no bullets, no code block.',
'',
'=== MY DOCUMENTS (paste below: notes, e-mails, attendee list, project glossary...) ===',
''].join('\n');
  return [
'Tu es expert en reconnaissance vocale automatique (ASR). Je transcris mes réunions professionnelles (français, avec du jargon anglais) via un outil qui accepte un vocabulaire métier, une entrée par ligne, sous deux formes :',
'',
'Terme                        -> oriente la transcription vers ce terme exact (nom propre, sigle, produit…)',
'variante1|variante2=>Terme   -> remplace automatiquement ces déformations par l\'orthographe exacte',
'',
'À partir des documents fournis plus bas, génère ce vocabulaire :',
'1. Relève les termes qu\'une transcription automatique risque d\'écorcher : noms du client et des projets, personnes, sigles et acronymes, produits, outils, jargon métier. Ignore les mots courants du français ou de l\'anglais, toujours bien transcrits.',
'2. N\'utilise le format avec => que pour des déformations phonétiques plausibles en français. Une variante (partie gauche) ne doit JAMAIS être un mot réel français ou anglais, ni un prénom courant : elle serait remplacée aveuglément partout dans le texte. Dans le doute, mets le terme seul, sans variante.',
'3. Variantes : 4 caractères minimum, distinctives ; plusieurs variantes séparées par |.',
'4. 80 lignes maximum, les plus importantes en premier.',
'',
'Réponds UNIQUEMENT avec les lignes du vocabulaire : pas de commentaire, pas de puces, pas de bloc de code.',
'',
'=== MES DOCUMENTS (collez ci-dessous : notes, mails, liste des participants, glossaire projet…) ===',
''].join('\n');
}
function wireSettings(){
  /* A setting is shown as changed only once it is written: on failure the visual state
     is reverted and a message says so (a silent failure would look like a success). */
  const setSwitch=(el,on)=>{el.classList.toggle('on',on);el.setAttribute('aria-checked',String(on));};
  $$('.toggle[role="switch"]').forEach(sw=>{const lb=sw.closest('.set-item');const b=lb&&lb.querySelector('.lbl b');if(b)sw.setAttribute('aria-label',b.textContent);});
  $$('.toggle[data-set]').forEach(tg=>tg.onclick=async()=>{
    const k=tg.dataset.set,on=!tg.classList.contains('on');
    setSwitch(tg,on);
    if(await saveSetting(k,on)){META.settings[k]=on;flashSaved(tg);}
    else{setSwitch(tg,!on);toast(t('setting_save_fail'),'err');}
  });
  $$('.seg[data-seg]').forEach(sg=>$$('button',sg).forEach(b=>b.onclick=async()=>{
    const k=sg.dataset.seg,v=b.dataset.val;
    const prev=$('button.active',sg);
    const mark=x=>$$('button',sg).forEach(y=>{y.classList.toggle('active',y===x);y.setAttribute('aria-pressed',String(y===x));});
    mark(b);
    if(!(await saveSetting(k,v))){mark(prev);toast(t('setting_save_fail'),'err');return;}
    META.settings[k]=v;flashSaved(sg);refreshProvSummaries();
    if(k==='app_lang'){try{api().set_lang(v);}catch(e){}applyLang(v);}
  }));
  const themeSeg=$('.seg[data-theme-seg]');if(themeSeg)$$('button',themeSeg).forEach(b=>b.onclick=()=>setTheme(b.dataset.val));
  const bn=(id,fn)=>{const e=$(id);if(e)e.onclick=fn;};
  const commit=(id,key)=>{const e=$(id);if(!e)return;let prev=e.value;e.onchange=async()=>{
    if(await saveSetting(key,e.value)){prev=e.value;META.settings[key]=e.value;flashSaved(e.parentElement||e);}
    else{e.value=prev;toast(t('setting_save_fail'),'err');}};};
  commit('#setUserName','user_name');
  /* audio retention: send a NUMBER (a string would be ignored by the typed merge on the
     C# side), 0 or at least RET_MIN days, as checked by the bridge (SettingRules) */
  const numSet=(id,key)=>{const e=$(id);if(!e)return;let prev=e.value;e.onchange=async()=>{let v=Math.min(RET_MAX,Math.max(0,parseInt(e.value,10)||0));
    if(v>0&&v<RET_MIN[key]){v=RET_MIN[key];toast(t('retention_min',v));}
    e.value=v;
    if(await saveSetting(key,v)){prev=String(v);META.settings[key]=v;flashSaved(e.parentElement||e);loadStorage();}
    else{e.value=prev;toast(t('setting_save_fail'),'err');}};};
  numSet('#retDays','audio_retention_days');numSet('#failRetDays','failed_audio_retention_days');
  /* "Configure" in the Transcription / Minutes cards → the Providers card */
  $$('[data-goto]').forEach(b=>b.onclick=()=>{const c=$('#set-'+b.dataset.goto);if(c)c.scrollIntoView({behavior:'smooth',block:'start'});});
  bn('#openRec3',()=>api().open_folder());
  bn('#sweepBtn',async function(){
    const st=$('#sweepStatus'),btn=this;
    btn.disabled=true;if(st)st.textContent=t('sweep_running');
    try{const r=await api().sweep_storage(true);
      if(st)st.textContent=(r&&r.bytes>0)?t('sweep_done').replace('{n}',r.sessions).replace('{size}',human(r.bytes)):t('sweep_nothing');
    }catch(e){if(st)st.textContent=String(e);}
    btn.disabled=false;loadStorage();
  });
  loadStorage();
  /* global shortcut: capture field (click, then type the combination; Escape cancels) */
  const hk=$('#hotkeyInput');
  if(hk){
    let hkOld='';
    hk.onfocus=()=>{hkOld=hk.value;hk.value='';hk.placeholder=t('hotkey_press');};
    hk.onblur=()=>{if(!hk.value)hk.value=hkOld;hk.placeholder='';};
    hk.onkeydown=async e=>{
      if(e.key==='Tab')return;                                       // let the keyboard leave the field
      e.preventDefault();e.stopPropagation();
      if(e.key==='Escape'){hk.blur();return;}
      if(['Control','Alt','Shift','Meta'].includes(e.key))return;   // wait for the main key
      const mods=[];if(e.ctrlKey)mods.push('Ctrl');if(e.altKey)mods.push('Alt');if(e.shiftKey)mods.push('Shift');
      if(!mods.length)return;                                        // at least one modifier
      let key=null;
      if(e.key.length===1&&/[a-z0-9]/i.test(e.key))key=e.key.toUpperCase();
      else if(/^F\d{1,2}$/.test(e.key))key=e.key;
      else if(e.code==='Space')key='Space';
      if(!key)return;
      const combo=mods.join('+')+'+'+key;
      const prev=hkOld;
      hk.value=combo;hkOld=combo;
      if(await saveSetting('hotkey',combo)){META.settings.hotkey=combo;toast(combo);}
      else{hk.value=prev;hkOld=prev;toast(t('setting_save_fail'),'err');}
      hk.blur();
    };
  }
  const dt=$('#setDefTpl');
  if(dt){let prev=dt.value;dt.onchange=async()=>{let ok=false;try{ok=await api().set_default_template(dt.value);}catch(e){}
    if(!ok){dt.value=prev;toast(t('setting_save_fail'),'err');return;}
    prev=dt.value;META.default_template=dt.value;renderTplManager();};}
  /* minutes formats (at least one) */
  $$('#fmtChecks .checkchip').forEach(ch=>ch.onclick=async()=>{
    const cur=new Set((Array.isArray(META.settings.cr_formats)&&META.settings.cr_formats.length?META.settings.cr_formats:['eml']));
    const f=ch.dataset.fmt;
    if(cur.has(f)&&cur.size===1){toast(t('format_required'));return;}
    const wasOn=cur.has(f);
    wasOn?cur.delete(f):cur.add(f);
    const arr=['eml','md','docx'].filter(x=>cur.has(x));
    ch.classList.toggle('on',!wasOn);ch.setAttribute('aria-checked',String(!wasOn));
    if(await saveSetting('cr_formats',arr)){META.settings.cr_formats=arr;}
    else{ch.classList.toggle('on',wasOn);ch.setAttribute('aria-checked',String(wasOn));toast(t('setting_save_fail'),'err');}
  });
  /* API keys: save_* returns false if the key is empty or could not be encrypted/written */
  const saveKeyBtn=(btn,input,status,call,metaKey,okKey,prov)=>bn(btn,async()=>{
    const v=$(input).value.trim();if(!v)return;
    let ok=false;try{ok=await api()[call](v);}catch(e){}
    if(!ok){toast(t('key_save_fail'),'err');return;}
    $(input).value='';$(status).textContent=t('key_set');META[metaKey]=true;toast(t(okKey));loadModelLists(prov);
  });
  saveKeyBtn('#saveKey','#keyInput','#keyStatus','save_key','key_present','key_saved','mistral');
  bn('#testKey',async()=>{const b=$('#testKey');b.innerHTML='<span class="spinner dark"></span>';let r=null;try{r=await api().test_key($('#keyInput').value.trim()||null);}catch(e){}finally{b.textContent=t('test');}if(!r)r={ok:false,msg:t('key_test_fail')};toast(r.msg,r&&r.ok?undefined:'err');showKeyTest('#keyTestStatus',r);if(r&&r.ok)loadModelLists('mistral');});
  saveKeyBtn('#saveGkey','#gkeyInput','#gkeyStatus','save_google_key','google_key_present','gkey_saved','gemini');
  bn('#testGkey',async()=>{const b=$('#testGkey');b.innerHTML='<span class="spinner dark"></span>';let r=null;try{r=await api().test_google_key($('#gkeyInput').value.trim()||null);}catch(e){}finally{b.textContent=t('test');}if(!r)r={ok:false,msg:t('key_test_fail')};toast(r.msg,r&&r.ok?undefined:'err');showKeyTest('#gkeyTestStatus',r);if(r&&r.ok)loadModelLists('gemini');});
  saveKeyBtn('#saveOkey','#okeyInput','#okeyStatus','save_openrouter_key','openrouter_key_present','okey_saved','openrouter');
  bn('#testOkey',async()=>{const b=$('#testOkey');b.innerHTML='<span class="spinner dark"></span>';let r=null;try{r=await api().test_openrouter_key($('#okeyInput').value.trim()||null);}catch(e){}finally{b.textContent=t('test');}if(!r)r={ok:false,msg:t('key_test_fail')};toast(r.msg,r&&r.ok?undefined:'err');showKeyTest('#okeyTestStatus',r);if(r&&r.ok)loadModelLists('openrouter');});
  saveKeyBtn('#saveCkey','#ckeyInput','#ckeyStatus','save_cloudflare_key','cloudflare_key_present','ckey_saved','cloudflare');
  bn('#testCkey',async()=>{const b=$('#testCkey');b.innerHTML='<span class="spinner dark"></span>';const acct=($('#cfAcctInput')||{value:''}).value.replace(/\s+/g,'');let r=null;try{r=await api().test_cloudflare_key($('#ckeyInput').value.trim()||null,acct||null);}catch(e){}finally{b.textContent=t('test');}if(!r)r={ok:false,msg:t('key_test_fail')};toast(r.msg,r&&r.ok?undefined:'err');showKeyTest('#ckeyTestStatus',r);if(acct){META.settings.cloudflare_account_id=acct;}if(r&&r.ok)loadModelLists('cloudflare');});
  const cfAcct=$('#cfAcctInput');
  if(cfAcct){let prev=cfAcct.value;
    cfAcct.onchange=async()=>{const v=cfAcct.value.replace(/\s+/g,'');cfAcct.value=v;
      if(!/^[A-Za-z0-9]*$/.test(v)){cfAcct.value=prev;toast(t('cacct_invalid'),'err');return;}
      if(!(await saveSetting('cloudflare_account_id',v))){cfAcct.value=prev;toast(t('setting_save_fail'),'err');return;}
      prev=v;META.settings.cloudflare_account_id=v;flashSaved(cfAcct.parentElement||cfAcct);loadModelLists('cloudflare');};
    cfAcct.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();cfAcct.blur();}};}
  wireModelPicks();
  bn('#modelDetailsTog',function(){
    const on=!this.classList.contains('on');
    setSwitch(this,on);setModelDetails(on);
    const card=$('#set-integ');if(card)card.classList.toggle('models-hidden',!on);
  });
  bn('#importTeams2',()=>api().import_teams());
  bn('#autoRecTog',async function(){
    const el=this,on=!el.classList.contains('on');
    setSwitch(el,on);
    if(!(await saveSetting('auto_record',on))){setSwitch(el,!on);toast(t('setting_save_fail'),'err');return;}
    META.settings.auto_record=on;flashSaved(el);
    if(on){   // automatic recording requires meeting detection
      const dtg=document.querySelector('.toggle[data-set="auto_detect"]');
      if(await saveSetting('auto_detect',true)){META.settings.auto_detect=true;if(dtg)setSwitch(dtg,true);}
      else toast(t('setting_save_fail'),'err');
    }
  });
  bn('#autostartTog',async function(){
    const el=this,on=!el.classList.contains('on');
    setSwitch(el,on);
    let ok=false;try{ok=await api().set_autostart(on);}catch(e){}
    if(ok){META.autostart=on;flashSaved(el);}else{setSwitch(el,!on);toast(t('setting_save_fail'),'err');}
  });
  bn('#openRec2',()=>api().open_folder());
  bn('#changeRec',async()=>{try{const r=await api().pick_recordings_dir();if(r&&r.dir){META.rec_dir=r.dir;$$('#recDirPath,#recDirPath2').forEach(e=>e.textContent=r.dir);ALL_CACHE=[];toast(t('recdir_changed'));}}catch(e){}});
  bn('#checkUpd',async()=>{
    $('#updStatus').textContent=t('checking');
    const r=await api().check_update();
    $('#updStatus').textContent=r&&r.available?t('update_avail_status',r.version):t('up_to_date');
    if(r&&r.available){
      const ok=await askConfirm(t('update_avail_title'),t('update_avail_sub',r.version),t('do_update'));
      if(ok){let rr=null;try{rr=await api().apply_update();}catch(e){}if(rr&&rr.ok===false)toast(errText(rr,'update_fail'),'err');}
    }
  });
  bn('#rollbackBtn',async()=>{const ok=await askConfirm(t('rollback_title'),t('rollback_sub'),t('restore'),true);if(!ok)return;let rr=null;try{rr=await api().rollback();}catch(e){}if(rr&&rr.ok===false)toast(errText(rr,'update_fail'),'err');});
  bn('#helpBtn',()=>api().open_help());
  bn('#addTplBtn',()=>editTemplate(null));
  /* business vocabulary: global (context_bias.txt) + per mission (vocab\<id>.txt) */
  const vt=$('#vocabText'),vm=$('#vocabMission');
  if(vt){
    const mission=()=>(vm&&vm.value)?vm.value:null;   // null/'' = general vocabulary
    const loadVocab=async()=>{vt.placeholder=t('loading');try{const r=await api().read_vocab(mission());vt.value=(r&&typeof r.text==='string')?r.text:'';}catch(e){vt.value='';}vt.placeholder='';};
    loadVocab();
    if(vm)vm.onchange=loadVocab;
    bn('#vocabSave',async()=>{const r=await api().write_vocab(vt.value,mission());
      if(r&&r.ok)toast(typeof r.terms==='number'?t('vocab_saved_counts',r.terms,r.corrections):t('vocab_saved'));
      else toast(errText(r,'vocab_save_fail'),'err');});
    bn('#vocabPrompt',async()=>{
      const txt=vocabPromptText();
      try{await navigator.clipboard.writeText(txt);}
      catch(e){const ta=document.createElement('textarea');ta.value=txt;document.body.appendChild(ta);ta.select();document.execCommand('copy');ta.remove();}
      toast(t('vocab_prompt_copied'));
    });
    bn('#vocabImport',async()=>{
      const r=await api().import_vocab(mission());
      if(r&&r.ok){
        if(r.added>0){try{const rr=await api().read_vocab(mission());if(rr&&typeof rr.text==='string')vt.value=rr.text;}catch(e){}
          toast(`${r.added} ${plu(r.added,'term_sg','term_pl')} ${plu(r.added,'added_sg','added_pl')}`);}
        else toast(t('no_new_term'));
      }else if(r&&(r.error||r.error_code))toast(errText(r,'vocab_save_fail'),'err');
    });
  }
}

/* ============================== live state ============================== */
/* API indicator (sidebar, above the profile): discreet green when the key responds;
   red button when it is missing or a call failed, click = online help, API keys
   section. Redrawn only when the state changes. */
let _apiIndLast='';
function updateApiInd(api,msg){
  const el=$('#apiInd');if(!el||!api)return;
  const sig=api+'|'+(msg||'');
  if(sig===_apiIndLast)return;
  _apiIndLast=sig;
  el.style.display='';
  if(api==='ok'){
    el.className='api-ind ok';el.title=t('api_ok_tip');el.onclick=null;el.style.cursor='default';el.removeAttribute('role');el.removeAttribute('tabindex');
    el.innerHTML='<span class="dot"></span>API';
  }else{
    el.className='api-ind err';el.title=msg||'';el.style.cursor='pointer';el.setAttribute('role','button');el.tabIndex=0;
    el.textContent=t(api==='off'?'api_off':'api_err');
    el.onclick=()=>{try{api_open_help();}catch(e){}};
  }
}
/* Help on GitHub: the section of the provider in use when one provider does both jobs,
   otherwise the "API keys" overview. */
function api_open_help(){
  const s=(META&&META.settings)||{};
  const tr=s.transcription_provider||'mistral',cr=s.cr_provider||'mistral';
  api().open_help(tr===cr?tr:'api-keys');
}
/* get_state + poll_toasts every second, never two calls in flight at once, and nothing at
   all while the window is hidden or minimized (resumes immediately when shown again). */
let _tickBusy=false,_tickTimer=0;
async function tick(){
  if(!READY||_tickBusy)return;
  _tickBusy=true;
  try{
    const st=await api().get_state();
    const b=$('#recBanner');b.classList.toggle('on',st.recording);
    if(st.recording){
      $('#rbTimer').textContent=st.elapsed_str;
      $('#rbName').textContent=st.meeting_name||t('meeting_default');
      // Capture health (no audio from the participants, microphone not picked up...): text
      // translated by the bridge, codes loopback_dead | no_mic | silent_teams.
      const w=$('#rbWarn'),msg=st.health?(st.health_msg||st.health):'';
      if(w.textContent!==msg)w.textContent=msg;
      w.classList.toggle('on',!!msg);
    }
    const rl=$('#recordLbl'),rb=$('#recordBtn');
    if(st.recording){rl.textContent=t('record_stop');rb.classList.add('rec');}
    else{rl.textContent=t('record_new');rb.classList.remove('rec');}
    updateApiInd(st.api,st.api_msg);
    // System notifications relayed as an in-app toast, only while the window is visible
    // (otherwise the bridge has already shown a balloon).
    if(document.visibilityState==='visible'){
      const ts=await api().poll_toasts();if(ts&&ts.length)ts.forEach(m=>toast(m));
    }
  }catch(e){}
  finally{_tickBusy=false;}
}
function startTicking(){
  clearInterval(_tickTimer);_tickTimer=0;
  if(document.hidden)return;
  tick();_tickTimer=setInterval(tick,1000);
}
document.addEventListener('visibilitychange',()=>{if(READY)startTicking();});

/* Visibility reported to the bridge: routes notifications (in-app toast when visible,
   system balloon when Echo is in the background or minimized). */
function reportVis(){try{if(api())api().set_ui_visible('main',document.visibilityState==='visible');}catch(e){}}
document.addEventListener('visibilitychange',reportVis);
window.addEventListener('focus',reportVis);
window.addEventListener('blur',reportVis);

async function boot(){
  READY=true;
  reportVis();
  try{
    await refreshMeta();
    LANG=(META&&META.settings&&META.settings.app_lang==='en')?'en':'fr';
    document.documentElement.setAttribute('lang',LANG);
    applyStaticI18n();
    const th=META&&META.settings&&META.settings.ui_theme;
    if(th==='dark'||th==='light')document.documentElement.setAttribute('data-theme',th);
    await loadHome();
    showWhatsNew();
  }catch(e){console.error(e);}
  startTicking();
}
/* ── "What's new" notice: once per version, first launch after an update. A fresh
   install (no key stored yet) just records the version silently: there is no
   previous version to compare with, and the setup guidance already covers keys. */
async function showWhatsNew(){
  try{
    if(!META||!META.version)return;
    const s=META.settings||{};const seen=s.last_seen_version||'';
    if(seen===META.version)return;
    const anyKey=!!(META.key_present||META.google_key_present||META.cloudflare_key_present||META.openrouter_key_present);
    const upgraded=!!seen||anyKey;
    await saveSetting('last_seen_version',META.version);
    s.last_seen_version=META.version;
    if(!upgraded)return;
    /* WN_LINE: the notice below describes the 5.10 release; a user who already saw a
       5.10.x version does not get it again on a hotfix. Bump WN_LINE for the next notice. */
    const WN_LINE='5.10';
    if(seen.startsWith(WN_LINE+'.')||seen===WN_LINE)return;
    const items=['wn510_widget','wn510_tray','wn510_launch','wn510_fallback','wn510_safety'];
    const body=`<ul class="wn-list">${items.map(k=>`<li>${t(k)}</li>`).join('')}</ul>`;
    await modal({title:t('wn_title56').replace('{v}',META.version),sub:t('wn_sub510'),body,okLabel:t('wn_ok'),cancelLabel:null,wide:true,collect:()=>true});
  }catch(e){console.error(e);}
}
window.addEventListener('pywebviewready',boot);
setTimeout(()=>{if(!READY&&api())boot();},1200);
