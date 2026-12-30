// Playback engine for songs, radio and videos: one queue, one volume, and the state kept between visits.
// It knows nothing about the page; site.js draws it through Player.on(), and lends it the <video> element
// through Player.attachVideo().
const Player = (() => {
    const QUEUE_KEY = 'rw_queue';
    const POSITION_KEY = 'rw_position';
    const RADIO_TIMEOUT = 15000;

    const audio = new Audio();
    audio.preload = 'metadata';
    let video = null;
    let hooks = null;        // see attachVideo()
    let media = audio;       // the element of the current track

    const listeners = [];
    let queue = [];          // tracks, each with a uid so that the same song can appear twice
    let index = -1;
    let original = [];       // uids in their unshuffled order
    let context = '';        // the list the queue came from, e.g. "playlist:5"
    let shuffle = false;
    let repeat = 'none';     // none | all | one
    let volume = 70;
    let muted = false;
    let loading = false;
    let counted = false;     // whether this play was already added to the history
    let startAt = 0;         // position to resume from once the media is ready
    let pending = false;     // a video should start as soon as its address is known
    let radioTimer = null;
    let nextUid = 1;
    let lastPositionSave = 0;

    const current = () => queue[index] || null;
    const isRadio = t => !!t && t.kind === 'radio';
    const isVideo = t => !!t && t.kind === 'video';
    const isSong = t => !!t && !isRadio(t) && !isVideo(t);
    const keyOf = t => `${t.kind || 'song'}:${t.id}`;
    const hasSource = () => media.hasAttribute('src');
    const emit = type => listeners.forEach(fn => fn(type));
    const withUid = t => ({
        id: String(t.id), kind: t.kind || 'song', title: t.title || 'Unknown',
        artist: t.artist || '', album: t.album || '', art: t.art || '', uid: nextUid++
    });

    function savePosition() {
        if (!current()) return;
        lastPositionSave = Date.now();
        try {
            localStorage.setItem(POSITION_KEY, JSON.stringify({ time: startAt || media.currentTime, playing: hasSource() ? !media.paused : pending }));
        } catch { /* storage full or blocked: playback still works */ }
    }

    function saveQueue() {
        try {
            localStorage.setItem(QUEUE_KEY, JSON.stringify({ queue, index, original, context, shuffle, repeat, volume, muted, nextUid }));
        } catch { /* see above */ }
    }

    function changed() {
        saveQueue();
        savePosition();
        emit('change');
    }

    function shuffled(list) {
        const a = [...list];
        for (let i = a.length - 1; i > 0; i--) {
            const j = Math.floor(Math.random() * (i + 1));
            [a[i], a[j]] = [a[j], a[i]];
        }
        return a;
    }

    function unload() {
        clearTimeout(radioTimer);
        pending = false;
        if (!hasSource()) return;
        if (media === video) hooks.leave();
        media.pause();
        media.removeAttribute('src');                                  // ends the download
        media.load();
    }

    function setSource(time = 0) {
        const t = current();
        clearTimeout(radioTimer);
        if (media === video || isVideo(t)) unload();
        media = isVideo(t) ? video : audio;
        counted = false;
        startAt = time;
        pending = false;
        if (isVideo(t)) hooks.load(t, time);                           // answers later with setVideoUrl()
        else audio.src = isRadio(t) ? `/Emissors/Stream/${t.id}` : `/Songs/Stream/${t.id}`;
    }

    function start() {
        if (!hasSource()) { pending = loading = true; return; }
        loading = media.readyState < 3;
        if (isRadio(current())) radioTimer = setTimeout(fail, RADIO_TIMEOUT);
        const src = media.getAttribute('src');
        media.play().catch(e => {
            if (e.name === 'AbortError' || media.getAttribute('src') !== src) return;   // another track replaced this one
            if (e.name === 'NotAllowedError') {                        // the browser wants a click first
                clearTimeout(radioTimer);
                loading = false;
                emit('change');
            } else fail();
        });
    }

    function fail() {
        if (!hasSource()) return;                                      // already handled
        const radio = isRadio(current());
        if (isVideo(current())) {
            const src = media.getAttribute('src'), time = api.time, wasPlaying = !media.paused;
            unload();
            startAt = time;
            pending = loading = wasPlaying;
            if (hooks.failed(src)) { changed(); return; }              // it will come back with another address
        }
        unload();
        loading = false;
        startAt = 0;
        emit(radio ? 'radio-error' : 'song-error');
        changed();
    }

    function go(i) {
        index = i;
        setSource();
        start();
        changed();
    }

    /** Listens on both elements, but only the one in use counts. */
    function onMedia(type, fn) {
        listen.push(el => el.addEventListener(type, () => { if (el === media && hasSource()) fn(); }));
    }
    const listen = [];
    onMedia('loadedmetadata', () => {
        // A video left within its last seconds starts over.
        if (isVideo(current()) && startAt > media.duration - 5) startAt = 0;
        if (startAt && isFinite(media.duration)) media.currentTime = Math.min(startAt, media.duration);
        startAt = 0;
        emit('time');
    });
    onMedia('playing', () => {
        clearTimeout(radioTimer);
        loading = false;
        if (!counted && isSong(current())) { counted = true; emit('played'); }
        savePosition();
        emit('change');
    });
    onMedia('waiting', () => { if (!media.paused) { loading = true; emit('change'); } });
    onMedia('pause', () => {
        if (media.ended) return;                                       // 'ended' decides what comes next
        loading = false;
        savePosition();
        emit('change');
    });
    onMedia('timeupdate', () => {
        emit('time');
        if (Date.now() - lastPositionSave > 5000) savePosition();
    });
    onMedia('ended', () => {
        if (repeat === 'one') { media.currentTime = 0; counted = false; start(); }
        else api.next();
    });
    onMedia('error', fail);
    listen.forEach(add => add(audio));
    window.addEventListener('pagehide', savePosition);

    function applyVolume() {
        [audio, video].forEach(el => { if (el) { el.volume = volume / 100; el.muted = muted; } });
    }

    const api = {
        on(fn) { listeners.push(fn); },
        /**
         * Gives the player the element for videos. The hooks are load(track, time), which must find an address and
         * call setVideoUrl(); leave(), just before the video is taken out; and failed(url), which returns whether
         * it will try another address.
         */
        attachVideo(element, videoHooks) {
            video = element;
            hooks = videoHooks;
            listen.forEach(add => add(video));
            applyVolume();
            // The browser's own controls, in full screen, change the volume too.
            video.addEventListener('volumechange', () => {
                const now = Math.round(video.volume * 100);
                if (now === volume && video.muted === muted) return;
                volume = now;
                muted = video.muted;
                applyVolume();
                changed();
            });
        },
        /** Sets the address of the current video, keeping its place and whether it was playing. */
        setVideoUrl(url, time = api.time) {
            const play = hasSource() ? !video.paused : pending;
            startAt = time;
            pending = false;
            video.src = url;
            if (play) start();
            changed();
        },
        /** The current video can't start yet: it needs something from the user or the server. */
        videoWaiting() { if (!hasSource()) { loading = false; changed(); } },
        keyOf,
        isRadio,
        isVideo,
        isSong,
        get current() { return current(); },
        get playing() { return hasSource() && !media.paused; },
        get loading() { return loading; },
        get context() { return context; },
        get shuffle() { return shuffle; },
        get repeat() { return repeat; },
        get volume() { return muted ? 0 : volume; },
        get time() { return startAt || (hasSource() ? media.currentTime : 0); },
        get duration() { return hasSource() && isFinite(media.duration) ? media.duration : 0; },
        get upcoming() { return queue.slice(index + 1); },

        /** Plays a list from one of its tracks; with no start, from the first (or a random one when shuffling). */
        play(tracks, startIndex = null, newContext = '') {
            if (!tracks.length) return;
            let list = tracks.map(withUid);
            original = list.map(t => t.uid);
            context = newContext;
            let i = startIndex ?? (shuffle ? Math.floor(Math.random() * list.length) : 0);
            if (shuffle) {
                const first = list[i];
                list = [first, ...shuffled(list.filter(t => t !== first))];
                i = 0;
            }
            queue = list;
            go(i);
        },
        toggle() {
            if (!current()) return;
            if (pending && loading) {                                  // still looking for the video
                pending = loading = false;
                changed();
            } else if (!api.playing) {
                if (!hasSource()) setSource(startAt);
                start();
                emit('change');
            } else if (isRadio(current())) {
                // Pausing live radio drops the connection, so that resuming returns to the live signal.
                unload();
                loading = false;
                changed();
            } else media.pause();
        },
        next() {
            if (!queue.length) return;
            if (index < queue.length - 1) go(index + 1);
            else if (repeat === 'all') go(0);
            else if (isSong(current()) || media.ended) {               // end of the queue; an unfinished video keeps its place
                media.pause();
                media.currentTime = 0;
                counted = false;
                changed();
            }
        },
        prev() {
            if (!queue.length) return;
            const radio = isRadio(current());
            if (!radio && media.currentTime > 3) api.seek(0);
            else if (index > 0) go(index - 1);
            else if (repeat === 'all') go(queue.length - 1);
            else api.seek(0);
        },
        jumpTo(uid) {
            const i = queue.findIndex(t => t.uid === uid);
            if (i >= 0) go(i);
        },
        seek(seconds) {
            if (isRadio(current()) || !api.duration) return;
            media.currentTime = Math.max(0, Math.min(seconds, api.duration));
            emit('time');
        },
        playNext(track) {
            if (!current()) { api.play([track]); return; }
            queue.splice(index + 1, 0, { ...withUid(track), queued: true });
            changed();
        },
        addToQueue(track) {
            if (!current()) { api.play([track]); return; }
            let i = index + 1;
            while (queue[i]?.queued) i++;                              // after what was queued by hand
            queue.splice(i, 0, { ...withUid(track), queued: true });
            changed();
        },
        removeFromQueue(uid) {
            const i = queue.findIndex(t => t.uid === uid);
            if (i > index) { queue.splice(i, 1); changed(); }
        },
        clearUpcoming() { queue.length = index + 1; changed(); },
        toggleShuffle() {
            shuffle = !shuffle;
            const now = current();
            if (now) {
                const queued = queue.slice(index + 1).filter(t => t.queued);
                const rest = queue.filter(t => t !== now && !t.queued);
                if (shuffle) {
                    queue = [now, ...queued, ...shuffled(rest)];
                    index = 0;
                } else {
                    const position = new Map(original.map((uid, i) => [uid, i]));
                    queue = [...rest, ...(position.has(now.uid) ? [now] : [])]
                        .sort((a, b) => position.get(a.uid) - position.get(b.uid));
                    if (!position.has(now.uid)) queue.unshift(now);
                    index = queue.indexOf(now);
                    queue.splice(index + 1, 0, ...queued);
                }
            }
            changed();
        },
        cycleRepeat() {
            repeat = { none: 'all', all: 'one', one: 'none' }[repeat];
            changed();
        },
        setVolume(value) {
            volume = Math.max(0, Math.min(100, Math.round(value)));
            muted = false;
            applyVolume();
            changed();
        },
        toggleMute() {
            if (volume === 0) { volume = 50; muted = false; }
            else muted = !muted;
            applyVolume();
            changed();
        },
        /** Forgets what was playing, for when the user logs out. */
        reset() {
            unload();
            queue = []; index = -1; original = []; context = ''; startAt = 0;
            saveQueue();
            localStorage.removeItem(POSITION_KEY);
            emit('change');
        },
        restore() {
            localStorage.removeItem('rw_player_state');                // format used by older versions
            let position = {};
            try {
                const s = JSON.parse(localStorage.getItem(QUEUE_KEY)) || {};
                position = JSON.parse(localStorage.getItem(POSITION_KEY)) || {};
                queue = s.queue || [];
                index = queue[s.index] ? s.index : -1;
                original = s.original || [];
                context = s.context || '';
                shuffle = !!s.shuffle;
                repeat = s.repeat || 'none';
                volume = s.volume ?? 70;
                muted = !!s.muted;
                nextUid = s.nextUid || 1;
            } catch { queue = []; index = -1; }
            applyVolume();
            if (current() && (position.playing || !isRadio(current()))) {
                setSource(position.time || 0);
                counted = true;                                        // same play as before the reload
                if (position.playing) start();
            }
            emit('change');
        }
    };
    return api;
})();
