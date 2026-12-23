(() => {
    const api = globalThis.browser ?? chrome;
    // Em janelas privativas só roda se o usuário permitir no navegador (no Chromium o manifesto proíbe).
    if (window !== window.top) return;
    const host = document.createElement("div");
    host.id = "rbdm-video";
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
      #choices button {background:white;display:flex;width:100%;align-items:center;justify-content:space-between;
        border-radius:7px; padding:10px; color:#006b54; font-weight:600;font-variant-numeric:tabular-nums;}
      #choices button:hover { background:#d9f7ed }
      #choices span {font-size:12px;color:#50617a;font-weight:400}
      p {margin:9px 10px;color:#50617a;white-space:normal}
      #playlist {display:block;width:calc(100% - 12px);margin:6px 6px 0;padding:10px;border-radius:7px;
        background:#d9f7ed;color:#004d3d;font-weight:600;text-align:left}
      #playlist:hover {background:#bdeedd}
      #playlist[hidden] {display:none}
    </style>
    <section id="panel" hidden aria-label="Resoluções do vídeo">
      <header>Baixar com RBDM<button type="button" aria-label="Fechar"><svg width="16" height="16" viewBox="0 0 16 16" stroke="currentColor" stroke-width="1.6"><path d="M3 3l10 10M13 3L3 13"/></svg></button></header>
      <button id="playlist" type="button" hidden>Baixar a playlist inteira</button>
      <div id="choices" aria-live="polite"></div>
    </section>`;
    globalThis.rbdmButton(root);
    const trigger = root.querySelector("#trigger");
    const panel = root.querySelector("#panel");
    const choices = root.querySelector("#choices");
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
    let current, generation = 0;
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
    function accessOptions(id, version, explanation) {
        message(explanation);
        function action(text, run) {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = text;
            button.addEventListener("click", event => {
                if (event.isTrusted && version === generation && id === videoId()) run();
            });
            choices.append(button);
        }
        for (const file of availableFiles(id)) {
            action(file.height + "p · MP4 do player", async () => {
                message("Verificando arquivo…");
                try {
                    const reply = await api.runtime.sendMessage({ command: "youtubeFile", id, url: file.url,
                        title: document.title.replace(/ - YouTube$/, ""), height: file.height });
                    if (version === generation) {
                        if (reply?.ok) message(reply.message);
                        else accessOptions(id, version, reply?.message || "O link expirou.");
                    }
                } catch { if (version === generation) message("Teste a conexão com o RBDM."); }
            });
        }
        action("Consultar resoluções novamente", open);
        const menu = document.querySelector("ytd-watch-metadata #actions button[aria-label='Mais ações'], " +
            "ytd-watch-metadata #actions button[aria-label='More actions'], " +
            "ytd-watch-metadata #actions button[aria-label='Más acciones']");
        if (!menu) return;
        const tip = document.createElement("p");
        tip.textContent = "Com Premium, use Download no YouTube para ver off-line. Essa opção fica no YouTube.";
        choices.append(tip);
        action("Abrir Mais ações do YouTube", () => {
            if (!menu.isConnected) return;
            close();
            menu.scrollIntoView({ block: "center" });
            menu.click();
        });
    }
    async function open() {
        const id = videoId(), version = ++generation;
        current = id;
        trigger.setAttribute("aria-expanded", "true");
        playlistButton.hidden = !playlistId();
        panel.hidden = false;
        message("Consultando resoluções disponíveis…");
        try {
            let result = await api.runtime.sendMessage({ command: "formats", id });
            // Primeira vez: o RBDM baixa sozinho o suporte a vídeo; mostra o progresso e tenta de novo.
            for (const until = Date.now() + 20 * 60000; result?.pending && Date.now() < until;) {
                if (version !== generation || id !== videoId()) return;
                message(result.message);
                await new Promise(resolve => setTimeout(resolve, 2500));
                if (version !== generation || id !== videoId()) return;
                result = await api.runtime.sendMessage({ command: "formats", id });
            }
            if (version !== generation || id !== videoId()) return;
            if (result?.needsSignIn) return accessOptions(id, version, result.message);
            if (!result?.ok || !result.formats?.length) return message(result?.message || "Nenhuma resolução disponível.");
            choices.replaceChildren();
            const tracks = result.tracks || [];
            const languages = [...new Set([...tracks, ...result.formats].map(t => t.language || "und"))];
            const names = new Intl.DisplayNames(["pt-BR"], { type: "language" });
            const label = document.createElement("label");
            label.textContent = "Idioma do áudio";
            const select = document.createElement("select");
            for (const code of languages) {
                let name = "Idioma não informado";
                if (code !== "und") {
                    try { name = names.of(code) || code; } catch { name = code; }
                    name = name.charAt(0).toUpperCase() + name.slice(1);
                }
                if (tracks.some(t => t.language === code && t.original)) name += " · Original";
                select.add(new Option(name, code));
            }
            label.append(select);
            const list = document.createElement("div");
            choices.append(label, list);
            function render() {
                list.replaceChildren();
                const language = select.value;
                const matches = tracks.filter(t => t.language === language);
                for (const source of result.formats) {
                    const video = { ...source };
                    if (source.format.includes("+") && tracks.length) {
                        const target = source.videoExt === "mp4" ? "m4a" : "webm";
                        const track = matches.find(t => t.ext === target) || matches[0];
                        if (!track) continue;
                        video.format = source.format.split("+")[0] + "+" + track.id;
                        video.language = language;
                        video.ext = track.ext === target ? source.videoExt : "mkv";
                        video.bytes = source.videoBytes && track.bytes ? source.videoBytes + track.bytes : null;
                    } else if ((source.language || "und") !== language) continue;
                    addOption(video);
                }
            }
            select.addEventListener("change", render);
            render();
            function addOption(video) {
                const button = document.createElement("button");
                button.type = "button";
                button.textContent = Math.min(video.width, video.height) + "p" + (video.fps > 30 ? " · " + video.fps + " fps" : "");
                button.title = video.width + " × " + video.height;
                const detail = document.createElement("span");
                detail.textContent = video.ext.toUpperCase() + (video.bytes ? " · ≈ " + size(video.bytes) : "");
                button.append(detail);
                button.addEventListener("click", async event => {
                    if (!event.isTrusted || version !== generation || id !== videoId()) return;
                    message("Abrindo confirmação…");
                    try {
                        const reply = await api.runtime.sendMessage({ command: "video", id, title: video.language && video.language !== "und" ? "[" + video.language + "] " + result.title : result.title, video });
                        if (version === generation) message(reply.message);
                    } catch { if (version === generation) message("Confira a conexão com o RBDM."); }
                });
                list.append(button);
            }
        } catch { if (version === generation) message("Não foi possível consultar o RBDM. Teste a conexão na extensão."); }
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
    setInterval(attach, 1200);
    attach();
})();
