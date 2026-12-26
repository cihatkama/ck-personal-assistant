(function () {
  const $ = (s, r = document) => r.querySelector(s);
  const dlg = $('#askDlg');
  if ($('#askBtn') && dlg) {
    $('#askBtn').addEventListener('click', () => { dlg.showModal(); $('#askInput').focus(); });
    $('#askClose').addEventListener('click', () => dlg.close());
    $('#askForm').addEventListener('submit', async (e) => {
      e.preventDefault();
      const out = $('#askOut');
      const q = $('#askInput').value.trim();
      if (!q) return;
      out.innerHTML = '<div class="bubble muted">Düşünüyorum…</div>';
      try {
        const token = $('#askForm input[name=__RequestVerificationToken]').value;
        const r = await fetch('/api/assistant', { method: 'POST', headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token }, body: JSON.stringify({ question: q }) });
        if (!r.ok) throw new Error(r.status);
        const j = await r.json();
        const esc = (t) => String(t).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
        const bad = j.kind === 'ai-unavailable' || j.kind === 'empty';
        let html = `<div class="bubble ${bad ? 'err' : ''}">${esc(j.text)}`;
        if (j.link) html += `<div style="margin-top:10px"><a class="btn sm primary" href="${esc(j.link)}">${esc(j.linkText || 'Aç')}</a></div>`;
        if (j.options && j.options.length) html += '<div class="stack" style="margin-top:10px">' + j.options.map(o => `<a class="item" href="${esc(o.link)}"><span class="grow">${esc(o.text)}</span></a>`).join('') + '</div>';
        out.innerHTML = html + '</div>';
      } catch (err) {
        out.innerHTML = '<div class="bubble err">İstek tamamlanamadı. Form ve filtre işlemleri kullanılabilir; biraz sonra tekrar deneyin.</div>';
      }
    });
  }

  const bell = $('#bellBtn'), notif = $('#notif');
  if (bell && notif) {
    bell.addEventListener('click', () => notif.classList.toggle('open'));
    notif.querySelectorAll('[data-read]').forEach(a => a.addEventListener('click', () => {
      const token = document.querySelector('input[name=__RequestVerificationToken]');
      navigator.sendBeacon && fetch('/api/reminders/' + a.dataset.read + '/read', { method: 'POST', headers: { 'RequestVerificationToken': token ? token.value : '' }, keepalive: true });
    }));
  }

  // Favori yıldızı
  document.querySelectorAll('form[data-fav]').forEach(f => f.addEventListener('submit', () => {}));
})();
