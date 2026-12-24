// Mesmo botão e mesmo painel no YouTube, no Cinema Livre e em players incorporados. Segue o tema claro ou escuro do navegador.
globalThis.rbdmSkin = `
  :host { all:initial; font:14px/1.4 "Segoe UI Variable Text","Segoe UI",sans-serif; color:var(--ink); color-scheme:light dark; z-index:2147483000;
    --surface:#fcfdfe; --ink:#0f1b33; --muted:#4f5d78; --line:#d8dfea; --soft:#e3e9f3; --hover:#dfe8fb; --accent:#1d4ed0; --edge:#8f9fbd;
    --warn:#6b4300; --warn-soft:#f8ebd5; --focus:#7ea6ff; }
  @media (prefers-color-scheme:dark) { :host { --surface:#121c33; --ink:#ecf1fb; --muted:#9dacc9; --line:#22304f; --soft:#213052; --hover:#1e3160;
    --accent:#ddbf76; --edge:#5b6f9e; --warn:#f4cf94; --warn-soft:#3b3018; } }
  * { box-sizing:border-box }
  button { font:inherit; cursor:pointer; border:0 }
  button:focus-visible, select:focus-visible { outline:2px solid var(--focus); outline-offset:2px }
  section { background:var(--surface); border-radius:14px; box-shadow:0 1px 3px #0003,0 18px 40px -12px #030a1c99; overflow:hidden; transform-origin:100% 0 }
  section:not([hidden]) { animation:arrive .2s cubic-bezier(.16,1,.3,1) }
  @keyframes arrive { from { opacity:.3; translate:0 -6px; scale:.98 } }
  header { display:flex; align-items:center; justify-content:space-between; padding:12px 10px 12px 16px; font-weight:600; color:#fff; background:linear-gradient(155deg,#17377c,#0c1f47 50%,#0a1a3a) }
  header button { display:grid; place-items:center; width:28px; height:28px; padding:0; border-radius:7px; background:none; color:#c2cee6; transition:background .14s,color .14s }
  header button:hover { background:#ffffff1f; color:#fff }
  #choices { padding:6px; scrollbar-width:thin; scrollbar-color:var(--edge) transparent }
  #choices button { display:flex; align-items:center; justify-content:space-between; gap:12px; width:100%; padding:10px 11px; border-radius:9px; text-align:left;
    background:none; color:var(--ink); font-weight:600; font-variant-numeric:tabular-nums; transition:background .14s,color .14s }
  #choices button:hover { background:var(--hover); color:var(--accent) }
  #choices span { font-size:12px; font-weight:400; color:var(--muted); text-align:right }
  p { margin:9px 11px; color:var(--muted); white-space:normal }
  @media (prefers-reduced-motion:reduce) { *,section:not([hidden]) { animation:none!important; transition:none!important } }`;
// Tela cheia pedida nesta página ou na página que contém este quadro (player incorporado), e também o F11.
globalThis.rbdmFullscreen = () => Boolean(document.fullscreenElement || document.webkitFullscreenElement || matchMedia("(display-mode: fullscreen)").matches);
// `bounds` devolve o retângulo do player. A função devolvida recoloca o botão depois que o player muda de lugar ou de tamanho.
globalThis.rbdmButton = (root, bounds) => {
    const template = document.createElement("template");
    template.innerHTML = `<style>
      #trigger { display:flex; align-items:center; justify-content:center; width:42px; height:42px; margin-left:auto; padding:0; border-radius:12px; touch-action:none; user-select:none; -webkit-user-select:none;
        background:linear-gradient(155deg,#1f4699,#0c1f47 60%,#0a1a3a); box-shadow:inset 0 1px #ffffff40,0 0 0 1px #ffffff24,0 4px 14px #0007; transition:filter .14s,scale .1s }
      #trigger:hover,#trigger[aria-expanded=true] { filter:brightness(1.3) }
      #trigger:active { scale:.95 }
      #trigger[data-moving] { cursor:grabbing }
      #trigger #arrow { transition:translate .18s cubic-bezier(.16,1,.3,1) }
      #trigger:hover #arrow,#trigger[aria-expanded=true] #arrow { translate:0 1.6px }
      </style>
      <button id="trigger" type="button" title="Baixar com RBDM. Arraste para mudar de lugar." aria-label="Baixar com RBDM"
        aria-expanded="false" aria-controls="panel">
      <svg width="30" height="30" viewBox="0 0 32 32" aria-hidden="true">
        <defs><linearGradient id="sky" x1="0" y1="0" x2="0" y2="1"><stop stop-color="#fff"/><stop offset=".45" stop-color="#c3daff"/><stop offset="1" stop-color="#3f7dff"/></linearGradient>
          <linearGradient id="gold" x1="0" y1="0" x2="0" y2="1"><stop stop-color="#ffd670"/><stop offset="1" stop-color="#e2a11f"/></linearGradient></defs>
        <path fill="url(#sky)" d="M8.6 20.2A5.7 5.7 0 0 1 7.700 8.900 8.400 8.400 0 0 1 23.600 8.300 6 6 0 0 1 23.700 20.200Z"/>
        <path id="arrow" fill="url(#gold)" stroke="#0c1f47" stroke-width="1.300" stroke-linejoin="round" d="M13.300 12.200h5.400v8.300h4.500L16 29l-7.200-8.500h4.500Z"/>
      </svg>
    </button>`;
    // O estilo comum vem antes, para cada painel poder ajustar o seu.
    const skin = document.createElement("style");
    skin.textContent = globalThis.rbdmSkin;
    root.prepend(skin, template.content);

    // Arrastar: `spot` guarda o lugar como fração do player, o mesmo em todos os vídeos. Sem ele, vale o canto de sempre.
    const api = globalThis.browser ?? chrome, host = root.host, half = 21, edge = 6;
    const trigger = root.querySelector("#trigger"), panel = root.querySelector("#panel");
    let spot, held, moved = false, dx = 0, dy = 0;
    const within = (value, low, high) => Math.max(low, Math.min(Math.max(low, high), value));
    function area() {
        const box = host.isConnected && bounds();
        if (!box) return null;
        const left = Math.max(0, box.left) + edge, top = Math.max(0, box.top) + edge;
        const right = Math.min(innerWidth, box.right) - edge, bottom = Math.min(innerHeight, box.bottom) - edge;
        return right - left > half * 2 && bottom - top > half * 2 ? { left, top, right, bottom } : null;
    }
    function center() {
        const box = trigger.getBoundingClientRect();
        return { x: box.left + box.width / 2, y: box.top + box.height / 2 };
    }
    function settle() {
        const free = spot && area();
        if (!free) return;
        const x = free.left + half + spot.x * (free.right - free.left - half * 2);
        const y = free.top + half + spot.y * (free.bottom - free.top - half * 2);
        // O painel sai do fluxo antes da medida: aberto, ele mudaria o ponto de partida do botão.
        panel.style.position = "absolute";
        panel.style.margin = "0";
        const now = center();
        dx += x - now.x;
        dy += y - now.y;
        host.style.translate = `${dx}px ${dy}px`;
        if (panel.hidden) return;
        // O painel abre para o lado em que há espaço, sempre dentro do player.
        const width = panel.offsetWidth, below = free.bottom - y - half - 8, above = y - half - 8 - free.top;
        const beside = Math.max(below, above) < 150, down = below >= Math.min(330, above);
        let left = within(x + half - width, free.left, free.right - width);
        if (beside) left = x - half - 8 - width >= free.left ? x - half - 8 - width : x + half + 8;
        panel.style.right = "auto";
        panel.style.left = left - (x - half) + "px";
        panel.style.maxHeight = (beside ? free.bottom - free.top : down ? below : above) + "px";
        panel.style.overflowY = "auto";
        panel.style.top = beside ? free.top - (y - half) + "px" : down ? half * 2 + 8 + "px" : "auto";
        panel.style.bottom = beside || down ? "auto" : half * 2 + 8 + "px";
    }
    trigger.addEventListener("pointerdown", event => {
        moved = false;
        if (!event.isTrusted || event.button !== 0 || !event.isPrimary) return;
        const now = center();
        held = { id: event.pointerId, x: event.clientX, y: event.clientY, gapX: event.clientX - now.x, gapY: event.clientY - now.y };
        trigger.setPointerCapture(event.pointerId);
    });
    trigger.addEventListener("pointermove", event => {
        if (event.pointerId !== held?.id) return;
        // Uma tremida da mão ainda é um clique.
        if (!moved && Math.hypot(event.clientX - held.x, event.clientY - held.y) < 5) return;
        const free = area();
        if (!free) return;
        moved = true;
        trigger.dataset.moving = "";
        spot = { x: within((event.clientX - held.gapX - free.left - half) / (free.right - free.left - half * 2), 0, 1),
            y: within((event.clientY - held.gapY - free.top - half) / (free.bottom - free.top - half * 2), 0, 1) };
        settle();
    });
    function drop(event) {
        if (event.pointerId !== held?.id) return;
        held = null;
        delete trigger.dataset.moving;
        if (moved) api.storage.local.set({ buttonSpot: spot }).catch(() => {});
    }
    for (const type of ["pointerup", "pointercancel", "lostpointercapture"]) trigger.addEventListener(type, drop);
    // Soltar depois de arrastar não abre a lista.
    trigger.addEventListener("click", event => {
        if (moved && event.detail) event.stopImmediatePropagation();
        moved = false;
    }, true);
    new MutationObserver(settle).observe(panel, { attributes: true, attributeFilter: ["hidden"] });
    const usable = value => Number.isFinite(value?.x) && Number.isFinite(value?.y);
    const take = value => {
        if (held || !usable(value)) return;
        spot = { x: within(value.x, 0, 1), y: within(value.y, 0, 1) };
        settle();
    };
    api.storage.local.get("buttonSpot").then(saved => take(saved.buttonSpot)).catch(() => {});
    return settle;
};
