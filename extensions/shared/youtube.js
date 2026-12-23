(() => {
    const api = globalThis.browser ?? chrome;
    // Em janelas privativas só roda se o usuário permitir no navegador (Permitir na navegação anônima).
    if (window !== window.top) return;
    // Uma cópia por página: a extensão pode se atualizar com a página aberta ou abrindo.
    try { globalThis.rbdmStop?.(); } catch { /* Cópia de uma versão já encerrada. */ }
    let stopped = false;
    globalThis.rbdmStop = () => {
        stopped = true;
        saving?.end();
        clearInterval(watch);
        playerMode.disconnect();
        host.remove();
    };
    document.querySelectorAll("#rbdm-video").forEach(old => old.remove());
    const host = document.createElement("div");
    host.id = "rbdm-video";
    host.dataset.rbdm = api.runtime.getManifest().version;
    const root = host.attachShadow({ mode: "open" });
    root.innerHTML = `
    <style>
      :host { display:block; position:absolute; top:54px; right:14px }
      section { margin-top:8px; width:min(310px,80vw) }
      #choices { max-height:min(42vh,330px); overflow:auto }
      label { display:block; margin:6px 8px 10px; color:var(--muted); font-size:13px }
      select { display:block; margin-top:5px; width:100%; padding:8px; color:var(--ink); background:var(--surface);
        border:1px solid var(--edge); border-radius:8px; font:600 14px "Segoe UI Variable Text","Segoe UI",sans-serif }
      #playlist,#extra button { background:var(--soft); color:var(--ink); font-weight:600; transition:background .14s,color .14s }
      #playlist:hover,#extra button:hover { background:var(--hover); color:var(--accent) }
      #playlist { display:block; width:calc(100% - 12px); margin:6px 6px 0; padding:10px 11px; border-radius:9px; text-align:left }
      #playlist[hidden],#extra[hidden],#extra button[hidden] { display:none }
      #extra { padding:11px 16px 13px; border-top:1px solid var(--line); font-size:12px; color:var(--muted) }
      #extra p { margin:0 }
      #extra[data-alert=true],#extra[data-alert=true] p { background:var(--warn-soft); color:var(--warn) }
      #extra button { margin-top:8px; padding:7px 12px; border-radius:8px }
    </style>
    <section id="panel" hidden aria-label="Resoluções do vídeo">
      <header>Baixar com RBDM<button type="button" aria-label="Fechar"><svg width="16" height="16" viewBox="0 0 16 16" stroke="currentColor" stroke-width="1.6"><path d="M3 3l10 10M13 3L3 13"/></svg></button></header>
      <button id="playlist" type="button" hidden>Baixar a playlist inteira</button>
      <div id="choices" aria-live="polite"></div>
      <footer id="extra" hidden><p></p><button type="button" hidden>Conectar conta do YouTube</button></footer>
    </section>`;
    globalThis.rbdmButton(root);
    const trigger = root.querySelector("#trigger");
    const panel = root.querySelector("#panel");
    const choices = root.querySelector("#choices");
    const extra = root.querySelector("#extra");
    const connectButton = extra.querySelector("button");
    const playlistButton = root.querySelector("#playlist");
    const playlistId = () => {
        const list = new URL(location.href).searchParams.get("list");
        return list && /^[A-Za-z0-9_-]{2,64}$/.test(list) ? list : null;
    };
    playlistButton.addEventListener("click", async event => {
        const list = playlistId();
        if (!event.isTrusted || !list) return;
        const version = generation;
        message("Abrindo a playlist no RBDM…");
        try {
            const reply = await api.runtime.sendMessage({ command: "playlist", list });
            if (version === generation) message(reply?.message || "Confira a conexão com o RBDM.");
        } catch { if (version === generation) message("Confira a conexão com o RBDM."); }
    });
    let current, generation = 0, resume = null, saving = null;
    const videoId = () => location.pathname === "/watch" ? new URL(location.href).searchParams.get("v") :
        location.pathname.match(/^\/shorts\/([\w-]{11})$/)?.[1];
    function close() {
        generation++;
        panel.hidden = true;
        trigger.setAttribute("aria-expanded", "false");
    }
    // Até 1023 MB mostra MB inteiro; a partir de 1 GB mostra GB com uma casa (ex.: 2,3 GB).
    function size(bytes) {
        const mb = Math.max(1, Math.round(bytes / 1048576));
        return mb >= 1024 ? (bytes / 1073741824).toLocaleString("pt-BR", { maximumFractionDigits: 1 }) + " GB" : mb + " MB";
    }
    function message(text) {
        const p = document.createElement("p");
        p.textContent = text;
        choices.replaceChildren(p);
    }
    // Somente arquivos completos já publicados pelo player para o vídeo atual.
    // Não remontar URLs, decifrar assinaturas ou misturar faixas adaptativas.
    function availableFiles(id) {
        if (document.querySelector("#movie_player video")?.mediaKeys) return [];
        for (const script of document.querySelectorAll("script:not([src])")) {
            const data = script.textContent.trim().match(/^(?:var\s+)?ytInitialPlayerResponse\s*=\s*(\{.*\});?$/s);
            if (!data) continue;
            let info;
            try { info = JSON.parse(data[1]); } catch { continue; }
            if (info.videoDetails?.videoId !== id || info.videoDetails.isLive ||
                info.playabilityStatus?.status !== "OK" || info.streamingData?.drmFamilies?.length) continue;
            const files = info.streamingData?.formats;
            if (!Array.isArray(files)) continue;
            return files.filter(f => f?.url && !f.cipher && !f.signatureCipher && !f.drmFamilies?.length &&
                !f.drmTrackType && f.audioQuality && Number.isInteger(f.height) && f.height > 0 &&
                /^video\/mp4\b/.test(f.mimeType) && /^https:\/\/[\w.-]+\.googlevideo\.com\/videoplayback\?/.test(f.url));
        }
        return [];
    }
    const connected = state => state === "on" || state === "borrowed";
    // O botão do rodapé depende da conta: conectar, usar a da janela normal ou parar de usá-la.
    const offers = { off: "Conectar conta do YouTube", available: "Usar a conta da janela normal", borrowed: "Parar de usar a conta" };
    let offered = "off";
    function note(text, { offer = null, alert = false } = {}) {
        extra.hidden = !text;
        extra.dataset.alert = String(alert);
        extra.querySelector("p").textContent = text || "";
        connectButton.hidden = !offers[offer];
        if (offers[offer]) connectButton.textContent = offers[offered = offer];
    }
    // Abre o painel da extensão, o único lugar em que o navegador aceita o pedido. Ao voltar, continua de onde parou.
    function connect(wanted = null) {
        resume = { id: videoId(), wanted };
        close();
        void api.runtime.sendMessage({ command: "youtubeAccount" }).catch(() => {});
    }
    // Só em janela anônima: a pessoa escolhe usar a conta que já conectou na janela normal, sem entrar nesta.
    async function normalAccount(use, wanted = null) {
        const version = generation;
        await api.runtime.sendMessage({ command: "normalAccount", use }).catch(() => null);
        if (version === generation) void open(wanted);
    }
    connectButton.addEventListener("click", event => {
        if (event.isTrusted) offered === "off" ? connect() : void normalAccount(offered === "available");
    });
    api.runtime.onMessage.addListener(message => {
        if (stopped || message?.command !== "youtubeConnected") return;
        const wanted = resume?.id === videoId() ? resume.wanted : null;
        resume = null;
        void open(wanted);
    });
    // Sem conta e sem consulta ao YouTube: o player da página toca o vídeo e o RBDM guarda o que ele recebe.
    async function saveFromPlayer(pick, title, state) {
        const id = videoId(), token = crypto.randomUUID().replaceAll("-", "");
        saving?.end();
        let store = token, sizes = { video: 0, audio: 0 }, line = Promise.resolve(), over = false, quiet = false;
        const drop = () => { const capture = store; line = line.then(() => api.runtime.sendMessage({ command: "captureDrop", id, capture })).catch(() => {}); };
        const job = saving = { id, text: "Preparando o player…", show() {
            if (panel.hidden || saving !== job) return;
            message(job.text);
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = "Cancelar";
            button.addEventListener("click", event => { if (event.isTrusted) { job.end(); close(); } });
            choices.append(button);
            note("O vídeo toca sem som e acelerado enquanto baixa. Deixe esta aba aberta.");
        }, end(text) {
            if (over) return;
            over = true;
            window.removeEventListener("message", listen);
            window.postMessage({ rbdm: token, type: "cancel" }, location.origin);
            if (!quiet) drop();
            if (saving === job) saving = null;
            if (text && !stopped && !panel.hidden && id === videoId()) {
                accessOptions(id, ++generation, text, state, pick);
            }
        } };
        function say(text) { if (job.text !== text) { job.text = text; job.show(); } }
        const encode = data => new Promise((resolve, reject) => {
            const reader = new FileReader();
            reader.onload = () => resolve(reader.result.slice(reader.result.indexOf(",") + 1));
            reader.onerror = reject;
            reader.readAsDataURL(new Blob([data]));
        });
        let meta;
        async function listen(event) {
            const data = event.data;
            if (event.source !== window || data?.rbdm !== token || over) return;
            if (data.type === "progress") say(data.ad ? "Aguardando o anúncio terminar…" : data.paused ? "Vídeo pausado. Toque para continuar o download." :
                "Baixando " + pick.caption + " pelo player… " + Math.floor(data.done * 100) + "%");
            else if (data.type === "failed") job.end(String(data.message));
            else if (data.type === "reset") { drop(); store = crypto.randomUUID().replaceAll("-", ""); sizes = { video: 0, audio: 0 }; }
            else if (data.type === "part" && data.track in sizes) {
                const capture = store, offset = sizes[data.track];
                const blob = new Blob([data.data]);
                sizes[data.track] += blob.size;
                line = line.then(async () => {
                    if (over) return;
                    const reply = await api.runtime.sendMessage({ command: "capturePart", id, capture, track: data.track, offset, data: await encode(blob) });
                    if (!reply?.ok) job.end(reply?.message || "O RBDM não guardou o vídeo. Confira a conexão.");
                }).catch(() => job.end("Confira a conexão com o RBDM."));
            } else if (data.type === "done") {
                say("Montando o arquivo no RBDM…");
                await line;
                if (over) return;
                // Recipiente que aceita as duas faixas sem converter.
                const web = /webm|av01/.test(data.video) && /opus/.test(data.audio);
                const ext = web ? "webm" : /avc1|av01|hvc1|hev1/.test(data.video) && /mp4a/.test(data.audio) ? "mp4" : "mkv";
                const reply = await api.runtime.sendMessage({ command: "captured", id, title, video: { ...meta, format: "captured", ext, premium: false,
                    language: pick.language === "und" ? null : pick.language, bytes: sizes.video + sizes.audio, videoBytes: sizes.video, capture: store } }).catch(() => null);
                quiet = reply?.ok === true;
                if (quiet && !panel.hidden) { generation++; message(reply.message); note(""); }
                job.end(quiet ? undefined : reply?.message || "Confira a conexão com o RBDM.");
            }
        }
        window.addEventListener("message", listen);
        generation++;
        job.show();
        const started = await api.runtime.sendMessage({ command: "captureStart", id, token, size: pick.size, language: pick.language }).catch(() => null);
        if (!started?.ok) return job.end(started?.message || "Recarregue a página e tente de novo.");
        meta = { width: started.width, height: started.height, fps: Math.min(1000, Math.round(started.fps)) };
    }
    function accessOptions(id, version, explanation, state, wanted) {
        message(explanation);
        note("");
        function action(text, run) {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = text;
            button.addEventListener("click", event => {
                if (event.isTrusted && version === generation && id === videoId()) run();
            });
            choices.append(button);
        }
        action(["off", "available", "signedOut"].includes(state) ? "Tentar de novo sem conta" : "Tentar de novo", () => open(wanted));
        for (const file of availableFiles(id)) {
            action(file.height + "p · MP4 do player", async () => {
                message("Verificando arquivo…");
                try {
                    const reply = await api.runtime.sendMessage({ command: "youtubeFile", id, url: file.url,
                        title: document.title.replace(/ - YouTube$/, ""), height: file.height });
                    if (version === generation) {
                        if (reply?.ok) message(reply.message);
                        else accessOptions(id, version, reply?.message || "O link expirou.", state, wanted);
                    }
                } catch { if (version === generation) message("Teste a conexão com o RBDM."); }
            });
        }
        // A conta só é necessária para Premium: numa recusa ela vem por último, como opção.
        if (state === "off") action("Opcional: conectar conta do YouTube", () => connect(wanted));
        if (state === "available") action("Opcional: " + (wanted ? "baixar " + wanted.caption + " com" : "usar") + " a conta da janela normal", () => normalAccount(true, wanted));
        if (wanted) action("Voltar às resoluções", () => open());
    }
    function signInHelp(state) {
        return connected(state) ? "O YouTube recusou o download com a sua conta. Recarregue a página, confira o login e tente de novo." :
            "O YouTube está recusando downloads sem conta nesta rede, em qualquer resolução. " +
            (state === "signedOut" ? "Tente mais tarde." : "Tente mais tarde ou, se quiser, use a opção com conta.");
    }
    const titleFor = (language, title) => language && language !== "und" ? "[" + language + "] " + title : title;
    const short = video => Math.min(video.width, video.height);
    const caption = video => short(video) + "p" + (video.premium ? " Premium" : "");
    // Português, idioma original e os demais em ordem alfabética: a mesma ordem na lista da página e na da consulta.
    function languagesOf(list) {
        const rank = code => ({ "pt-br": 0, pt: 1 })[code.toLowerCase()] ??
            (/^pt-/i.test(code) ? 2 : list.tracks?.some(t => t.language === code && t.original) ? 3 : 4);
        return [...new Set([...list.tracks || [], ...list.formats].map(t => t.language || "und"))]
            .filter((code, _, all) => code !== "und" || all.length === 1)
            .sort((a, b) => rank(a) - rank(b) || languageName(a).localeCompare(languageName(b), "pt-BR"));
    }
    function languageName(code) {
        if (code === "und") return "Áudio do vídeo";
        let name = code;
        try { name = new Intl.DisplayNames(["pt-BR"], { type: "language" }).of(code) || code; } catch { /* Código fora do padrão. */ }
        return name.charAt(0).toUpperCase() + name.slice(1);
    }
    // Uma linha por resolução, já com a faixa do idioma escolhido.
    function videosIn(list, language) {
        const tracks = list.tracks || [], matches = tracks.filter(t => t.language === language), videos = [];
        for (const source of list.formats) {
            const video = { ...source };
            if (source.format.includes("+") && tracks.length) {
                const target = source.videoExt === "mp4" ? "m4a" : "webm";
                const track = matches.find(t => t.ext === target) || matches[0];
                if (!track) continue;
                video.format = source.format.split("+")[0] + "+" + track.id;
                video.language = language;
                video.ext = track.ext === target ? source.videoExt : "mkv";
                video.bytes = source.videoBytes && track.bytes ? source.videoBytes + track.bytes : null;
            } else if ((source.language || "und") !== language && languagesOf(list).length > 1) continue;
            videos.push(video);
        }
        return videos;
    }
    // Primeira vez: o RBDM baixa sozinho o suporte a vídeo; mostra o progresso e tenta de novo.
    async function consult(id, alive, progress) {
        try {
            for (const until = Date.now() + 20 * 60000; ;) {
                const result = await api.runtime.sendMessage({ command: "formats", id });
                if (!result?.pending || Date.now() > until || !alive()) return result;
                progress(result.message);
                await new Promise(resolve => setTimeout(resolve, 2500));
                if (!alive()) return result;
            }
        } catch { return { ok: false, message: "Não foi possível consultar o RBDM. Teste a conexão na extensão." }; }
    }
    // Mostra na hora as resoluções e os idiomas que a página já conhece. A consulta do RBDM corre junto: confirma a
    // lista, acrescenta os formatos Premium da conta e fornece o formato exato que será baixado.
    async function open(wanted = null) {
        const id = videoId(), version = ++generation;
        if (saving?.id === id) {
            trigger.setAttribute("aria-expanded", "true");
            playlistButton.hidden = true;
            panel.hidden = false;
            return saving.show();
        }
        const alive = () => version === generation && id === videoId();
        let list = null, select = null, rows = null, chosen = null, state = "off";
        current = id;
        trigger.setAttribute("aria-expanded", "true");
        playlistButton.hidden = !playlistId();
        panel.hidden = false;
        message("Consultando resoluções disponíveis…");
        note("");
        const query = consult(id, alive, text => { if (chosen || !list) message(text); else note(text); });
        const known = await api.runtime.sendMessage({ command: "pageFormats", id }).catch(() => null);
        if (!alive()) return;
        state = known?.accountState ?? state;
        if (known?.ok) show(known);
        if (wanted && list) void choose(wanted);
        else if (list) note(connected(state) ? "Conta conectada. Procurando formatos Premium…" :
            state === "available" ? "Opcional: use a conta da janela normal para ver também os formatos Premium." :
            state === "signedOut" ? "Opcional: entre no YouTube nesta janela para ver também os formatos Premium." :
            "Opcional: conecte sua conta para ver também os formatos Premium.", { offer: state });
        const result = await query;
        if (!alive()) return;
        state = result?.accountState ?? state;
        if (chosen) return;
        if (result?.ok && result.formats?.length) {
            show(result);
            if (wanted) return void choose(wanted);
            if (connected(state)) note(!result.account ? "O YouTube não aceitou a sua conta agora. Recarregue a página para tentar de novo." :
                result.formats.some(f => f.premium) ? "Conta conectada. Formatos Premium incluídos." :
                "Conta conectada. Este vídeo não tem formatos Premium para ela.", { offer: state });
        } else if (!list) {
            if (result?.needsSignIn) accessOptions(id, version, signInHelp(state), state);
            else message(result?.message || "Nenhuma resolução disponível.");
        } else note("Escolha a resolução: o RBDM baixa pelo player desta página, sem conta.",
            { offer: result?.needsSignIn && state !== "borrowed" ? state : null });

        function show(next) {
            const codes = languagesOf(next);
            const same = list && select?.isConnected && languagesOf(list).join() === codes.join();
            const before = select?.value;
            list = next;
            if (!same) {
                const label = document.createElement("label");
                label.textContent = codes.length > 1 ? "Idioma do áudio · " + codes.length + " disponíveis" : "Idioma do áudio";
                select = document.createElement("select");
                for (const code of codes)
                    select.add(new Option(languageName(code) + (next.tracks?.some(t => t.language === code && t.original) ? " · Original" : ""), code));
                if (codes.includes(before)) select.value = before;
                select.addEventListener("change", render);
                label.append(select);
                rows = document.createElement("div");
                choices.replaceChildren(label, rows);
            }
            render();
        }
        function render() {
            rows.replaceChildren(...videosIn(list, select.value).map(video => {
                const button = document.createElement("button");
                button.type = "button";
                button.textContent = caption(video) + (video.fps > 30 ? " · " + video.fps + " fps" : "");
                button.title = video.width + " × " + video.height;
                const detail = document.createElement("span");
                detail.textContent = video.ext.toUpperCase() + (video.bytes ? " · ≈ " + size(video.bytes) : "");
                button.append(detail);
                button.addEventListener("click", event => {
                    if (event.isTrusted && alive())
                        void choose({ size: short(video), premium: Boolean(video.premium), language: select.value, caption: caption(video) });
                });
                return button;
            }));
        }
        async function choose(pick) {
            chosen = pick;
            message("Preparando " + pick.caption + "…");
            note("");
            const reply = await query;
            if (!alive()) return;
            state = reply?.accountState ?? state;
            // Recusado fora do navegador, mas o player desta página já recebe o vídeo: salva por ele, sem conta.
            if (!reply?.ok && !pick.premium && known?.ok) return void saveFromPlayer(pick, titleFor(pick.language, known.title), state);
            if (reply?.needsSignIn) return accessOptions(id, version, signInHelp(state), state, pick);
            if (!reply?.ok || !reply.formats?.length) return accessOptions(id, version, reply?.message || "O RBDM não conseguiu consultar este vídeo.", state === "off" ? "" : state, pick);
            const codes = languagesOf(reply);
            const language = codes.includes(pick.language) ? pick.language : pick.language === "und" || codes.length === 1 && codes[0] === "und" ? codes[0] : null;
            const video = videosIn(reply, language).find(v => short(v) === pick.size && Boolean(v.premium) === pick.premium);
            if (!video) {
                chosen = list = null;
                show(reply);
                return note("O YouTube não liberou " + pick.caption + " neste idioma para download. Estas são as opções disponíveis.", { alert: true });
            }
            message("Abrindo confirmação…");
            try {
                const sent = await api.runtime.sendMessage({ command: "video", id, video, account: reply.account === true,
                    title: titleFor(language, reply.title) });
                if (version !== generation) return;
                message(sent.message);
                if (sent.ok && known?.ok && !pick.premium) {
                    const button = document.createElement("button");
                    button.type = "button";
                    button.textContent = "Falhou no RBDM? Baixar pelo player";
                    button.addEventListener("click", event => { if (event.isTrusted && alive()) void saveFromPlayer(pick, titleFor(language, reply.title), state); });
                    choices.append(button);
                }
            } catch { if (version === generation) message("Confira a conexão com o RBDM."); }
        }
    }
    trigger.addEventListener("click", e => { if (e.isTrusted) panel.hidden ? open() : close(); });
    root.querySelector("header button").addEventListener("click", close);
    for (const type of ["mousedown", "pointerdown", "click", "dblclick", "keydown", "wheel"]) {
        host.addEventListener(type, event => {
            event.stopPropagation();
            if (event.key === "Escape" && event.composedPath()[0].tagName !== "SELECT") { close(); trigger.focus(); }
        });
    }
    document.addEventListener("pointerdown", e => { if (!panel.hidden && !e.composedPath().includes(host)) close(); }, true);
    const playerMode = new MutationObserver(() => attach());
    let observedPlayer;
    function attach() {
        if (stopped) return;
        // A extensão foi atualizada com a página aberta: esta cópia sai de cena para a nova assumir.
        let connected = false;
        try { connected = Boolean(api.runtime?.id); } catch { /* Contexto encerrado. */ }
        if (!connected) return globalThis.rbdmStop();
        const id = videoId();
        if (saving && saving.id !== id) saving.end();
        if (id !== current) { close(); current = id; }
        const player = document.querySelector("ytd-reel-video-renderer[is-active] #movie_player") ||
            document.querySelector("#movie_player, #player-container-id, #player-container");
        if (player !== observedPlayer) {
            playerMode.disconnect();
            observedPlayer = player;
            if (player) playerMode.observe(player, { attributes: true, attributeFilter: ["class"] });
        }
        if (globalThis.rbdmFullscreen() ||
            player?.classList.contains("ytp-fullscreen")) {
            if (!panel.hidden) close();
            host.remove();
            return;
        }
        if (!id || !/^[\w-]{11}$/.test(id) || !player || !player.querySelector("video") || player.classList.contains("ad-showing")) {
            host.remove();
            return;
        }
        if (host.parentElement !== player) player.append(host);
    }
    document.addEventListener("fullscreenchange", attach);
    document.addEventListener("webkitfullscreenchange", attach);
    window.addEventListener("resize", attach);
    document.addEventListener("yt-navigate-start", close);
    document.addEventListener("yt-navigate-finish", attach);
    window.addEventListener("popstate", attach);
    const watch = setInterval(attach, 1200);
    attach();
})();
