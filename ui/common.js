/* Helpers shared by ui/index.html and ui/widget.html (loaded first by both pages). */

/* HTML-escape for text AND attribute values (quotes included, so a name containing "
   cannot break out of an attribute). */
function esc(s){
  return (s==null?'':String(s)).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}
