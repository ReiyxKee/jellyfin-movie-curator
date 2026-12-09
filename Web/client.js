/*
 * Movie Curator: "Metadata Fetcher" in jellyfin-web's item ⋯ menu (added to index.html by the plugin as it is served).
 * It opens the Curator's identify window over the current page:
 *   Movie / Series -> search the chosen sources, pick a result -> an edit window prefilled with that result's full
 *                     metadata and every image on offer -> edit -> Save (server job: unlock, apply, NFO, lock, verify).
 *   Season         -> search the show's sources, pick a result: its name becomes the season title (locked).
 * "Episode screenshots" (series / season): one frame from each episode's video becomes its thumbnail (server job).
 * jellyfin-web has no API for this menu: the script watches for the action sheet to open and adds a button to it.
 */
(function () {
  'use strict';
  if (window.__movieCuratorMenu) return;
  window.__movieCuratorMenu = true;

  var FRESH_MS = 4000; // the menu must open this soon after the click that opened it
  var last = null;     // { id, type, at }: the item whose menu is (probably) opening
  var TYPES = { Movie: 1, Series: 1, Season: 1 };

  // same values as the Curator page: rate limits per source, and the remembered source choice (shared via localStorage)
  var THROTTLE = { 'AniDB': 2500, 'AniSearch': 1200, 'AniList': 800, 'MyAnimeList': 1100, 'The Open Movie Database': 500, 'TheMovieDb': 300 };
  var DEFAULT_GAP = 300;
  var NOTES = { 'AniDB': 'strict rate limit, slow', 'The Open Movie Database': 'mostly by IMDb ID' };
  var ID_SKIP = { Zap2It: 1, TvRage: 1 };

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }
  function api() { return window.ApiClient; }

  /** Curator is admin-only (its API too): resolves true for an administrator. Cached per signed-in user. */
  var adminCache = {};
  function isAdmin() {
    var a = api();
    if (!a || !a.getCurrentUserId || !a.getCurrentUserId()) return Promise.resolve(false);
    var uid = a.getCurrentUserId();
    if (!adminCache[uid]) {
      adminCache[uid] = a.getCurrentUser().then(function (u) { return !!(u && u.Policy && u.Policy.IsAdministrator); }, function () {
        delete adminCache[uid];
        return false;
      });
    }
    return adminCache[uid];
  }
  function getItem(id) { return api().getItem(api().getCurrentUserId(), id); }
  function http(method, path, body) {
    return fetch(api().getUrl(path), {
      method: method,
      headers: { 'Authorization': 'MediaBrowser Token="' + api().accessToken() + '"', 'Content-Type': 'application/json' },
      body: body ? JSON.stringify(body) : undefined
    }).then(function (r) {
      if (!r.ok) {
        return r.text().then(function (t) {
          var msg = t;
          try { var j = JSON.parse(t); msg = j.detail || j.title || t; } catch (e) { /* plain text */ }
          throw new Error(msg && msg.length < 300 ? msg : r.status + ' ' + r.statusText);
        });
      }
      return r.status === 204 ? null : r.json();
    });
  }

  // ------------------------------------------------------------------ the ⋯ menu entry
  function detailsId() {
    var h = location.hash || '';
    if (h.indexOf('#/details') !== 0) return null;
    var m = /[?&]id=([0-9a-f]{32})/i.exec(h);
    return m ? m[1] : null;
  }

  /** Remember which item a click / long-press / right-click was on: a card or list row, else the details page's item. */
  function remember(e) {
    var t = e.target;
    if (!t || !t.closest || t.closest('.actionSheet, .mcf')) return;
    var row = t.closest('.card[data-id], .listItem[data-id]');
    if (row) {
      last = { id: row.getAttribute('data-id'), type: row.getAttribute('data-type'), at: Date.now() };
      return;
    }
    var id = detailsId();
    if (id) last = { id: id, type: null, at: Date.now() };
  }
  ['pointerdown', 'click', 'contextmenu'].forEach(function (ev) { document.addEventListener(ev, remember, true); });

  function addEntry(sheet) {
    if (sheet.__mc) return;
    var q = function (id) { return sheet.querySelector('.actionSheetMenuItem[data-id="' + id + '"]'); };
    var anchor = q('identify') || q('editimages') || q('edit');
    var refresh = q('refresh');
    if (!anchor && !refresh) return; // not an item's edit menu (or no edit rights)
    if (!last || Date.now() - last.at > FRESH_MS) return;
    sheet.__mc = true;
    var target = last;
    var typed = target.type ? Promise.resolve({ Id: target.id, Type: target.type }) : getItem(target.id);
    Promise.all([typed, isAdmin()]).then(function (res) {
      var item = res[0];
      if (!res[1] || !TYPES[item.Type] || !sheet.isConnected) return; // admins only
      var entries = [{ text: 'Metadata Fetcher', icon: 'travel_explore', run: function () { openFetcher(item.Id); } }];
      if (item.Type === 'Series' || item.Type === 'Season') {
        entries.push({ text: 'Episode screenshots', icon: 'photo_camera', run: function () { openScreenshots(item.Id); } });
      }
      // its own section at the bottom of the menu, under a divider (jellyfin-web's own divider style)
      var model = anchor || refresh, list = model.parentNode;
      var divider = document.createElement('div');
      divider.className = 'actionsheetDivider';
      list.appendChild(divider);
      entries.forEach(function (en) {
        var btn = model.cloneNode(true);
        btn.setAttribute('data-id', 'movieCurator'); // unknown to the menu: it just closes, our click handler does the work
        btn.removeAttribute('autofocus');
        var icon = btn.querySelector('.actionsheetMenuItemIcon');
        if (icon) {
          icon.className = icon.className.replace(/\s[a-z_]+$/, '') + ' ' + en.icon;
          icon.style.visibility = '';
        }
        var text = btn.querySelector('.actionSheetItemText');
        if (text) text.textContent = en.text;
        btn.querySelectorAll('.secondary, .actionSheetItemAsideText').forEach(function (x) { x.remove(); });
        btn.addEventListener('click', function () { setTimeout(en.run, 0); });
        list.appendChild(btn);
      });
    }).catch(function () { /* item not readable: no entry */ });
  }

  /** "Movie Curator" as the 3rd entry of the sidebar's Administration section (which jellyfin-web shows to admins only). */
  function addSidebarLink() {
    var after = document.querySelector('.adminMenuOptions .editorViewMenu');
    if (!after || after.parentNode.querySelector('.mcCuratorLink')) return;
    var a = after.cloneNode(true);
    a.classList.remove('editorViewMenu', 'navMenuOption-selected');
    a.classList.add('mcCuratorLink');
    a.setAttribute('data-itemid', 'moviecurator');
    a.setAttribute('href', '#/configurationpage?name=MovieCurator');
    var icon = a.querySelector('.navMenuOptionIcon');
    if (icon) icon.className = 'material-icons navMenuOptionIcon drive_file_move';
    var text = a.querySelector('.navMenuOptionText');
    if (text) text.textContent = 'Movie Curator';
    after.parentNode.insertBefore(a, after.nextSibling);
  }

  new MutationObserver(function (muts) {
    var sidebar = false;
    muts.forEach(function (m) {
      m.addedNodes.forEach(function (n) {
        if (n.nodeType !== 1) return;
        var sheet = n.classList.contains('actionSheet') ? n : n.querySelector('.actionSheet');
        if (sheet) addEntry(sheet);
        if (n.classList.contains('adminMenuOptions') || n.querySelector('.editorViewMenu') || n.classList.contains('editorViewMenu')) sidebar = true;
      });
    });
    if (sidebar) addSidebarLink();
  }).observe(document.body, { childList: true, subtree: true });
  addSidebarLink();

  // ------------------------------------------------------------------ sources
  var available = {}; // 'movies' | 'series' -> fetcher names
  function storageKey(kind) { return 'movieCurator.sources.v3.' + kind; }
  function loadSources(kind) {
    if (available[kind]) return Promise.resolve(available[kind]);
    var t = kind === 'series' ? 'Series' : 'Movie';
    return http('GET', 'Libraries/AvailableOptions?libraryContentType=' + (kind === 'series' ? 'tvshows' : 'movies')).then(function (res) {
      var opt = (res.TypeOptions || []).filter(function (o) { return o.Type === t; })[0];
      available[kind] = (opt ? opt.MetadataFetchers : []).map(function (f) { return f.Name; });
      return available[kind];
    }).catch(function () { available[kind] = ['TheMovieDb']; return available[kind]; });
  }
  function chosenSources(kind) {
    var list = available[kind] || [], saved = null;
    try { saved = JSON.parse(localStorage.getItem(storageKey(kind)) || 'null'); } catch (e) { saved = null; }
    var chosen = (saved || list).filter(function (n) { return list.indexOf(n) >= 0; });
    return chosen.length ? chosen : list.slice();
  }
  function strictSource(n) { return (THROTTLE[n] || 0) >= 1000; }

  var lastCall = {};
  function throttle(provider) {
    var gap = THROTTLE[provider] != null ? THROTTLE[provider] : DEFAULT_GAP;
    var wait = Math.max(0, (lastCall[provider] || 0) + gap - Date.now());
    lastCall[provider] = Date.now() + wait;
    return new Promise(function (resolve) { setTimeout(resolve, wait); });
  }

  /** Search the sources one by one (throttled), merged; resolves { results, counts }. */
  function searchSources(itemId, kind, info, providers, onStep, alive) {
    var counts = {}, all = [], chain = Promise.resolve();
    providers.forEach(function (name, k) {
      chain = chain.then(function () {
        if (!alive()) return null;
        onStep(name, k + 1, providers.length);
        return throttle(name).then(function () {
          return http('POST', 'Items/RemoteSearch/' + (kind === 'series' ? 'Series' : 'Movie'),
            { SearchInfo: info, ItemId: itemId, IncludeDisabledProviders: true, SearchProviderName: name });
        }).then(function (res) {
          res = res || [];
          counts[name] = res.length;
          res.forEach(function (r) { r.SearchProviderName = r.SearchProviderName || name; all.push(r); });
        }, function () { counts[name] = 'error'; });
      });
    });
    return chain.then(function () { return { results: all, counts: counts }; });
  }
  function countsText(counts) {
    return Object.keys(counts).map(function (k) {
      return k + ' ' + (counts[k] === 'error' ? 'failed' : counts[k] === 0 ? '0' : counts[k]);
    }).join(' · ');
  }
  function norm(t) { return String(t || '').toLowerCase().replace(/[^a-z0-9À-￿]+/g, ' ').trim(); }
  function bestMatch(results, q, y) {
    var nq = norm(q), year = parseInt(y, 10), best = null, bestScore = -1;
    results.slice(0, 8).forEach(function (r, i) {
      var score = 0, n = norm(r.Name);
      if (year && r.ProductionYear === year) score += 3;
      else if (year && r.ProductionYear && Math.abs(r.ProductionYear - year) === 1) score += 1;
      if (n === nq) score += 3; else if (n.indexOf(nq) === 0 || nq.indexOf(n) === 0) score += 1;
      score -= i * 0.1;
      if (score > bestScore) { bestScore = score; best = i; }
    });
    return bestScore >= 2.5 ? best : null;
  }

  /** IMDb / TMDB (/ TVDB) always, then one per ID type an installed plugin adds (AniList, AniDB...). */
  function idFieldsFor(itemId, kind) {
    var base = [{ key: 'Imdb', name: 'IMDb ID (tt…)' }, { key: 'Tmdb', name: 'TMDB ID' }];
    if (kind === 'series') base.push({ key: 'Tvdb', name: 'TVDB ID' });
    var want = kind === 'series' ? 'Series' : 'Movie';
    return http('GET', 'Items/' + itemId + '/ExternalIdInfos').then(function (list) {
      (list || []).forEach(function (x) {
        if (!x || !x.Key || ID_SKIP[x.Key] || (x.Type && x.Type !== want)) return;
        if (base.some(function (f) { return f.key.toLowerCase() === x.Key.toLowerCase(); })) return;
        base.push({ key: x.Key, name: (x.Name || x.Key) + ' ID' });
      });
      return base;
    }).catch(function () { return base; });
  }
  /** Which sources look an ID up: TMDB takes IMDb / TVDB ids too, OMDb takes IMDb; the rest their own. */
  function idShownFor(key, sources) {
    var s = sources.map(function (n) { return n.toLowerCase(); });
    var has = function (n) { return s.indexOf(n) >= 0; };
    switch (key.toLowerCase()) {
      case 'imdb': return has('themoviedb') || has('the open movie database');
      case 'tmdb': return has('themoviedb');
      case 'tvdb': return has('themoviedb') || has('thetvdb') || has('tvdb');
      default: return has(key.toLowerCase());
    }
  }

  // ------------------------------------------------------------------ the window
  var CSS = [
    '.mcf [hidden]{display:none !important}', // the display rules below would otherwise beat the hidden attribute
    '.mcf{position:fixed;inset:0;z-index:99999;background:rgba(0,0,0,.65);display:flex;align-items:center;justify-content:center;font-size:.92em}',
    '.mcf-box{background:#1c1c1c;color:#eee;border-radius:.5em;width:min(64em,96vw);height:min(46em,92vh);display:flex;flex-direction:column;box-shadow:0 .6em 2.5em rgba(0,0,0,.7)}',
    '.mcf-head{padding:1em 1.2em .8em;border-bottom:1px solid #333}',
    '.mcf-headbtns{display:flex;gap:.5em;flex-wrap:wrap;justify-content:flex-end}',
    '.mcf-title{display:flex;align-items:flex-start;gap:1em}.mcf-title h3{margin:0;flex:1;font-size:1.25em}',
    '.mcf-where{display:block;font-weight:normal;font-size:.75em;opacity:.65;margin-top:.2em;word-break:break-all}',
    '.mcf-form{display:flex;flex-wrap:wrap;gap:.5em;margin-top:.8em;align-items:center}',
    '.mcf input[type=text]{padding:.5em .6em;font-size:1em;background:#2a2a2a;color:#eee;border:1px solid #4a4a4a;border-radius:.3em;min-width:0}',
    '.mcf .mcf-name{flex:1 1 18em}.mcf .mcf-year{width:5.5em}.mcf .mcf-id{width:10em}',
    '.mcf button{padding:.5em 1em;border:0;border-radius:.3em;cursor:pointer;background:#333;color:#eee;font-size:.95em}',
    '.mcf button:disabled{opacity:.5;cursor:default}.mcf button.mcf-go{background:#00a4dc;color:#fff}',
    '.mcf-bar{display:flex;flex-wrap:wrap;gap:.8em;align-items:center;width:100%}',
    '.mcf details{position:relative}.mcf summary{cursor:pointer;padding:.45em .7em;background:#2a2a2a;border-radius:.3em;list-style:none}',
    '.mcf-srcs{position:absolute;z-index:2;top:2.4em;left:0;background:#262626;border:1px solid #444;border-radius:.3em;padding:.5em .8em;min-width:20em;max-height:20em;overflow:auto}',
    '.mcf-srcs label{display:block;padding:.25em 0;white-space:nowrap}.mcf-note{opacity:.55;font-size:.85em;margin-left:.5em}',
    '.mcf-status{opacity:.75;font-size:.9em}',
    '.mcf-prog{height:3px;background:#333;margin-top:.7em;border-radius:2px;overflow:hidden}.mcf-prog>div{height:100%;width:0;background:#00a4dc;transition:width .3s}',
    '.mcf-body{flex:1;overflow:auto;padding:1em 1.2em;min-height:0}',
    '.mcf-body.mcf-editing{overflow:hidden;padding:0}',
    '.mcf-results{display:grid;grid-template-columns:repeat(auto-fill,minmax(11em,1fr));gap:1em}',
    '.mcf-r{background:#252525;border-radius:.4em;padding:.6em;display:flex;flex-direction:column;gap:.3em;border:2px solid transparent}',
    '.mcf-r.mcf-best{border-color:#00a4dc}',
    '.mcf-r img{width:100%;aspect-ratio:2/3;object-fit:cover;background:#333;border-radius:.25em}',
    '.mcf-r b{line-height:1.25}.mcf-meta{opacity:.65;font-size:.82em;word-break:break-word}',
    '.mcf-ov{font-size:.8em;opacity:.75;display:-webkit-box;-webkit-line-clamp:4;-webkit-box-orient:vertical;overflow:hidden}',
    '.mcf-r button{margin-top:auto}',
    // edit window: fields | images, side by side, each scrolling on its own inside the window
    '.mcf-edit{display:grid;grid-template-columns:minmax(17em,24em) 1fr;height:100%}',
    '.mcf-edit>.mcf-fields{overflow:auto;padding:1em 1.2em;border-right:1px solid #333}',
    '.mcf-edit>.mcf-imgs{display:flex;flex-direction:column;min-height:0;min-width:0}',
    '@media (max-width:50em){.mcf-body.mcf-editing{overflow:auto}.mcf-edit{grid-template-columns:1fr;height:auto}.mcf-edit>.mcf-fields{border:0;overflow:visible}.mcf-edit>.mcf-imgs{min-height:30em}}',
    '.mcf-chosen{display:flex;gap:.6em;padding:.8em 1.2em .6em;border-bottom:1px solid #333;flex-wrap:wrap}',
    '.mcf-chosen>div{cursor:pointer;text-align:center;font-size:.75em;opacity:.85;border:2px solid transparent;border-radius:.3em;padding:.15em}',
    '.mcf-chosen>div.mcf-cur{border-color:#00a4dc;opacity:1}',
    '.mcf-chosen img,.mcf-chosen .mcf-none{height:4.5em;max-width:8em;object-fit:contain;background:#111;border-radius:.2em;display:block;margin:0 auto .2em}',
    '.mcf-chosen .mcf-none{width:3em;display:flex;align-items:center;justify-content:center}',
    '.mcf-chosen b{display:block;font-weight:600}.mcf-chosen i{font-style:normal;opacity:.65}',
    '.mcf-tabs{display:flex;gap:.3em;padding:.5em 1.2em 0;border-bottom:1px solid #333;flex-wrap:wrap}',
    '.mcf-tabs button{background:transparent;border-radius:.3em .3em 0 0;padding:.5em .9em;opacity:.7}',
    '.mcf-tabs button.mcf-cur{background:#2a2a2a;opacity:1;box-shadow:inset 0 -2px 0 #00a4dc}',
    '.mcf-grid{flex:0 0 auto;overflow:auto;padding:1em 1.2em;display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:.8em;align-content:start}',
    '.mcf-grid.wide{grid-template-columns:repeat(3,minmax(0,1fr))}',
    '.mcf-foot{display:flex;gap:.6em;align-items:center;padding:.8em 1.2em;border-top:1px solid #333}',
    '.mcf-fstatus{flex:1;opacity:.75;font-size:.9em}',
    '.mcf-info{background:#252525;border-radius:.35em;padding:.6em .8em;margin-bottom:1em;font-size:.85em;line-height:1.5}',
    '.mcf-info b{opacity:.65;font-weight:normal;display:inline-block;min-width:6.5em}',
    '.mcf-fields label{display:block;margin-bottom:.65em;font-size:.85em;opacity:.9}',
    '.mcf-fields label>input,.mcf-fields label>textarea{display:block;width:100%;box-sizing:border-box;margin-top:.2em}',
    '.mcf textarea{padding:.5em .6em;font:inherit;font-size:1em;background:#2a2a2a;color:#eee;border:1px solid #4a4a4a;border-radius:.3em;min-height:9em;resize:vertical}',
    '.mcf input[type=date],.mcf input[type=number]{padding:.45em .6em;font-size:1em;background:#2a2a2a;color:#eee;border:1px solid #4a4a4a;border-radius:.3em;color-scheme:dark}',
    '.mcf-row2{display:grid;grid-template-columns:1fr 1fr;gap:.6em}',
    '.mcf-idrow{display:flex;gap:.4em;margin-bottom:.35em}.mcf-idrow input{flex:1}.mcf-idrow .mcf-idk{flex:0 0 8em}',
    '.mcf-tile{cursor:pointer;border:3px solid transparent;border-radius:.35em;padding:.15em;background:#252525;text-align:center;min-width:0}',
    '.mcf-tile.mcf-on{border-color:#00a4dc;background:#16303b}',
    '.mcf-tile img,.mcf-tile .mcf-none{width:100%;aspect-ratio:2/3;object-fit:cover;background:#111;border-radius:.2em;display:flex;align-items:center;justify-content:center}',
    '.mcf-grid.wide .mcf-tile img,.mcf-grid.wide .mcf-tile .mcf-none{aspect-ratio:16/9;object-fit:contain}',
    '.mcf-empty{opacity:.7;padding:1em .2em;line-height:1.5}',
    '.mcf-imgbar{display:flex;gap:.6em;align-items:center;padding:.7em 1.2em 0;font-size:.9em}',
    '.mcf-imgbar select,.mcf-url{padding:.4em .5em;background:#2a2a2a;color:#eee;border:1px solid #4a4a4a;border-radius:.3em;font-size:1em}',
    '.mcf-urlbar{display:flex;gap:.5em;padding:.2em 1.2em 1em}.mcf-url{flex:1;min-width:0}',
    '.mcf-tile.mcf-noimg .mcf-none{font-size:2em;opacity:.5}',
    '.mcf-tile span{display:block;font-size:.72em;opacity:.7;margin-top:.2em;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}',
    '.mcf-actions{display:flex;gap:.6em;justify-content:flex-end;margin-top:.8em;align-items:center}',
    '.mcf-warn{background:#3a2f12;color:#f3d27a;padding:.5em .7em;border-radius:.3em;margin-bottom:.8em;font-size:.85em}'
  ].join('');

  var current = null; // the open window's state

  function openFetcher(id) {
    if (!document.getElementById('mcfCss')) {
      var st = document.createElement('style'); st.id = 'mcfCss'; st.textContent = CSS + PILL_CSS; document.head.appendChild(st);
    }
    if (current) current.close();
    getItem(id).then(function (item) {
      var season = item.Type === 'Season';
      var kind = season || item.Type === 'Series' ? 'series' : 'movies';
      // a season is searched as its show (seasons have no search of their own); the picked name becomes its title
      var searchId = season ? item.SeriesId : item.Id;
      var generic = /^season\s*\d+$/i.test(item.Name || '') || /^specials$/i.test(item.Name || '');
      var state = {
        item: item, season: season, kind: kind, searchId: searchId, results: [], sources: null, fields: [], typed: {}, alive: true
      };
      current = state;

      var wrap = document.createElement('div');
      wrap.className = 'mcf';
      wrap.innerHTML =
        '<div class="mcf-box"><div class="mcf-head">' +
          '<div class="mcf-title"><h3>' + (season ? 'Season title: ' : 'Metadata Fetcher: ') + esc(season ? (item.SeriesName || '') + ' · ' + (item.Name || '') : item.Name) +
            '<span class="mcf-where">' + (season ? 'Season ' + esc(item.IndexNumber != null ? item.IndexNumber : '?') + ' · order stays by season number · ' : '') +
            (item.Path ? '📁 ' + esc(item.Path) : '') + '</span></h3>' +
            '<span class="mcf-headbtns"><button type="button" class="mcf-close">Close</button></span></div>' +
          '<form class="mcf-form">' +
            '<input type="text" class="mcf-name" placeholder="Name">' +
            '<input type="text" class="mcf-year" placeholder="Year" inputmode="numeric">' +
            '<span class="mcf-ids"></span>' +
            '<div class="mcf-bar"><span class="mcf-picker"></span>' +
              '<button type="submit" class="mcf-go">Search</button>' +
              (season ? '' : '<label><input type="checkbox" class="mcf-images" checked> Replace existing images</label>') +
              '<span class="mcf-status"></span></div>' +
          '</form>' +
          '<div class="mcf-prog" hidden><div></div></div>' +
        '</div><div class="mcf-body"><div class="mcf-results"></div><div class="mcf-edit" hidden></div></div>' +
        '<div class="mcf-foot" hidden><span class="mcf-fstatus"></span>' +
          '<button type="button" class="mcf-back">← Back to results</button><button type="button" class="mcf-go mcf-save">Save</button></div>' +
        '</div>';
      document.body.appendChild(wrap);
      var $ = function (s) { return wrap.querySelector(s); };

      $('.mcf-name').value = season ? (generic ? (item.SeriesName || '') : item.Name) : (item.Name || '');
      $('.mcf-year').value = season ? '' : (item.ProductionYear || '');

      function status(t) {
        $('.mcf-status').textContent = t;
        $('.mcf-fstatus').textContent = $('.mcf-form').hidden ? t : '';
      }
      function progress(done, total) {
        var p = $('.mcf-prog');
        p.hidden = total == null;
        if (total != null) p.firstChild.style.width = Math.round(100 * done / Math.max(1, total)) + '%';
      }
      function renderPicker() {
        var list = available[kind] || [], chosen = state.sources;
        var all = list.length > 0 && list.every(function (n) { return chosen.indexOf(n) >= 0; });
        var open = $('.mcf-picker details') && $('.mcf-picker details').open;
        $('.mcf-picker').innerHTML = '<details' + (open ? ' open' : '') + '><summary>Sources: ' + esc(all ? 'All' : chosen.join(', ') || 'none') + ' ▾</summary><div class="mcf-srcs">' +
          '<label><input type="checkbox" class="mcf-all"' + (all ? ' checked' : '') + '> <b>All</b></label>' +
          list.map(function (n) {
            return '<label><input type="checkbox" class="mcf-src" value="' + esc(n) + '"' + (chosen.indexOf(n) >= 0 ? ' checked' : '') + '> ' + esc(n) +
              (strictSource(n) ? '<span class="mcf-note">rate-limited: slow</span>' : NOTES[n] ? '<span class="mcf-note">' + esc(NOTES[n]) + '</span>' : '') + '</label>';
          }).join('') + '</div></details>';
      }
      function renderIds() {
        $('.mcf-ids').querySelectorAll('input[data-key]').forEach(function (el) { state.typed[el.getAttribute('data-key')] = el.value; });
        $('.mcf-ids').innerHTML = state.fields.filter(function (f) { return idShownFor(f.key, state.sources); }).map(function (f) {
          return '<input type="text" class="mcf-id" data-key="' + esc(f.key) + '" placeholder="' + esc(f.name) + '" value="' + esc(state.typed[f.key] || '') + '">';
        }).join(' ');
      }

      function search() {
        var info = { Name: $('.mcf-name').value.trim(), ProviderIds: {} };
        var y = $('.mcf-year').value.trim();
        if (/^\d{4}$/.test(y)) info.Year = parseInt(y, 10);
        $('.mcf-ids').querySelectorAll('input[data-key]').forEach(function (el) {
          if (el.value.trim()) info.ProviderIds[el.getAttribute('data-key')] = el.value.trim();
        });
        var providers = state.sources.slice();
        if (!providers.length) { status('Pick at least one source.'); return; }
        var run = state.run = {};
        status('Searching ' + providers.join(', ') + '…');
        $('.mcf-results').innerHTML = '';
        searchSources(state.searchId, kind, info, providers, function (name, k, n) {
          if (state.run === run) { progress(k - 1, n); status('Searching ' + name + '…'); }
        }, function () { return state.alive && state.run === run; }).then(function (found) {
          if (state.run !== run) return;
          progress(null, null);
          state.results = found.results;
          var best = bestMatch(found.results, info.Name, y);
          status(countsText(found.counts) + (found.results.length ? '' : '. Try another name, remove the year, enter an ID, or pick other sources.'));
          $('.mcf-results').innerHTML = found.results.slice(0, 30).map(function (r, i) {
            return '<div class="mcf-r' + (i === best ? ' mcf-best' : '') + '">' +
              (r.ImageUrl ? '<img loading="lazy" referrerpolicy="no-referrer" src="' + esc(r.ImageUrl) + '">' : '<img alt="">') +
              '<b>' + (r.Name ? esc(r.Name) : '<i style="opacity:.6">(no title from ' + esc(r.SearchProviderName || 'this source') + ')</i>') + '</b><span class="mcf-meta">' + esc(r.ProductionYear || '?') + ' · ' + esc(r.SearchProviderName || '') + '</span>' +
              '<span class="mcf-meta">' + esc(Object.keys(r.ProviderIds || {}).sort().map(function (k) { return k + ' ' + r.ProviderIds[k]; }).join(' · ')) + '</span>' +
              (r.Overview ? '<span class="mcf-ov">' + esc(r.Overview) + '</span>' : '') +
              '<button type="button" class="mcf-go mcf-pick" data-i="' + i + '">' + 'Select' + '</button></div>';
          }).join('');
        }).catch(function (e) { progress(null, null); status('Search failed: ' + e.message); });
      }

      function lockButtons(on) { wrap.querySelectorAll('.mcf-pick, .mcf-go').forEach(function (b) { b.disabled = on; }); }

      function pick(r) {
        if (season) { showSeasonEditor(r); return; }
        lockButtons(true);
        status('Loading metadata and images for "' + (r.Name || 'this result') + '" from ' + (r.SearchProviderName || 'the source') + '…');
        progress(0, 1);
        http('POST', 'MovieCurator/Fetcher/Preview', { itemId: item.Id, result: r }).then(function (pv) {
          if (!state.alive) return;
          progress(null, null);
          lockButtons(false);
          status('');
          showEditor(r, pv);
        }).catch(function (e) {
          progress(null, null);
          lockButtons(false);
          status('Could not open the editor: ' + (e && e.message || e));
          if (window.console) console.error('Metadata Fetcher', e);
        });
      }

      // -------------------------------------------------------------- edit window (prefilled from the picked result)
      var IMG_TYPES = [['Primary', 'Poster'], ['Backdrop', 'Backdrop'], ['Logo', 'Logo'], ['Thumb', 'Thumb'], ['Banner', 'Banner']];
      var WIDE = { Backdrop: 1, Logo: 1, Thumb: 1, Banner: 1 };

      function showEditor(r, pv) {
        var e = pv.edits || {}, ed = $('.mcf-edit');
        var replace = $('.mcf-images') ? $('.mcf-images').checked : true;
        var have = item.ImageTags || {}, backdrops = item.BackdropImageTags || [];
        state.editing = { result: r, picked: {} };
        var field = function (label, key, val, type) {
          return '<label>' + label + '<input type="' + (type || 'text') + '" data-f="' + key + '" value="' + esc(val == null ? '' : val) + '"' +
            (key === 'communityRating' ? ' step="0.1" min="0" max="10"' : key === 'year' ? ' step="1" min="1870" max="2100"' : '') + '></label>';
        };
        var ids = e.providerIds || {};
        var info = function (rows) {
          return '<div class="mcf-info">' + rows.filter(function (x) { return x[1] != null && x[1] !== ''; }).map(function (x) {
            return '<div><b>' + esc(x[0]) + '</b>' + esc(x[1]) + '</div>';
          }).join('') + '</div>';
        };
        var html = '<div class="mcf-fields">' +
          info([['Source', r.SearchProviderName], ['Current', item.Name + (item.ProductionYear ? ' (' + item.ProductionYear + ')' : '')],
            ['Year', e.year], ['Genres', (e.genres || []).join(', ')], ['Rating', e.communityRating != null ? e.communityRating + ' / 10' : ''],
            [kind === 'series' ? 'Seasons' : 'Runtime', kind === 'series' ? (item.ChildCount != null ? item.ChildCount + ' in your library' : '') :
              (item.RunTimeTicks ? Math.round(item.RunTimeTicks / 600000000) + ' min' : '')],
            ['File', item.Path]]) +
          (pv.full ? '' : '<div class="mcf-warn">' + esc(r.SearchProviderName || 'This source') + ' can\'t be asked on its own: the fields come from the search result only.</div>') +
          field('Title', 'name', e.name || e.originalTitle || r.Name || item.Name) +
          field('Original title', 'originalTitle', e.originalTitle) +
          field('Sort title', 'sortName', e.sortName) +
          '<div class="mcf-row2">' + field('Year', 'year', e.year, 'number') + field('Community rating', 'communityRating', e.communityRating, 'number') + '</div>' +
          '<div class="mcf-row2">' + field(kind === 'series' ? 'First aired' : 'Release date', 'premiereDate', e.premiereDate, 'date') +
            (kind === 'series' ? field('Ended', 'endDate', e.endDate, 'date') : field('Parental rating', 'officialRating', e.officialRating)) + '</div>' +
          (kind === 'series' ? field('Parental rating', 'officialRating', e.officialRating) : '') +
          field('Tagline', 'tagline', e.tagline) +
          '<label>Overview<textarea data-f="overview">' + esc(e.overview || '') + '</textarea></label>' +
          field('Genres (comma separated)', 'genres', (e.genres || []).join(', ')) +
          field('Studios (comma separated)', 'studios', (e.studios || []).join(', ')) +
          field('Tags (comma separated)', 'tags', (e.tags || []).join(', ')) +
          '<label style="display:flex;gap:.5em;align-items:center"><input type="checkbox" data-f="clearCast" checked style="width:auto;display:inline;margin:0"> ' +
            'Leave cast empty <span class="mcf-meta">(removes the current cast and keeps it empty; untick to leave it as it is)</span></label>' +
          '<label>IDs</label><div class="mcf-idlist">' + Object.keys(ids).sort().map(function (k) { return idRow(k, ids[k]); }).join('') + '</div>' +
          '<button type="button" class="mcf-addid">+ ID</button>' +
        '</div><div class="mcf-imgs"><div class="mcf-chosen"></div><div class="mcf-tabs"></div><div class="mcf-imgbar"></div><div class="mcf-grid"></div>' +
          '<div class="mcf-urlbar"><input type="text" class="mcf-url" placeholder="…or paste an image URL"><button type="button" class="mcf-addurl">Add</button></div></div>';
        // per type: the images on offer, what the item has now, and what is picked ('' = keep current)
        state.editing.images = {};
        IMG_TYPES.forEach(function (t) {
          var opts = (pv.images || []).filter(function (i) { return i.type === t[0]; });
          var hasNow = t[0] === 'Backdrop' ? backdrops.length > 0 : !!have[t[0]];
          var pick = replace && opts.length && t[0] !== 'Banner' ? opts[0].url : '';
          state.editing.picked[t[0]] = pick;
          state.editing.images[t[0]] = {
            label: t[1], opts: opts,
            now: hasNow ? api().getUrl('Items/' + item.Id + '/Images/' + t[0] + (t[0] === 'Backdrop' ? '/0' : ''), { maxHeight: 300, quality: 80 }) : null
          };
        });
        // the other search results' posters too (another source's, when this one has none)
        var poster = state.editing.images.Primary, seenUrl = {};
        poster.opts.forEach(function (o) { seenUrl[o.url] = 1; });
        state.results.forEach(function (x) {
          if (x === r || !x.ImageUrl || seenUrl[x.ImageUrl]) return;
          seenUrl[x.ImageUrl] = 1;
          poster.opts.push({ url: x.ImageUrl, provider: 'Other results', note: x.Name + (x.ProductionYear ? ' (' + x.ProductionYear + ')' : '') + ' · ' + (x.SearchProviderName || '') });
        });
        state.editing.filter = {};
        state.editing.tab = 'Primary';
        ed.innerHTML = html;
        renderImages();
        editorShown(true);
      }
      /** A season: title, overview and poster (this result's first, then every other result's poster). */
      function showSeasonEditor(r) {
        var ed = $('.mcf-edit');
        state.editing = { result: r, picked: {}, season: true };
        var posters = [r].concat(state.results.filter(function (x) { return x !== r; }))
          .filter(function (x) { return x.ImageUrl; })
          .filter(function (x, i, all) { return all.findIndex(function (y) { return y.ImageUrl === x.ImageUrl; }) === i; });
        var pick = posters.length && posters[0] === r ? r.ImageUrl : '';
        state.editing.picked.Primary = pick;
        var now = (item.ImageTags || {}).Primary ? api().getUrl('Items/' + item.Id + '/Images/Primary', { maxHeight: 300, quality: 80 }) : null;
        var pd = r.PremiereDate ? String(r.PremiereDate).slice(0, 10) : (item.PremiereDate ? String(item.PremiereDate).slice(0, 10) : '');
        ed.innerHTML = '<div class="mcf-fields">' +
            '<div class="mcf-info">' +
              '<div><b>Show</b>' + esc(item.SeriesName || '') + '</div>' +
              '<div><b>Season</b>' + esc(item.IndexNumber != null ? item.IndexNumber : '?') + ' now</div>' +
              '<div><b>Now titled</b>' + esc(item.Name || '') + '</div>' +
              '<div><b>Episodes</b>' + esc(item.ChildCount != null ? item.ChildCount : '?') + '</div>' +
              '<div><b>Source</b>' + esc(r.SearchProviderName || '') + '</div>' +
              (item.Path ? '<div><b>Folder</b>' + esc(item.Path) + '</div>' : '') +
            '</div>' +
            '<label>Season title<input type="text" data-f="name" value="' + esc(r.Name || item.Name || '') + '"></label>' +
            '<div class="mcf-row2"><label>Season number<input type="number" data-f="season" step="1" min="0" max="999" value="' + esc(item.IndexNumber != null ? item.IndexNumber : '') + '"></label>' +
              '<label>Year<input type="number" data-f="year" step="1" min="1870" max="2100" value="' + esc(r.ProductionYear || item.ProductionYear || '') + '"></label></div>' +
            '<div class="mcf-warn mcf-renum" hidden></div>' +
            '<label>First aired<input type="date" data-f="premiereDate" value="' + esc(pd) + '"></label>' +
            '<label>Overview<textarea data-f="overview">' + esc(r.Overview || item.Overview || '') + '</textarea></label>' +
            '<div class="mcf-meta">Title, year, date, overview and poster are locked so refreshes keep them.</div>' +
          '</div><div class="mcf-imgs"><div class="mcf-chosen"></div><div class="mcf-tabs"></div><div class="mcf-imgbar"></div><div class="mcf-grid"></div>' +
          '<div class="mcf-urlbar"><input type="text" class="mcf-url" placeholder="…or paste an image URL"><button type="button" class="mcf-addurl">Add</button></div></div>';
        state.editing.images = { Primary: { label: 'Poster', now: now, opts: posters.map(function (x) {
          return { url: x.ImageUrl, provider: x === r ? (x.SearchProviderName || 'This result') : 'Other results', note: x.Name + ' · ' + (x.SearchProviderName || '') };
        }) } };
        state.editing.filter = {};
        state.editing.tab = 'Primary';
        renderImages();
        editorShown(true);
        // the show's other seasons: a number already in use can't be picked
        state.editing.siblings = [];
        if (item.SeriesId) {
          http('GET', 'Items?ParentId=' + item.SeriesId + '&IncludeItemTypes=Season').then(function (res) {
            if (state.editing && state.editing.season) {
              state.editing.siblings = (res.Items || []).filter(function (x) { return x.Id !== item.Id; });
              renumberNote();
            }
          }, function () { /* no check then: the server checks too */ });
        }
        $('.mcf-edit [data-f="season"]').addEventListener('input', renumberNote);
        $('.mcf-edit [data-f="name"]').addEventListener('input', renumberNote);
      }
      /** The typed season number: null = empty / invalid. */
      function seasonNo() {
        var v = $('.mcf-edit [data-f="season"]').value.trim();
        return /^\d{1,3}$/.test(v) ? parseInt(v, 10) : null;
      }
      /** What Save will do with a new number (rename), or why it can't (taken / invalid). Returns an error or null. */
      function renumberNote() {
        var el = $('.mcf-renum'), n = seasonNo(), cur = item.IndexNumber;
        if (!el) return null;
        var err = null, text = '';
        if (n === null) err = 'Season number must be 0 to 999.';
        else if (n !== cur) {
          var taken = (state.editing.siblings || []).filter(function (x) { return x.IndexNumber === n; })[0];
          if (taken) err = 'Season ' + n + ' already exists: ' + taken.Name + '.';
          else {
            var title = $('.mcf-edit [data-f="name"]').value.trim() || item.Name;
            text = 'Save renames the folder to “' + (n === 0 ? 'Specials' : n + '. ' + title) + '” and the episodes to S' +
              (n < 10 ? '0' + n : n) + 'E…, and updates their NFO files. Undo in 🕘 History on the Curator page.';
          }
        }
        el.hidden = !err && !text;
        el.textContent = err || text;
        el.style.background = err ? '#4a1f1f' : '';
        return err;
      }
      function seasonBody(name) {
        var p = state.editing.picked.Primary || '';
        return {
          itemId: item.Id, name: name, overview: $('.mcf-edit [data-f="overview"]').value,
          imageUrl: p && p !== '-' ? p : '', removePoster: p === '-',
          year: parseInt($('.mcf-edit [data-f="year"]').value, 10) || null, premiereDate: $('.mcf-edit [data-f="premiereDate"]').value || null
        };
      }
      function saveSeason() {
        var name = $('.mcf-edit [data-f="name"]').value.trim();
        if (!name) { status('The title can\'t be empty.'); return; }
        var err = renumberNote();
        if (err) { status(err); return; }
        var n = seasonNo(), renumber = n !== item.IndexNumber;
        var failed = function (e) {
          progress(null, null);
          lockButtons(false);
          wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = false; });
          status('Could not save: ' + e.message);
        };
        lockButtons(true);
        wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = true; });
        if (!renumber) {
          status('Saving "' + name + '"…');
          http('POST', 'MovieCurator/Fetcher/Season', seasonBody(name)).then(function () { close(); reloadView(); }, failed);
          return;
        }
        if (!confirm('Rename the folder and episode files of "' + name + '" to season ' + n + '?\n(Logged: undo in 🕘 History on the Curator page.)')) {
          failed({ message: 'cancelled' });
          return;
        }
        var body = seasonBody(name);
        body.season = n;
        status('Renaming to season ' + n + '…');
        http('POST', 'MovieCurator/Fetcher/SeasonRenumber', body).then(function (job) { followFolderJob(job.id); }, failed);

        function followFolderJob(id) {
          http('GET', 'MovieCurator/FolderJobs/' + id).then(function (j) {
            if (!state.alive) return;
            if (!j.finished) {
              if (j.total) progress(j.done || 0, j.total);
              status(j.current || 'working…');
              setTimeout(function () { followFolderJob(id); }, 1500);
              return;
            }
            progress(null, null);
            var r = j.result || { done: 0, errors: [] };
            if (r.errors && r.errors.length) {
              lockButtons(false);
              wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = false; });
              status('Done with problems: ' + r.errors.join(' · '));
              return;
            }
            close();
            // the season has a new id now: open the show
            location.hash = '#/details?id=' + item.SeriesId + (api().serverId ? '&serverId=' + api().serverId() : '');
            setTimeout(function () { location.reload(); }, 50);
          }, function () { if (state.alive) setTimeout(function () { followFolderJob(id); }, 3000); });
        }
      }
      function idRow(k, v) {
        return '<div class="mcf-idrow"><input type="text" class="mcf-idk" placeholder="Source" value="' + esc(k) + '">' +
          '<input type="text" class="mcf-idv" placeholder="ID" value="' + esc(v) + '"><button type="button" class="mcf-delid" title="Remove">✕</button></div>';
      }
      /** The image panel: what's picked per type (click to switch), tabs with counts, a wrapping grid of choices. */
      function renderImages() {
        var E = state.editing, types = Object.keys(E.images), tab = E.tab;
        var thumb = function (url) { return url ? '<img loading="lazy" referrerpolicy="no-referrer" src="' + esc(url) + '">' : '<div class="mcf-none">none</div>'; };
        // picked: a URL = new image, '' = keep current, '-' = no image (removed on Save)
        $('.mcf-chosen').innerHTML = types.map(function (t) {
          var im = E.images[t], p = E.picked[t] || '';
          var state2 = p === '-' ? 'no image' : p ? 'new' : im.now ? 'keep current' : 'none';
          return '<div class="' + (t === tab ? 'mcf-cur' : '') + '" data-tab="' + t + '" title="' + esc(im.label) + '">' +
            thumb(p === '-' ? null : (p || im.now)) + '<b>' + esc(im.label) + '</b><i>' + state2 + '</i></div>';
        }).join('');
        $('.mcf-tabs').innerHTML = types.length < 2 ? '' : types.map(function (t) {
          return '<button type="button" class="' + (t === tab ? 'mcf-cur' : '') + '" data-tab="' + t + '">' + esc(E.images[t].label) + ' (' + E.images[t].opts.length + ')</button>';
        }).join('');
        $('.mcf-tabs').hidden = types.length < 2;

        var im = E.images[tab], picked = E.picked[tab] || '';
        // source filter: the sources that have this type, with counts
        var counts = {};
        im.opts.forEach(function (o) { var k = o.provider || 'Other'; counts[k] = (counts[k] || 0) + 1; });
        var srcs = Object.keys(counts).sort(function (a, b) { return a === 'Other results' ? 1 : b === 'Other results' ? -1 : a.localeCompare(b); });
        var filter = E.filter[tab] && counts[E.filter[tab]] ? E.filter[tab] : 'all';
        $('.mcf-imgbar').innerHTML = '<label>Source <select class="mcf-srcsel"><option value="all">All sources (' + im.opts.length + ')</option>' +
          srcs.map(function (k) { return '<option value="' + esc(k) + '"' + (k === filter ? ' selected' : '') + '>' + esc(k) + ' (' + counts[k] + ')</option>'; }).join('') +
          '</select></label>';
        var shown = filter === 'all' ? im.opts : im.opts.filter(function (o) { return (o.provider || 'Other') === filter; });

        var grid = $('.mcf-grid');
        grid.classList.toggle('wide', tab !== 'Primary');
        grid.innerHTML =
          '<div class="mcf-tile' + (picked === '' ? ' mcf-on' : '') + '" data-url="">' + thumb(im.now) + '<span>Keep current</span></div>' +
          '<div class="mcf-tile mcf-noimg' + (picked === '-' ? ' mcf-on' : '') + '" data-url="-"><div class="mcf-none">∅</div><span>No image' + (im.now ? ' (remove)' : '') + '</span></div>' +
          shown.map(function (i) {
            return '<div class="mcf-tile' + (i.url === picked ? ' mcf-on' : '') + '" data-url="' + esc(i.url) + '" title="' + esc(i.note || i.url) + '">' +
              thumb(i.thumb || i.url) + '<span>' +
              esc(i.note || [i.provider, i.language, i.width && i.height ? i.width + '×' + i.height : ''].filter(Boolean).join(' · ')) + '</span></div>';
          }).join('') +
          (im.opts.length ? '' : '<div class="mcf-empty" style="grid-column:1/-1">No ' + esc(im.label.toLowerCase()) + ' from any source for this result. ' +
            'Keep the current one, choose No image, or paste an image URL below.</div>');
        fitGrid();
      }

      /** A pasted image URL becomes a choice of the current type, and is picked. */
      function addUrl() {
        var input = $('.mcf-url'), url = input.value.trim();
        if (!/^https?:\/\/\S+$/i.test(url)) { status('Paste a full image URL (http… / https…).'); return; }
        var E = state.editing, im = E.images[E.tab];
        if (!im.opts.some(function (o) { return o.url === url; })) im.opts.unshift({ url: url, provider: 'Pasted URL' });
        E.picked[E.tab] = url;
        E.filter[E.tab] = 'all';
        input.value = '';
        status('');
        renderImages();
        $('.mcf-grid').scrollTop = 0;
      }

      /** The grid shows 2.5 rows (the half row says "scroll for more"); re-measured on every render / resize. */
      function fitGrid() {
        var grid = $('.mcf-grid'), tile = grid && grid.querySelector('.mcf-tile');
        if (!tile || !grid.offsetParent) return;
        var cs = getComputedStyle(grid), gap = parseFloat(cs.rowGap) || 0;
        grid.style.height = Math.round(2.5 * tile.offsetHeight + 2 * gap + (parseFloat(cs.paddingTop) || 0)) + 'px';
      }
      window.addEventListener('resize', function () { if (state.alive && state.editing) fitGrid(); });

      /** Switch between the results and the edit window (Back / Save sit in the top bar, always in view). */
      function editorShown(on) {
        $('.mcf-results').hidden = on;
        $('.mcf-form').hidden = on;
        $('.mcf-edit').hidden = !on;
        $('.mcf-foot').hidden = !on;
        $('.mcf-body').classList.toggle('mcf-editing', on);
        if (on) { $('.mcf-body').scrollTop = 0; fitGrid(); }
      }
      function backToResults() {
        state.editing = null;
        editorShown(false);
        $('.mcf-edit').innerHTML = '';
        status('');
      }
      function collectEdits() {
        var f = function (k) { var el = $('.mcf-edit [data-f="' + k + '"]'); return el ? el.value.trim() : ''; };
        var list = function (k) { return f(k).split(',').map(function (x) { return x.trim(); }).filter(Boolean); };
        var num = function (k, int) { var v = f(k); if (!v) return null; var n = int ? parseInt(v, 10) : parseFloat(v); return isNaN(n) ? null : n; };
        var ids = {};
        wrap.querySelectorAll('.mcf-idrow').forEach(function (row) {
          var k = row.querySelector('.mcf-idk').value.trim(), v = row.querySelector('.mcf-idv').value.trim();
          if (k && v) ids[k] = v;
        });
        var images = {}, remove = [];
        Object.keys(state.editing.picked).forEach(function (t) {
          var v = state.editing.picked[t];
          if (v === '-') remove.push(t); else if (v) images[t] = v;
        });
        return {
          name: f('name'), originalTitle: f('originalTitle'), sortName: f('sortName'), year: num('year', true),
          premiereDate: f('premiereDate'), endDate: f('endDate'), overview: f('overview'), tagline: f('tagline'),
          officialRating: f('officialRating'), communityRating: num('communityRating'),
          genres: list('genres'), studios: list('studios'), tags: list('tags'), providerIds: ids, images: images, removeImages: remove,
          clearCast: !!($('.mcf-edit [data-f="clearCast"]') || {}).checked
        };
      }
      function saveEdits() {
        var edits = collectEdits(), r = state.editing.result;
        if (!edits.name) { status('The title can\'t be empty.'); return; }
        if (!Object.keys(edits.providerIds).length && !confirm('No IDs: the item won\'t be linked to any metadata source. Save anyway?')) return;
        lockButtons(true);
        wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = true; });
        status('Saving "' + edits.name + '"…');
        http('POST', 'MovieCurator/IdentifyJobs', {
          type: kind,
          items: [{ itemId: item.Id, path: item.Path || null, name: item.Name, result: r, replaceImages: true, edits: edits }],
          lockAfter: true, writeNfo: true, lockNfo: true
        }).then(function (job) { follow(job.id, { Name: edits.name }); }, function (e) {
          lockButtons(false);
          wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = false; });
          status('Could not save: ' + e.message);
        });
      }

      /** Poll the apply job (it keeps running on the server if the window is closed). */
      function follow(jobId, r) {
        http('GET', 'MovieCurator/IdentifyJobs/' + jobId).then(function (j) {
          if (!state.alive) return;
          var it = j.items[0] || {};
          if (!j.finished) {
            progress(it.stepIndex || 0, j.steps || 6);
            status(r.Name + ' · ' + (it.step || 'queued (another job is running)…'));
            setTimeout(function () { follow(jobId, r); }, 1000);
            return;
          }
          progress(null, null);
          if (it.status === 'done') { close(); reloadView(); return; }
          lockButtons(false);
          wrap.querySelectorAll('.mcf-back').forEach(function (b) { b.disabled = false; });
          status(it.status === 'failed' ? 'Could not apply: ' + (it.error || 'failed') : 'Stopped (' + it.status + ').');
        }, function (e) {
          if (state.alive) setTimeout(function () { follow(jobId, r); }, 2000);
          status('Waiting for the job… (' + e.message + ')');
        });
      }

      function onKey(e) {
        if (e.key !== 'Escape') return;
        e.stopPropagation();
        if (state.editing && !$('.mcf-edit').hidden) backToResults(); else close();
      }
      function close() {
        state.alive = false;
        if (current === state) current = null;
        document.removeEventListener('keydown', onKey, true);
        wrap.remove();
      }
      state.close = close;
      document.addEventListener('keydown', onKey, true);

      wrap.addEventListener('click', function (e) {
        if (e.target === wrap || e.target.closest('.mcf-close')) { close(); return; }
        var b = e.target.closest('.mcf-pick');
        if (b) pick(state.results[parseInt(b.getAttribute('data-i'), 10)]);
        if (e.target.closest('.mcf-back')) backToResults();
        if (e.target.closest('.mcf-save')) { if (state.editing && state.editing.season) saveSeason(); else saveEdits(); }
        if (e.target.closest('.mcf-addid')) $('.mcf-idlist').insertAdjacentHTML('beforeend', idRow('', ''));
        if (e.target.closest('.mcf-delid')) e.target.closest('.mcf-idrow').remove();
        var tabEl = e.target.closest('[data-tab]');
        if (tabEl && state.editing) { state.editing.tab = tabEl.getAttribute('data-tab'); renderImages(); $('.mcf-grid').scrollTop = 0; }
        var tile = e.target.closest('.mcf-tile');
        if (tile && state.editing) { state.editing.picked[state.editing.tab] = tile.getAttribute('data-url'); renderImages(); }
        if (e.target.closest('.mcf-addurl') && state.editing) addUrl();
        var det = $('.mcf-picker details');
        if (det && det.open && !e.target.closest('.mcf-picker')) det.open = false;
      });
      wrap.addEventListener('change', function (e) {
        var c = e.target;
        if (c.classList.contains('mcf-srcsel') && state.editing) {
          state.editing.filter[state.editing.tab] = c.value;
          renderImages();
          $('.mcf-grid').scrollTop = 0;
          return;
        }
        if (!c.classList.contains('mcf-src') && !c.classList.contains('mcf-all')) return;
        var list = available[kind] || [];
        state.sources = c.classList.contains('mcf-all')
          ? (c.checked ? list.slice() : [])
          : Array.prototype.map.call(wrap.querySelectorAll('.mcf-src:checked'), function (x) { return x.value; });
        renderPicker();
        renderIds();
      });
      $('.mcf-form').addEventListener('submit', function (e) { e.preventDefault(); search(); });

      Promise.all([loadSources(kind), idFieldsFor(searchId, kind)]).then(function (res) {
        if (!state.alive) return;
        state.sources = chosenSources(kind); // this window's pick only; the Curator page keeps the remembered one
        state.fields = res[1];
        renderPicker();
        renderIds();
        status('Pick the sources, fill in the name / year / IDs, then press Search.'); // no search until you ask
      });
      $('.mcf-name').focus();
    }).catch(function (e) { alert('Metadata Fetcher: could not read the item (' + e.message + ')'); });
  }

  // ------------------------------------------------------------------ episode screenshots (series / season)
  // A job runs on the server; a badge at the bottom right follows it while the window is closed (and after a reload).
  var PILL_CSS = '.mcf-pills{position:fixed;right:1em;bottom:1em;z-index:99998;display:flex;flex-direction:column;gap:.5em;align-items:flex-end;font-size:.9em}' +
    '.mcf-pill{background:#202020;color:#eee;border-radius:2em;padding:.55em 1em;box-shadow:0 .3em 1.2em rgba(0,0,0,.6);cursor:pointer;display:flex;gap:.7em;align-items:center;max-width:26em}' +
    '.mcf-pill b{font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.mcf-pill .mcf-x{opacity:.6;padding:0 .2em}' +
    '.mcf-pill.done{background:#14384a}';
  var shotJobs = {};      // job id -> { job, pill }
  var shotListeners = []; // open dialogs that want every update

  function ensureCss() {
    if (!document.getElementById('mcfCss')) {
      var st = document.createElement('style'); st.id = 'mcfCss'; st.textContent = CSS + PILL_CSS; document.head.appendChild(st);
    }
  }
  function pills() {
    var box = document.querySelector('.mcf-pills');
    if (!box) { box = document.createElement('div'); box.className = 'mcf-pills'; document.body.appendChild(box); }
    return box;
  }
  function shotText(j) {
    return j.finished
      ? (j.stopped ? 'Stopped. ' : 'Done. ') + j.saved + ' saved, ' + j.skipped + ' kept, ' + j.errors.length + ' failed.'
      : j.done + ' / ' + j.total + ' · ' + (j.current || '');
  }
  /** Follow a job: one poller per job, a badge, and every open dialog for it gets each update. */
  function trackShots(j) {
    ensureCss();
    var t = shotJobs[j.id];
    if (!t) {
      var pill = document.createElement('div');
      pill.className = 'mcf-pill';
      pill.innerHTML = '<span>📷</span><b></b><span class="mcf-x" title="Hide (the job keeps running)">✕</span>';
      pill.addEventListener('click', function (e) {
        if (e.target.closest('.mcf-x')) { pill.remove(); return; }
        var cur = shotJobs[j.id].job;
        if (cur.finished) { pill.remove(); if (cur.saved) reloadView(); } else openScreenshots(cur.itemId);
      });
      pills().appendChild(pill);
      t = shotJobs[j.id] = { job: j, pill: pill };
      poll();
    }
    update(j);
    function update(job) {
      t.job = job;
      t.pill.querySelector('b').textContent = 'Screenshots · ' + job.title + ' · ' + shotText(job) + (job.finished && job.saved ? ' Click to reload.' : '');
      t.pill.classList.toggle('done', !!job.finished);
      shotListeners.forEach(function (fn) { fn(job); });
    }
    function poll() {
      http('GET', 'MovieCurator/ScreenshotJobs/' + j.id).then(function (job) {
        update(job);
        if (!job.finished) setTimeout(poll, 1000);
      }, function () { setTimeout(poll, 3000); });
    }
  }
  // after a page load: badges for jobs still running (only admins can read them; others just get nothing)
  setTimeout(function () {
    if (!api() || !api().accessToken || !api().accessToken()) return;
    isAdmin().then(function (admin) { if (admin) checkRunning(); });
  }, 3000);
  function checkRunning() {
    http('GET', 'MovieCurator/ScreenshotJobs').then(function (list) { (list || []).forEach(trackShots); }, function () { /* not reachable */ });
  }

  function openScreenshots(id) {
    ensureCss();
    var old = document.querySelector('.mcf-shots');
    if (old) old.remove();
    getItem(id).then(function (item) {
      var title = item.Type === 'Season' ? (item.SeriesName || '') + ' · ' + item.Name : item.Name;
      var wrap = document.createElement('div');
      wrap.className = 'mcf mcf-shots';
      wrap.innerHTML = '<div class="mcf-box" style="height:auto;width:min(34em,94vw)"><div class="mcf-head" style="border:0">' +
        '<div class="mcf-title"><h3>Episode screenshots: ' + esc(title) +
          '<span class="mcf-where">One frame from each episode\'s video becomes its thumbnail. Runs on the server: you can close this window.</span></h3>' +
          '<button type="button" class="mcf-close">Close</button></div>' +
        '<div class="mcf-fields" style="margin-top:1em">' +
          '<label>Episodes<select class="mcf-mode" style="display:block;width:100%;margin-top:.2em;padding:.5em;font-size:1em;background:#2a2a2a;color:#eee;border:1px solid #4a4a4a;border-radius:.3em">' +
            '<option value="missing">Only episodes without an image</option><option value="all">Replace every episode image</option></select></label>' +
          '<label>Take the frame at (% of each episode)<input type="number" class="mcf-pct" value="10" min="1" max="95" step="1"></label>' +
          '<div class="mcf-meta" style="margin:-.4em 0 .8em">10% skips most openings. Try another value if many frames are black or show the opening.</div>' +
        '</div>' +
        '<div class="mcf-prog" hidden><div></div></div>' +
        '<div class="mcf-status" style="margin-top:.6em;white-space:pre-line"></div>' +
        '<div class="mcf-actions"><button type="button" class="mcf-stop" hidden>Stop</button><button type="button" class="mcf-go mcf-start">Start</button></div>' +
        '</div></div>';
      document.body.appendChild(wrap);
      var $ = function (s) { return wrap.querySelector(s); };
      var jobId = null;

      function show(j) {
        if (j.id !== jobId) return;
        var p = $('.mcf-prog');
        p.hidden = j.finished;
        p.firstChild.style.width = Math.round(100 * j.done / Math.max(1, j.total)) + '%';
        $('.mcf-status').textContent = shotText(j) +
          (j.finished && j.errors.length ? '\n' + j.errors.slice(0, 8).join('\n') + (j.errors.length > 8 ? '\n…' : '') : '');
        $('.mcf-stop').hidden = j.finished;
        $('.mcf-start').disabled = !j.finished;
        if (j.finished) $('.mcf-start').textContent = 'Run again';
      }
      shotListeners.push(show);
      function close() {
        shotListeners = shotListeners.filter(function (fn) { return fn !== show; });
        document.removeEventListener('keydown', onKey, true);
        wrap.remove(); // the job (if any) keeps running; its badge stays
      }
      function onKey(e) { if (e.key === 'Escape') { e.stopPropagation(); close(); } }
      document.addEventListener('keydown', onKey, true);

      // a job already running for this show / season: show it instead of an empty form
      Object.keys(shotJobs).forEach(function (k) {
        var j = shotJobs[k].job;
        if (j.itemId === item.Id && !j.finished) { jobId = j.id; show(j); }
      });
      if (!jobId) {
        http('GET', 'MovieCurator/ScreenshotJobs').then(function (list) {
          var j = (list || []).filter(function (x) { return x.itemId === item.Id; })[0];
          if (j && !jobId) { jobId = j.id; trackShots(j); show(j); }
        }, function () { /* none */ });
      }

      wrap.addEventListener('click', function (e) {
        if (e.target === wrap || e.target.closest('.mcf-close')) { close(); return; }
        if (e.target.closest('.mcf-stop') && jobId) http('POST', 'MovieCurator/ScreenshotJobs/' + jobId + '/Stop');
        if (e.target.closest('.mcf-start')) {
          var mode = $('.mcf-mode').value;
          if (mode === 'all' && !confirm('Replace the image of every episode in ' + title + ' with a screenshot?')) return;
          $('.mcf-start').disabled = true;
          $('.mcf-status').textContent = 'Starting…';
          http('POST', 'MovieCurator/ScreenshotJobs', { itemId: item.Id, percent: parseFloat($('.mcf-pct').value) || 10, mode: mode }).then(function (j) {
            jobId = j.id;
            trackShots(j);
            show(j);
          }, function (err) { $('.mcf-start').disabled = false; $('.mcf-status').textContent = 'Could not start: ' + err.message; });
        }
      });
    }).catch(function (e) { alert('Episode screenshots: could not read the item (' + e.message + ')'); });
  }

  /** Show the new metadata: reload the page (same URL, so it comes back to this item). */
  function reloadView() { location.reload(); }
})();
