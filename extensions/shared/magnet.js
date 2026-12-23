// Clique em link magnet: vai para o RBDM sem depender do programa registrado no Windows. Só o clique da própria pessoa
// conta. Com Alt, com "Capturar downloads" desligado ou se o RBDM não responder, o navegador segue como sempre.
(() => {
    const api = globalThis.browser ?? chrome;
    let automatic = false;
    api.storage.local.get({ automatic: true }).then(settings => { automatic = settings.automatic; });
    api.storage.onChanged.addListener((changes, area) => {
        if (area === "local" && changes.automatic) automatic = changes.automatic.newValue !== false;
    });
    // Página que põe em tela cheia um player de outro endereço: o quadro do vídeo não é avisado pelo navegador, e a seta ficaria à vista.
    let covering = false;
    document.addEventListener("fullscreenchange", () => {
        const full = document.fullscreenElement, now = Boolean(full && (full.matches("iframe") || full.querySelector("iframe")));
        if (now === covering || !api.runtime?.id) return;
        covering = now;
        api.runtime.sendMessage({ command: "fullscreen" }).catch(() => {});
    });
    window.addEventListener("click", event => {
        if (!event.isTrusted || event.button || event.altKey || !automatic || !api.runtime?.id) return;
        const link = event.composedPath().find(node => node instanceof Element && node.matches("a[href], area[href]"));
        const url = link?.href;
        if (typeof url !== "string" || !/^magnet:\?/i.test(url)) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        api.runtime.sendMessage({ command: "magnet", url }).catch(() => null)
            .then(reply => { if (!reply?.ok) location.href = url; });
    }, true);
})();
