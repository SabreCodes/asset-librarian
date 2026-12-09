// ==UserScript==
// @name         Asset Librarian: itch.io library downloads
// @namespace    asset-librarian
// @version      1.0
// @description  Downloads everything in your itch.io library into Downloads/itch.io/<creator>/<title>/, using your own itch.io API key.
// @match        https://itch.io/*
// @grant        GM_download
// @grant        GM_xmlhttpRequest
// @grant        GM_registerMenuCommand
// @grant        GM_getValue
// @grant        GM_setValue
// @connect      api.itch.io
// @connect      *
// ==/UserScript==
//
// Made by Asset Librarian. Only downloads things you already own; nothing is sent anywhere except to itch.io.
//
// HOW TO USE (Tampermonkey):
// 1. Tampermonkey > Dashboard > Settings. Set "Config mode" to Advanced. Under "Downloads":
//      - Download Mode: Browser API (accept Chrome's permission prompt)
//      - Whitelisted File Extensions: add  .zip  .rar  .7z  .unitypackage  .blend  .fbx  .png  .wav  .ogg  .mp3  .pdf
// 2. Tampermonkey > Create a new script, delete what's there, paste this whole script, File > Save.
// 3. Make an API key at https://itch.io/user/settings/api-keys ("Generate new API key"). You can revoke it there any time.
// 4. Open any itch.io page. Click the Tampermonkey icon and choose:
//      "itch.io: set my API key"      and paste the key (it is kept only in Tampermonkey on this PC).
//      "itch.io: dry run (list only)" first. Press F12 > Console to see the table.
//      "itch.io: download everything" when the list looks right. Keep the tab open until it says it's finished.
// Files already downloaded are remembered and skipped next time ("itch.io: forget what was downloaded" resets that).
// Files hosted somewhere else (Google Drive, Dropbox...) can't be fetched; they are listed at the end for you to get by hand.

(function () {
  'use strict';
  const API = 'https://api.itch.io';
  const DELAY_MS = 5000;      // pause between downloads, to go easy on itch.io
  const CALL_DELAY_MS = 1000; // pause between API calls
  const ROOT = 'itch.io';     // folder inside Downloads

  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const clean = t => (t || '').replace(/\s+/g, ' ').trim();
  const folderName = t => clean((t || '').replace(/[<>:"/\\|?*\x00-\x1f]/g, ' ')).replace(/[. ]+$/, '') || 'Unknown';
  const fileSafe = t => clean((t || '').replace(/[<>:"/\\|?*\x00-\x1f]/g, '_')) || 'download';
  const key = () => GM_getValue('apiKey', '');

  const call = (path, params) => new Promise((resolve, reject) => {
    const url = new URL(API + path);
    Object.entries(params || {}).forEach(([k, v]) => url.searchParams.set(k, v));
    GM_xmlhttpRequest({
      method: 'GET', url: url.toString(), timeout: 30000,
      headers: { Authorization: key(), Accept: 'application/vnd.itch.v2' },
      onload: r => {
        if (r.status === 401 || r.status === 403) return reject(new Error('itch.io refused the API key (make a new one and set it again)'));
        if (r.status < 200 || r.status >= 300) return reject(new Error(`HTTP ${r.status}`));
        try { resolve(JSON.parse(r.responseText)); } catch (e) { reject(new Error('Bad reply from itch.io')); }
      },
      onerror: () => reject(new Error('Network error')),
      ontimeout: () => reject(new Error('Timed out')),
    });
  });

  // The download link redirects to the real file; ask for the final address so the API key isn't in the download history.
  const resolveFile = (uploadId, keyId) => new Promise(resolve => {
    const url = `${API}/uploads/${uploadId}/download?api_key=${encodeURIComponent(key())}&download_key_id=${keyId}`;
    GM_xmlhttpRequest({
      method: 'HEAD', url, timeout: 30000,
      // The file host may refuse a HEAD request, but by then we already know where it lives.
      onload: r => resolve(r.finalUrl && !r.finalUrl.startsWith(API) ? r.finalUrl : url),
      onerror: () => resolve(url), ontimeout: () => resolve(url),
    });
  });

  const download = (url, name) => new Promise(resolve => {
    GM_download({
      url, name, conflictAction: 'uniquify', saveAs: false,
      onload: () => resolve(null),
      onerror: e => resolve((e && (e.error || e.details && e.details.current)) || 'failed'),
      ontimeout: () => resolve('timed out'),
    });
  });

  async function ownedKeys() {
    const all = [];
    for (let page = 1; page < 500; page++) {
      const r = await call('/profile/owned-keys', { page });
      const keys = r.owned_keys || [];
      all.push(...keys);
      console.log(`[itch.io] page ${page}: ${keys.length} items`);
      if (!keys.length || (r.per_page && keys.length < r.per_page)) break;
      await sleep(CALL_DELAY_MS);
    }
    return all;
  }

  async function plan() {
    if (!key()) { alert('Set your itch.io API key first (Tampermonkey menu > "itch.io: set my API key").'); return null; }
    const done = GM_getValue('done', {});
    const rows = [], elsewhere = [];
    for (const k of await ownedKeys()) {
      const g = k.game || {};
      const creator = folderName((g.user && (g.user.display_name || g.user.username)) || 'Unknown');
      const title = folderName(g.title || `game ${k.game_id}`);
      await sleep(CALL_DELAY_MS);
      let uploads = [];
      try { uploads = (await call(`/games/${k.game_id}/uploads`, { download_key: k.id, download_key_id: k.id })).uploads || []; }
      catch (e) { rows.push({ creator, title, file: '(could not list files)', size: '', status: e.message }); continue; }
      for (const u of uploads) {
        if (u.storage && u.storage !== 'hosted') { elsewhere.push(`${title}: ${u.display_name || u.filename || 'external link'} (${g.url || ''})`); continue; }
        const name = fileSafe(u.filename || `upload ${u.id}`);
        rows.push({
          creator, title, file: name, size: u.size ? `${Math.round(u.size / 1048576)} MB` : '',
          status: done[u.id] ? 'already downloaded' : 'to download', uploadId: u.id, keyId: k.id,
          path: `${ROOT}/${creator}/${title}/${name}`,
        });
      }
    }
    return { rows, elsewhere };
  }

  async function run(dry) {
    let p;
    try { p = await plan(); } catch (e) { alert('itch.io: ' + e.message); return; }
    if (!p) return;
    console.table(p.rows.map(({ creator, title, file, size, status }) => ({ creator, title, file, size, status })));
    if (p.elsewhere.length) console.log('[itch.io] Hosted elsewhere, get these by hand:\n' + p.elsewhere.join('\n'));
    const todo = p.rows.filter(r => r.status === 'to download');
    if (dry) { alert(`itch.io dry run: ${todo.length} files to download, ${p.rows.length - todo.length} skipped, ${p.elsewhere.length} hosted elsewhere. See the Console (F12) for the list.`); return; }
    const done = GM_getValue('done', {});
    let ok = 0; const failed = [];
    for (const [i, r] of todo.entries()) {
      console.log(`[itch.io] ${i + 1}/${todo.length} ${r.path}`);
      const url = await resolveFile(r.uploadId, r.keyId);
      const err = await download(url, r.path);
      if (err) failed.push(`${r.path}: ${err}`); else { ok++; done[r.uploadId] = true; GM_setValue('done', done); }
      await sleep(DELAY_MS);
    }
    if (failed.length) console.log('[itch.io] Failed:\n' + failed.join('\n'));
    alert(`itch.io: finished. ${ok} downloaded, ${failed.length} failed, ${p.elsewhere.length} hosted elsewhere (see Console).`);
  }

  GM_registerMenuCommand('itch.io: set my API key', () => {
    const k = prompt('Paste your itch.io API key (from itch.io/user/settings/api-keys):', '');
    if (k !== null) { GM_setValue('apiKey', k.trim()); alert(k.trim() ? 'Key saved.' : 'Key removed.'); }
  });
  GM_registerMenuCommand('itch.io: dry run (list only)', () => run(true));
  GM_registerMenuCommand('itch.io: download everything', () => run(false));
  GM_registerMenuCommand('itch.io: forget what was downloaded', () => { GM_setValue('done', {}); alert('Forgotten. Everything will download again next time.'); });
})();
