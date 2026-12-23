// Página aberta pelo RBDM em Navegadores. Confere a versão, recarrega a extensão, a remove ou leva à liberação de janelas anônimas, a pedido do
// aplicativo. Não depende do service worker: funciona mesmo com uma versão anterior ainda na memória.
(async () => {
    const api = globalThis.browser ?? chrome;
    const host = "com.rbdownloadmanager.bridge";
    const status = document.querySelector("#status");
    const show = text => { status.textContent = text; };
    const version = api.runtime.getManifest().version;
    const brands = (navigator.userAgentData?.brands ?? []).map(b => b.brand).join();
    const client = !navigator.userAgentData ? "firefox" : /Edge/.test(brands) ? "edge" : /Brave/.test(brands) ? "brave"
        : /Opera/.test(brands) ? "opera" : "chrome";
    const native = command => api.runtime.sendNativeMessage(host, { command, client, clientVersion: version });
    let reply;
    try { reply = await native("checkin"); } catch { /* sem ponte */ }
    if (!reply?.ok) {
        show("A extensão está ativa, mas não encontrou o RBDM. No aplicativo, abra Navegadores e clique em Reconectar.");
        return;
    }
    if (reply.order === "remove") {
        show("Removendo a extensão…");
        try {
            await native("checkout");
            await api.management.uninstallSelf({ showConfirmDialog: false });
        } catch {
            try { await native("checkin"); } catch { /* sem ponte */ }
            show("O navegador não deixou remover a extensão. Remova-a na página de extensões.");
        }
        return;
    }
    if (reply.order === "private") {
        // Só a pessoa pode ligar a opção. O RBDM não consegue abrir esta página do navegador; a extensão consegue.
        const own = await api.tabs.getCurrent();
        await api.tabs.create({ url: "chrome://extensions/?id=" + api.runtime.id });
        if (own) await api.tabs.remove(own.id);
        return;
    }
    const self = await api.management.getSelf();
    if (reply.message !== version && self.installType === "development") {
        show("Atualizando para a versão " + reply.message + "…");
        api.runtime.reload();
        return;
    }
    show("Extensão " + version + " conectada ao RBDM.");
    const tab = await api.tabs.getCurrent();
    setTimeout(() => { if (tab) void api.tabs.remove(tab.id); }, 1500);
})();
