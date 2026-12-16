// Small browser-side helpers the Blazor pages can't do from C# alone.
window.lemon = {
    // Passes a message to the assistant's cat (the avatar iframe), if it is on the page.
    avatarSend(message) {
        const frame = document.getElementById('lr-avatar');
        if (frame && frame.contentWindow) frame.contentWindow.postMessage(message, '*');
    },

    // Dictation: records the microphone, turns it into a 16 kHz mono WAV in the browser and posts it to /api/dictate.
    // The samples are kept at the sound card's own rate and averaged down at the end, which works in every browser.
    mic: (function () {
        const TARGET_RATE = 16000, MAX_SECONDS = 600;
        let stream = null, context = null, source = null, node = null, chunks = [], rate = TARGET_RATE, kept = 0;
        let analyser = null, meter = null, toAvatar = false, shown = 0;

        // How loud the microphone is, many times a second, for the avatar (only while the app asks for it).
        function startMeter() {
            stopMeter();
            analyser = context.createAnalyser();
            analyser.fftSize = 1024;
            source.connect(analyser); // a side branch: it is not connected onwards, so nothing is played
            const samples = new Float32Array(analyser.fftSize);
            meter = setInterval(function () {
                if (!toAvatar) return;
                analyser.getFloatTimeDomainData(samples);
                let sum = 0;
                for (let i = 0; i < samples.length; i++) sum += samples[i] * samples[i];
                const loud = Math.min(1, Math.sqrt(sum / samples.length) * 6);
                shown = loud > shown ? loud : shown * 0.8; // opens at once, closes more slowly
                window.lemon.avatarSend({ type: 'level', value: shown });
            }, 33);
        }
        function stopMeter() {
            if (meter) { clearInterval(meter); meter = null; }
            if (analyser) { try { analyser.disconnect(); } catch (e) { } analyser = null; }
            shown = 0;
        }

        function release() {
            stopMeter();
            if (node) { node.onaudioprocess = null; try { node.disconnect(); } catch (e) { } }
            if (source) { try { source.disconnect(); } catch (e) { } }
            if (stream) { stream.getTracks().forEach(t => t.stop()); }
            if (context) { try { context.close(); } catch (e) { } }
            node = source = stream = context = null;
        }
        function toWav(samples) {
            const buffer = new ArrayBuffer(44 + samples.length * 2), view = new DataView(buffer);
            const text = (at, s) => { for (let i = 0; i < s.length; i++) view.setUint8(at + i, s.charCodeAt(i)); };
            text(0, 'RIFF'); view.setUint32(4, 36 + samples.length * 2, true); text(8, 'WAVE'); text(12, 'fmt ');
            view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
            view.setUint32(24, TARGET_RATE, true); view.setUint32(28, TARGET_RATE * 2, true);
            view.setUint16(32, 2, true); view.setUint16(34, 16, true); text(36, 'data');
            view.setUint32(40, samples.length * 2, true);
            for (let i = 0; i < samples.length; i++) {
                const s = Math.max(-1, Math.min(1, samples[i]));
                view.setInt16(44 + i * 2, s < 0 ? s * 0x8000 : s * 0x7fff, true);
            }
            return new Blob([buffer], { type: 'audio/wav' });
        }
        function resample(all, from) {
            if (from === TARGET_RATE) return all;
            const ratio = from / TARGET_RATE, out = new Float32Array(Math.floor(all.length / ratio));
            for (let i = 0; i < out.length; i++) {
                const a = Math.floor(i * ratio), b = Math.min(all.length, Math.max(a + 1, Math.floor((i + 1) * ratio)));
                let sum = 0;
                for (let j = a; j < b; j++) sum += all[j];
                out[i] = sum / (b - a);
            }
            return out;
        }
        function joined() {
            const all = new Float32Array(kept);
            let at = 0;
            chunks.forEach(c => { all.set(c, at); at += c.length; });
            return all;
        }
        // Live dictation: the same microphone, but streamed to /api/dictate/live as 16 kHz 16-bit audio while the person
        // speaks. The words come back as small messages and go to the page (Home.razor, OnLiveDictation).
        let socket = null, outgoing = [], carry = new Float32Array(0), phase = 0, ratio = 1, liveRef = null, finishLive = null, stoppingLive = false;

        function emit(type, text) {
            if (liveRef) liveRef.invokeMethodAsync('OnLiveDictation', type, text || '').catch(() => { });
        }
        // Averages the samples down to 16 kHz a block at a time; what does not fill a block yet waits in carry.
        function livePush(input) {
            const buf = new Float32Array(carry.length + input.length);
            buf.set(carry); buf.set(input, carry.length);
            const out = [];
            while (phase + ratio <= buf.length) {
                const a = Math.floor(phase), b = Math.max(a + 1, Math.floor(phase + ratio));
                let sum = 0;
                for (let j = a; j < b; j++) sum += buf[j];
                out.push(sum / (b - a));
                phase += ratio;
            }
            const drop = Math.min(buf.length, Math.floor(phase));
            carry = buf.slice(drop); phase -= drop;
            return out;
        }
        // Sends what has gathered as 16-bit audio, in pieces of about a fifth of a second.
        function liveSend(force) {
            if (!socket || socket.readyState !== 1 || !outgoing.length) return;
            if (outgoing.length < 3200 && !force) return;
            const pcm = new Int16Array(outgoing.length);
            for (let i = 0; i < pcm.length; i++) {
                const s = Math.max(-1, Math.min(1, outgoing[i]));
                pcm[i] = s < 0 ? s * 0x8000 : s * 0x7fff;
            }
            outgoing = [];
            socket.send(pcm.buffer);
        }
        function liveEnded(message) {
            const wasLive = socket !== null;
            socket = null; release(); outgoing = [];
            if (finishLive) finishLive();
            else if (wasLive && !stoppingLive) emit('error', message || 'The live connection ended.');
        }
        function openSocket() {
            return new Promise(function (resolve) {
                let settled = false, timer = null;
                const settle = function (value) { if (!settled) { settled = true; clearTimeout(timer); resolve(value); } };
                const ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/api/dictate/live');
                timer = setTimeout(function () {
                    try { ws.close(); } catch (e) { }
                    settle({ error: 'server', message: 'The live connection took too long to open (a speech model may still be loading).' });
                }, 120000);
                ws.onmessage = function (ev) {
                    let m = null;
                    try { m = JSON.parse(ev.data); } catch (e) { return; }
                    if (!settled) {
                        if (m.type === 'ready') { socket = ws; settle({ ok: true }); }
                        else if (m.type === 'error') settle({ error: 'server', message: m.message });
                        return;
                    }
                    if (m.type === 'done') { if (finishLive) finishLive(); return; }
                    if (m.type === 'error') { liveEnded(m.message); try { ws.close(); } catch (e) { } return; }
                    emit(m.type, m.text);
                };
                ws.onerror = function () { settle({ error: 'server', message: 'Could not open the live connection to the app.' }); };
                ws.onclose = function () {
                    settle({ error: 'server', message: 'The live connection closed.' });
                    if (socket === ws) liveEnded('The live connection to the app closed.');
                };
            });
        }

        return {
            async startLive(ref) {
                if (!window.isSecureContext || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return { error: 'insecure' };
                liveRef = ref; stoppingLive = false;
                const opened = await openSocket(); // first, so a refusal shows before the microphone is switched on
                if (!opened.ok) return opened;
                try {
                    stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1 } });
                } catch (e) {
                    const name = e && e.name;
                    try { socket.close(); } catch (x) { }
                    socket = null;
                    if (name === 'NotAllowedError' || name === 'SecurityError') return { error: 'denied' };
                    if (name === 'NotFoundError' || name === 'OverconstrainedError') return { error: 'nomic' };
                    return { error: 'failed' };
                }
                try {
                    const Context = window.AudioContext || window.webkitAudioContext;
                    context = new Context();
                    rate = context.sampleRate;
                    ratio = rate / TARGET_RATE; carry = new Float32Array(0); phase = 0; outgoing = [];
                    source = context.createMediaStreamSource(stream);
                    node = context.createScriptProcessor(4096, 1, 1);
                    startMeter();
                    node.onaudioprocess = ev => {
                        const out = livePush(new Float32Array(ev.inputBuffer.getChannelData(0)));
                        for (let i = 0; i < out.length; i++) outgoing.push(out[i]);
                        liveSend(false);
                    };
                    source.connect(node);
                    node.connect(context.destination);
                    if (context.state === 'suspended') await context.resume();
                } catch (e) {
                    release();
                    try { socket.close(); } catch (x) { }
                    socket = null;
                    return { error: 'failed' };
                }
                return { ok: true };
            },
            async stopLive() {
                const ws = socket;
                if (!ws) { release(); liveRef = null; return { ok: true }; }
                stoppingLive = true;
                release(); // the microphone first, then whatever audio is still waiting, then ask for the last words
                liveSend(true);
                const done = new Promise(function (resolve) { finishLive = resolve; });
                try { ws.send('stop'); } catch (e) { finishLive(); }
                await Promise.race([done, new Promise(function (resolve) { setTimeout(resolve, 15000); })]);
                finishLive = null; socket = null; stoppingLive = false; liveRef = null;
                try { ws.close(); } catch (e) { }
                return { ok: true };
            },
            async start() {
                if (!window.isSecureContext || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return { error: 'insecure' };
                try {
                    stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1 } });
                } catch (e) {
                    const name = e && e.name;
                    if (name === 'NotAllowedError' || name === 'SecurityError') return { error: 'denied' };
                    if (name === 'NotFoundError' || name === 'OverconstrainedError') return { error: 'nomic' };
                    return { error: 'failed' };
                }
                try {
                    const Context = window.AudioContext || window.webkitAudioContext;
                    context = new Context();
                    rate = context.sampleRate;
                    source = context.createMediaStreamSource(stream);
                    node = context.createScriptProcessor(4096, 1, 1);
                    chunks = []; kept = 0;
                    startMeter();
                    node.onaudioprocess = ev => {
                        if (kept >= MAX_SECONDS * rate) return;
                        const copy = new Float32Array(ev.inputBuffer.getChannelData(0));
                        chunks.push(copy); kept += copy.length;
                    };
                    source.connect(node);
                    node.connect(context.destination); // a processor only runs while it is connected onwards
                    if (context.state === 'suspended') await context.resume();
                } catch (e) {
                    release();
                    return { error: 'failed' };
                }
                return { ok: true };
            },
            async stop() {
                const all = joined();
                release();
                chunks = []; kept = 0;
                if (all.length < rate * 0.3) return { error: 'short' };
                const wav = toWav(resample(all, rate));
                try {
                    const response = await fetch('/api/dictate', { method: 'POST', body: wav, credentials: 'same-origin', headers: { 'Content-Type': 'audio/wav' } });
                    const data = await response.json().catch(() => ({}));
                    if (!response.ok) return { error: 'server', message: data.error || ('HTTP ' + response.status) };
                    return { text: data.text || '' };
                } catch (e) {
                    return { error: 'server', message: 'The app could not be reached.' };
                }
            },
            // The app turns this on while the avatar is listening and off when it is busy or speaking.
            avatarLevels(on) {
                toAvatar = !!on;
                if (!on) { shown = 0; window.lemon.avatarSend({ type: 'level', value: 0 }); }
            },
            cancel() { release(); chunks = []; kept = 0; if (socket) { try { socket.close(); } catch (e) { } socket = null; } liveRef = null; },
        };
    })(),

    // Reading aloud: each piece of text is fetched from /api/speak (an MP3 from Lemonade's text-to-speech model), decoded
    // and queued behind the one before, so the sentences run together. While it plays, the loudness of the sound is passed
    // to the avatar page many times a second, so the mouth moves with the voice instead of with the text. The page is told
    // when the sound starts and ends (OnVoiceEvent), and an end always comes, even after an error.
    voice: (function () {
        const LOOKAHEAD = 3;  // pieces fetched ahead of the one playing
        let ctx = null, analyser = null, run = null, meter = null, level = 0, host = null, paused = false;

        function context() {
            if (!ctx) {
                const Context = window.AudioContext || window.webkitAudioContext;
                ctx = new Context();
                analyser = ctx.createAnalyser();
                analyser.fftSize = 1024;
                analyser.connect(ctx.destination);
            }
            return ctx;
        }
        // Browsers only let a page make sound after the person has used it, so the first click or key press readies the sound.
        function unlock() { if (paused) return; try { const c = context(); if (c.state === 'suspended') c.resume(); } catch (e) { } }
        document.addEventListener('pointerdown', unlock, true);
        document.addEventListener('keydown', unlock, true);

        function emit(type, id, message) {
            if (host) host.invokeMethodAsync('OnVoiceEvent', type, id, message || '').catch(() => { });
        }
        function avatarLevel(value) { window.lemon.avatarSend({ type: 'level', value: value }); }
        function startMeter() {
            if (meter) return;
            const samples = new Float32Array(analyser.fftSize);
            meter = setInterval(function () {
                analyser.getFloatTimeDomainData(samples);
                let sum = 0;
                for (let i = 0; i < samples.length; i++) sum += samples[i] * samples[i];
                const loud = ctx.state === 'running' ? Math.min(1, Math.sqrt(sum / samples.length) * 5) : 0; // paused: a still mouth
                level = loud > level ? loud : level * 0.6 + loud * 0.4;  // open quickly, close a little slower
                avatarLevel(level);
            }, 33);
        }
        function stopMeter() {
            if (meter) { clearInterval(meter); meter = null; }
            level = 0;
            avatarLevel(0);
        }
        function fetchPiece(r, text) {
            return fetch('/api/speak', {
                method: 'POST', credentials: 'same-origin', signal: r.abort.signal,
                headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(Object.assign({}, r.opts, { text: text })),
            }).then(async function (response) {
                if (response.redirected) throw new Error('Your sign-in has ended. Reload the page.');
                if (!response.ok) {
                    const data = await response.json().catch(function () { return {}; });
                    throw new Error(data.error || ('HTTP ' + response.status));
                }
                const rate = Math.max(0.25, Math.min(4, parseFloat(response.headers.get('X-Voice-Rate')) || 1));
                const gap = Math.max(0, Math.min(5, parseFloat(response.headers.get('X-Voice-Gap')) || 0));
                return { buffer: await context().decodeAudioData(await response.arrayBuffer()), rate: rate, gap: gap };
            });
        }
        // Starts the requests for the pieces about to be played (not all of a long text at once).
        function prefetch(r) {
            for (let i = r.next; i < Math.min(r.texts.length, r.next + LOOKAHEAD); i++) {
                if (!r.fetches[i]) { r.fetches[i] = fetchPiece(r, r.texts[i]); r.fetches[i].catch(function () { }); }
            }
        }
        function finishRun(r) {
            if (r.over) return;
            r.over = true;
            if (paused) { paused = false; try { ctx.resume(); } catch (e) { } }
            if (run === r) { run = null; stopMeter(); }
            emit('end', r.id);
            if (r.done) r.done(r.message);
        }
        function maybeEnd(r) { if (r.pumped && r.playing === 0) finishRun(r); }
        function fail(r, message) {
            if (r.over) return;
            r.dead = true;
            r.message = message;
            try { r.abort.abort(); } catch (e) { }
            r.sources.forEach(function (s) { try { s.stop(); } catch (e) { } });
            emit('error', r.id, message);
            finishRun(r);
        }
        async function pump(r) {
            while (!r.dead) {
                if (r.next < r.texts.length) {
                    prefetch(r);
                    const index = r.next++;
                    let got;
                    try { got = await r.fetches[index]; } catch (e) {
                        if (!r.dead) fail(r, (e && e.message) || 'The voice could not be reached.');
                        return;
                    }
                    if (r.dead) return;
                    const c = context();
                    if (c.state === 'suspended' && !paused) { try { await c.resume(); } catch (e) { } }
                    if (c.state === 'suspended' && !paused) { fail(r, 'The browser is not allowing sound yet. Click anywhere on the page and try again.'); return; }
                    const buffer = got.buffer;
                    const source = c.createBufferSource();
                    source.buffer = buffer;
                    source.playbackRate.value = got.rate;
                    source.connect(analyser);
                    const at = Math.max(c.currentTime + 0.03, r.playAt);
                    source.start(at);
                    r.playAt = at + buffer.duration / got.rate + got.gap;
                    r.sources.push(source);
                    r.playing++;
                    source.onended = function () { r.playing--; maybeEnd(r); };
                    if (!r.started) { r.started = true; startMeter(); emit('start', r.id); }
                } else if (r.closed) {
                    break;
                } else {
                    await new Promise(function (resolve) { r.wake = resolve; });
                }
            }
            r.pumped = true;
            maybeEnd(r);
        }
        function wake(r) { if (r.wake) { const w = r.wake; r.wake = null; w(); } }

        const self = {
            // Begin a new reading (anything being read is stopped first); dotNetRef hears when it starts and ends.
            // opts (voice, speed, pitch, model) are sent with every piece in place of the saved settings.
            start: function (id, dotNetRef, opts) {
                self.stop();
                host = dotNetRef;
                unlock();
                const r = { id: id, texts: [], fetches: [], next: 0, closed: false, dead: false, over: false, started: false,
                            pumped: false, playing: 0, playAt: 0, sources: [], abort: new AbortController(), wake: null,
                            opts: opts || {}, message: '', done: null };
                run = r;
                pump(r);
            },
            // Add a piece of text to the reading with this id.
            add: function (id, text) {
                const r = run;
                if (!r || r.id !== id || r.closed) return;
                r.texts.push(text);
                prefetch(r);
                wake(r);
            },
            // No more text is coming: the reading ends when what is queued has been said.
            close: function (id) {
                const r = run;
                if (!r || r.id !== id) return;
                r.closed = true;
                wake(r);
            },
            // Hold the sound where it is (and the avatar's mouth still), or carry on from there.
            pause: function () {
                if (!run || !ctx || paused) return;
                paused = true;
                ctx.suspend();
                emit('pause', run.id);
            },
            resume: function () {
                if (!paused) return;
                paused = false;
                ctx.resume();
                if (run) emit('resume', run.id);
            },
            // Says a short text (each line a paragraph) with the given options (Try this voice); the promise gives ''
            // when it was heard, else what went wrong.
            sample: function (text, opts) {
                return new Promise(function (resolve) {
                    const id = 'sample-' + Date.now();
                    self.start(id, null, opts);
                    run.done = resolve;
                    const lines = String(text).split('\n').filter(function (l) { return l.trim(); });
                    lines.forEach(function (l, i) { self.add(id, i < lines.length - 1 ? l + '\n' : l); });
                    self.close(id);
                });
            },
            stop: function () {
                if (paused) { paused = false; try { ctx.resume(); } catch (e) { } }
                const r = run;
                if (!r) return;
                r.dead = true;
                try { r.abort.abort(); } catch (e) { }
                r.sources.forEach(function (s) { try { s.onended = null; s.stop(); } catch (e) { } });
                wake(r);
                finishRun(r);
            },
        };
        return self;
    })(),

    // Enter sends, Shift+Enter inserts a newline (matches the desktop apps).
    // Has to be a real DOM listener: a Blazor @onkeydown can't conditionally
    // preventDefault in time, since the round trip to the server is async.
    initChatInput(element, dotNetRef) {
        if (!element || element.__lemonInit) return;
        element.__lemonInit = true;
        element.addEventListener('keydown', e => {
            if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
                e.preventDefault();
                dotNetRef.invokeMethodAsync('OnEnterPressed');
            }
        });
        element.addEventListener('input', () => window.lemon.autoGrow(element));
    },

    // Grows with its content up to a max height, then scrolls.
    autoGrow(element) {
        if (!element) return;
        element.style.height = 'auto';
        element.style.height = Math.min(element.scrollHeight, 140) + 'px';
    },

    // Theme: 'light' | 'dark' | 'system'. Stored per browser (localStorage);
    // 'system' removes the override so the OS preference applies.
    getTheme() {
        try { return localStorage.getItem('lemon-theme') || 'system'; } catch (e) { return 'system'; }
    },

    setTheme(theme) {
        try {
            if (theme === 'light' || theme === 'dark') {
                localStorage.setItem('lemon-theme', theme);
                document.documentElement.setAttribute('data-theme', theme);
            } else {
                localStorage.removeItem('lemon-theme');
                document.documentElement.removeAttribute('data-theme');
            }
        } catch (e) { }
    },

    async copyText(text) {
        await navigator.clipboard.writeText(text ?? '');
    },

    // Clipboard images must be PNG - re-encode through a canvas if needed.
    async copyImage(url) {
        const response = await fetch(url);
        let blob = await response.blob();
        if (blob.type !== 'image/png') {
            const bitmap = await createImageBitmap(blob);
            const canvas = document.createElement('canvas');
            canvas.width = bitmap.width;
            canvas.height = bitmap.height;
            canvas.getContext('2d').drawImage(bitmap, 0, 0);
            blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
        }
        await navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]);
    },
};

// Chat/log lists follow new content, but only while the user is already at
// (or near) the bottom - scrolling up to read must not get yanked back down.
(function () {
    const followSelectors = ['.messages', '.log-entries'];
    // Last scrollHeight seen per element. Whether the user was at the bottom
    // is decided against the PREVIOUS height (before this change grew the
    // content) - independent of scroll events, which browsers throttle.
    const lastHeight = new WeakMap();

    function scrollIfStuck(element) {
        const previous = lastHeight.get(element);
        const wasAtBottom = previous === undefined
            || previous - element.scrollTop - element.clientHeight < 40;
        if (wasAtBottom) element.scrollTop = element.scrollHeight;
        lastHeight.set(element, element.scrollHeight);
    }

    function check() {
        for (const selector of followSelectors) {
            document.querySelectorAll(selector).forEach(scrollIfStuck);
        }
    }

    new MutationObserver(check).observe(document.documentElement, { childList: true, subtree: true, characterData: true });
})();

// A round button over the bottom of the chat, shown while the chat is scrolled well above its newest message.
(function () {
    function button() {
        let b = document.getElementById('lemon-scroll-down');
        if (!b) {
            b = document.createElement('button');
            b.id = 'lemon-scroll-down';
            b.type = 'button';
            b.className = 'scroll-down-button';
            b.title = 'Scroll to the latest message';
            b.setAttribute('aria-label', 'Scroll to the latest message');
            b.innerHTML = '<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 5v14"/><path d="m19 12-7 7-7-7"/></svg>';
            b.addEventListener('click', function () {
                const list = document.querySelector('.messages');
                if (list) list.scrollTo({ top: list.scrollHeight, behavior: 'smooth' });
            });
            document.body.appendChild(b);
        }
        return b;
    }
    function update() {
        if (!document.body) return;
        const list = document.querySelector('.messages');
        const b = button();
        if (!list) { b.classList.remove('scroll-down-on'); return; }
        const rect = list.getBoundingClientRect();
        b.style.left = (rect.left + rect.width / 2) + 'px';
        b.style.top = (rect.bottom - 52) + 'px';
        b.classList.toggle('scroll-down-on', list.scrollHeight - list.scrollTop - list.clientHeight > 300);
    }
    document.addEventListener('scroll', update, true); // scroll events do not bubble, so listen while they travel down
    window.addEventListener('resize', update);
    setInterval(update, 500); // the chat also grows by itself while a reply streams in
})();

// Keep the saved theme applied across Blazor's in-app (enhanced) navigation,
// which patches the document and can drop the <html data-theme> attribute the
// inline script in App.razor set on first load - so re-assert it whenever it
// disappears or changes behind our back.
(function () {
    function saved() { try { return localStorage.getItem('lemon-theme'); } catch (e) { return null; } }
    function apply() {
        const t = saved();
        const want = (t === 'light' || t === 'dark') ? t : null;
        if (document.documentElement.getAttribute('data-theme') !== want) {
            if (want) document.documentElement.setAttribute('data-theme', want);
            else document.documentElement.removeAttribute('data-theme');
        }
    }
    apply();
    new MutationObserver(apply).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
    if (window.Blazor && Blazor.addEventListener) Blazor.addEventListener('enhancedload', apply);
})();

// Resizable side panes (sidebar / right panel): drag a .resize-handle, double-click to reset. The widths live in CSS
// variables on <html> and are remembered per browser (localStorage 'lemon-layout'); re-applied whenever in-app
// navigation drops the style attribute (same reason as the theme above).
(function () {
    const LIMITS = { '--sidebar-w': [200, 560], '--rpanel-w': [220, 520] };
    let dragging = false;
    function load() { try { return JSON.parse(localStorage.getItem('lemon-layout') || '{}'); } catch (e) { return {}; } }
    function save(o) { try { localStorage.setItem('lemon-layout', JSON.stringify(o)); } catch (e) { } }
    function apply() {
        if (dragging) return;
        const o = load(), root = document.documentElement;
        for (const k in LIMITS) {
            const want = o[k] ? o[k] + 'px' : '';
            if (root.style.getPropertyValue(k) !== want) {
                if (want) root.style.setProperty(k, want); else root.style.removeProperty(k);
            }
        }
    }
    apply();
    new MutationObserver(apply).observe(document.documentElement, { attributes: true, attributeFilter: ['style'] });

    document.addEventListener('pointerdown', e => {
        const handle = e.target.closest && e.target.closest('.resize-handle');
        if (!handle) return;
        e.preventDefault();
        const varName = handle.dataset.var, side = handle.dataset.side;
        const pane = document.querySelector(side === 'left' ? '.sidebar' : '.right-panel');
        const [min, max] = LIMITS[varName];
        dragging = true;
        try { handle.setPointerCapture(e.pointerId); } catch (x) { }
        handle.classList.add('dragging');
        document.body.style.userSelect = 'none';
        const move = ev => {
            const r = pane.getBoundingClientRect();
            const w = side === 'left' ? ev.clientX - r.left : r.right - ev.clientX;
            document.documentElement.style.setProperty(varName, Math.round(Math.min(max, Math.max(min, w))) + 'px');
        };
        const up = ev => {
            handle.removeEventListener('pointermove', move);
            handle.removeEventListener('pointerup', up);
            try { handle.releasePointerCapture(ev.pointerId); } catch (x) { }
            handle.classList.remove('dragging');
            document.body.style.userSelect = '';
            const o = load();
            o[varName] = parseInt(document.documentElement.style.getPropertyValue(varName));
            save(o);
            dragging = false;
        };
        handle.addEventListener('pointermove', move);
        handle.addEventListener('pointerup', up);
    });

    document.addEventListener('dblclick', e => {
        const handle = e.target.closest && e.target.closest('.resize-handle');
        if (!handle) return;
        const o = load();
        delete o[handle.dataset.var];
        save(o);
        document.documentElement.style.removeProperty(handle.dataset.var);
    });
})();

// Scrolling to the message a search found, and marking the typed words inside it. The words are marked with the
// browser's own highlight feature, which paints over text without changing the page, so a bubble that Blazor
// redraws does not lose or break it. Where the browser lacks it, the message still scrolls into view and glows.
(function () {
    window.lemon.clearHighlight = function () {
        if (window.CSS && CSS.highlights) CSS.highlights.delete('lemon-search');
    };
    function highlight(root, words) {
        window.lemon.clearHighlight();
        if (!root || !words || !words.length || !window.CSS || !CSS.highlights || typeof Highlight === 'undefined') return;
        const escaped = words.filter(Boolean).map(function (w) { return w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'); });
        if (!escaped.length) return;
        // A search matches the beginnings of words ("hik" finds "hiking"), so the typed part is marked where a word starts.
        const pattern = new RegExp('(?<![\\p{L}\\p{N}])(?:' + escaped.join('|') + ')', 'giu');
        const ranges = [];
        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
        for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            pattern.lastIndex = 0;
            let found;
            while ((found = pattern.exec(node.data)) !== null) {
                const range = new Range();
                range.setStart(node, found.index);
                range.setEnd(node, found.index + found[0].length);
                ranges.push(range);
                if (found[0].length === 0) pattern.lastIndex++;
            }
        }
        if (ranges.length) CSS.highlights.set('lemon-search', new Highlight(...ranges));
    }
    // The message may not be on screen yet (it is drawn as the chat opens), so look a few times.
    window.lemon.jumpTo = function (id, words, tries) {
        tries = tries || 0;
        const element = document.querySelector('.message-row.m-' + id);
        if (!element) {
            if (tries < 20) setTimeout(function () { window.lemon.jumpTo(id, words, tries + 1); }, 100);
            return;
        }
        element.scrollIntoView({ block: 'center' });
        element.classList.remove('search-found');
        void element.offsetWidth; // lets the glow start again if it was just playing
        element.classList.add('search-found');
        setTimeout(function () { element.classList.remove('search-found'); }, 2600);
        highlight(element, words);
    };
})();

// Find in this chat: a small bar over the messages that marks every match, steps through them and says how many there
// are. Only the text of the messages is searched (not the side lists), and only text that is showing. The marks use the
// browser's highlight feature, so nothing on the page is changed.
(function () {
    let bar = null, input = null, count = null, timer = null, matches = [], index = -1;
    function root() { return document.querySelector('.messages'); }
    const svg = function (path) {
        return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + path + '</svg>';
    };
    function build() {
        if (bar) return;
        bar = document.createElement('div');
        bar.className = 'chat-find';
        bar.setAttribute('role', 'search');
        bar.hidden = true;
        bar.innerHTML = '<input type="text" placeholder="Find in this chat" aria-label="Find in this chat">'
            + '<span class="chat-find-count"></span>'
            + '<button type="button" data-act="prev" title="Previous match (Shift+Enter)" aria-label="Previous match">' + svg('<path d="m18 15-6-6-6 6"/>') + '</button>'
            + '<button type="button" data-act="next" title="Next match (Enter)" aria-label="Next match">' + svg('<path d="m6 9 6 6 6-6"/>') + '</button>'
            + '<button type="button" data-act="close" title="Close (Esc)" aria-label="Close find">' + svg('<path d="M18 6 6 18"/><path d="m6 6 12 12"/>') + '</button>';
        document.body.appendChild(bar);
        input = bar.querySelector('input');
        count = bar.querySelector('.chat-find-count');
        input.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(function () { search(true); }, 150); });
        input.addEventListener('keydown', function (e) {
            if (e.key === 'Enter') { e.preventDefault(); step(e.shiftKey ? -1 : 1); }
            else if (e.key === 'Escape') { e.preventDefault(); close(); }
        });
        bar.addEventListener('click', function (e) {
            const b = e.target.closest('button');
            if (!b) return;
            if (b.dataset.act === 'close') close(); else step(b.dataset.act === 'next' ? 1 : -1);
        });
    }
    function place() {
        const r = root() ? root().getBoundingClientRect() : null;
        bar.style.top = ((r ? r.top : 56) + 8) + 'px';
        bar.style.right = Math.max(16, r ? window.innerWidth - r.right + 20 : 16) + 'px';
    }
    function clearMarks() {
        if (!window.CSS || !CSS.highlights) return;
        CSS.highlights.delete('lemon-find');
        CSS.highlights.delete('lemon-find-current');
    }
    function collect(text) {
        const found = [], base = root();
        if (!base || !text) return found;
        const needle = text.toLowerCase();
        const walker = document.createTreeWalker(base, NodeFilter.SHOW_TEXT);
        for (let node = walker.nextNode(); node && found.length < 2000; node = walker.nextNode()) {
            const parent = node.parentElement;
            if (!parent || parent.closest('script,style') || parent.getClientRects().length === 0) continue;  // not showing
            const hay = node.data.toLowerCase();
            for (let at = hay.indexOf(needle); at !== -1 && found.length < 2000; at = hay.indexOf(needle, at + needle.length)) {
                const range = new Range();
                range.setStart(node, at);
                range.setEnd(node, at + needle.length);
                found.push(range);
            }
        }
        return found;
    }
    function paint(scroll) {
        clearMarks();
        if (!matches.length) { count.textContent = input.value ? 'No matches' : ''; return; }
        count.textContent = (index + 1) + ' of ' + matches.length + (matches.length >= 2000 ? '+' : '');
        if (window.CSS && CSS.highlights && typeof Highlight !== 'undefined') {
            CSS.highlights.set('lemon-find', new Highlight(...matches));
            CSS.highlights.set('lemon-find-current', new Highlight(matches[index]));
        }
        if (scroll) {
            const target = matches[index].startContainer.parentElement;
            if (target) target.scrollIntoView({ block: 'center' });
        }
    }
    function search(fromStart) {
        matches = collect(input.value);
        if (!matches.length) { index = -1; paint(false); return; }
        if (fromStart || index < 0 || index >= matches.length) {
            // the first match that is on screen or below it, so a long chat does not jump to its very start
            const first = matches.findIndex(function (m) { return m.getBoundingClientRect().top >= 0; });
            index = fromStart ? (first === -1 ? matches.length - 1 : first) : 0;
        }
        paint(true);
    }
    function step(direction) {
        const previous = index;
        matches = collect(input.value);   // the chat may have grown since the last look
        if (!matches.length) { index = -1; paint(false); return; }
        index = previous < 0 ? 0 : (previous + direction + matches.length) % matches.length;
        paint(true);
    }
    function open() {
        build();
        place();
        bar.hidden = false;
        const selected = window.getSelection ? String(window.getSelection()).trim() : '';
        if (selected && selected.length < 80 && selected.indexOf('\n') === -1) input.value = selected;
        input.focus();
        input.select();
        if (input.value) search(true);
    }
    function close() {
        if (!bar) return;
        bar.hidden = true;
        clearMarks();
        matches = []; index = -1;
    }
    function toggle() { if (bar && !bar.hidden) close(); else open(); }
    window.lemon.find = { open: open, close: close, toggle: toggle };
    window.addEventListener('resize', function () { if (bar && !bar.hidden) place(); });
    // Ctrl+F (or Command+F) opens it instead of the browser's own find, which would also search the side lists.
    document.addEventListener('keydown', function (e) {
        if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && (e.key === 'f' || e.key === 'F') && root()) {
            e.preventDefault();
            open();
        }
    }, true);
})();
