(() => {
    const api = globalThis.browser ?? chrome;
    // Em janelas privativas só roda se o usuário permitir no navegador (Permitir na navegação anônima).
    if (window !== window.top) return;
    // Uma cópia por página: a extensão pode se atualizar com a página aberta ou abrindo.
    try { globalThis.rbdmStop?.(); } catch { /* Cópia de uma versão já encerrada. */ }
    let stopped = false;
    globalThis.rbdmStop = () => {
        stopped = true;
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
      :host { all:initial; display:block; position:absolute; top:54px; right:14px; z-index:2147483000;
        font:14px/1.4 "Segoe UI",sans-serif; color:#13243d; color-scheme:light; }
      button { font:inherit; cursor:pointer; border:0; }
      button:focus-visible {outline:3px solid #609bfa;outline-offset:2px}
      section { margin-top:8px; width:min(310px,80vw); background:white; border-radius:12px;
        box-shadow:0 8px 30px #06192e40; overflow:hidden }
      header {background:#13243d;color:white; padding:12px 15px;font-weight:600;display:flex;justify-content:space-between}
      header button {background:none;color:white; padding:0 3px;display:grid;place-items:center}
      #choices {max-height:min(42vh,330px);overflow:auto;padding:6px;scrollbar-color:#adb9cb white}
      label { display:block; margin:6px 8px 10px; color:#50617a; font-size:13px; }
      select {display:block; margin-top:5px; width:100%; padding:8px; color:#13243d; background:white;
        border:1px solid #9cacbf; border-radius:6px; font: 600 14px "Segoe UI",sans-serif; }
      select:focus-visible {outline:2px solid #006b54}
      #choices button {background:white;display:flex;width:100%;text-align:left;align-items:center;justify-content:space-between;
        border-radius:7px; padding:10px; color:#006b54; font-weight:600;font-variant-numeric:tabular-nums;}
      #choices button:hover { background:#d9f7ed }
      #choices span {font-size:12px;color:#50617a;font-weight:400}
      p {margin:9px 10px;color:#50617a;white-space:normal}
      #playlist {display:block;width:calc(100% - 12px);margin:6px 6px 0;padding:10px;border-radius:7px;
        background:#d9f7ed;color:#004d3d;font-weight:600;text-align:left}
      #playlist:hover {background:#bdeedd}
      #playlist[hidden],#extra[hidden],#extra button[hidden] {display:none}
      #extra {padding:10px 16px 12px;border-top:1px solid #dbe3ec;font-size:12px;color:#50617a}
      #extra[data-alert=true] {background:#fff5e5;color:#6b4300}
      #extra p {margin:0}
      #extra button {margin-top:7px;padding:7px 11px;border-radius:6px;background:#d9f7ed;color:#004d3d;font-weight:600}
      #extra button:hover {background:#bdeedd}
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
    let current, generation = 0, resume = null;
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
        } else note(result?.needsSignIn ? signInHelp(state) : result?.message || "O RBDM não conseguiu consultar este vídeo.",
            { offer: result?.needsSignIn && state !== "borrowed" ? state : null, alert: true });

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
                    title: language && language !== "und" ? "[" + language + "] " + reply.title : reply.title });
                if (version === generation) message(sent.message);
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
        if (id !== current) { close(); current = id; }
        const player = document.querySelector("ytd-reel-video-renderer[is-active] #movie_player") ||
            document.querySelector("#movie_player, #player-container-id, #player-container");
        if (player !== observedPlayer) {
            playerMode.disconnect();
            observedPlayer = player;
            if (player) playerMode.observe(player, { attributes: true, attributeFilter: ["class"] });
        }
        if (document.fullscreenElement || document.webkitFullscreenElement ||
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
    document.addEventListener("yt-navigate-start", close);
    document.addEventListener("yt-navigate-finish", attach);
    window.addEventListener("popstate", attach);
    const watch = setInterval(attach, 1200);
    attach();
})();
