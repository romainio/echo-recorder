const $=s=>document.querySelector(s);
const api=()=> (window.pywebview && window.pywebview.api) || null;
let notes=[], elapsed=0, notesOpen=false, railed=false, pinned=true;
let cardW=340, lastCapPath=null;

/* ---- i18n FR/EN (the widget reads the language at boot from get_meta.app_lang) ---- */
let LANG='fr';
const I18N={
 fr:{
  w_meeting:"Réunion", w_recording:"Enregistrement en cours", w_pin:"Toujours au premier plan",
  w_rail:"Réduire en barre latérale", w_hide:"Masquer (pour le ré-afficher : clic droit sur l'icône Echo près de l'horloge)",
  w_last_capture:"Dernière capture", w_open_capture:"Ouvrir la capture",
  w_hint:"Cliquez pour saisir une note, ou Entrée…", w_notes:"Notes", w_note_ph:"Prendre une note…",
  w_link_cap:"Lier la note à la dernière capture", w_timestamp:"Horodater", w_add_enter:"Ajouter (Entrée)",
  w_take_notes:"Prendre des notes", w_flag:"Marquer un moment clé", w_screenshot:"Capture d'écran",
  w_stop:"Arrêter et traiter", w_resize:"Redimensionner", w_move:"Déplacer", w_expand:"Déplier le widget",
  w_no_notes:"Aucune note.<br/>Chaque note est horodatée et enregistrée dans <b>notes.md</b>.",
  w_key_moment:"Moment clé",
  w_note_fail:"Note non enregistrée (l'enregistrement est peut-être arrêté). Votre texte est resté dans le champ.",
 },
 en:{
  w_meeting:"Meeting", w_recording:"Recording in progress", w_pin:"Always on top",
  w_rail:"Minimize to side rail", w_hide:"Hide (to show it again: right-click the Echo icon near the clock)",
  w_last_capture:"Last capture", w_open_capture:"Open capture",
  w_hint:"Click to type a note, or press Enter…", w_notes:"Notes", w_note_ph:"Take a note…",
  w_link_cap:"Link the note to the last capture", w_timestamp:"Timestamp", w_add_enter:"Add (Enter)",
  w_take_notes:"Take notes", w_flag:"Flag a key moment", w_screenshot:"Screenshot",
  w_stop:"Stop and process", w_resize:"Resize", w_move:"Move", w_expand:"Expand the widget",
  w_no_notes:"No notes.<br/>Each note is timestamped and saved in <b>notes.md</b>.",
  w_key_moment:"Key moment",
  w_note_fail:"Note not saved (the recording may have stopped). Your text is still in the field.",
 }
};
function t(key){const tbl=I18N[LANG]||I18N.fr;return (key in tbl)?tbl[key]:(key in I18N.fr?I18N.fr[key]:key);}
function applyStaticI18n(){
  document.querySelectorAll('[data-i18n]').forEach(e=>e.textContent=t(e.dataset.i18n));
  document.querySelectorAll('[data-i18n-html]').forEach(e=>e.innerHTML=t(e.dataset.i18nHtml));
  document.querySelectorAll('[data-i18n-title]').forEach(e=>e.title=t(e.dataset.i18nTitle));
  document.querySelectorAll('[data-i18n-ph]').forEach(e=>e.setAttribute('placeholder',t(e.dataset.i18nPh)));
  // icon-only buttons: the accessible name repeats the tooltip
  document.querySelectorAll('button[data-i18n-title],[role="button"][data-i18n-title]').forEach(e=>e.setAttribute('aria-label',e.title));
}

/* ---- sizing: fixed heights per state ---- */
const H_HEAD=51, H_HINT=47, H_NOTES=216, H_FOOT=56, H_CAP=128, PAD=4;
function targetH(){
  return H_HEAD + (($('#cap').classList.contains('show'))?H_CAP:0)
       + (notesOpen?H_NOTES:H_HINT) + H_FOOT + PAD;
}
function fit(){ try{ if(api()) api().widget_resize(railed?52:cardW, railed?216:targetH()); }catch(e){} }

/* ---- notes ---- */
function fmt(s){const m=Math.floor(s/60),x=s%60;const h=Math.floor(m/60);return h?`${h}:${String(m%60).padStart(2,'0')}:${String(x).padStart(2,'0')}`:`${String(m).padStart(2,'0')}:${String(x).padStart(2,'0')}`;}
function renderNotes(){
  $('#nc').textContent=notes.length;
  const l=$('#nlist');
  if(!notes.length){l.innerHTML=`<div class="nempty">${t('w_no_notes')}</div>`;return;}
  l.innerHTML=notes.map(n=>`<div class="nitem${n.flag?' flag':''}"><span class="nts">${n.flag?'⚑ ':''}${esc(n.ts)}</span><span class="ntx">${esc(n.tx)}</span></div>`).join('');
  l.scrollTop=l.scrollHeight;
}
/* The session's notes.md ("- [mm:ss] ⚑ text") is reread when the widget is recreated (it is
   destroyed each time it is hidden), so the list is not empty in the middle of a meeting. */
function parseNotesMd(md){
  return (md||'').split('\n').filter(l=>/^\s*-\s/.test(l)).map(l=>{
    let s=l.replace(/^\s*-\s*/,''),ts='';
    const m=s.match(/^\[(\d{1,3}:\d{2}(?::\d{2})?)\]\s*/);if(m){ts=m[1];s=s.slice(m[0].length);}
    const flag=s.startsWith('⚑');if(flag)s=s.replace(/^⚑\s*/,'');
    return {ts,tx:s,flag};
  });
}
let _notesGen=0;
async function loadNotes(dir){
  const gen=++_notesGen;
  let md='';try{md=await api().read_notes(dir);}catch(e){return;}
  if(gen!==_notesGen||dir!==lastDir)return;   // another session, or a note was added meanwhile
  notes=parseNotesMd(md);renderNotes();
}
function toggleNotes(force){
  notesOpen=(force!==undefined)?force:!notesOpen;
  $('#card').classList.toggle('notes-open',notesOpen);
  $('#noteBtn').classList.toggle('on',notesOpen);
  $('#noteBtn').setAttribute('aria-pressed',String(notesOpen));
  fit();
  if(notesOpen)setTimeout(()=>$('#nfield').focus(),60);
}
function noteError(on){const e=$('#nerr');e.textContent=on?t('w_note_fail'):'';e.classList.toggle('on',!!on);}
/* A note is shown only once it is written to notes.md: add_note returns false outside a
   recording or on a write error. */
async function addNote(text,flag,field){
  text=(text||'').trim(); if(!text)return;
  const useTs=$('#tsToggle').classList.contains('on');
  // Link to the last capture if linking is on AND a capture is shown.
  const link=$('#linkCap').classList.contains('on')&&$('#cap').classList.contains('show');
  const cap=link?($('#capTs').textContent||'capture'):null;
  const ts=useTs?fmt(elapsed):'';
  let ok=false;
  try{ ok=await api().add_note(text,!!flag,useTs,cap); }catch(e){}
  if(!ok){
    noteError(true);
    if(field&&!field.value)field.value=text;                 // nothing is lost
    if(!notesOpen)toggleNotes(true);
    return;
  }
  noteError(false);
  _notesGen++;                                               // a reload in progress must not overwrite this note
  notes.push({ts,tx:(cap?'[capture] ':'')+text,flag:!!flag});
  renderNotes();
}
function submitField(){const f=$('#nfield');const v=f.value;f.value='';addNote(v,false,f);}
$('#hint').onclick=()=>toggleNotes(true);
$('#noteBtn').onclick=()=>toggleNotes();
$('#nadd').onclick=submitField;
$('#nfield').addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();submitField();}});
$('#tsToggle').onclick=function(){this.classList.toggle('on');this.setAttribute('aria-pressed',String(this.classList.contains('on')));$('#nfield').focus();};
$('#linkCap').onclick=function(){this.classList.toggle('on');this.setAttribute('aria-pressed',String(this.classList.contains('on')));$('#nfield').focus();};

/* ---- actions ---- */
function flagAction(btn){
  addNote(t('w_key_moment'),true);
  const s=btn.querySelector('svg');s.classList.remove('flash');void s.offsetWidth;s.classList.add('flash');
}
$('#flagBtn').onclick=()=>flagAction($('#flagBtn'));
$('#flagBtn2').onclick=()=>flagAction($('#flagBtn2'));
function snap(){ if(api()){api().capture_now(); setTimeout(refreshCapture,1400);} }
$('#camBtn').onclick=snap; $('#camBtn2').onclick=snap;
$('#stopBtn').onclick=()=>{if(api())api().stop();};
$('#stopBtn2').onclick=()=>{if(api())api().stop();};
$('#hideBtn').onclick=()=>{if(api())api().widget_hide();};
function showPin(){const b=$('#pinBtn');b.classList.toggle('on',pinned);b.setAttribute('aria-pressed',String(pinned));}
$('#pinBtn').onclick=async function(){
  const want=!pinned;
  try{const r=await api().widget_pin(want);pinned=(r===undefined||r===null)?want:!!r;}catch(e){}
  showPin();
};

/* ---- card <-> rail ---- */
function setRail(on){
  railed=on;
  document.body.classList.toggle('railed',on);
  fit();
}
$('#railBtn').onclick=()=>setRail(true);
$('#expandBtn').onclick=()=>setRail(false);

/* ---- keyboard: Enter / Space on role="button" elements that are not <button> ---- */
document.addEventListener('keydown',e=>{
  if(e.key!=='Enter'&&e.key!==' ')return;
  const el=e.target;
  if(!el||el.tagName==='BUTTON'||el.tagName==='INPUT')return;
  if(el.matches&&el.matches('[role="button"]')){e.preventDefault();el.click();}
});

/* ---- resize grip (manual width/height) ---- */
(function(){
  // Smooth resize: at most one update per animation frame (rAF).
  const g=$('#grip'); let sx,sw,drag=false,raf=0;
  g.addEventListener('pointerdown',e=>{drag=true;g.setPointerCapture(e.pointerId);sx=e.screenX;sw=cardW;e.preventDefault();});
  g.addEventListener('pointermove',e=>{
    if(!drag)return;
    cardW=Math.min(560,Math.max(300,sw+(e.screenX-sx)));
    if(!raf)raf=requestAnimationFrame(()=>{raf=0;fit();});
  });
  g.addEventListener('pointerup',e=>{drag=false;g.releasePointerCapture(e.pointerId);fit();});
})();

/* ---- last capture ---- */
async function refreshCapture(){
  if(!api()||railed||document.hidden)return;
  try{
    const c=await api().get_last_capture();
    const box=$('#cap');
    if(c&&c.dataurl){
      const had=box.classList.contains('show');
      $('#capImg').src=c.dataurl;
      $('#capTs').textContent=c.ts||'';
      $('#capN').textContent=c.count||1;
      lastCapPath=c.path;
      box.classList.add('show');
      if(!had)fit();
    }else if(box.classList.contains('show')&&!c){
      box.classList.remove('show');lastCapPath=null;fit();
    }
  }catch(e){}
}
$('#capThumb').onclick=()=>{if(lastCapPath&&api())api().open_path(lastCapPath);};

/* ---- live state: get_state every second, never two calls in flight, paused while
   the widget is hidden (resumes immediately when it is shown again) ---- */
let lastDir=null,_tickBusy=false,_tickTimer=0;
async function tick(){
  if(!api()||_tickBusy)return;
  _tickBusy=true;
  try{
    const st=await api().get_state();
    elapsed=st.elapsed_s||0;
    $('#timer').textContent=st.elapsed_str||fmt(elapsed);
    $('#mtg').textContent=st.meeting_name||t('w_meeting');
    // Capture health: warning text translated by the bridge (never tied to microphone silence).
    const warn=st.health?(st.health_msg||st.health):'';
    const lbl=$('#stLbl'),txt=warn||t('w_recording');
    if(lbl.textContent!==txt){lbl.textContent=txt;lbl.title=warn;$('#stRow').classList.toggle('warn',!!warn);}
    if(st.session_dir!==lastDir){
      lastDir=st.session_dir;notes=[];renderNotes();toggleNotes(false);noteError(false);
      $('#cap').classList.remove('show');lastCapPath=null;fit();
      if(lastDir)loadNotes(lastDir);
    }
  }catch(e){}
  finally{_tickBusy=false;}
}
function startTicking(){
  clearInterval(_tickTimer);_tickTimer=0;
  if(document.hidden)return;
  tick();_tickTimer=setInterval(tick,1000);
}
renderNotes();
if(/rail=1/.test(location.search))setRail(true);      /* dev harness only */
if(/notes=1/.test(location.search))setTimeout(()=>toggleNotes(true),2500);  /* dev harness only */
let started=false;
async function boot(){
  if(started)return; started=true;
  try{const m=await api().get_meta();const th=m&&m.settings&&m.settings.ui_theme;if(th)document.documentElement.setAttribute('data-theme',th);
    LANG=(m&&m.settings&&m.settings.app_lang==='en')?'en':'fr';document.documentElement.setAttribute('lang',LANG);}catch(e){}
  applyStaticI18n();
  // actual pinned state of the window (the page is recreated each time it is shown)
  try{const p=await api().widget_pinned();if(typeof p==='boolean')pinned=p;}catch(e){}
  showPin();
  startTicking();
  document.addEventListener('visibilitychange',()=>{startTicking();if(!document.hidden)refreshCapture();});
  refreshCapture(); setInterval(refreshCapture,4000);
  fit();
}
window.addEventListener('pywebviewready',boot);
setTimeout(()=>{if(!started&&api())boot();},1200);
