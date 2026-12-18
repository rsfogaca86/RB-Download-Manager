(() => {
    const api = globalThis.browser ?? chrome;
    if (window !== window.top) return;
    // O Plyr apaga as fontes do HTML assim que inicia: guarda cada uma enquanto a página carrega.
    const found = new Map();
    function collect() {
        for (const source of document.querySelectorAll("#plyr-player source[size]")) {
            const height = Number(source.getAttribute("size"));
            // O site não oferece acima de 720p.
            if (source.src.startsWith("https://") && height > 0 && height <= 720 && !found.has(height))
                found.set(height, { url: source.src, height });
        }
    }
    const parsing = new MutationObserver(collect);
    parsing.observe(document, { childList: true, subtree: true });
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start, { once: true });
    else start();

    function start() {
        collect();
        parsing.disconnect();
        const container = document.querySelector(".plyr-container");
        if (!container) return;

        // O site interrompe o filme para visitantes ("guest") e contas grátis ("gratis", "gratis_245").
        // O RBDM respeita esse limite: só oferece o download a quem pode assistir ao filme inteiro.
        function restriction() {
            for (const script of document.querySelectorAll("script:not([src])")) {
                const mode = script.textContent.match(/CL_REDIRECT_APOS_PLAY\s*=\s*["'](\w+)["']/)?.[1];
                if (mode === "guest") return "Entre na sua conta do Cinema Livre para baixar este filme.";
                if (mode || /(?<!function\s+)\bnao_pago\(\)/.test(script.textContent)) return "Sua conta do Cinema Livre não libera o filme completo. O download exige esse acesso.";
            }
            return null;
        }
        const sources = [...found.values()].sort((a, b) => b.height - a.height);
        const title = document.title.replace(/\s*(FILME ONLINE.*|\|\s*Cinema Livre.*)$/i, "").trim() || "Filme";

        const host = document.createElement("div");
        host.id = "rbdm-video";
        const root = host.attachShadow({ mode: "open" });
        root.innerHTML = `
        <style>
          :host { all:initial; display:block; position:absolute; top:54px; right:14px; z-index:2147483000;
            font:14px/1.4 "Segoe UI",sans-serif; color:#13243d; color-scheme:light; }
          button { font:inherit; cursor:pointer; border:0; }
          button:focus-visible {outline:3px solid #609bfa;outline-offset:2px}
          #trigger { display:flex;align-items:center;justify-content:center; width:39px;height:39px;
            border-radius:11px;background:#103930;color:#adf3d9;box-shadow:0 3px 12px #0005; margin-left:auto; }
          #trigger:hover,#trigger[aria-expanded=true] {background:#006b54}
          section { margin-top:8px; width:min(310px,80vw); background:white; border-radius:12px;
            box-shadow:0 8px 30px #06192e40; overflow:hidden }
          header {background:#13243d;color:white; padding:12px 15px;font-weight:600;display:flex;justify-content:space-between}
          header button {background:none;color:white; padding:0 3px;display:grid;place-items:center}
          #choices {padding:6px}
          #choices button {background:white;display:flex;width:100%;align-items:center;justify-content:space-between;
            border-radius:7px; padding:10px; color:#006b54; font-weight:600;font-variant-numeric:tabular-nums;}
          #choices button:hover { background:#d9f7ed }
          #choices span {font-size:12px;color:#50617a;font-weight:400}
          p {margin:9px 10px;color:#50617a}
        </style>
        <button id="trigger" type="button" title="Baixar com RBDM" aria-label="Baixar com RBDM" aria-expanded="false" aria-controls="panel">
          <svg width="25" height="25" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round">
            <path d="M12 3v13m-6-6 6 6 6-6M4 21h16"/>
          </svg>
        </button>
        <section id="panel" hidden aria-label="Resoluções do filme">
          <header>Baixar com RBDM<button type="button" aria-label="Fechar"><svg width="16" height="16" viewBox="0 0 16 16" stroke="currentColor" stroke-width="1.6"><path d="M3 3l10 10M13 3L3 13"/></svg></button></header>
          <div id="choices" aria-live="polite"></div>
        </section>`;
        const trigger = root.querySelector("#trigger");
        const panel = root.querySelector("#panel");
        const choices = root.querySelector("#choices");

        function message(text) {
            const p = document.createElement("p");
            p.textContent = text;
            choices.replaceChildren(p);
        }
        function close() {
            panel.hidden = true;
            trigger.setAttribute("aria-expanded", "false");
        }
        function expired(url) {
            const until = Number(new URL(url).searchParams.get("expires"));
            return until > 0 && until * 1000 <= Date.now();
        }
        function open() {
            panel.hidden = false;
            trigger.setAttribute("aria-expanded", "true");
            const blocked = restriction();
            if (blocked) return message(blocked);
            if (!sources.length) return message("Nenhuma resolução disponível.");
            choices.replaceChildren(...sources.map(source => {
                const button = document.createElement("button");
                button.type = "button";
                button.textContent = source.height + "p";
                const detail = document.createElement("span");
                detail.textContent = "MP4";
                button.append(detail);
                button.addEventListener("click", async event => {
                    if (!event.isTrusted) return;
                    // Os links do site valem por algumas horas.
                    if (expired(source.url)) return message("O link do filme expirou. Recarregue a página e tente de novo.");
                    message("Abrindo confirmação…");
                    try {
                        const reply = await api.runtime.sendMessage({ command: "movie", url: source.url, title, height: source.height });
                        message(reply?.message || "Confira a conexão com o RBDM.");
                    } catch { message("Confira a conexão com o RBDM."); }
                });
                return button;
            }));
        }
        trigger.addEventListener("click", event => { if (event.isTrusted) panel.hidden ? open() : close(); });
        root.querySelector("header button").addEventListener("click", close);
        // O clique na seta não pode chegar ao player (daria play ou pausa).
        for (const type of ["mousedown", "pointerdown", "click", "dblclick", "keydown", "wheel"]) {
            host.addEventListener(type, event => {
                event.stopPropagation();
                if (event.key === "Escape") { close(); trigger.focus(); }
            });
        }
        document.addEventListener("pointerdown", event => {
            if (!panel.hidden && !event.composedPath().includes(host)) close();
        }, true);
        document.addEventListener("fullscreenchange", () => {
            close();
            host.style.display = document.fullscreenElement ? "none" : "";
        });
        container.append(host);
    }
})();
