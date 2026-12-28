// Page behaviour. Links swap the #view element instead of reloading, so the music never stops.
// Views carry no scripts: they use data-* attributes, and everything is handled here by delegation.
(() => {
    const $ = (sel, root = document) => root.querySelector(sel);
    const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
    const view = $('#view');
    const scroller = $('#scroller');
    const csrfToken = $('meta[name=csrf-token]').content;
    const signedIn = document.body.dataset.user !== '';
    const liked = new Set();
    let pageTitle = document.title;

    const icon = name => `<svg class="ic"><use href="#i-${name}"/></svg>`;
    const formatTime = s => {
        const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, two = n => String(n).padStart(2, '0');
        return `${h ? `${h}:${two(m)}` : m}:${two(Math.floor(s % 60))}`;
    };
    const debounce = (fn, ms) => { let id; return (...a) => { clearTimeout(id); id = setTimeout(() => fn(...a), ms); }; };

    // Stable colour per name. Must match Ui.Hue() in Models/ViewModels.cs.
    function hue(text) {
        let h = 7;
        for (let i = 0; i < text.length; i++) h = (h * 31 + text.charCodeAt(i)) % 360;
        return h;
    }

    function el(tag, className, text) {
        const e = document.createElement(tag);
        if (className) e.className = className;
        if (text != null) e.textContent = text;
        return e;
    }

    function coverEl(art, seed, iconName = 'note') {
        const c = el('span', 'cover');
        c.style.setProperty('--h', hue(seed || ''));
        c.innerHTML = icon(iconName);
        if (art && !art.includes('via.placeholder.com')) {
            const img = el('img');
            img.src = art; img.alt = ''; img.draggable = false;
            c.append(img);
        }
        return c;
    }
    const trackCover = t => t.kind === 'radio' ? coverEl(t.art, t.title, 'radio') : coverEl(t.art, t.album || t.title);

    // A broken image reveals the coloured placeholder underneath.
    document.addEventListener('error', e => { if (e.target.matches?.('.cover img')) e.target.remove(); }, true);

    // ---------- Server ----------
    const GENERIC_ERROR = 'Something went wrong. Please try again.';
    async function request(url, options = {}) {
        const headers = { 'X-Requested-With': 'XMLHttpRequest', ...options.headers };
        if (options.method === 'POST') headers.RequestVerificationToken = csrfToken;
        const res = await fetch(url, { ...options, headers });
        if (res.status === 401) { location.href = '/Account/Login'; throw new Error('Please log in again.'); }
        if (!res.ok) throw new Error(GENERIC_ERROR);
        return res;
    }
    async function checked(res) {
        const data = await res.json();
        if (data.success === false) throw new Error(data.message || GENERIC_ERROR);
        return data;
    }
    const getJson = url => request(url).then(r => r.json());
    const postForm = (url, data) => request(url, { method: 'POST', body: new URLSearchParams(data) }).then(checked);
    const postJson = (url, data) => request(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) }).then(checked);
    const parse = html => new DOMParser().parseFromString(html, 'text/html');

    // ---------- Toasts and dialogs ----------
    function toast(message, action) {
        const t = el('div', 'toast', message);
        if (action) {
            const b = el('button', '', action.label);
            b.onclick = () => { t.remove(); action.run(); };
            t.append(b);
        }
        const box = $('#toasts');
        while (box.children.length > 1) box.firstChild.remove();
        box.append(t);
        setTimeout(() => t.remove(), action ? 6000 : 3000);
    }
    const showError = e => toast(e instanceof TypeError ? "Can't reach the server. Check your connection." : e.message);

    /** Resolves to the text typed (or true when there is no input), or null if cancelled. */
    function ask({ title, body = '', input = null, ok = 'OK', danger = false, cancel = true }) {
        const d = $('#dialog'), field = $('input', d), submit = $('[type=submit]', d), cancelBtn = $('[data-cancel]', d);
        $('h2', d).textContent = title;
        $('.dialog-body', d).replaceChildren(body);
        field.hidden = input === null;
        field.value = input ?? '';
        field.setAttribute('aria-label', title);
        submit.textContent = ok;
        submit.classList.toggle('danger', danger);
        cancelBtn.hidden = !cancel;
        cancelBtn.onclick = () => d.close();
        $('form', d).onsubmit = e => {
            e.preventDefault();
            if (input === null || field.value.trim()) d.close('ok');
        };
        d.returnValue = '';
        d.showModal();
        if (input !== null) field.select();
        return new Promise(done => d.addEventListener('close', () =>
            done(d.returnValue === 'ok' ? (input === null ? true : field.value.trim()) : null), { once: true }));
    }

    function showShortcuts() {
        const dl = el('dl');
        [['Space', 'Play / pause'], ['Ctrl → / ←', 'Next / previous'], ['→ / ←', 'Skip 5 seconds'], ['Ctrl ↑ / ↓', 'Volume'],
         ['M', 'Mute'], ['S', 'Shuffle'], ['R', 'Repeat'], ['L', 'Like current song'], ['Q', 'Queue'], ['F', 'Full screen video'], ['Ctrl K', 'Search']]
            .forEach(([k, what]) => { const dt = el('dt'); dt.append(el('kbd', '', k)); dl.append(dt, el('dd', '', what)); });
        ask({ title: 'Keyboard shortcuts', body: dl, ok: 'Got it', cancel: false });
    }

    // ---------- Video ----------
    // The video page uses the browser's own controls. Only one thing sounds at a time: video or music.
    const video = () => $('video', view);
    const toggleVideo = v => v.paused ? v.play().catch(() => {}) : v.pause();
    function stopVideo() {
        const v = video();
        if (!v) return;
        saveVideo(v);
        clearTimeout(convertTimer);
        v.pause();
        v.removeAttribute('src');                                      // ends the download
        v.load();
    }
    view.addEventListener('play', () => { if (Player.playing) Player.toggle(); }, true);
    view.addEventListener('error', e => { if (e.target.matches('video')) videoFailed(e.target); }, true);
    view.addEventListener('loadedmetadata', e => {
        const v = e.target;
        if (!v.matches('video')) return;
        const at = v.resumeAt;
        v.resumeAt = 0;
        if (at > 0 && at < v.duration - 5) {
            v.currentTime = at;
            if (!v.greeted) toast(`Resumed at ${formatTime(at)}`, { label: 'Start over', run: () => { v.currentTime = 0; } });
        }
        v.greeted = true;
        v.ready = true;                                                // from here on the position is worth saving
    }, true);
    view.addEventListener('timeupdate', e => { if (Math.abs(e.target.currentTime - (e.target.savedAt ?? 0)) >= 10) saveVideo(e.target); }, true);
    view.addEventListener('pause', e => { if (!e.target.ended) saveVideo(e.target); }, true);
    view.addEventListener('ended', e => saveVideo(e.target), true);
    window.addEventListener('pagehide', () => { if (video()) saveVideo(video()); });

    const remember = (key, value) => { try { localStorage.setItem(key, value); } catch { /* not essential */ } };

    /** Keeps the place in the server, so that it can be resumed on another device. The credits count as the end. */
    function saveVideo(v) {
        if (!v.ready || !v.duration || v.savedAt === v.currentTime) return;
        const finished = v.ended || v.currentTime > v.duration * .95;
        if (v.finished && finished) return;
        if (!v.savedAt && v.currentTime < 5) return;                   // opened and left
        v.savedAt = v.currentTime;
        v.finished = finished;
        request('/Videos/Progress', { method: 'POST', keepalive: true, body: new URLSearchParams({ id: v.dataset.videoId, position: Math.floor(v.currentTime), finished }) }).catch(() => {});
    }

    // Some files need a copy made by the server: for another audio track, or for sound or picture the browser can't play.
    let convertTimer = null;
    const wanted = v => ({ id: v.dataset.videoId, audio: $('#video-audio')?.value || 0, picture: v.convertPicture });

    function setupVideo() {
        const v = video();
        if (!v || v.dataset.setup) return;
        v.dataset.setup = '1';
        v.resumeAt = +v.dataset.position;
        const support = v.dataset.picture;
        v.convertPicture = support === 'no' || (support !== 'yes' && !v.canPlayType(support));
        const audio = $('#video-audio');
        const saved = localStorage.getItem('rw_audio_' + v.dataset.videoId);
        if (audio && saved && audio.options[saved]) audio.value = saved;

        const subtitles = $('#video-subtitles');
        if (subtitles) {
            const language = localStorage.getItem('rw_subtitles');
            const i = language ? [...v.textTracks].findIndex(t => t.language === language) : -1;
            if (i >= 0) showSubtitles(v, i);
            v.textTracks.addEventListener('change', () => {            // also from the video's own menu
                const on = [...v.textTracks].findIndex(t => t.mode === 'showing');
                subtitles.value = on;
                remember('rw_subtitles', on >= 0 ? v.textTracks[on].language : '');
            });
        }
        chooseSource(v);
    }
    function showSubtitles(v, index) {
        [...v.textTracks].forEach((t, i) => { t.mode = i === index ? 'showing' : 'disabled'; });
        $('#video-subtitles').value = index;
        const track = $$('track', v)[index];
        if (track && track.readyState < 2) {
            const wait = setTimeout(() => toast('Reading the subtitles. With a long movie this can take a minute.'), 1500);
            track.addEventListener('load', () => clearTimeout(wait), { once: true });
            track.addEventListener('error', () => { clearTimeout(wait); toast("These subtitles can't be read."); }, { once: true });
        }
    }
    function setSource(v, url) {
        const paused = v.getAttribute('src') && v.paused;
        if (v.ready) v.resumeAt = v.currentTime;
        v.ready = false;
        notice(v, '');
        v.src = url;
        if (!paused) v.play().catch(() => {});
    }
    function notice(v, text, { button = '', progress = null } = {}) {
        const box = $('.video-notice', view), bar = $('progress', box), b = $('button', box);
        box.hidden = !text;
        $('p', box).textContent = text;
        bar.hidden = progress === null;
        if (progress === null) bar.removeAttribute('value'); else bar.value = progress;
        b.hidden = !button;
        b.textContent = button;
    }
    async function chooseSource(v) {
        clearTimeout(convertTimer);
        const { problem, canConvert, videoId } = v.dataset;
        const want = wanted(v);
        const direct = `/Videos/Stream/${videoId}`;
        if (!canConvert || (!problem && +want.audio === 0 && !v.convertPicture && !v.directFailed)) { setSource(v, direct); return; }
        try {
            const { state, progress } = await getJson('/Videos/ConversionStatus?' + new URLSearchParams(want));
            if (video() !== v || JSON.stringify(want) !== JSON.stringify(wanted(v))) return;   // something else was chosen meanwhile
            if (state === 'ready') { setSource(v, `/Videos/Converted/${videoId}?audio=${want.audio}&picture=${want.picture}`); return; }
            if (state === 'working') {
                v.working = true;
                notice(v, progress ? `Preparing the video: ${Math.floor(progress * 100)}%. Keep this page open.` : 'Preparing the video…', { button: 'Cancel', progress });
                convertTimer = setTimeout(() => chooseSource(v), 2000);
                return;
            }
            v.working = false;
            notice(v, state === 'failed' ? "The video couldn't be prepared. The file may be damaged, or the server may be out of space."
                : v.convertPicture ? "Your browser can't show this video's picture format. It can be converted once, but it may take as long as the movie itself."
                : +want.audio > 0 ? 'This audio track needs a copy of the video. It is made once and usually takes a few minutes.'
                : problem && problem !== 'format' ? `Browsers can't play this movie's sound (${problem}). It can be converted once and usually takes a few minutes.`
                : "Your browser can't play this file as it is. It can be converted once and usually takes a few minutes.",
                { button: state === 'failed' ? 'Try again' : 'Prepare video' });
        } catch (e) { showError(e); }
    }
    function videoFailed(v) {
        const src = v.getAttribute('src') || '';
        if (!src) return;
        if (v.dataset.canConvert && !(src.includes('/Converted/') && v.convertPicture)) {
            if (src.includes('/Converted/')) v.convertPicture = true;  // the new container was not enough
            else v.directFailed = true;
            if (v.ready) { v.resumeAt = v.currentTime; v.ready = false; }
            chooseSource(v);
        } else toast("This video can't be played. The file may have been moved, or your browser doesn't support its format.");
    }
    view.addEventListener('change', e => {
        const v = video();
        if (e.target.id === 'video-subtitles') showSubtitles(v, +e.target.value);
        else if (e.target.id === 'video-audio') {
            remember('rw_audio_' + v.dataset.videoId, e.target.value);
            chooseSource(v);
        }
    });

    // ---------- Navigation ----------
    let navigation = null;
    let entry = history.state?.entry ?? 0;
    const scrolls = new Map();
    history.scrollRestoration = 'manual';
    history.replaceState({ entry }, '');

    async function navigate(url, { mode = 'push', keepScroll = false } = {}) {
        navigation?.abort();
        const mine = navigation = new AbortController();
        closeMenu();
        document.body.classList.add('navigating');
        try {
            const res = await fetch(url, { signal: mine.signal });
            const isPage = res.headers.get('content-type')?.includes('text/html');
            const doc = isPage ? parse(await res.text()) : null;
            const fresh = doc && $('#view', doc);
            // Anything that is not one of our pages, for this same user, needs a real page load.
            if (!fresh || doc.body.dataset.user !== document.body.dataset.user) { location.href = url; return; }

            if (mode === 'push') {
                scrolls.set(entry, scroller.scrollTop);
                history.pushState({ entry: ++entry }, '', res.url);
            } else if (mode === 'replace') history.replaceState({ entry }, '', res.url);

            const top = keepScroll ? scroller.scrollTop : mode === 'pop' ? scrolls.get(entry) || 0 : 0;
            const active = view.contains(document.activeElement) ? document.activeElement : null;

            stopVideo();
            view.innerHTML = fresh.innerHTML;
            view.dataset.page = fresh.dataset.page || '';
            pageTitle = doc.title;
            scroller.scrollTop = top;

            const twin = mode === 'replace' && active?.name && $(`[name="${CSS.escape(active.name)}"]`, view);
            if (twin) {                                                // keep typing in a live filter
                twin.focus();
                if (active.type === 'search') { twin.value = active.value; twin.setSelectionRange(active.selectionStart, active.selectionEnd); }
            } else if (mode === 'push' && document.activeElement !== $('#search')) scroller.focus({ preventScroll: true });
            closeNowPlaying();
            viewChanged();
        } catch (e) {
            if (e.name !== 'AbortError') showError(e);
        } finally {
            if (navigation === mine) { navigation = null; document.body.classList.remove('navigating'); }
        }
    }
    // A page with a video is left alone, or the video would start again.
    const refresh = () => video() ? undefined : navigate(location.href, { mode: 'replace', keepScroll: true });

    window.addEventListener('popstate', e => {
        scrolls.set(entry, scroller.scrollTop);
        entry = e.state?.entry ?? 0;
        navigate(location.href, { mode: 'pop' });
    });

    const moreObserver = new IntersectionObserver(entries => entries.forEach(async ({ isIntersecting, target }) => {
        if (!isIntersecting) return;
        moreObserver.unobserve(target);
        target.textContent = 'Loading…';
        try {
            const doc = parse(await (await request(target.href)).text());
            if (!target.isConnected) return;
            $('[data-list]', view).append(...$$('[data-track], [data-video]', doc));
            const more = $('[data-more]', doc);
            if (more) { target.replaceWith(more); moreObserver.observe(more); } else target.remove();
            markCurrent();
            markLiked();
        } catch (e) { target.textContent = 'Load more'; showError(e); }
    }), { root: scroller, rootMargin: '600px' });

    function viewChanged() {
        const page = view.dataset.page;
        $$('[data-nav]').forEach(a => {
            const on = a.dataset.nav.split(' ').includes(page);
            a.classList.toggle('on', on);
            if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
        });
        $$('#sidebar-playlists a').forEach(a => a.classList.toggle('on', a.pathname === location.pathname));
        const search = $('#search');
        if (search !== document.activeElement)
            search.value = page === 'search' ? new URLSearchParams(location.search).get('q') || '' : '';
        $$('[data-more]', view).forEach(a => moreObserver.observe(a));
        setupVideo();
        markCurrent();
        markLiked();
        drawTitle();
    }

    const submitLive = debounce(form => {
        if (!form.isConnected) return;
        const q = new URLSearchParams([...new FormData(form)].filter(([, v]) => v !== '')).toString();
        navigate(form.getAttribute('action') + (q ? '?' + q : ''), { mode: 'replace' });
    }, 250);
    const liveSearch = debounce(() => {
        const q = $('#search').value.trim();
        const searching = view.dataset.page === 'search';
        if (q || searching) navigate('/Home/Search' + (q ? '?q=' + encodeURIComponent(q) : ''), { mode: searching ? 'replace' : 'push' });
    }, 250);
    const suggest = debounce(async input => {
        try {
            const html = await (await request(`/Playlists/Suggestions/${input.dataset.suggest}?q=${encodeURIComponent(input.value)}`)).text();
            if (input.isConnected) $('#suggestions').innerHTML = html;
        } catch (e) { showError(e); }
    }, 250);

    // ---------- Tracks ----------
    const trackOf = node => {
        const { id, kind = 'song', title, artist = '', album = '', art = '' } = node.dataset;
        return { id, kind, title, artist, album, art };
    };

    async function playList(list, node) {
        const rows = $$('[data-track]', list);
        let tracks = rows.map(trackOf);
        let i = node ? rows.indexOf(node) : null;
        if (list.dataset.source && $('[data-more]', view)) {
            try {
                const all = await getJson(list.dataset.source);
                const at = node ? all.findIndex(t => String(t.id) === node.dataset.id) : null;
                if (at !== -1) { tracks = all; i = at; }
            } catch { /* play the rows already on the page */ }
        }
        Player.play(tracks, i, list.dataset.context);
    }
    function playTrack(node) {
        const list = node.closest('[data-list]');
        const t = trackOf(node);
        if (Player.current && Player.keyOf(Player.current) === Player.keyOf(t)) Player.toggle();
        else if (list) return playList(list, node);
        else Player.play([t]);
    }
    async function playPlaylist(id) {
        const context = 'playlist:' + id;
        if (Player.current && Player.context === context) Player.toggle();
        else Player.play(await getJson('/Playlists/SongsJson/' + id), null, context);
    }

    function markCurrent() {
        const key = Player.current && Player.keyOf(Player.current);
        $$('[data-track]', view).forEach(n => {
            const on = key === `${n.dataset.kind || 'song'}:${n.dataset.id}`;
            n.classList.toggle('is-current', on);
            n.classList.toggle('sounding', on && Player.playing);
        });
        $$('[data-context-id]').forEach(n => n.classList.toggle('sounding', Player.playing && n.dataset.contextId === Player.context));
    }

    function setLikeButton(b, on) {
        const label = on ? 'Remove from Liked Songs' : 'Save to Liked Songs';
        b.classList.toggle('on', on);
        b.setAttribute('aria-label', label);
        b.title = label;
    }
    function markLiked() {
        $$('.track .like', view).forEach(b => setLikeButton(b, liked.has(b.closest('[data-track]').dataset.id)));
        const t = Player.current;
        $$('[data-np=like]').forEach(b => {
            b.hidden = !t || Player.isRadio(t) || !signedIn;
            setLikeButton(b, !!t && liked.has(t.id));
        });
    }
    async function toggleLike(track) {
        if (!track || track.kind === 'radio' || !signedIn) return;
        const set = on => { if (on) liked.add(track.id); else liked.delete(track.id); markLiked(); };
        const before = liked.has(track.id);
        set(!before);
        try {
            const { favorite } = await postForm('/Songs/ToggleFavorite', { songId: track.id });
            set(favorite);
            toast(favorite ? 'Added to Liked Songs' : 'Removed from Liked Songs', { label: 'Undo', run: () => toggleLike(track) });
            if (view.dataset.page === 'liked') refresh();
        } catch (e) { set(before); showError(e); }
    }

    // ---------- Playlists ----------
    async function loadSidebar() {
        const playlists = await getJson('/Playlists/ListJson');
        $('#sidebar-playlists').replaceChildren(...playlists.map(p => {
            const a = el('a', 'lib-item');
            a.href = '/Playlists/Details/' + p.id;
            a.dataset.contextId = 'playlist:' + p.id;
            a.dataset.playlistCard = p.id;
            a.dataset.name = p.name;
            const text = el('span', 'lib-text');
            text.append(el('b', '', p.name), el('small', '', `Playlist • ${p.count} song${p.count === 1 ? '' : 's'}`));
            a.append(coverEl(p.art, p.name, 'playlist'), text);
            a.classList.toggle('on', a.pathname === location.pathname);
            return a;
        }));
        markCurrent();
    }
    /** After changing a playlist: redraws the sidebar and the current page. */
    const playlistsChanged = () => Promise.all([loadSidebar(), refresh()]);

    async function createPlaylist() {
        const name = await ask({ title: 'Create playlist', input: 'My playlist', ok: 'Create' });
        return name && postForm('/Playlists/Create', { name });
    }
    async function addToPlaylist(playlist, track) {
        await postForm('/Playlists/AddSong', { playlistId: playlist.id, songId: track.id });
        toast(`Added to ${playlist.name}`);
        await playlistsChanged();
    }
    async function removeFromPlaylist(playlistId, track) {
        await postJson('/Playlists/RemoveSong', { playlistId: +playlistId, songId: +track.id });
        toast('Removed from playlist');
        await playlistsChanged();
    }
    async function renamePlaylist(id, oldName) {
        const name = await ask({ title: 'Rename playlist', input: oldName, ok: 'Save' });
        if (!name || name === oldName) return;
        await postForm('/Playlists/Rename', { id, name });
        await playlistsChanged();
    }
    async function deletePlaylist(id, name) {
        const sure = await ask({ title: `Delete ${name}?`, body: "This can't be undone. Your songs stay in your library.", ok: 'Delete', danger: true });
        if (!sure) return;
        await postJson('/Playlists/Delete', +id);
        toast(`${name} deleted`);
        if ($(`[data-playlist-page="${id}"]`)) await Promise.all([loadSidebar(), navigate('/Playlists', { mode: 'replace' })]);
        else await playlistsChanged();
    }
    async function saveOrder(list) {
        try {
            await postJson('/Playlists/UpdateOrder', { playlistId: +list.dataset.playlist, songIds: $$('[data-track]', list).map(r => +r.dataset.id) });
        } catch (e) { showError(e); refresh(); }
    }
    function moveRow(row, up) {
        if (up) row.previousElementSibling.before(row); else row.nextElementSibling.after(row);
        return saveOrder(row.closest('[data-list]'));
    }

    // ---------- Menus ----------
    const menu = $('#ctx-menu');
    let menuRow = null, menuOpener = null;

    function closeMenu() {
        if (menu.hidden) return;
        const hadFocus = menu.contains(document.activeElement);
        menu.hidden = true;
        menuRow?.classList.remove('menu-open');
        if (hadFocus && menuOpener?.isConnected) menuOpener.focus({ preventScroll: true });
        menuRow = menuOpener = null;
    }
    function placeMenu(x, y) {
        menu.style.left = Math.max(8, Math.min(x, innerWidth - menu.offsetWidth - 8)) + 'px';
        menu.style.top = Math.max(8, Math.min(y, innerHeight - menu.offsetHeight - 8)) + 'px';
        $('button', menu)?.focus({ preventScroll: true });
    }
    function fillMenu(items) {
        menu.replaceChildren(...items.filter(Boolean).map(item => {
            if (item === '-') return el('hr');
            if (item.heading) return el('span', 'menu-label', item.heading);
            const b = el('button');
            b.setAttribute('role', 'menuitem');
            b.innerHTML = icon(item.icon);
            b.append(el('span', '', item.label));
            b.onclick = async e => {
                e.stopPropagation();
                if (!item.stay) closeMenu();
                try { await item.run(); } catch (err) { showError(err); }
            };
            return b;
        }));
    }
    function openMenu(items, { x, y, anchor, row }) {
        closeMenu();
        fillMenu(items);
        menu.hidden = false;
        menuOpener = anchor;
        if (row?.matches('.track')) { menuRow = row; row.classList.add('menu-open'); }
        if (anchor) { const r = anchor.getBoundingClientRect(); x = r.right - menu.offsetWidth; y = r.bottom + 4; }
        placeMenu(x, y);
    }
    async function showPlaylistPicker(track) {
        const playlists = await getJson('/Playlists/ListJson');
        if (menu.hidden) return;
        fillMenu([
            { heading: 'Add to playlist' },
            { icon: 'plus', label: 'New playlist', run: async () => { const p = await createPlaylist(); if (p) await addToPlaylist(p, track); } },
            playlists.length > 0 && '-',
            ...playlists.map(p => ({ icon: 'playlist', label: p.name, run: () => addToPlaylist(p, track) }))
        ]);
        placeMenu(menu.offsetLeft, menu.offsetTop);
    }
    function trackMenu(track, row) {
        if (track.kind === 'radio' || !signedIn) return null;
        const playlistId = row?.closest('[data-list]')?.dataset.playlist;
        return [
            { icon: 'next', label: 'Play next', run: () => { Player.playNext(track); toast('Playing next'); } },
            { icon: 'queue', label: 'Add to queue', run: () => { Player.addToQueue(track); toast('Added to queue'); } },
            '-',
            { icon: 'heart', label: liked.has(track.id) ? 'Remove from Liked Songs' : 'Save to Liked Songs', run: () => toggleLike(track) },
            { icon: 'plus', label: 'Add to playlist…', stay: true, run: () => showPlaylistPicker(track) },
            ...(playlistId ? [
                '-',
                row.previousElementSibling.matches('.track') && { icon: 'up', label: 'Move up', run: () => moveRow(row, true) },
                row.nextElementSibling && { icon: 'down', label: 'Move down', run: () => moveRow(row, false) },
                { icon: 'close', label: 'Remove from this playlist', run: () => removeFromPlaylist(playlistId, track) }
            ] : [])
        ];
    }
    const playlistMenu = (id, name) => [
        { icon: 'edit', label: 'Rename', run: () => renamePlaylist(id, name) },
        { icon: 'close', label: 'Delete', run: () => deletePlaylist(id, name) }
    ];

    document.addEventListener('contextmenu', e => {
        const row = e.target.closest('[data-track]');
        const card = e.target.closest('[data-playlist-card]');
        const items = row ? trackMenu(trackOf(row), row) : card && playlistMenu(card.dataset.playlistCard, card.dataset.name);
        if (!items) return;
        e.preventDefault();
        openMenu(items, { x: e.clientX, y: e.clientY, row });
    });
    scroller.addEventListener('scroll', closeMenu, { passive: true });
    window.addEventListener('resize', closeMenu);

    // ---------- Player bar, now playing and queue ----------
    const now = $('#now');
    const panel = $('#panel');
    let shownUid = null;
    let dragging = false;
    let drawnQueue = '';

    const setRange = (r, value, max) => {
        r.max = max;
        r.value = value;
        r.style.setProperty('--p', value / max * 100 + '%');
    };
    const closeNowPlaying = () => { now.hidden = true; };

    function drawTitle() {
        const t = Player.current;
        document.title = t && Player.playing ? `${t.title}${t.artist ? ' • ' + t.artist : ''}` : pageTitle;
    }
    function drawTrack(t) {
        document.body.classList.toggle('no-track', !t);
        $$('[data-np=title]').forEach(n => { n.textContent = t?.title || ''; n.title = t?.title || ''; });
        $$('[data-np=artist]').forEach(n => n.textContent = t?.artist || '');
        $$('[data-np=cover]').forEach(n => n.replaceChildren(...(t ? [trackCover(t)] : [])));
        if (t) now.style.setProperty('--h', hue(t.kind === 'radio' ? t.title : t.album || t.title));
        else closeNowPlaying();
        if ('mediaSession' in navigator) {
            navigator.mediaSession.metadata = t && new MediaMetadata({
                title: t.title, artist: t.artist, album: t.album,
                artwork: t.art ? [{ src: new URL(t.art, location.href).href }] : []
            });
        }
    }
    function drawPlayer() {
        const t = Player.current;
        if ((t?.uid ?? 0) !== shownUid) { shownUid = t?.uid ?? 0; drawTrack(t); }
        $$('[data-np=play]').forEach(b => {
            b.classList.toggle('sounding', Player.playing);
            b.classList.toggle('is-loading', Player.loading);
            b.setAttribute('aria-label', Player.playing ? 'Pause' : 'Play');
        });
        $$('[data-np=shuffle]').forEach(b => { b.classList.toggle('on', Player.shuffle); b.setAttribute('aria-pressed', Player.shuffle); });
        $$('[data-np=repeat]').forEach(b => {
            b.classList.toggle('on', Player.repeat !== 'none');
            b.classList.toggle('one-on', Player.repeat === 'one');
            b.setAttribute('aria-label', { none: 'Repeat: off', all: 'Repeat: all', one: 'Repeat: this song' }[Player.repeat]);
        });
        $$('[data-np=add]').forEach(b => b.hidden = !t || Player.isRadio(t) || !signedIn);
        $$('[data-np=mute]').forEach(b => {
            $('use', b).setAttribute('href', Player.volume ? '#i-volume' : '#i-mute');
            b.setAttribute('aria-label', Player.volume ? 'Mute' : 'Unmute');
        });
        $$('[data-np=volume]').forEach(r => setRange(r, Player.volume, 100));
        if ('mediaSession' in navigator) navigator.mediaSession.playbackState = !t ? 'none' : Player.playing ? 'playing' : 'paused';
        markCurrent();
        markLiked();
        drawTitle();
        drawQueue();
        drawTime();
    }
    function drawTime() {
        if (dragging) return;
        const radio = Player.isRadio(Player.current);
        const { time, duration } = Player;
        $$('[data-np=seek]').forEach(r => {
            r.disabled = radio || !duration;
            setRange(r, duration ? time : 0, duration || 1);
            r.setAttribute('aria-valuetext', radio ? 'Live' : `${formatTime(time)} of ${formatTime(duration)}`);
        });
        $$('[data-np=time]').forEach(n => n.textContent = formatTime(time));
        $$('[data-np=duration]').forEach(n => n.textContent = radio ? 'LIVE' : formatTime(duration));
    }
    function queueItem(t, isNow) {
        const row = el('div', 'q-item' + (isNow ? ' now-item' : ''));
        const open = el('button', 'q-open');
        open.append(el('span', 't-title', t.title), el('span', 't-artist', t.artist));
        open.onclick = () => isNow ? Player.toggle() : Player.jumpTo(t.uid);
        row.append(trackCover(t), open);
        if (!isNow) {
            const x = el('button', 'icon-btn');
            x.innerHTML = icon('close');
            x.setAttribute('aria-label', `Remove ${t.title} from queue`);
            x.onclick = () => Player.removeFromQueue(t.uid);
            row.append(x);
        }
        return row;
    }
    function drawQueue() {
        if (panel.hidden) return;
        const t = Player.current, upcoming = Player.upcoming;
        const signature = [t?.uid, ...upcoming.map(x => x.uid)].join();
        if (signature === drawnQueue) return;                          // keeps scroll and focus while playing
        drawnQueue = signature;
        if (!t) { $('#queue').replaceChildren(el('p', '', 'Play something to start a queue.')); return; }
        const parts = [el('h3', '', 'Now playing'), queueItem(t, true)];
        if (upcoming.length) {
            const h = el('h3', '', 'Next up');
            const clear = el('button', '', 'Clear');
            clear.onclick = () => Player.clearUpcoming();
            h.append(clear);
            parts.push(h, ...upcoming.slice(0, 100).map(x => queueItem(x, false)));
            if (upcoming.length > 100) parts.push(el('p', '', `and ${upcoming.length - 100} more`));
        }
        $('#queue').replaceChildren(...parts);
    }
    function toggleQueue() {
        panel.hidden = !panel.hidden;
        $$('[data-np=queue]').forEach(b => { b.classList.toggle('on', !panel.hidden); b.setAttribute('aria-expanded', !panel.hidden); });
        drawnQueue = '';
        drawQueue();
    }

    if ('mediaSession' in navigator) {
        const on = (name, fn) => { try { navigator.mediaSession.setActionHandler(name, fn); } catch { /* not supported */ } };
        on('play', () => { if (video()) video().play().catch(() => {}); else if (!Player.playing) Player.toggle(); });
        on('pause', () => { if (Player.playing) Player.toggle(); else video()?.pause(); });
        on('nexttrack', () => Player.next());
        on('previoustrack', () => Player.prev());
        on('seekto', d => Player.seek(d.seekTime));
    }

    Player.on(type => {
        if (type === 'time') drawTime();
        else if (type === 'change') { if (Player.playing) video()?.pause(); drawPlayer(); }
        else if (type === 'played') request('/Songs/TrackPlay', { method: 'POST', body: new URLSearchParams({ songId: Player.current.id }) }).catch(() => {});
        else if (type === 'radio-error') toast("This station isn't responding. It may be offline.");
        else if (type === 'song-error') toast("This song can't be played. The file may have been moved.");
    });

    $$('[data-np=seek]').forEach(r => {
        r.addEventListener('input', () => {
            dragging = true;
            r.style.setProperty('--p', r.value / r.max * 100 + '%');
            $$('[data-np=time]').forEach(n => n.textContent = formatTime(+r.value));
        });
        r.addEventListener('change', () => { dragging = false; Player.seek(+r.value); });
    });
    $$('[data-np=volume]').forEach(r => r.addEventListener('input', () => Player.setVolume(+r.value)));

    // ---------- Events ----------
    const actions = {
        'play-track': b => playTrack(b.closest('[data-track]')),
        'play-list': b => {
            if (Player.current && Player.context === b.dataset.contextId) Player.toggle();
            else return playList($('[data-list]', view), null);
        },
        'play-playlist': b => playPlaylist(b.closest('[data-playlist-card]').dataset.playlistCard),
        'like': b => toggleLike(trackOf(b.closest('[data-track]'))),
        'like-current': () => toggleLike(Player.current),
        'track-menu': b => { const row = b.closest('[data-track]'); openMenu(trackMenu(trackOf(row), row), { anchor: b, row }); },
        'current-menu': b => { const items = Player.current && trackMenu(Player.current); if (items) openMenu(items, { anchor: b }); },
        'add-current': b => { openMenu([{ heading: 'Loading…' }], { anchor: b }); return showPlaylistPicker(Player.current); },
        'playlist-menu': b => { const p = b.closest('[data-playlist-page]').dataset; openMenu(playlistMenu(p.playlistPage, p.name), { anchor: b }); },
        'new-playlist': async () => {
            const p = await createPlaylist();
            if (p) await Promise.all([loadSidebar(), navigate('/Playlists/Details/' + p.id)]);
        },
        'add-suggestion': async b => {
            const page = b.closest('[data-playlist-page]').dataset;
            const text = $('[data-suggest]').value;
            b.disabled = true;
            try { await addToPlaylist({ id: page.playlistPage, name: page.name }, trackOf(b.closest('[data-track]'))); }
            finally { b.disabled = false; }
            const input = $('[data-suggest]');
            if (text && input) { input.value = text; suggest(input); }
        },
        'scan': async b => {
            const label = b.textContent;
            b.disabled = true;
            b.textContent = 'Scanning…';
            try {
                const { success, added } = await (await request('/Songs/Scan', { method: 'POST' })).json();
                toast(!success ? "The music folder wasn't found. Check MusicFolder in appsettings.json."
                    : added ? `${added} new song${added === 1 ? '' : 's'} added` : 'Your library is up to date');
                if (added) await refresh();
            } finally { b.disabled = false; b.textContent = label; }
        },
        'scan-videos': async b => {
            const label = b.textContent;
            b.disabled = true;
            b.textContent = 'Scanning…';
            try {
                const { success, added } = await (await request('/Videos/Scan', { method: 'POST' })).json();
                toast(!success ? "The video folder wasn't found. Check VideoFolder in appsettings.json."
                    : added ? `${added} new video${added === 1 ? '' : 's'} added` : 'Your videos are up to date');
                if (added) await refresh();
            } finally { b.disabled = false; b.textContent = label; }
        },
        'convert-video': async b => {
            const v = video();
            b.disabled = true;
            try {
                await postForm(v.working ? '/Videos/CancelConversion' : '/Videos/Convert', wanted(v));
                if (v.working) await new Promise(done => setTimeout(done, 500));
                await chooseSource(v);
            } finally { b.disabled = false; }
        },
        'toggle-watched': async b => {
            const watched = !b.dataset.watched;
            await postForm('/Videos/SetWatched', { id: video().dataset.videoId, watched });
            b.dataset.watched = watched ? '1' : '';
            b.textContent = watched ? 'Mark as not watched' : 'Mark as watched';
        },
        'toggle': () => Player.toggle(),
        'next': () => Player.next(),
        'prev': () => Player.prev(),
        'shuffle': () => Player.toggleShuffle(),
        'repeat': () => Player.cycleRepeat(),
        'mute': () => Player.toggleMute(),
        'toggle-queue': toggleQueue,
        'open-now-playing': () => { if (Player.current) now.hidden = false; },
        'close-now-playing': closeNowPlaying,
        'back': () => history.back(),
        'forward': () => history.forward(),
        'shortcuts': () => { $('.user-menu').open = false; showShortcuts(); }
    };

    const touch = matchMedia('(hover: none)');
    document.addEventListener('click', async e => {
        const userMenu = $('.user-menu[open]');
        if (userMenu && !userMenu.contains(e.target)) userMenu.open = false;
        if (!menu.contains(e.target)) closeMenu();

        const button = e.target.closest('[data-action]');
        if (button) {
            try { await actions[button.dataset.action](button); } catch (err) { showError(err); }
            return;
        }
        // One tap plays a row on touch screens; a click anywhere plays a station.
        const track = e.target.closest('.station, .track');
        if (track && (touch.matches || track.matches('.station'))) { e.preventDefault(); playTrack(track); return; }

        const a = e.target.closest('a[href]');
        if (!a || e.ctrlKey || e.metaKey || e.shiftKey || a.target || a.origin !== location.origin || a.getAttribute('href').startsWith('#')) return;
        e.preventDefault();
        if (a.matches('.tabs [data-nav=search]')) $('#search').focus();
        navigate(a.href, { mode: a.href === location.href ? 'replace' : 'push' });
    });
    document.addEventListener('dblclick', e => {
        const row = e.target.closest('.track');
        if (row && !touch.matches && !e.target.closest('button, a')) playTrack(row);
    });
    document.addEventListener('submit', e => {
        if (e.target.matches('[data-logout]')) Player.reset();
        else if (e.target.matches('.search')) { e.preventDefault(); $('#search').blur(); liveSearch(); }
        else if (e.target.matches('[data-live]')) { e.preventDefault(); submitLive(e.target); }
    });
    document.addEventListener('input', e => {
        if (e.target.id === 'search') liveSearch();
        else if (e.target.matches('[data-suggest]')) suggest(e.target);
        else if (e.target.closest('[data-live]')) submitLive(e.target.closest('[data-live]'));
    });

    document.addEventListener('keydown', e => {
        if (!menu.hidden) {
            const items = $$('button', menu);
            const step = { ArrowDown: 1, ArrowUp: -1 }[e.key];
            if (step && items.length) { e.preventDefault(); items.at((items.indexOf(document.activeElement) + step) % items.length).focus(); return; }
            if (e.key === 'Escape') { closeMenu(); return; }
        }
        if ($('#dialog').open) return;
        const mod = e.ctrlKey || e.metaKey;
        if (mod && e.key.toLowerCase() === 'k') { e.preventDefault(); $('#search').select(); return; }
        if (e.key === 'Escape') { closeNowPlaying(); return; }
        if (e.altKey || e.target.closest('input, select, textarea')) return;
        const v = video();
        if (v && !mod && !Player.playing) {                            // on a video page the keys control the video
            if (e.target === v && e.key !== 'f') return;               // its own controls already handle them
            const keys = {
                ' ': () => toggleVideo(v), m: () => { v.muted = !v.muted; },
                f: () => document.fullscreenElement ? document.exitFullscreen() : v.requestFullscreen?.(),
                ArrowRight: () => { v.currentTime += 5; }, ArrowLeft: () => { v.currentTime -= 5; }
            }[e.key.length === 1 ? e.key.toLowerCase() : e.key];
            if (keys && !(e.key === ' ' && e.target.closest('button, a, summary'))) { e.preventDefault(); if (!e.repeat || e.key !== ' ') keys(); return; }
        }
        if (e.code === 'Space') {
            if (e.target.closest('button, a, summary')) return;
            e.preventDefault();
            if (!e.repeat) Player.toggle();
            return;
        }
        const arrows = mod
            ? { ArrowRight: () => Player.next(), ArrowLeft: () => Player.prev(), ArrowUp: () => Player.setVolume(Player.volume + 5), ArrowDown: () => Player.setVolume(Player.volume - 5) }
            : { ArrowRight: () => Player.seek(Player.time + 5), ArrowLeft: () => Player.seek(Player.time - 5) };
        const letters = { m: () => Player.toggleMute(), s: () => Player.toggleShuffle(), r: () => Player.cycleRepeat(), l: () => toggleLike(Player.current), q: toggleQueue };
        const run = arrows[e.key] || (!mod && letters[e.key.toLowerCase()]);
        if (run) { e.preventDefault(); run(); }
    });

    // Drag to reorder a playlist. On touch and keyboard, the song menu has Move up / Move down.
    let dragged = null;
    const clearDrop = () => $$('.drop-before, .drop-after', view).forEach(n => n.classList.remove('drop-before', 'drop-after'));
    const dropTarget = e => {
        const row = e.target.closest?.('.track');
        return dragged && row && row !== dragged ? row : null;
    };
    const isBelowMiddle = (e, row) => { const r = row.getBoundingClientRect(); return e.clientY > r.top + r.height / 2; };
    view.addEventListener('dragstart', e => {
        dragged = e.target.closest?.('.track[draggable=true]') || null;
        if (!dragged) return;
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', dragged.dataset.title);
        dragged.classList.add('dragging');
    });
    view.addEventListener('dragover', e => {
        clearDrop();
        const row = dropTarget(e);
        if (!row) return;
        e.preventDefault();
        row.classList.add(isBelowMiddle(e, row) ? 'drop-after' : 'drop-before');
    });
    view.addEventListener('drop', e => {
        const row = dropTarget(e);
        if (!row) return;
        e.preventDefault();
        if (isBelowMiddle(e, row)) row.after(dragged); else row.before(dragged);
        saveOrder(dragged.closest('[data-list]'));
    });
    view.addEventListener('dragend', () => { dragged?.classList.remove('dragging'); dragged = null; clearDrop(); });

    // ---------- Start ----------
    viewChanged();
    if (signedIn) {
        Player.restore();
        getJson('/Songs/FavoriteIds').then(ids => { ids.forEach(id => liked.add(String(id))); markLiked(); }).catch(showError);
        loadSidebar().catch(showError);
    }
})();
