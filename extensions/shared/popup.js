const api = globalThis.browser ?? chrome;
const form = document.querySelector("#send");
const auto = document.querySelector("#automatic");
const minimum = document.querySelector("#minimum");
const check = document.querySelector("#check");
const status = document.querySelector("#status");
const url = document.querySelector("#url");
const detect = document.querySelector("#detect");
const hint = document.querySelector("#hint");
const videos = document.querySelector("#videos");
const sites = { origins: ["http://*/*", "https://*/*"] };
let mediaKey, tabTitle, reading = 0;
const account = document.querySelector("#account");
const accountHint = document.querySelector("#accountHint");
const gecko = Boolean(api.runtime.getManifest().browser_specific_settings);
// Igual ao que background.js confere antes de ler os cookies do YouTube.
const accountAccess = {
    permissions: ["cookies"], origins: ["https://*.youtube.com/*"],
    ...(gecko && { data_collection: ["authenticationInfo"] })
};

async function loadAccount(message) {
    const enabled = await api.permissions.contains(accountAccess);
    account.textContent = enabled ? "Desconectar conta" : "Conectar conta do YouTube";
    account.setAttribute("aria-pressed", String(enabled));
    account.disabled = false;
    accountHint.textContent = message || (enabled
        ? "Conta conectada. Com assinatura Premium, os formatos Premium também aparecem."
        : "Opcional. Mostra os formatos da sua assinatura Premium e libera o download quando o YouTube pede confirmação. " +
          "Os cookies do YouTube vão só para o RBDM neste computador.");
}
// Aberto pela seta do YouTube: depois de conectar, volta ao vídeo e continua de onde parou.
async function backToVideo() {
    const tab = await api.tabs.getCurrent();
    const origin = tab?.openerTabId || Number(new URLSearchParams(location.search).get("aba"));
    if (!tab || !origin) return false;
    try { await api.tabs.sendMessage(origin, { command: "youtubeConnected" }); } catch { return false; }
    const { windowId } = await api.tabs.update(origin, { active: true });
    // Vindo de uma janela anônima, o vídeo está em outra janela.
    if (windowId !== tab.windowId) await api.windows.update(windowId, { focused: true });
    await api.tabs.remove(tab.id);
    return true;
}
account.addEventListener("click", async () => {
    account.disabled = true;
    try {
        if (account.getAttribute("aria-pressed") === "true") {
            // O acesso ao site também serve à detecção de vídeos: só a leitura da conta é retirada.
            const { origins, ...access } = accountAccess;
            await api.permissions.remove(access);
            await loadAccount();
        } else {
            const granted = await api.permissions.request(accountAccess);
            if (granted && await backToVideo()) return;
            await loadAccount(granted ? "Pronto. Volte ao vídeo e clique no botão do RBDM." : "");
        }
    } catch { await loadAccount("Confira as permissões da extensão no navegador."); }
});

// Mostra a lista na hora e completa com as qualidades assim que forem lidas.
async function readVideos(list = []) {
    const version = ++reading, key = mediaKey;
    list = rbdmQuality.recent(list);
    if (list.some(item => !item.info)) renderVideos(rbdmQuality.describe(list).map(item => item.info ? item : { ...item, title: "Lendo a qualidade…" }));
    const reply = list.length ? await api.runtime.sendMessage({ command: "qualities", tabId: Number(key.slice(6)) }).catch(() => null) : null;
    if (version === reading && key === mediaKey) renderVideos(reply?.items ?? rbdmQuality.describe(list), reply?.message);
}

function renderVideos(list, empty) {
    videos.replaceChildren();
    hint.textContent = !list.length ? empty || "Reproduza o vídeo. Se a lista ficar vazia, recarregue a página e tente novamente." :
        list.filter(item => item.format === "hls").length > 1 ? "Para garantir o áudio, prefira a opção com “melhor de”." : "";
    const title = tabTitle.replace(/^\(\d+\+?\)\s*/, "").replace(/[\\/]/g, "-").slice(0, 125).trim() || "Vídeo";
    for (const item of list) {
        const source = new URL(item.url);
        const stream = item.format === "hls" || item.format === "dash";
        const row = document.createElement("div");
        row.className = "video";
        const info = document.createElement("div");
        const label = document.createElement("strong");
        label.textContent = item.title;
        const quality = document.createElement("small");
        quality.textContent = quality.title = item.detail;
        const detail = document.createElement("small");
        detail.textContent = source.hostname + " / " + (source.pathname.split("/").filter(Boolean).pop() || "vídeo");
        detail.title = detail.textContent;
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = "Baixar";
        button.setAttribute("aria-label", "Baixar " + label.textContent + " · " + item.detail + " de " + detail.textContent);
        button.addEventListener("click", () => {
            const ext = "." + (stream ? "mp4" : item.format);
            const fileName = title.toLowerCase().endsWith(ext) ? title : title + ext;
            void show({ command: "add", url: item.url, fileName, size: item.size ?? undefined, audio: item.audio }, button);
        });
        info.append(label, quality, detail);
        row.append(info, button);
        videos.append(row);
    }
}

async function loadVideos() {
    mediaKey = null;
    videos.replaceChildren();
    const { detection } = await api.storage.local.get({ detection: true });
    const allowed = await api.permissions.contains(sites), enabled = detection && allowed;
    detect.textContent = enabled ? "Desativar" : "Ativar detecção";
    detect.setAttribute("aria-pressed", String(enabled));
    detect.disabled = false;
    if (!enabled) {
        hint.textContent = allowed ? "Detecção desligada. Ative para ver o botão do RBDM nos vídeos dos sites." :
            "Falta permitir o acesso aos sites. Clique em Ativar detecção e aceite o pedido do navegador, uma única vez.";
        return;
    }
    const [tab] = await api.tabs.query({ active: true, currentWindow: true });
    if (!/^https?:\/\//i.test(tab?.url)) {
        hint.textContent = "Abra uma página de vídeo com acesso permitido à extensão.";
        return;
    }
    const page = new URL(tab.url);
    if (["www.youtube.com", "m.youtube.com"].includes(page.hostname) ||
        (page.hostname === "cinemalivre.com.br" && page.pathname.startsWith("/filmes/"))) {
        hint.textContent = "Use o botão do RBDM sobre o player para escolher a qualidade.";
        return;
    }
    tabTitle = /^https?:\/\//i.test(tab.title) ? "" : tab.title || "";
    mediaKey = "media:" + tab.id;
    await readVideos((await api.storage.session.get(mediaKey))[mediaKey]);
}

api.storage.onChanged.addListener((changes, area) => {
    if (area === "session" && mediaKey && changes[mediaKey]) void readVideos(changes[mediaKey].newValue);
});
detect.addEventListener("click", async () => {
    detect.disabled = true;
    try {
        // O acesso é fixo e não pode ser devolvido por aqui: desligar vale pela preferência.
        if (detect.getAttribute("aria-pressed") === "true") await api.storage.local.set({ detection: false });
        else if (await api.permissions.request(sites)) await api.storage.local.set({ detection: true });
        await loadVideos();
    } catch {
        detect.disabled = false;
        hint.textContent = "Confira a permissão de acesso aos sites nas configurações da extensão.";
    }
});

async function show(message, button) {
    button.disabled = true;
    status.textContent = "Conectando…";
    status.dataset.error = "false";
    try {
        const reply = await api.runtime.sendMessage(message);
        status.textContent = reply.message;
        status.dataset.error = String(!reply.ok);
        if (reply.ok && form.contains(button)) url.value = "";
    } catch {
        status.textContent = "Não foi possível conectar. Recarregue a extensão e tente novamente.";
        status.dataset.error = "true";
    } finally {
        button.disabled = false;
    }
}

async function init() {
    const settings = await api.storage.local.get({ automatic: true, minimumMiB: 0, lastMessage: "" });
    auto.checked = Boolean(settings.automatic);
    minimum.value = String(settings.minimumMiB);
    minimum.disabled = !auto.checked;
    status.textContent = settings.lastMessage ?? "";
    await api.storage.local.remove("lastMessage");
    await api.action.setBadgeText({ text: "" });
}

auto.addEventListener("change", async () => {
    minimum.disabled = !auto.checked;
    await api.storage.local.set({ automatic: auto.checked });
    if (auto.checked) await show({ command: "ping" }, check);
});
minimum.addEventListener("change", () => api.storage.local.set({ minimumMiB: Number(minimum.value) }));
check.addEventListener("click", () => show({ command: "ping" }, check));
form.addEventListener("submit", async event => {
    event.preventDefault();
    // Janela anônima: a sessão da janela normal não pode ser usada para ler um .torrent.
    const [tab] = await api.tabs.query({ active: true, currentWindow: true });
    void show({ command: "add", url: url.value.trim(), incognito: tab?.incognito === true }, form.querySelector("button"));
});
// Só a pessoa pode liberar janelas anônimas, na página do próprio navegador. O painel leva até lá.
async function loadPrivate() {
    if (await api.extension.isAllowedIncognitoAccess()) return;
    const brands = (navigator.userAgentData?.brands ?? []).map(b => b.brand).join();
    const open = document.querySelector("#allowPrivate");
    document.querySelector("#privateTitle").textContent = gecko ? "Janelas privativas" : /Edge/.test(brands) ? "Janelas InPrivate" : "Janelas anônimas";
    document.querySelector("#privateHint").textContent = gecko
        ? "Para usar o RBDM nelas, abra about:addons, clique em RB Download Manager e, em Executar em janelas privativas, escolha Permitir."
        : "O navegador bloqueia extensões nelas. Clique em Liberar e, na página que abrir, ligue " +
          (/Edge/.test(brands) ? "Permitir no modo InPrivate." : "Permitir na navegação anônima.");
    open.hidden = gecko;
    open.addEventListener("click", () => api.tabs.create({ url: "chrome://extensions/?id=" + api.runtime.id }));
    document.querySelector("#private").hidden = false;
}
void init();
void loadPrivate();
void loadVideos();
void loadAccount();
