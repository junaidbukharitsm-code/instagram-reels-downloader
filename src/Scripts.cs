namespace ReelSaver
{
    /// <summary>JavaScript that runs inside the Instagram page. Each script returns a JSON string.</summary>
    internal static class Scripts
    {
        // Remembers every reel link the page shows, even after Instagram removes old rows while scrolling.
        public const string Watch = @"(() => {
  if (!window.__rs) {
    const rs = window.__rs = { seen: new Set(), fresh: [] };
    const add = a => {
      const m = /^\/(?:[A-Za-z0-9._]+\/)?reel\/([A-Za-z0-9_-]{5,})/.exec(a.getAttribute('href') || '');
      if (m && !rs.seen.has(m[1])) { rs.seen.add(m[1]); rs.fresh.push(m[1]); }
    };
    rs.scan = n => {
      if (n.nodeType !== 1) return;
      if (n.tagName === 'A') add(n);
      n.querySelectorAll('a[href*=""/reel/""]').forEach(add);
    };
    new MutationObserver(ms => ms.forEach(m => m.type === 'attributes' ? rs.scan(m.target) : m.addedNodes.forEach(rs.scan)))
      .observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['href'] });
  }
  window.__rs.scan(document.documentElement);
  const fresh = window.__rs.fresh.splice(0);
  return JSON.stringify({ path: location.pathname, fresh: fresh, seen: window.__rs.seen.size });
})()";

        public const string IsWatching = @"(() => JSON.stringify({ path: location.pathname, watching: !!window.__rs }))()";

        public const string ScrollDown = @"(() => { window.scrollTo(0, document.documentElement.scrollHeight); return '{}'; })()";
        public const string ScrollNudge = @"(() => { window.scrollBy(0, -900); return '{}'; })()";

        private const string Helpers = @"
  const pick = it => {
    const v = (it.video_versions || []).filter(x => x && x.url)
      .sort((a, b) => (b.width || 0) * (b.height || 0) - (a.width || 0) * (a.height || 0))[0];
    if (!v) return { error: 'novideo' };
    return { video: v.url, caption: (it.caption && it.caption.text) || '', taken: it.taken_at || 0,
             user: (it.user && it.user.username) || (it.owner && it.owner.username) || '' };
  };
  const walk = (o, code) => {
    const stack = [o];
    while (stack.length) {
      const x = stack.pop();
      if (!x || typeof x !== 'object') continue;
      if (x.code === code && Array.isArray(x.video_versions) && 'caption' in x) return x;
      for (const k in x) stack.push(x[k]);
    }
    return null;
  };
  const fromTexts = (texts, code) => {
    for (const t of texts) {
      if (t.indexOf('video_versions') < 0 || t.indexOf(code) < 0) continue;
      try { const hit = walk(JSON.parse(t), code); if (hit) return pick(hit); } catch (e) { }
    }
    return null;
  };";

        // Asks Instagram for one reel: first the media endpoint, then the reel page itself.
        public static string Details(string code)
        {
            return @"(async () => {" + Helpers + @"
  const code = '" + code + @"';
  const block = (status, url, body) => {
    if (status === 429 || /wait a few minutes/i.test(body)) return 'rate';
    if (/checkpoint_required|challenge_required/.test(body) || /\/challenge\//.test(url)) return 'challenge';
    if (/login_required/.test(body) || /\/accounts\/login/.test(url)) return 'login';
    return null;
  };
  const get = (url, o) => { const c = new AbortController(); setTimeout(() => c.abort(), 30000);
    return fetch(url, Object.assign({ credentials: 'include', signal: c.signal }, o)); };
  try {
    if ((window.__rsInfoFails || 0) < 3) {
      const abc = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
      let id = 0n;
      for (const c of (code.length > 28 ? code.slice(0, -28) : code)) id = id * 64n + BigInt(abc.indexOf(c));
      const csrf = (/csrftoken=([^;]+)/.exec(document.cookie) || [])[1] || '';
      const r = await get('/api/v1/media/' + id + '/info/', {
        headers: { 'X-IG-App-ID': '936619743392459', 'X-CSRFToken': csrf, 'X-Requested-With': 'XMLHttpRequest' } });
      const t = await r.text();
      let j = null; try { j = JSON.parse(t); } catch (e) { }
      if (j && j.items && j.items[0]) { window.__rsInfoFails = 0; return JSON.stringify(pick(j.items[0])); }
      const b = block(r.status, r.url, j ? t : '');
      if (b) return JSON.stringify({ error: b });
      if (r.status !== 404 && r.status !== 400) window.__rsInfoFails = (window.__rsInfoFails || 0) + 1;
    }
    const p = await get('/reel/' + code + '/', {});
    if (p.status === 404) return JSON.stringify({ error: 'gone' });
    const b2 = block(p.status, p.url, '');
    if (b2) return JSON.stringify({ error: b2 });
    const html = await p.text();
    const texts = [...html.matchAll(/<script type=""application\/json""[^>]*>([\s\S]*?)<\/script>/g)].map(m => m[1]);
    return JSON.stringify(fromTexts(texts, code) || { error: 'nodata' });
  } catch (e) { return JSON.stringify({ error: 'network', message: String(e) }); }
})()";
        }

        // Last resort: the app has opened the reel itself, so read the data that page was built from.
        public static string DetailsFromOpenPage(string code)
        {
            return @"(() => {" + Helpers + @"
  const texts = [...document.querySelectorAll('script[type=""application/json""]')].map(s => s.textContent);
  return JSON.stringify(fromTexts(texts, '" + code + @"') || { error: 'nodata' });
})()";
        }
    }
}
