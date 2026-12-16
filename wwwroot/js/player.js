// Playback engine: one audio element, the queue, and the state kept between visits.
// It knows nothing about the page; site.js draws it through Player.on().
const Player = (() => {
    const QUEUE_KEY = 'rw_queue';
    const POSITION_KEY = 'rw_position';
    const RADIO_TIMEOUT = 15000;

    const audio = new Audio();
    audio.preload = 'metadata';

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
    let startAt = 0;         // position to resume from once the audio is ready
    let radioTimer = null;
    let nextUid = 1;
    let lastPositionSave = 0;

    const current = () => queue[index] || null;
    const isRadio = t => !!t && t.kind === 'radio';
    const keyOf = t => `${t.kind || 'song'}:${t.id}`;
    const hasSource = () => audio.hasAttribute('src');
    const emit = type => listeners.forEach(fn => fn(type));
    const withUid = t => ({
        id: String(t.id), kind: t.kind || 'song', title: t.title || 'Unknown',
        artist: t.artist || '', album: t.album || '', art: t.art || '', uid: nextUid++
    });

    function savePosition() {
        if (!current()) return;
        lastPositionSave = Date.now();
        try {
            localStorage.setItem(POSITION_KEY, JSON.stringify({ time: startAt || audio.currentTime, playing: hasSource() && !audio.paused }));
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
        audio.pause();
        audio.removeAttribute('src');
        audio.load();
    }

    function setSource(time = 0) {
        const t = current();
        clearTimeout(radioTimer);
        counted = false;
        startAt = time;
        audio.src = isRadio(t) ? `/Emissors/Stream/${t.id}` : `/Songs/Stream/${t.id}`;
    }

    function start() {
        loading = audio.readyState < 3;
        if (isRadio(current())) radioTimer = setTimeout(fail, RADIO_TIMEOUT);
        audio.play().catch(e => {
            if (e.name === 'AbortError') return;                       // another track replaced this one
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

    audio.addEventListener('loadedmetadata', () => {
        if (startAt && isFinite(audio.duration)) audio.currentTime = Math.min(startAt, audio.duration);
        startAt = 0;
        emit('time');
    });
    audio.addEventListener('playing', () => {
        clearTimeout(radioTimer);
        loading = false;
        if (!counted && !isRadio(current())) { counted = true; emit('played'); }
        savePosition();
        emit('change');
    });
    audio.addEventListener('waiting', () => { if (!audio.paused) { loading = true; emit('change'); } });
    audio.addEventListener('pause', () => {
        if (audio.ended) return;                                       // 'ended' decides what comes next
        loading = false;
        savePosition();
        emit('change');
    });
    audio.addEventListener('timeupdate', () => {
        if (!hasSource()) return;
        emit('time');
        if (Date.now() - lastPositionSave > 5000) savePosition();
    });
    audio.addEventListener('ended', () => {
        if (repeat === 'one') { audio.currentTime = 0; counted = false; start(); }
        else api.next();
    });
    audio.addEventListener('error', fail);
    window.addEventListener('pagehide', savePosition);

    const api = {
        on(fn) { listeners.push(fn); },
        keyOf,
        isRadio,
        get current() { return current(); },
        get playing() { return hasSource() && !audio.paused; },
        get loading() { return loading; },
        get context() { return context; },
        get shuffle() { return shuffle; },
        get repeat() { return repeat; },
        get volume() { return muted ? 0 : volume; },
        get time() { return startAt || (hasSource() ? audio.currentTime : 0); },
        get duration() { return hasSource() && isFinite(audio.duration) ? audio.duration : 0; },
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
            if (!api.playing) {
                if (!hasSource()) setSource(startAt);
                start();
                emit('change');
            } else if (isRadio(current())) {
                // Pausing live radio drops the connection, so that resuming returns to the live signal.
                unload();
                loading = false;
                changed();
            } else audio.pause();
        },
        next() {
            if (!queue.length) return;
            if (index < queue.length - 1) go(index + 1);
            else if (repeat === 'all') go(0);
            else if (!isRadio(current())) {                            // end of the queue
                audio.pause();
                audio.currentTime = 0;
                counted = false;
                changed();
            }
        },
        prev() {
            if (!queue.length) return;
            const radio = isRadio(current());
            if (!radio && audio.currentTime > 3) api.seek(0);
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
            audio.currentTime = Math.max(0, Math.min(seconds, api.duration));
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
            audio.volume = volume / 100;
            changed();
        },
        toggleMute() {
            if (volume === 0) { volume = 50; muted = false; }
            else muted = !muted;
            audio.volume = api.volume / 100;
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
            audio.volume = api.volume / 100;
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
