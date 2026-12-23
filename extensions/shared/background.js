const api = globalThis.browser ?? chrome;
const host = "com.rbdownloadmanager.bridge";
const forwarding = new Set();
const attempted = new Set();
const defaults = { automatic: true, minimumMiB: 0 };
const mediaSites = ["http://*/*", "https://*/*"];

async function feedback(reply) {
    await api.action.setBadgeText({ text: reply.ok ? "OK" : "!" });
    await api.action.setBadgeBackgroundColor({ color: reply.ok ? "#087054" : "#9E3427" });
    await api.storage.local.set({ lastMessage: reply.message });
}

function directLink(value) {
    try {
        const url = new URL(value);
        return ["http:", "https:"].includes(url.protocol) && !url.username && !url.password;
    } catch {
        return false;
    }
}

// Um player com src="blob:…" pode buscar o manifesto por fetch/XHR, até em outro domínio.
// Observe só a resposta HTTP. Nunca encaminhe cabeçalhos nem inicie downloads aqui.
const videoTypes = new Map([
    ["application/vnd.apple.mpegurl", "hls"], ["application/x-mpegurl", "hls"],
    ["application/dash+xml", "dash"], ["video/mp4", "mp4"], ["video/webm", "webm"],
    ["video/quicktime", "mov"], ["video/x-matroska", "mkv"], ["video/x-m4v", "m4v"],
    ["video/x-msvideo", "avi"], ["video/mpeg", "mpeg"], ["video/ogg", "ogv"],
    ["video/3gpp", "3gp"], ["video/x-ms-wmv", "wmv"], ["video/x-flv", "flv"]
]);

function detectVideo({ url, method, statusCode, responseHeaders = [] }) {
    if (method !== "GET" || ![200, 206].includes(statusCode) || url.length > 8192 || !directLink(url)) return;
    const { hostname, pathname } = new URL(url);
    if (/(^|\.)(googlevideo|sproutvideo)\.com$/i.test(hostname)) return;
    const path = pathname.toLowerCase().replace(/\/+$/, "");
    const header = name => responseHeaders.find(h => h.name.toLowerCase() === name)?.value;
    const mime = header("content-type")?.split(";")[0].trim().toLowerCase();
    if (mime === "text/html" || mime === "application/xhtml+xml" || mime === "application/json") return;
    if (path.endsWith(".m3u8")) return { url, format: "hls" };
    if (path.endsWith(".mpd")) return { url, format: "dash" };
    const type = videoTypes.get(mime);
    if (type === "hls" || type === "dash") return { url, format: type };
    // Alguns servidores rotulam até a inicialização e os fragmentos como video/mp4.
    if (/\.(ts|m4s|m4a|cmfv|cmfa|aac|vtt|key)$/.test(path) ||
        /\/(?:init|seg(?:ment)?|frag(?:ment)?|chunk)(?:[-_.\d][^/]*)?\.(mp4|webm)$/.test(path)) return;
    const file = header("content-disposition")?.match(/filename\*?\s*=\s*"?([^";]+)/i)?.[1];
    const suffix = /\.(mp4|webm|mkv|mov|m4v|avi|mpg|mpeg|ogv|3gp|wmv|flv)$/i;
    if (!type && mime && mime !== "application/octet-stream" && mime !== "binary/octet-stream") return;
    const format = type || (suffix.exec(path) || suffix.exec(file))?.[1].toLowerCase();
    if (!format) return;
    const size = Number(statusCode === 206 ? header("content-range")?.split("/")[1] : header("content-length"));
    return { url, format, size: Number.isSafeInteger(size) && size > 0 ? size : null };
}

// Uma alteração por vez em cada aba: o player pode pedir várias faixas no mesmo instante.
// storage.session sobrevive à suspensão do worker, sem gravar os links no disco.
const pendingMedia = new Map();
function updateMedia(tabId, video, frameId = 0) {
    const key = "media:" + tabId;
    const task = (pendingMedia.get(tabId) ?? Promise.resolve()).then(async () => {
        if (!video && !frameId) return api.storage.session.remove(key);
        if (!await api.permissions.contains({ origins: mediaSites })) return;
        const list = (await api.storage.session.get(key))[key] ?? [];
        if (!video) {
            if (list.some(item => item.frameId === frameId))
                await api.storage.session.set({ [key]: list.filter(item => item.frameId !== frameId) });
            return;
        }
        if (list.some(item => item.url === video.url && item.frameId === frameId)) return;
        const first = !list.some(item => item.frameId === frameId);
        list.push({ ...video, frameId, id: crypto.randomUUID() });
        if (list.length > 24) {
            const direct = list.findIndex(item => item.format !== "hls" && item.format !== "dash");
            list.splice(Math.max(0, direct), 1);
        }
        await api.storage.session.set({ [key]: list });
        if (first) await showPlayer(tabId, frameId);
    }).catch(() => console.warn("RBDM: não foi possível atualizar os vídeos da aba.")).finally(() => {
        if (pendingMedia.get(tabId) === task) pendingMedia.delete(tabId);
    });
    pendingMedia.set(tabId, task);
}

api.webRequest.onResponseStarted.addListener(details => {
    if (details.tabId < 0) return;
    if (details.type === "sub_frame" && details.frameId > 0) updateMedia(details.tabId, null, details.frameId);
    const video = detectVideo(details);
    if (video) updateMedia(details.tabId, video, details.frameId);
}, { urls: mediaSites, types: ["media", "xmlhttprequest", "object", "other", "sub_frame", "main_frame"] },
["responseHeaders"]);
api.tabs.onUpdated.addListener((tabId, change) => {
    if (change.status === "loading" || change.url) updateMedia(tabId);
});
api.tabs.onRemoved.addListener(tabId => updateMedia(tabId));
api.permissions.onRemoved.addListener(async permissions => {
    if (!permissions.origins?.length) return;
    await Promise.all([...pendingMedia.values()]);
    const keys = Object.keys(await api.storage.session.get(null)).filter(key => key.startsWith("media:"));
    await api.storage.session.remove(keys);
    await Promise.allSettled(keys.map(key => api.tabs.sendMessage(Number(key.slice(6)), { command: "stopPlayer" })));
});

function ownPlayer(url) {
    return /^https?:\/\/(?:(?:www\.|m\.)?youtube\.com\/|cinemalivre\.com\.br\/filmes\/)/i.test(url);
}

async function showPlayer(tabId, frameId) {
    try {
        const tab = await api.tabs.get(tabId);
        if (ownPlayer(tab.url)) return;
        await api.scripting.executeScript({
            target: { tabId, frameIds: [frameId] }, files: ["player-ui.js", "player.js"]
        });
    } catch { /* Leitor interno ou frame já encerrado. A lista do painel continua disponível. */ }
}

// Um frame só pode selecionar uma resposta já observada nele. O endereço fica no worker.
async function playerRequest(message, sender) {
    const tab = sender.tab;
    if (ownPlayer(tab.url) || ownPlayer(sender.url) || !await api.permissions.contains({ origins: mediaSites }))
        return { ok: false, message: "Ative a detecção no painel do RBDM." };
    await pendingMedia.get(tab.id);
    const key = "media:" + tab.id;
    const list = ((await api.storage.session.get(key))[key] || []).filter(item => item.frameId === sender.frameId);
    if (message.command === "playerSources") {
        const current = list.find(item => item.url === message.src);
        return { ok: true, items: (current ? [current] : list).map(({ id, format, size, url }) =>
            ({ id, format, size, master: /\/master\.m3u8$/i.test(new URL(url).pathname) })) };
    }
    const item = list.find(entry => entry.id && entry.id === message.id);
    if (!item) return { ok: false, message: "A página mudou. Abra a lista novamente." };
    const ext = ["hls", "dash"].includes(item.format) ? "mp4" : item.format;
    const title = (/^https?:\/\//i.test(tab.title) ? "" : tab.title || "").replace(/[\\/]/g, "-").slice(0, 125).trim() || "Vídeo";
    const fileName = title.toLowerCase().endsWith("." + ext) ? title : title + "." + ext;
    return send({ command: "add", url: item.url, fileName, size: item.size || undefined });
}

async function send(command) {
    if (command.command === "add" && !directLink(command.url)) {
        return { ok: false, message: "Informe um link direto HTTP ou HTTPS." };
    }
    try {
        return await api.runtime.sendNativeMessage(host, command);
    } catch (error) {
        const detail = /forbidden|denied|permission/i.test(error.message)
            ? "Extensão sem acesso. Carregue a pasta oficial desta versão."
            : /not found|no such|does not exist/i.test(error.message)
                ? "Ponte ausente. No RBDM, abra Navegadores e clique em Reconectar."
                : "A ponte não respondeu. Abra o RBDM e use Reconectar em Navegadores.";
        return { ok: false, message: detail };

    }
}

function clientName() {
    if (!navigator.userAgentData) return "firefox";
    const brands = navigator.userAgentData.brands.map(b => b.brand).join();
    return /Edge/.test(brands) ? "edge" : /Brave/.test(brands) ? "brave" : /Opera/.test(brands) ? "opera" : "chrome";
}

// Apresenta a extensão ao RBDM (navegador e versão em uso) e recebe de volta a versão do aplicativo.
// Depois que o RBDM atualiza a pasta da extensão, recarrega para aplicar a nova versão. Se a pasta
// ainda não tinha sido atualizada na hora (o RBDM copia ao abrir), o alarme confere de novo.
async function followApp() {
    try {
        const current = api.runtime.getManifest().version;
        const reply = await api.runtime.sendNativeMessage(host, { command: "checkin", client: clientName(), clientVersion: current });
        if (!reply?.ok || !/^\d+\.\d+\.\d+$/.test(reply.message) || reply.message === current) return;
        // XPI assinado do Firefox (ou cópia antiga de loja): quem atualiza é o navegador; recarregar não adianta.
        const self = await api.management?.getSelf?.().catch(() => null);
        if (self && self.installType !== "development") {
            try { await api.runtime.requestUpdateCheck?.(); } catch { /* sem canal de atualização */ }
            return;
        }
        // A pasta é lida do disco: só recarrega quando o RBDM já pôs a versão nova nela. Senão, o alarme tenta depois.
        const onDisk = await (await fetch(api.runtime.getURL("manifest.json"), { cache: "no-store" })).json();
        if (onDisk.version === current) return;
        // Trava contra repetição: a mesma versão não recarrega de novo em menos de um minuto.
        const { reloadedFor, reloadedAt = 0 } = await api.storage.local.get(["reloadedFor", "reloadedAt"]);
        if (reloadedFor === onDisk.version && Date.now() - reloadedAt < 60 * 1000) return;
        await api.storage.local.set({ reloadedFor: onDisk.version, reloadedAt: Date.now() });
        api.runtime.reload();
    } catch {
        // Ponte ausente: a extensão continua funcionando com a versão carregada.
    }
}

api.runtime.onStartup.addListener(() => { void followApp(); });
// Com o navegador parado nada acorda a extensão: o alarme garante a atualização mesmo assim.
api.alarms.get("rbdm-versao").then(alarm => alarm ?? api.alarms.create("rbdm-versao", { periodInMinutes: 10 }));
api.alarms.onAlarm.addListener(alarm => { if (alarm.name === "rbdm-versao") void followApp(); });
// O service worker acorda várias vezes: consulta a ponte no máximo a cada 2 minutos (resposta local e rápida).
api.storage.local.get("versionCheckedAt").then(({ versionCheckedAt }) => {
    if (Date.now() - (versionCheckedAt ?? 0) < 2 * 60 * 1000) return;
    void api.storage.local.set({ versionCheckedAt: Date.now() }).then(followApp);
});

api.runtime.onInstalled.addListener(() => {
    void followApp();
    api.contextMenus.create({
        id: "rbdm-download",
        title: "Baixar com RB Download Manager",
        contexts: ["link"],
        targetUrlPatterns: ["http://*/*", "https://*/*"]
    });
});

api.contextMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId !== "rbdm-download") return;
    const reply = await send({ command: "add", url: info.linkUrl });
    await feedback(reply);
});

api.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.tab && ["playerSources", "playerCapture"].includes(message?.command)) {
        playerRequest(message, sender).then(respond, () => respond({ ok: false, message: "Recarregue a página." }));
        return true;
    }
    if (sender.tab && sender.frameId === 0 &&
        ["formats", "video", "youtubeFile"].includes(message?.command)) {
        const page = new URL(sender.url);
        if (!["https://www.youtube.com", "https://m.youtube.com"].includes(page.origin)) return false;
        // YouTube replaces the visible URL without replacing the sender document.
        // Only the isolated top-frame script supplies the live ID. Never forward an arbitrary URL.
        const id = message.id;
        if (typeof id !== "string" || !/^[A-Za-z0-9_-]{11}$/.test(id)) {
            respond({ ok: false, message: "Abra a página de um vídeo do YouTube." });
            return false;
        }
        if (message.command === "youtubeFile") {
            const { url, title, height } = message;
            const file = directLink(url) && typeof url === "string" && url.length <= 8192 && new URL(url);
            if (!file || file.protocol !== "https:" || file.port || !file.hostname.endsWith(".googlevideo.com") ||
                file.pathname !== "/videoplayback" || file.searchParams.has("range") || file.searchParams.has("sq") ||
                typeof title !== "string" || !Number.isInteger(height) || height < 1 || height > 16384) {
                respond({ ok: false, message: "O player não forneceu um arquivo completo." });
                return false;
            }
            const name = title.replace(/[\\/]/g, "-").slice(0, 125).trim() || "Vídeo";
            send({ command: "add", url, fileName: `${name} - ${height}p.mp4` }).then(respond);
            return true;
        }
        send({ command: message.command, url: "https://www.youtube.com/watch?v=" + id,
            fileName: message.title, video: message.video }).then(respond);
        return true;
    }
    if (sender.tab && sender.frameId === 0 && message?.command === "playlist") {
        const page = new URL(sender.url);
        if (!["https://www.youtube.com", "https://m.youtube.com"].includes(page.origin)) return false;
        // Só o ID da playlist atravessa; o endereço é montado aqui.
        const list = message.list;
        if (typeof list !== "string" || !/^[A-Za-z0-9_-]{2,64}$/.test(list)) {
            respond({ ok: false, message: "Abra um vídeo de uma playlist do YouTube." });
            return false;
        }
        send({ command: "playlist", url: "https://www.youtube.com/playlist?list=" + list }).then(respond);
        return true;
    }
    if (sender.tab && sender.frameId === 0 && message?.command === "movie") {
        if (new URL(sender.url).origin !== "https://cinemalivre.com.br") return false;
        const { url, title, height } = message;
        // Só os MP4 do serviço de vídeo usado pelo site atravessam.
        if (!directLink(url) || !/^https:\/\/([\w-]+\.)+sproutvideo\.com\//.test(url) ||
            typeof title !== "string" || !Number.isInteger(height)) {
            respond({ ok: false, message: "Este filme usa um endereço que o RBDM ainda não reconhece." });
            return false;
        }
        const name = title.replace(/[\\/]/g, "-").slice(0, 125).trim();
        send({ command: "add", url, fileName: `${name} - ${height}p.mp4` }).then(respond);
        return true;
    }
    if (sender.url !== api.runtime.getURL("popup.html")) return false;
    if (!["add", "ping"].includes(message?.command)) return false;
    send({ command: message.command, url: message.url, fileName: message.fileName, size: message.size }).then(respond);
    return true;
});

function eligible(item) {
    return item && item.state === "in_progress" && item.danger === "safe" &&
        directLink(item.finalUrl || item.url);
}

async function consider(id) {
    if (forwarding.has(id) || attempted.has(id)) return;
    forwarding.add(id);
    let paused = false;
    let handedOff = false;
    let reply;
    try {
        const { automatic, minimumMiB } = await api.storage.local.get(defaults);
        if (!automatic) return;
        // The first event may arrive before the browser supplies a size or filename.
        for (const delay of [0, 150, 400, 900]) {
            if (delay) await new Promise(resolve => setTimeout(resolve, delay));
            const [item] = await api.downloads.search({ id });
            if (!item || item.paused || item.state !== "in_progress") return;
            if (!eligible(item) || !Number.isSafeInteger(item.totalBytes) || item.totalBytes <= 0) continue;
            if (item.totalBytes < minimumMiB * 1024 * 1024) return;

            attempted.add(id);
            if (attempted.size > 512) attempted.delete(attempted.values().next().value);
            await api.downloads.pause(id);
            paused = true;
            const [held] = await api.downloads.search({ id });
            if (!eligible(held) || !held.paused) return;
            const name = (held.filename || item.filename || "").split(/[\\/]/).pop();
            const temporary = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(name) ||
                /\.(crdownload|part|tmp)$/i.test(name);
            reply = await send({
                command: "add", url: held.finalUrl || held.url, size: item.totalBytes,
                fileName: name && !temporary ? name : undefined
            });
            if (reply.ok) {
                await api.downloads.cancel(id);
                handedOff = true;
            }
            return;
        }
    } catch {
        reply = { ok: false, message: "O navegador não concluiu a transferência para o RBDM. Confira as duas filas." };
    } finally {
        if (paused && !handedOff) {
            try { await api.downloads.resume(id); }
            catch { reply = { ok: false, message: "Confira o download no navegador. A retomada automática falhou." }; }
        }
        forwarding.delete(id);
        if (reply) await feedback(reply);
    }
}

api.downloads.onCreated.addListener(item => { void consider(item.id); });
api.downloads.onChanged.addListener(change => {
    if (change.totalBytes || change.filename || change.danger) void consider(change.id);
});
