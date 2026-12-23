(() => {
    if (globalThis.rbdmAttached || /(^|\.)(youtube\.com|cinemalivre\.com\.br|sproutvideo\.com)$/.test(location.hostname)) return;
    globalThis.rbdmAttached = true;
    const api = globalThis.browser ?? chrome;
    const host = document.createElement("div");
    host.id = "rbdm-video";
    const root = host.attachShadow({ mode: "open" });
    root.innerHTML = `
      <style>
        :host { all:initial; position:fixed; z-index:2147483000; font:14px/1.4 "Segoe UI",sans-serif;
          color:#13243d; color-scheme:light; }
        button { font:inherit; cursor:pointer; border:0; }
        button:focus-visible {outline:3px solid #609bfa;outline-offset:2px}
        section {position:absolute;right:0;top:47px;width:min(340px,88vw);background:white;border-radius:12px;
          box-shadow:0 8px 30px #06192e40;overflow:hidden}
        header {background:#13243d;color:white;padding:12px 15px;font-weight:600;display:flex;justify-content:space-between}
        header button {background:none;color:white}
        #choices {padding:6px;max-height:40vh;overflow:auto}
        #choices button {display:flex;align-items:center;justify-content:space-between;gap:12px;text-align:left;padding:10px;
          color:#006b54;font-weight:600;background:white;width:100%;border-radius:8px}
        #choices button:hover {background:#d9f7ed}
        #choices span {font-size:12px;color:#50617a;font-weight:400;text-align:right}
        @media (max-height:260px) {
          section {top:0;right:46px;width:min(340px,calc(100vw - 70px))}
          header {padding:6px}
          #choices {max-height:calc(100vh - 65px)}
        }
        p {margin:9px 10px}
      </style>
      <section id="panel" hidden><header>Baixar com RBDM<button type="button" aria-label="Fechar">✕</button></header>
        <div id="choices" aria-live="polite"></div></section>`;
    globalThis.rbdmButton(root);
    const trigger = root.querySelector("#trigger");
    const panel = root.querySelector("#panel");
    const choices = root.querySelector("#choices");
    let player, src, generation = 0;
    function close() {
        generation++;
        trigger.setAttribute("aria-expanded", "false");
        panel.hidden = true;
    }
    function message(text) {
        const label = document.createElement("p");
        label.textContent = text;
        choices.replaceChildren(label);
    }
    function position() {
        let next, bounds, best = 0;
        if (!document.fullscreenElement) {
            for (const video of document.querySelectorAll("video")) {
                const rect = video.getBoundingClientRect();
                if (rect.width < 160 || rect.height < 100 || rect.bottom < 60 || rect.top > innerHeight - 60 ||
                    rect.right < 60 || rect.left > innerWidth - 60 || video.mediaKeys) continue;
                const score = rect.width * rect.height * (video.paused ? 1 : 10);
                if (score > best) { best = score; bounds = rect; next = video; }
            }
        }
        if (next !== player || src !== next?.currentSrc) close();
        player = next;
        src = player?.currentSrc;
        if (!player) { host.remove(); return; }
        host.style.top = (innerHeight <= 260 ? 6 : Math.max(6, bounds.top + Math.min(54, bounds.height / 4))) + "px";
        host.style.right = Math.max(14, innerWidth - bounds.right + 14) + "px";
        if (!host.isConnected) document.documentElement.append(host);
    }
    trigger.addEventListener("click", async e => {
        if (!e.isTrusted || !player) return;
        if (!panel.hidden) return close();
        const version = ++generation;
        trigger.setAttribute("aria-expanded", "true");
        panel.hidden = false;
        message("Lendo as qualidades…");
        try {
            const result = await api.runtime.sendMessage({ command: "playerSources", src,
                width: player.videoWidth, height: player.videoHeight,
                seconds: Number.isFinite(player.duration) ? player.duration : 0 });
            if (version !== generation) return;
            if (!result?.items?.length) return message(result?.message || "Reproduza o vídeo e tente novamente.");
            choices.replaceChildren();
            for (const item of result.items) {
                const button = document.createElement("button");
                button.type = "button";
                const detail = document.createElement("span");
                detail.textContent = item.detail.replace(/ (MB|GB|áudio)/g, "\u00a0$1");
                button.append(item.title, detail);
                button.setAttribute("aria-label", "Baixar " + item.title + " · " + item.detail);
                button.addEventListener("click", async click => {
                    if (!click.isTrusted || version !== generation || player?.currentSrc !== src) return;
                    message("Abrindo confirmação…");
                    const reply = await api.runtime.sendMessage({ command: "playerCapture", id: item.id }).catch(() => null);
                    if (version === generation) message(reply?.message || "Teste a conexão no painel do RBDM.");
                });
                choices.append(button);
            }
        } catch { if (version === generation) message("Recarregue a página e tente novamente."); }
    });
    root.querySelector("header button").addEventListener("click", close);
    function outside(e) { if (!panel.hidden && !e.composedPath().includes(host)) close(); }
    document.addEventListener("pointerdown", outside, true);
    host.addEventListener("keydown", e => { if (e.key === "Escape") close(); });
    for (const event of ["click", "pointerdown", "mousedown", "dblclick", "keydown"])
        host.addEventListener(event, e => e.stopPropagation());
    const events = ["scroll", "resize", "play", "loadedmetadata", "fullscreenchange", "visibilitychange"];
    for (const event of events) window.addEventListener(event, position, true);
    function stop(message) {
        if (message && message.command !== "stopPlayer") return;
        close();
        clearInterval(timer);
        document.removeEventListener("pointerdown", outside, true);
        for (const event of events) window.removeEventListener(event, position, true);
        host.remove();
        globalThis.rbdmAttached = false;
        if (api.runtime?.id) api.runtime.onMessage.removeListener(stop);
    }
    api.runtime.onMessage.addListener(stop);
    const timer = setInterval(() => api.runtime?.id ? position() : stop(), 1200);
    position();
})();
