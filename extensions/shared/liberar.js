// Aberta uma vez depois de instalar ou atualizar, se faltar a liberação de janelas anônimas. Ao ligar a opção, o navegador
// recarrega a extensão e esta página se fecha sozinha.
(async () => {
    const api = globalThis.browser ?? chrome;
    const $ = id => document.getElementById(id);
    const brands = (navigator.userAgentData?.brands ?? []).map(b => b.brand).join();
    const edge = /Edge/.test(brands), chromeBrand = /Google Chrome/.test(brands);
    $("label").textContent = edge ? "Permitir no modo InPrivate" : chromeBrand ? "Permitir na navegação anônima" : "Permitir em janelas anônimas ou privativas";
    if (edge) $("title").textContent = document.title = "Falta uma opção para usar o RBDM em janelas InPrivate";
    const close = async () => { const tab = await api.tabs.getCurrent(); if (tab) await api.tabs.remove(tab.id); };
    $("later").addEventListener("click", close);
    $("open").addEventListener("click", () => api.tabs.create({ url: "chrome://extensions/?id=" + api.runtime.id }));
    if (await api.extension.isAllowedIncognitoAccess()) {
        $("title").textContent = "O RBDM já está liberado nessas janelas";
        $("reason").textContent = "Não falta nada. Pode fechar esta página.";
        $("steps").hidden = $("open").hidden = true;
        $("later").textContent = "Fechar";
    }
})();
