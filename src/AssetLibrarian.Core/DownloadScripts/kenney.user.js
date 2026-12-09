// ==UserScript==
// @name         Asset Librarian: Kenney downloads
// @namespace    asset-librarian
// @version      1.0
// @description  Downloads Kenney's free (CC0) asset packs from kenney.nl into Downloads/Kenney/<pack name>/.
// @match        https://kenney.nl/*
// @match        https://www.kenney.nl/*
// @grant        GM_download
// @grant        GM_registerMenuCommand
// @grant        GM_getValue
// @grant        GM_setValue
// ==/UserScript==
//
// Made by Asset Librarian. Kenney's assets are CC0 (public domain). Each zip includes Kenney's licence file.
// Tip: Kenney sells "Kenney Game Assets All-in-1" (kenney.itch.io/kenney-game-assets), everything in one
// download, and buying it supports him. This script is for grabbing packs from kenney.nl directly.
//
// HOW TO USE (Tampermonkey):
// 1. Tampermonkey > Dashboard > Settings. Set "Config mode" to Advanced. Under "Downloads":
//      - Download Mode: Browser API (accept Chrome's permission prompt)
//      - Whitelisted File Extensions: add  .zip
// 2. Tampermonkey > Create a new script, delete what's there, paste this whole script, File > Save.
// 3. Open https://kenney.nl/assets (or a category page, to get only those packs). Click the Tampermonkey icon:
//      "Kenney: dry run (list only)"   first. Press F12 > Console to see the table.
//      "Kenney: download these packs"  when the list looks right. Keep the tab open until it says it's finished.
// Packs already downloaded are remembered and skipped ("Kenney: forget what was downloaded" resets that).

(function () {
  'use strict';
  const DELAY_MS = 5000;       // pause between downloads, to go easy on Kenney's site
  const PAGE_DELAY_MS = 1500;  // pause between reading pages
  const MAX_LIST_PAGES = 60;
  const ROOT = 'Kenney';

  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const clean = t => (t || '').replace(/\s+/g, ' ').trim();
  const folderName = t => clean((t || '').replace(/[<>:"/\\|?*\x00-\x1f]/g, ' ')).replace(/[. ]+$/, '') || 'Unknown pack';
  const fileSafe = t => clean((t || '').replace(/[<>:"/\\|?*\x00-\x1f]/g, '_')) || 'download.zip';
  const isPack = u => u.origin === location.origin && /^\/assets\/[a-z0-9][a-z0-9-]*\/?$/i.test(u.pathname);
  const isListPage = u => u.origin === location.origin && /^\/assets/i.test(u.pathname) && /page/i.test(u.pathname + u.search);

  const load = async url => {
    const res = await fetch(url, { credentials: 'include' });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return new DOMParser().parseFromString(await res.text(), 'text/html');
  };
  const links = (doc, base) => [...doc.querySelectorAll('a[href]')].map(a => { try { return new URL(a.getAttribute('href'), base); } catch (e) { return null; } }).filter(Boolean);

  const download = (url, name) => new Promise(resolve => {
    GM_download({
      url, name, conflictAction: 'uniquify', saveAs: false,
      onload: () => resolve(null),
      onerror: e => resolve((e && (e.error || e.details && e.details.current)) || 'failed'),
      ontimeout: () => resolve('timed out'),
    });
  });

  // Every pack linked from this page and the list pages after it.
  async function findPacks() {
    const packs = new Map(), seen = new Set([location.href]), queue = [];
    const take = (doc, base) => {
      for (const u of links(doc, base)) {
        u.hash = '';
        if (isPack(u)) packs.set(u.pathname.replace(/\/$/, ''), u.href);
        else if (isListPage(u) && !seen.has(u.href) && seen.size < MAX_LIST_PAGES) { seen.add(u.href); queue.push(u.href); }
      }
    };
    if (isPack(new URL(location.href))) packs.set(location.pathname.replace(/\/$/, ''), location.href);
    take(document, location.href);
    while (queue.length) {
      const url = queue.shift();
      console.log('[Kenney] reading list page ' + url);
      try { take(await load(url), url); } catch (e) { console.log('[Kenney] could not read ' + url + ': ' + e.message); }
      await sleep(PAGE_DELAY_MS);
    }
    return [...packs.values()];
  }

  async function plan() {
    const done = GM_getValue('done', {});
    const rows = [];
    const packs = await findPacks();
    for (const [i, url] of packs.entries()) {
      console.log(`[Kenney] ${i + 1}/${packs.length} ${url}`);
      if (done[url]) { rows.push({ pack: url.split('/').pop(), file: '', status: 'already downloaded', url }); continue; }
      try {
        const doc = await load(url);
        const title = folderName((doc.querySelector('h1') || {}).textContent || url.split('/').pop());
        const zip = links(doc, url).find(u => /\.zip$/i.test(u.pathname));
        if (!zip) rows.push({ pack: title, file: '', status: 'no zip link found', url });
        else rows.push({ pack: title, file: fileSafe(decodeURIComponent(zip.pathname.split('/').pop())), status: 'to download', url, zip: zip.href });
      } catch (e) { rows.push({ pack: url, file: '', status: 'could not read: ' + e.message, url }); }
      await sleep(PAGE_DELAY_MS);
    }
    return rows;
  }

  async function run(dry) {
    const rows = await plan();
    console.table(rows.map(({ pack, file, status }) => ({ pack, file, status })));
    const todo = rows.filter(r => r.status === 'to download');
    if (dry) { alert(`Kenney dry run: ${todo.length} packs to download out of ${rows.length} found. See the Console (F12) for the list.`); return; }
    const done = GM_getValue('done', {});
    let ok = 0; const failed = [];
    for (const [i, r] of todo.entries()) {
      const path = `${ROOT}/${r.pack}/${r.file}`;
      console.log(`[Kenney] ${i + 1}/${todo.length} ${path}`);
      const err = await download(r.zip, path);
      if (err) failed.push(`${path}: ${err}`); else { ok++; done[r.url] = true; GM_setValue('done', done); }
      await sleep(DELAY_MS);
    }
    if (failed.length) console.log('[Kenney] Failed:\n' + failed.join('\n'));
    alert(`Kenney: finished. ${ok} downloaded, ${failed.length} failed (see Console).`);
  }

  GM_registerMenuCommand('Kenney: dry run (list only)', () => run(true));
  GM_registerMenuCommand('Kenney: download these packs', () => run(false));
  GM_registerMenuCommand('Kenney: forget what was downloaded', () => { GM_setValue('done', {}); alert('Forgotten. Everything will download again next time.'); });
})();
