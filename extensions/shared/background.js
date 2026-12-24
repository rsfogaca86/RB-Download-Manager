// No Firefox, quality.js vem pelo manifesto.
globalThis.importScripts?.("quality.js");
const api = globalThis.browser ?? chrome;
const host = "com.rbdownloadmanager.bridge";
const forwarding = new Set();
const attempted = new Set();
const defaults = { automatic: true, minimumMiB: 0 };
const mediaSites = ["http://*/*", "https://*/*"];
const gecko = Boolean(api.runtime.getManifest().browser_specific_settings);
// Igual ao pedido feito em popup.js. No Firefox inclui o consentimento de dados de autenticação.
const accountAccess = {
    permissions: ["cookies"], origins: ["https://*.youtube.com/*"],
    ...(gecko && { data_collection: ["authenticationInfo"] })
};

async function feedback(reply) {
    await api.action.setBadgeText({ text: reply.ok ? "OK" : "!" });
    await api.action.setBadgeBackgroundColor({ color: reply.ok ? "#1D4ED0" : "#A82B33" });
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

// Facebook e Instagram pedem cada faixa em intervalos (bytestart e byteend no endereço). Sem eles, o mesmo endereço traz a
// faixa inteira. O campo efg diz a que vídeo ela pertence, a duração e se é a do som.
function metaTrack(url) {
    const address = new URL(url);
    if (!/(^|\.)(fbcdn\.net|cdninstagram\.com)$/i.test(address.hostname)) return;
    const whole = url.replace(/([?&])(?:bytestart|byteend)=\d*(?=&|$)/g, "$1").replace(/&&+/g, "&").replace("?&", "?").replace(/[?&]$/, "");
    const track = { url: whole, cut: whole !== url };
    try {
        const data = JSON.parse(atob(address.searchParams.get("efg").replace(/-/g, "+").replace(/_/g, "/")));
        const tag = String(data.vencode_tag ?? "");
        if (data.xpv_asset_id) Object.assign(track, { asset: String(data.xpv_asset_id), seconds: Number(data.duration_s) || undefined,
            track: /audio/i.test(tag) ? "audio" : /progressive/i.test(tag) ? "whole" : "video" });
    } catch { /* Sem o campo, a faixa aparece sozinha na lista. */ }
    return track;
}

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
    const { cut, ...meta } = metaTrack(url) ?? {};
    return { url, format, size: !cut && Number.isSafeInteger(size) && size > 0 ? size : null, ...meta };
}

// Uma alteração por vez em cada aba: o player pode pedir várias faixas no mesmo instante.
// storage.session sobrevive à suspensão do worker, sem gravar os links no disco.
const pendingMedia = new Map();
// Ligada por padrão. O acesso aos sites vem com a extensão, mas a pessoa pode retirá-lo no navegador, e o Firefox não
// o concede sozinho a quem só atualizou.
async function detecting() {
    const { detection } = await api.storage.local.get({ detection: true });
    return detection && api.permissions.contains({ origins: mediaSites });
}
function queueMedia(tabId, change) {
    const task = (pendingMedia.get(tabId) ?? Promise.resolve()).then(change)
        .catch(() => console.warn("RBDM: não foi possível atualizar os vídeos da aba.")).finally(() => {
            if (pendingMedia.get(tabId) === task) pendingMedia.delete(tabId);
        });
    pendingMedia.set(tabId, task);
    return task;
}
function updateMedia(tabId, video, frameId = 0, samePage = false) {
    const key = "media:" + tabId;
    queueMedia(tabId, async () => {
        if (!video && !frameId) {
            // Facebook e Instagram trocam o endereço sem trocar de página, e o vídeo seguinte já foi carregado antes disso.
            const kept = samePage ? ((await api.storage.session.get(key))[key] ?? []).filter(item => item.asset) : [];
            return kept.length ? api.storage.session.set({ [key]: kept }) : api.storage.session.remove(key);
        }
        if (!await detecting()) return;
        const list = (await api.storage.session.get(key))[key] ?? [];
        if (!video) {
            if (list.some(item => item.frameId === frameId))
                await api.storage.session.set({ [key]: list.filter(item => item.frameId !== frameId) });
            return;
        }
        const known = list.findIndex(item => item.url === video.url && item.frameId === frameId);
        if (known >= 0) {
            // O vídeo que está tocando continua pedindo intervalos: fica entre os mais recentes.
            if (!video.asset || known >= list.length - 8) return;
            list.push(...list.splice(known, 1));
            return api.storage.session.set({ [key]: list });
        }
        const first = !list.some(item => item.frameId === frameId);
        list.push({ ...video, frameId, id: crypto.randomUUID() });
        if (list.length > (video.asset ? 60 : 24)) {
            const direct = list.findIndex(item => item.format !== "hls" && item.format !== "dash");
            list.splice(Math.max(0, direct), 1);
        }
        await api.storage.session.set({ [key]: list });
        if (first) await showPlayer(tabId, frameId);
    });
}

// Só quando a pessoa abre a lista: lê a qualidade dos vídeos ainda sem ela e guarda o que descobriu.
async function readMedia(tabId, frameId, wanted = rbdmQuality.recent) {
    const key = "media:" + tabId;
    await pendingMedia.get(tabId);
    const load = async () => (await api.storage.session.get(key))[key] ?? [];
    const own = list => frameId === undefined ? list : list.filter(item => item.frameId === frameId);
    const list = wanted(own(await load())), found = new Map();
    await Promise.all(list.filter(item => !item.info).map(async item => {
        const info = await rbdmQuality.read(item);
        if (info) found.set(item.id, info);
    }));
    if (found.size) await queueMedia(tabId, async () => {
        // A página pode ter mudado durante a leitura: só completa o que continua na lista.
        const now = await load();
        if (now.some(item => found.has(item.id)))
            await api.storage.session.set({ [key]: now.map(item => found.has(item.id) ? { ...item, info: found.get(item.id) } : item) });
    });
    return list.map(item => found.has(item.id) ? { ...item, info: found.get(item.id) } : item);
}
const onlyParts = "Este site envia o vídeo em pedaços que não tocam sozinhos. Reproduza mais um pouco e abra a lista de novo.";

api.webRequest.onResponseStarted.addListener(details => {
    if (details.tabId < 0) return;
    if (details.type === "main_frame") updateMedia(details.tabId);
    if (details.type === "sub_frame" && details.frameId > 0) updateMedia(details.tabId, null, details.frameId);
    const video = detectVideo(details);
    if (video) updateMedia(details.tabId, video, details.frameId);
}, { urls: mediaSites, types: ["media", "xmlhttprequest", "object", "other", "sub_frame", "main_frame"] },
["responseHeaders"]);
api.tabs.onUpdated.addListener((tabId, change) => {
    if (change.status === "loading" || change.url) updateMedia(tabId, null, 0, true);
});
api.tabs.onRemoved.addListener(tabId => updateMedia(tabId));
api.permissions.onRemoved.addListener(permissions => { if (permissions.origins?.length) void stopDetection(); });
api.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes.detection?.newValue === false) void stopDetection();
});
async function stopDetection() {
    await Promise.all([...pendingMedia.values()]);
    const keys = Object.keys(await api.storage.session.get(null)).filter(key => key.startsWith("media:"));
    await api.storage.session.remove(keys);
    await Promise.allSettled(keys.map(key => api.tabs.sendMessage(Number(key.slice(6)), { command: "stopPlayer" })));
}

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

const wholeUrl = src => { try { return metaTrack(src)?.url ?? src; } catch { return src; } };

// Numa página com vários vídeos do Facebook ou Instagram, fica só o que está no player: pelo endereço ou, com o endereço
// escondido (blob:), pela duração.
function playing(list, src, seconds) {
    const tracks = list.filter(item => item.asset);
    if (!tracks.length) return list;
    const exact = list.find(item => item.url === src);
    if (exact) return exact.asset ? tracks.filter(item => item.asset === exact.asset) : list;
    if (!/^(blob:|$)/.test(src ?? "")) return list;
    const close = tracks.filter(item => item.seconds && seconds > 0 && Math.abs(item.seconds + .5 - seconds) <= 1.2);
    return close.length ? close : rbdmQuality.recent(tracks, 1);
}

// Roda na página: os endereços de vídeo que ela já trouxe, inclusive as qualidades que o player ainda não pediu.
function pageVideos() {
    const found = new Set();
    for (const { textContent: text } of document.scripts) {
        if (!/\.mp4\?/.test(text)) continue;
        const plain = text.replace(/\\+u([0-9a-f]{4})/gi, (_, code) => String.fromCharCode(parseInt(code, 16)))
            .replace(/\\+\//g, "/").replace(/&amp;/g, "&");
        for (const [url] of plain.matchAll(/https?:\/\/[\w.-]+\.(?:fbcdn\.net|cdninstagram\.com)(?::\d+)?\/[^\s"'<>\\]+\.mp4\?[^\s"'<>\\]+/g)) found.add(url);
        if (found.size > 400) break;
    }
    return [...found];
}

async function addPageVideos(tabId, frameId, choose) {
    const key = "media:" + tabId;
    const own = ((await api.storage.session.get(key))[key] ?? []).filter(item => item.frameId === frameId);
    const assets = new Set(choose(own).map(item => item.asset).filter(Boolean));
    if (!assets.size) return;
    let urls = [];
    try { [{ result: urls }] = await api.scripting.executeScript({ target: { tabId, frameIds: [frameId] }, func: pageVideos }); }
    catch { return; }
    const known = new Set(own.map(item => item.url)), extra = [];
    for (const url of urls ?? []) {
        const { cut, ...meta } = url.length <= 8192 && directLink(url) && metaTrack(url) || {};
        if (!assets.has(meta.asset) || known.has(meta.url) || extra.length >= 24) continue;
        known.add(meta.url);
        extra.push({ format: "mp4", size: null, ...meta, page: true, frameId, id: crypto.randomUUID() });
    }
    if (extra.length) await queueMedia(tabId, async () => {
        const now = (await api.storage.session.get(key))[key];
        // Antes dos observados: não empurram para fora o vídeo que está tocando.
        if (now) await api.storage.session.set({ [key]: [...extra, ...now] });
    });
}

// Durações iguais: decide a proporção da imagem e, se ainda houver dúvida, o vídeo pedido por último.
function sameShape(list, width, height) {
    const assets = [...new Set(list.filter(item => item.asset).map(item => item.asset))];
    if (assets.length < 2) return list;
    const fits = asset => list.some(({ asset: own, info }) => own === asset && info?.width && height > 0 &&
        Math.abs(info.width / info.height - width / height) < .04);
    const chosen = assets.findLast(fits) ?? assets.at(-1);
    return list.filter(item => item.asset === chosen);
}

function pageTitle(tab) {
    // "(3) Facebook": o número é o contador de avisos da página.
    return (/^https?:\/\//i.test(tab.title) ? "" : tab.title || "").replace(/^\(\d+\+?\)\s*/, "").replace(/[\\/]/g, "-").slice(0, 125).trim() || "Vídeo";
}

// Um frame só pode selecionar uma resposta já observada nele. O endereço fica no worker.
async function playerRequest(message, sender) {
    const tab = sender.tab;
    if (ownPlayer(tab.url) || ownPlayer(sender.url) || !await detecting())
        return { ok: false, message: "Ative a detecção no painel do RBDM." };
    await pendingMedia.get(tab.id);
    const key = "media:" + tab.id;
    const list = ((await api.storage.session.get(key))[key] || []).filter(item => item.frameId === sender.frameId);
    if (message.command === "playerSources") {
        const { width, height, seconds } = message, source = wholeUrl(message.src);
        const choose = all => playing(all, source, seconds);
        await addPageVideos(tab.id, sender.frameId, choose);
        const read = await readMedia(tab.id, sender.frameId, choose);
        const current = read.find(item => item.url === source && !item.asset);
        // O player já sabe a resolução do vídeo que está tocando, mesmo que o servidor recuse a leitura.
        if (current && !current.info?.width && [width, height].every(n => Number.isInteger(n) && n > 0 && n <= 16384))
            current.info = { ...current.info, width, height };
        const items = rbdmQuality.describe(sameShape(read, width, height)).filter(item => !current || item.id === current.id);
        return { ok: true, items: items.map(({ id, title, detail }) => ({ id, title, detail })),
            message: read.length && !items.length ? onlyParts : undefined };
    }
    const item = list.find(entry => entry.id && entry.id === message.id);
    if (!item) return { ok: false, message: "A página mudou. Abra a lista novamente." };
    const ext = ["hls", "dash"].includes(item.format) ? "mp4" : item.format;
    const title = pageTitle(tab);
    const fileName = title.toLowerCase().endsWith("." + ext) ? title : title + "." + ext;
    const { audio } = rbdmQuality.describe(list).find(entry => entry.id === item.id) ?? {};
    return send({ command: "add", url: item.url, fileName, size: item.size || undefined, audio });
}

// Sessão do YouTube do próprio usuário. Só depois da autorização no painel, só cookies de youtube.com e só para a
// ponte deste computador. Nada é guardado na extensão.
async function youtubeAccount(tab) {
    if (!await api.permissions.contains(accountAccess) || !api.cookies) return { state: "off" };
    const stores = await api.cookies.getAllCookieStores();
    const read = storeId => api.cookies.getAll({
        url: "https://www.youtube.com/", ...(storeId && { storeId }), ...(gecko && { firstPartyDomain: null })
    });
    const signedIn = list => list.some(cookie => cookie.name === "LOGIN_INFO");
    let cookies = await read(stores.find(store => store.tabIds.includes(tab.id))?.id), state = "on";
    if (!signedIn(cookies)) {
        if (!tab.incognito) return { state: "signedOut" };
        // Janela anônima sem login: a conta da janela normal só é usada se a pessoa escolher, até fechar o navegador.
        cookies = await read(gecko ? "firefox-default" : "0").catch(() => []);
        if (!signedIn(cookies)) return { state: "signedOut" };
        if (!(await api.storage.session.get("normalAccount")).normalAccount) return { state: "available" };
        state = "borrowed";
    }
    // Os cookies ST-… são estados curtos de navegação, sem relação com o login.
    return { state, session: cookies.filter(cookie => !cookie.name.startsWith("ST-")).map(
        ({ name, value, domain, path, secure, expirationDate }) => ({ name, value, domain, path, secure, expires: expirationDate })) };
}

// Roda dentro da página, só quando o usuário abre a lista: lê o que o player já recebeu sobre o vídeo atual.
function readPlayer(id) {
    const replies = [...document.querySelectorAll("#movie_player, #shorts-player, .html5-video-player")].map(player => {
        try { return player.getPlayerResponse?.(); } catch { return null; }
    });
    const info = [...replies, window.ytInitialPlayerResponse].find(reply => reply?.videoDetails?.videoId === id);
    if (info?.playabilityStatus?.status !== "OK" || info.videoDetails.isLive) return null;
    const data = info.streamingData ?? {};
    return { title: info.videoDetails.title, files: [...(data.adaptiveFormats ?? []), ...(data.formats ?? [])]
        .filter(f => !f.drmFamilies?.length && !f.drmTrackType)
        .map(f => ({ id: f.itag, width: f.width, height: f.height, fps: f.fps, mime: f.mimeType, bytes: Number(f.contentLength),
            rate: f.bitrate, label: f.qualityLabel, language: f.audioTrack?.id, tags: f.xtags })) };
}

// Roda dentro da página quando a pessoa pede um vídeo. Abre a mesma página num quadro invisível e sem som e copia os
// trechos que o player do YouTube recebe ali, avançando conforme eles chegam. O vídeo que está na tela não é tocado.
// `from` e `to`: a parte do vídeo que cabe a este player, em segundos. Vários dividem um vídeo longo, como as conexões de um
// download comum: o player faz no máximo 20 pedidos a cada 10 segundos, e um só não ocupa uma internet rápida.
async function capturePlayer(token, id, size, language, from, to) {
    const refuse = message => ({ ok: false, message });
    const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
    const say = (type, data = {}, move = []) => window.postMessage({ rbdm: token, type, ...data }, location.origin, move);
    const batch = 6 * 1024 * 1024, waitingLimit = 48 * 1024 * 1024;
    // O quadro divide as preferências do player com a página: volume, qualidade e idioma voltam ao que eram no fim.
    const shared = globalThis.rbdmFrames ??= { count: 0, kept: [] };
    if (shared.count++ === 0) shared.kept = [localStorage, sessionStorage].flatMap(store =>
        ["yt-player-quality", "yt-player-volume", "yt-player-user-settings"].map(key => [store, key, store.getItem(key)]));
    // A resolução vai como a preferência que o menu do player grava: pedida só depois de abrir, às vezes ele a ignora.
    const shown = document.querySelector("#movie_player")?.getPlayerResponse?.();
    const level = shown?.videoDetails?.videoId === id && shown.streamingData?.adaptiveFormats?.find(f => f.quality && Math.min(f.width, f.height) === size)?.quality;
    const quality = { highres: 4320, large: 480, medium: 360, small: 240, tiny: 144 }[level] ?? (Number(/^hd(\d+)$/.exec(level)?.[1]) || size);
    localStorage.setItem("yt-player-quality", JSON.stringify({ data: JSON.stringify({ quality, previousQuality: quality }),
        expiration: Date.now() + 864e5, creation: Date.now() }));
    const frame = document.createElement("iframe");
    frame.allow = "autoplay; encrypted-media";
    frame.tabIndex = -1;
    frame.setAttribute("aria-hidden", "true");
    frame.style.cssText = "position:fixed;left:-20000px;top:0;width:1280px;height:720px;border:0;pointer-events:none";
    frame.src = location.origin + "/watch?v=" + id;
    const hooked = new WeakSet(), feeds = new Set();
    let view, player, info, picture, length, tracks = {}, armed = false, over = false, announced = false, ended = false;
    let sent = 0, stored = 0, moved = Date.now(), fed = moved, healed = 0, tries = 0, missing = false, loads = 0, switches = 0, pulse;
    let limit = to ?? Infinity, resting = false, hopped = 0, reached = -Infinity, told = 0, flushed = 0, closing = 0;

    const u32 = (b, i) => (b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]) >>> 0;
    const u64 = (b, i) => u32(b, i) * 2 ** 32 + u32(b, i + 4);
    const same = (a, b) => a.length === b.length && a.every((x, i) => x === b[i]);
    // MP4 em fragmentos: caixas com tamanho e nome.
    const name = (b, i) => String.fromCharCode(b[i], b[i + 1], b[i + 2], b[i + 3]);
    function* boxes(b, from = 0, to = b.length) {
        for (let i = from; i + 8 <= to;) {
            const long = u32(b, i) === 1, size = long ? i + 16 <= to ? u64(b, i + 8) : 0 : u32(b, i);
            if (size < 8) return;
            yield { type: name(b, i + 4), start: i, body: i + (long ? 16 : 8), end: i + size };
            i += size;
        }
    }
    function find(b, path, from, to) {
        let box = { body: from ?? 0, end: to ?? b.length };
        for (const type of path) {
            box = [...boxes(b, box.body, box.end)].find(x => x.type === type);
            if (!box) return null;
        }
        return box;
    }
    function readMoov(b) {
        const clock = find(b, ["moov", "trak", "mdia", "mdhd"]), shape = find(b, ["moov", "trak", "tkhd"]), extra = find(b, ["moov", "mvex", "trex"]);
        const at = shape ? shape.body + (b[shape.body] ? 88 : 76) : 0;
        return { scale: u32(b, clock.body + (b[clock.body] ? 20 : 12)), usual: extra ? u32(b, extra.body + 12) : 0,
            width: shape ? u32(b, at) >>> 16 : 0, height: shape ? u32(b, at + 4) >>> 16 : 0 };
    }
    function readMoof(b, box, { scale, usual }) {
        const part = find(b, ["traf"], box.body, box.end), clock = find(b, ["tfdt"], part.body, part.end), base = find(b, ["tfhd"], part.body, part.end);
        const flags = u32(b, base.body) & 0xffffff;
        const each = flags & 8 ? u32(b, base.body + 8 + (flags & 1 ? 8 : 0) + (flags & 2 ? 4 : 0)) : usual;
        const start = b[clock.body] ? u64(b, clock.body + 4) : u32(b, clock.body + 4);
        let ticks = 0;
        for (const run of boxes(b, part.body, part.end)) {
            if (run.type !== "trun") continue;
            const has = u32(b, run.body) & 0xffffff, count = u32(b, run.body + 4);
            const step = [0x100, 0x200, 0x400, 0x800].reduce((n, bit) => n + (has & bit ? 4 : 0), 0);
            let i = run.body + 8 + (has & 1 ? 4 : 0) + (has & 4 ? 4 : 0);
            if (!(has & 0x100)) ticks += count * each;
            else for (let n = 0; n < count; n++, i += step) ticks += u32(b, i);
        }
        return { start: start / scale, end: (start + ticks) / scale };
    }
    // WebM: identificador e tamanho de comprimento variável. Tamanho nulo: o elemento ainda não chegou inteiro.
    function element(b, i, to = b.length) {
        if (i >= to) return null;
        const wide = Math.clz32(b[i]) - 23, at = i + wide;
        if (at >= to) return null;
        const more = Math.clz32(b[at]) - 23;
        if (at + more > to) return null;
        let type = 0, size = b[at] & (1 << 8 - more) - 1, open = size === (1 << 8 - more) - 1;
        for (let n = 0; n < wide; n++) type = type * 256 + b[i + n];
        for (let n = 1; n < more; n++) { size = size * 256 + b[at + n]; open &&= b[at + n] === 255; }
        return { type, start: i, body: at + more, end: open ? Infinity : at + more + size };
    }
    function* elements(b, from, to) {
        for (let item, i = from; (item = element(b, i, to)) && item.end <= to; i = item.end) yield item;
    }
    const number = (b, item) => { let n = 0; for (let i = item.body; i < item.end; i++) n = n * 256 + b[i]; return n; };
    function readHead(b) {
        const found = { scale: 1e6, width: 0, height: 0 };
        (function walk(from, to) {
            for (const item of elements(b, from, to)) {
                if (item.type === 0x2AD7B1) found.scale = number(b, item);
                else if (item.type === 0xB0) found.width = number(b, item);
                else if (item.type === 0xBA) found.height = number(b, item);
                else if ([0x1549A966, 0x1654AE6B, 0xAE, 0xE0].includes(item.type)) walk(item.body, item.end);
            }
        })(element(b, element(b, 0).end).body, b.length);
        return found;
    }
    function readCluster(b, cluster, { scale }) {
        let base = 0, first = Infinity, last = 0, before = 0;
        const block = at => {
            const i = at + Math.clz32(b[at]) - 23, time = base + (b[i] << 24 >> 16 | b[i + 1]);
            first = Math.min(first, time);
            if (time > last) { before = last; last = time; }
        };
        for (const item of elements(b, cluster.body, cluster.end)) {
            if (item.type === 0xE7) { base = number(b, item); before = last = base; }
            else if (item.type === 0xA3) block(item.body);
            else if (item.type === 0xA0) for (const inner of elements(b, item.body, item.end)) if (inner.type === 0xA1) block(inner.body);
        }
        const second = scale / 1e9;
        return { start: Math.min(first, base) * second, end: (last + Math.min(last - before, 1 / second)) * second };
    }

    // Guarda cada trecho uma única vez e em ordem. Repetido é ignorado; salto é refeito a partir do ponto que falta.
    function begin(feed, head, facts) {
        feed.facts = facts;
        feed.on = armed;
        if (!armed) return;
        if (feed.kind === "audio" && speech()) {
            feed.on = false;
            player.setAudioTrack(speech());
            return reload();
        }
        if (feed.kind === "video" && facts.height && Math.abs(Math.min(facts.width, facts.height) - size) > 16) {
            feed.on = false;
            return reload();
        }
        const track = tracks[feed.kind];
        if (!track) {
            // O cabeçalho vai só na primeira parte: as outras continuam a mesma faixa.
            tracks[feed.kind] = { mime: feed.mime, head, waiting: from ? [] : [head], held: from ? 0 : head.length, size: 0, last: -1, next: from, edge: false, spare: [] };
        } else if (!same(track.head, head)) {
            // Outro codificador: as partes não combinam com as já guardadas. Recomeça, agora já na escolha certa.
            if (++switches > 3) return stop("O player trocou de formato durante o download. Tente de novo.");
            tracks = {};
            sent = stored = 0;
            say("reset");
            reload();
        }
    }
    function accept(feed, bytes, { start, end }) {
        const track = tracks[feed.kind], before = front();
        if (!feed.on || !track || start <= track.last) return;
        if (track.edge) {
            // Já é da parte seguinte. Fica à mão, para o caso de este player ter de assumi-la.
            const tail = track.spare.at(-1)[1];
            if (start > tail.start && start <= tail.end + .5) track.spare.push([bytes, { start, end }]);
            return;
        }
        // Uma parte do meio começa logo depois do trecho que pertence à anterior: sem ver esse trecho, não há certeza da emenda.
        if (start > track.next + (track.last < 0 && !from ? 1.5 : .5) || from && track.last < 0 && start >= from) { missing = true; return; }
        if (start >= limit) {
            track.edge = true;
            track.spare = [[bytes, { start, end }]];
            return;
        }
        track.last = start;
        track.next = Math.max(track.next, end);
        if (start >= from) {
            track.waiting.push(bytes);
            track.held += bytes.length;
            track.size += bytes.length;
        }
        if (front() > before) {
            moved = Date.now();
            loads = tries = 0;
            missing = false;
        }
        if (!announced && tracks.video?.size && tracks.audio?.size) announce();
        if (track.held >= batch) flush(feed.kind);
    }
    function join(parts, size) {
        if (parts.length === 1) return parts[0];
        const all = new Uint8Array(size);
        let at = 0;
        for (const part of parts) { all.set(part, at); at += part.length; }
        return all;
    }
    // Tudo o que já chegou, também o trecho pela metade: é o que o RBDM mostra. A entrega continua em trechos inteiros.
    function arrived() {
        let total = sent;
        for (const track of Object.values(tracks)) total += track.held;
        // O repetido e o que pertence a outro player não contam.
        for (const feed of feeds) {
            const track = tracks[feed.kind];
            if (feed.on && track && !track.edge && feed.next > track.last && feed.next >= from && feed.next < limit) total += feed.have;
        }
        return total;
    }
    function flush(kind) {
        const track = tracks[kind], all = join(track.waiting, track.held);
        flushed = Date.now();
        track.waiting = [];
        track.held = 0;
        sent += all.length;
        // Em 4K um trecho sozinho passa de 9 MB, e a ponte recusa mensagens grandes.
        for (let at = 0; at < all.length; at += batch) {
            const { buffer } = all.slice(at, at + batch);
            say("part", { track: kind, data: buffer }, [buffer]);
        }
    }
    function announce() {
        announced = true;
        const codec = mime => /codecs="([^".]+)/.exec(mime)?.[1], all = info.streamingData.adaptiveFormats;
        const bytes = f => Number(f?.contentLength) || Math.ceil((f?.bitrate ?? 0) * length / 8) || 1;
        const image = all.filter(f => f.mimeType.startsWith("video/") && Math.min(f.width, f.height) === size && codec(f.mimeType) === codec(tracks.video.mime));
        const sound = all.filter(f => f.mimeType.startsWith("audio/") && codec(f.mimeType) === codec(tracks.audio.mime)).sort((a, b) => b.bitrate - a.bitrate);
        const spoken = sound.find(f => String(f.audioTrack?.id ?? "").split(".")[0] === language) ?? sound[0];
        say("meta", { video: tracks.video.mime, audio: tracks.audio.mime, videoBytes: bytes(image[0] ?? picture), audioBytes: bytes(spoken),
            length, heads: [tracks.video, tracks.audio].map(track => Array.from(track.head).join()).join("|"), voices: voices() });
    }
    function read(feed) {
        const b = join(feed.rest, feed.have);
        let i = 0, whole = 0, next = -1;
        if (/mp4/.test(feed.mime)) {
            for (const box of boxes(b)) {
                if (box.end > b.length) {
                    whole = box.end;
                    if (feed.moof && feed.facts) next = readMoof(b, feed.moof, feed.facts).start;
                    break;
                }
                if (box.type === "ftyp") feed.from = box.start;
                else if (box.type === "moov") { const head = b.slice(feed.from ?? box.start, box.end); begin(feed, head, readMoov(head)); }
                else if (box.type === "moof") { feed.moof = box; continue; }
                else if (box.type === "mdat" && feed.moof && feed.facts) accept(feed, b.slice(feed.moof.start, box.end), readMoof(b, feed.moof, feed.facts));
                if (over) return;
                if (box.type !== "ftyp") { i = box.end; feed.moof = feed.from = null; }
            }
            feed.moof = feed.from = null;
        } else {
            for (let item; (item = element(b, i));) {
                if (item.type === 0x1A45DFA3) {
                    // Cabeçalho: vai até o fim da descrição das faixas.
                    let at = element(b, item.end)?.body, inner;
                    while (at && (inner = element(b, at)) && inner.end <= b.length && inner.type !== 0x1654AE6B) at = inner.end;
                    if (!inner || inner.end > b.length) break;
                    const head = b.slice(i, i = inner.end);
                    begin(feed, head, readHead(head));
                } else if (item.end > b.length) {
                    // O tempo vem nos primeiros bytes. Se nem eles chegaram, lê de novo no próximo pedaço.
                    if (b.length - item.body < 64) break;
                    whole = item.end;
                    if (item.type === 0x1F43B675 && feed.facts) next = readCluster(b, { body: item.body, end: b.length }, feed.facts).start;
                    break;
                }
                else {
                    if (item.type === 0x1F43B675 && feed.facts) accept(feed, b.slice(i, item.end), readCluster(b, item, feed.facts));
                    i = item.end;
                }
                if (over) return;
            }
        }
        feed.have = b.length - i;
        feed.rest = feed.have ? [b.slice(i)] : [];
        feed.need = Math.max(0, whole - i);
        feed.next = next;
    }
    function hook(w) {
        const { MediaSource: Source, SourceBuffer: Buffer, HTMLMediaElement: Media } = w;
        if (!Source || hooked.has(Source)) return;
        hooked.add(Source);
        const { addSourceBuffer, endOfStream } = Source.prototype, { appendBuffer, abort } = Buffer.prototype;
        const sound = Object.getOwnPropertyDescriptor(Media.prototype, "muted"), { play } = Media.prototype;
        const known = new WeakMap();
        // Nunca sai som deste quadro, nem no instante em que a página dele abre.
        Object.defineProperty(Media.prototype, "muted", { ...sound, set() { sound.set.call(this, true); } });
        Media.prototype.play = function () { this.muted = true; return play.call(this); };
        Source.prototype.addSourceBuffer = function (mime) {
            const buffer = addSourceBuffer.call(this, mime), kind = /^(video|audio)\//.exec(mime)?.[1];
            if (kind) {
                const feed = { source: this, buffer, mime, kind, rest: [], have: 0, need: 0, next: -1, on: false };
                known.set(buffer, feed);
                feeds.add(feed);
                buffer.addEventListener("updateend", step);
            }
            return buffer;
        };
        Buffer.prototype.appendBuffer = function (data) {
            appendBuffer.call(this, data);
            const feed = known.get(this);
            // O anúncio tem fonte própria, com outra duração.
            if (over || !feed || Math.abs(feed.source.duration - (length ?? feed.source.duration)) > 2) return;
            fed = Date.now();
            const bytes = ArrayBuffer.isView(data) ? new Uint8Array(data.buffer, data.byteOffset, data.byteLength) : new Uint8Array(data);
            feed.rest.push(bytes.slice());
            feed.have += bytes.length;
            // Um trecho de 4K passa de 9 MB e chega em centenas de pedaços: só junta quando ele está completo.
            if (feed.have < feed.need) return;
            try { read(feed); } catch { stop("O player entregou o vídeo num formato que o RBDM ainda não conhece."); }
        };
        Buffer.prototype.abort = function () {
            const feed = known.get(this);
            if (feed) Object.assign(feed, { rest: [], have: 0, need: 0, next: -1 });
            return abort.call(this);
        };
        Source.prototype.endOfStream = function (...reason) {
            const result = endOfStream.apply(this, reason);
            if (!reason.length && [...feeds].some(feed => feed.source === this && feed.on)) { ended = true; setTimeout(step, 0); }
            return result;
        };
    }
    const front = () => Math.min(tracks.video?.next ?? from, tracks.audio?.next ?? from);
    function load(at = from) {
        ended = false;
        hopped = closing = 0;
        reached = -Infinity;
        moved = fed = Date.now();
        player.mute();
        player.setPlaybackQualityRange?.(picture.quality, picture.quality);
        player.loadVideoById({ videoId: id, startSeconds: Math.max(0, Math.floor(at - 1)), suggestedQuality: picture.quality });
        // Pedida só antes, a qualidade às vezes se perde ao carregar, e o player começa em 360p.
        player.setPlaybackQualityRange?.(picture.quality, picture.quality);
    }
    const seek = time => player.seekTo(Math.max(0, time), true);
    // Pede o vídeo de novo a partir do ponto que falta: o que já foi guardado continua valendo.
    function reload() {
        if (++loads > 8) return stop("O player não entregou " + size + "p até o fim. Tente de novo ou escolha outra resolução.");
        // A primeira vez na hora. As seguintes dão tempo de o player assentar: sem pausa, as oito acabavam em um segundo.
        setTimeout(() => { if (!over) load(front()); }, loads < 2 ? 0 : 250 * loads);
    }
    const code = track => String(track?.getLanguageInfo?.().getId?.() ?? track?.id ?? "").split(".")[0];
    // Depois de um anúncio o player real volta ao idioma padrão. Devolve a faixa pedida quando ele diz estar em outra.
    const asked = () => language === "und" ? null : player.getAvailableAudioTracks?.().find(track => code(track) === language);
    function speech() {
        const now = code(player.getAudioTrack?.());
        return now && now !== "und" && now !== language ? asked() : null;
    }
    // Prova final: cada faixa tem um tamanho exato, sem o cabeçalho e o índice. Vale o que chegou, não o que o player diz.
    const voices = () => info.streamingData.adaptiveFormats.filter(f => f.mimeType.startsWith("audio/") && f.contentLength && f.indexRange)
        .map(f => ({ language: String(f.audioTrack?.id ?? "und").split(".")[0], bytes: Number(f.contentLength) - Number(f.indexRange.end) - 1 }));
    function wrongSpeech() {
        const heard = voices().filter(voice => voice.bytes === tracks.audio.size);
        return language !== "und" && heard.length > 0 && !heard.some(voice => voice.language === language);
    }
    // Esta parte chegou inteira. O player descansa até a página dizer se há mais a fazer.
    function rest() {
        for (const kind of ["video", "audio"]) if (tracks[kind].held) flush(kind);
        resting = true;
        player.pauseVideo?.();
        say("edge", { audio: tracks.audio.size });
    }
    function relearn() {
        if (++switches > 3) return stop("O player não trocou o idioma do áudio. Tente de novo.");
        tracks = {};
        sent = stored = 0;
        say("reset");
        const track = asked();
        if (track) player.setAudioTrack(track);
        reload();
    }
    function step() {
        if (over || !armed || resting) return;
        const ad = player.classList.contains("ad-showing"), media = player.querySelector("video"), now = Date.now(), done = front();
        // O navegador só deixa um player começar numa aba visível. Depois de começar, ele continua com a aba atrás.
        const waiting = document.hidden && !media?.readyState;
        if (now - told > 200) {
            told = now;
            say("progress", { at: Math.max(0, done - from), got: arrived(), ad, waiting });
        }
        // Entrega aos poucos: o RBDM recebe um fluxo contínuo, e não um bloco grande de vez em quando.
        if (now - flushed > 600 && sent - stored < batch) for (const kind of ["video", "audio"]) if (tracks[kind]?.held) flush(kind);
        if (media?.mediaKeys) return stop("Este vídeo é protegido e não pode ser baixado.");
        if (player.getPlayerState?.() === 2) player.playVideo();
        // Durante um anúncio não há o que avançar: ele toca até o fim, sem som, e o vídeo segue.
        if (ad || waiting || !media) { moved = fed = now; return; }
        if (tracks.audio && speech()) return relearn();
        const total = media.duration || length;
        const complete = kind => {
            const track = tracks[kind], buffered = [...feeds].find(feed => feed.kind === kind && feed.on)?.buffer;
            let end = total;
            try { if (ended && buffered.buffered.length) end = buffered.buffered.end(buffered.buffered.length - 1); } catch { /* Fonte já encerrada. */ }
            return track && track.next >= Math.max(end, total - 1.5) - .3;
        };
        if (tracks.video?.edge && tracks.audio?.edge) return rest();
        if (limit === Infinity && complete("video") && complete("audio")) {
            // O último trecho pode ter só alguns milésimos: pede o final e espera o player encerrar, ou 1,5 s sem chegar mais nada.
            if (!ended && !closing) {
                closing = now;
                return seek(Math.max(media.currentTime, total - 1));
            }
            if (!ended && now - Math.max(fed, closing) < 1500) return;
            return !from && wrongSpeech() ? relearn() : rest();
        }
        if (sent - stored > waitingLimit) { moved = fed = now; return; }
        let end = media.currentTime;
        for (let i = 0; i < media.buffered.length; i++)
            if (media.buffered.start(i) <= end + .3 && media.buffered.end(i) > end) end = media.buffered.end(i);
        // Um trecho se perdeu, ou o player parou de receber: volta ao ponto que falta. Se não bastar, carrega de novo dali.
        // Internet lenta não conta: enquanto chegam bytes, o trecho grande tem tempo de completar.
        const late = missing ? now - moved > 1200 : ended ? now - moved > 3000 : now - fed > 8000 || now - moved > 60000;
        if (late && now - healed > (missing ? 1200 : 5000)) {
            healed = now;
            missing = false;
            if (++tries > 2 || ended) { tries = 0; reload(); } else seek(done - .3);
        } else if (!media.seeking && end < total - 1 && done > media.currentTime + 2.5 && now - hopped > 700 && now - fed > 60 &&
            (done - reached > 5 || now - fed > 1500) && ![...feeds].some(feed => feed.on && feed.have)) {
            // Salta para onde termina o que chegou. Mais que isso gastaria a cota de pedidos do player, e ele pararia até a próxima.
            hopped = now;
            reached = done;
            seek(done + .1);
        }
    }
    function release() {
        clearInterval(pulse);
        window.removeEventListener("message", listen);
        frame.remove();
        if (--shared.count === 0) for (const [store, key, value] of shared.kept) value === null ? store.removeItem(key) : store.setItem(key, value);
    }
    function stop(problem) {
        if (over) return;
        over = true;
        if (problem) say("failed", { message: problem });
        release();
    }
    function listen(event) {
        if (event.source !== window || event.data?.rbdm !== token) return;
        if (event.data.type === "cancel") stop();
        else if (event.data.type === "stored") { stored += event.data.bytes; step(); }
        else if (event.data.type === "tick") step();
        else if (event.data.type === "again") { limit = Infinity; resting = false; relearn(); }
        else if (event.data.type === "range") {
            // Ficou também com a parte seguinte: continua de onde estava.
            limit = event.data.to ?? Infinity;
            for (const [kind, track] of Object.entries(tracks)) {
                const spare = track.spare;
                track.edge = false;
                track.spare = [];
                for (const [bytes, time] of spare) accept({ on: true, kind }, bytes, time);
            }
            if (!resting) return;
            resting = missing = false;
            moved = fed = Date.now();
            player.playVideo();
        }
    }
    window.addEventListener("message", listen);
    document.body.append(frame);
    const failed = message => { if (!over) { over = true; release(); } return refuse(message); };
    for (const until = Date.now() + 25000; !over; await sleep(20)) {
        try {
            view = frame.contentWindow;
            hook(view);
            player = view.document.querySelector("#movie_player");
            info = player?.getPlayerResponse?.();
            if (info?.videoDetails?.videoId === id && player.loadVideoById) break;
        } catch { /* Ainda navegando, ou fora do YouTube. */ }
        if (Date.now() > until) return failed("O player do YouTube não abriu. Recarregue a página e tente de novo.");
    }
    if (over) return refuse("Download cancelado.");
    if (info.playabilityStatus?.status !== "OK")
        return failed("O YouTube não liberou este vídeo" + (info.playabilityStatus?.reason ? ": " + info.playabilityStatus.reason : "."));
    if (info.videoDetails.isLive) return failed("Aguarde o fim da transmissão ao vivo.");
    picture = (info.streamingData?.adaptiveFormats ?? []).find(f => f.mimeType?.startsWith("video/") && f.quality &&
        !f.drmFamilies?.length && !f.drmTrackType && Math.min(f.width, f.height) === size);
    if (!picture) return failed("O player não oferece esta resolução.");
    length = Number(info.videoDetails.lengthSeconds);
    load();
    // O idioma só pode ser pedido depois que o vídeo carrega. Só então a cópia começa, para não misturar dois idiomas.
    if (language !== "und") for (let tries = 0, until = Date.now() + 15000; !over && Date.now() < until; await sleep(150)) {
        const offered = player.getAvailableAudioTracks?.() ?? [], wanted = offered.find(track => code(track) === language);
        if (offered.length && !wanted) return failed("O player não oferece este idioma.");
        if (!wanted) continue;
        if (code(player.getAudioTrack?.()) === language) break;
        if (tries++ > 4) return failed("O player não trocou o idioma do áudio. Tente de novo.");
        player.setAudioTrack(wanted);
        await sleep(400);
    }
    if (over) return refuse("Download cancelado.");
    // O que já estava no player antes daqui pode ser de outra qualidade ou idioma: só vale depois de um cabeçalho novo.
    for (const feed of feeds) feed.on = false;
    armed = true;
    load();
    pulse = setInterval(step, 100);
    return { ok: true, width: picture.width, height: picture.height, fps: picture.fps ?? 0 };
}

// Mesmas regras de ReadFormats em YouTube.cs. Serve só para mostrar: o que é baixado vem sempre da consulta do RBDM.
function pageList({ title, files }) {
    const size = f => Number.isSafeInteger(f.bytes) && f.bytes > 0 ? f.bytes : null;
    const mime = f => String(f.mime ?? "");
    const tag = (f, text) => { try { return atob(String(f.tags ?? "").replace(/-/g, "+").replace(/_/g, "/")).includes(text); } catch { return false; } };
    const rank = code => ({ "pt-br": 0, pt: 1 })[code.toLowerCase()] ?? (/^pt-/i.test(code) ? 2 : 3);
    const tracks = [];
    for (const f of files.filter(f => mime(f).startsWith("audio/")).sort((a, b) =>
        (tag(a, "drc") || tag(a, "vb")) - (tag(b, "drc") || tag(b, "vb")) || (b.rate ?? 0) - (a.rate ?? 0))) {
        const code = String(f.language ?? "").split(".")[0], ext = mime(f).startsWith("audio/mp4") ? "m4a" : "webm";
        const language = /^[a-zA-Z0-9-]{1,35}$/.test(code) ? code : "und";
        if (tracks.some(t => t.language === language && t.ext === ext)) continue;
        tracks.push({ language, original: tag(f, "original"), id: String(f.id), ext, bytes: size(f) });
    }
    tracks.sort((a, b) => rank(a.language) - rank(b.language) || b.original - a.original);
    const whole = f => /codecs="[^"]*,/.test(mime(f)), formats = [];
    // Formatos Premium ficam para a consulta com a conta, a única que consegue baixá-los.
    for (const f of files.filter(f => mime(f).startsWith("video/") && f.height > 0 && f.width > 0 && !/premium/i.test(f.label ?? "") &&
        (whole(f) || tracks.length)).sort((a, b) => b.height - a.height || tracks.length && whole(a) - whole(b) ||
            (b.fps ?? 0) - (a.fps ?? 0) || /avc1/.test(mime(b)) - /avc1/.test(mime(a)) || (b.rate ?? 0) - (a.rate ?? 0))) {
        // O player escolhe o codificador: vale o tamanho do maior, para o anunciado nunca ser menor que o arquivo.
        const listed = formats.find(x => x.height === f.height);
        if (listed) {
            if (size(f) > (listed.videoBytes ?? 0)) listed.bytes = listed.videoBytes = size(f);
            continue;
        }
        const ext = mime(f).startsWith("video/mp4") ? "mp4" : "webm";
        formats.push({ height: f.height, width: f.width, fps: f.fps ?? 0, format: whole(f) ? String(f.id) : f.id + "+0", ext,
            bytes: size(f), language: "und", videoBytes: size(f), videoExt: ext, premium: false });
    }
    return { ok: formats.length > 0, title, formats, tracks };
}

async function pageFormats(tab, id) {
    let list = { ok: false }, state = "off";
    try {
        const [{ result }] = await api.scripting.executeScript({ target: { tabId: tab.id }, world: "MAIN", func: readPlayer, args: [id] });
        if (result) list = pageList(result);
    } catch { /* Página sem acesso: a lista vem só da consulta do RBDM. */ }
    try { state = (await youtubeAccount(tab)).state; } catch { /* Segue sem conta. */ }
    return { ...list, accountState: state };
}

async function youtubeSend(command, tab, useAccount = true) {
    let account = { state: "off" };
    try { account = await youtubeAccount(tab); } catch { /* Sem acesso aos cookies: segue sem conta. */ }
    const reply = await send({ ...command, session: useAccount ? account.session : undefined });
    return { ...reply, accountState: account.state };
}

// Torrents: o link magnet segue como texto. O arquivo .torrent é lido aqui, com a sessão da pessoa naquele site, porque
// rastreadores privados só o entregam a quem está conectado. Se vier outra coisa (página de login), devolve nulo.
const isMagnet = value => typeof value === "string" && value.length <= 16384 && /^magnet:\?/i.test(value);
function isTorrent({ mime, filename, finalUrl, url }) {
    return mime === "application/x-bittorrent" || [filename, finalUrl, url].some(value => {
        try { return /\.torrent$/i.test(value && /^https?:/i.test(value) ? new URL(value).pathname : value ?? ""); } catch { return false; }
    });
}
async function readTorrent(url, incognito) {
    try {
        // Numa janela anônima a sessão da pessoa não chega aqui, e a da janela normal não deve ser usada.
        const response = await fetch(url, { credentials: incognito ? "omit" : "include", signal: AbortSignal.timeout(20000) });
        if (!response.ok || Number(response.headers.get("content-length")) > 16777216) return null;
        const data = new Uint8Array(await response.arrayBuffer());
        if (data[0] !== 100 || data.length > 16777216) return null;
        let text = "";
        for (let at = 0; at < data.length; at += 32768) text += String.fromCharCode(...data.subarray(at, at + 32768));
        return { command: "torrent", torrent: btoa(text) };
    } catch { return null; }
}

async function send(command, incognito) {
    if (command.command === "add" && isMagnet(command.url)) command = { command: "torrent", url: command.url };
    else if (command.command === "add" && !command.automatic && directLink(command.url) && isTorrent(command))
        command = await readTorrent(command.url, incognito) ?? command;
    if (command.command === "add" && !directLink(command.url)) {
        return { ok: false, message: "Informe um link direto HTTP, HTTPS ou magnet." };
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

// Os trechos de um vídeo vão todos por uma conexão só. Abrir a ponte a cada um custava 0,2 s e segurava a velocidade.
const lines = new Map();
// Downloads do YouTube em andamento e o último sinal de cada um.
const capturing = new Map();
function deliver(command) {
    const id = command.capture;
    let line = lines.get(id);
    return new Promise((resolve, reject) => {
        if (!line) {
            const port = api.runtime.connectNative(host), asked = [];
            line = { port, asked };
            lines.set(id, line);
            port.onMessage.addListener(reply => asked.shift()?.resolve(reply));
            port.onDisconnect.addListener(() => {
                void api.runtime.lastError;
                if (lines.get(id)?.port === port) lines.delete(id);
                for (const item of asked.splice(0)) item.reject();
            });
        }
        clearTimeout(line.idle);
        line.idle = setTimeout(() => hangUp(id), 60000);
        line.asked.push({ resolve, reject });
        line.port.postMessage(command);
    }).catch(() => send(command)).then(reply => {
        // Sem conexão, vai como mensagem avulsa. Um trecho que já estava gravado é recusado pela posição, nunca repetido.
        if (command.command === "captureDone" || command.command === "captureDrop") hangUp(id);
        return reply;
    });
}
function hangUp(id) {
    const line = lines.get(id);
    if (!line) return;
    lines.delete(id);
    clearTimeout(line.idle);
    line.port.disconnect();
    for (const item of line.asked.splice(0)) item.reject();
}

function clientName() {
    if (!navigator.userAgentData) return "firefox";
    const brands = navigator.userAgentData.brands.map(b => b.brand).join();
    return /Edge/.test(brands) ? "edge" : /Brave/.test(brands) ? "brave" : /Opera/.test(brands) ? "opera" : "chrome";
}

// O RBDM atualiza a pasta da extensão ao abrir (o manifesto por último). A cada minuto a extensão compara o disco com
// a versão em uso e se recarrega sozinha: ninguém precisa abrir Navegadores nem clicar em Atualizar.
// `tab`: a aba em que a pessoa acabou de abrir o menu, que reabre sozinho na versão nova. Devolve se vai recarregar.
async function followFolder(tab) {
    // Recarregar no meio perderia o download. O alarme tenta de novo no minuto seguinte.
    if ([...capturing.values()].some(at => Date.now() - at < 60000)) return false;
    const current = api.runtime.getManifest().version;
    const self = await api.management?.getSelf?.().catch(() => null);
    if (self && self.installType !== "development") return false;
    const onDisk = await (await fetch(api.runtime.getURL("manifest.json"), { cache: "no-store" })).json();
    if (onDisk.version === current) return false;
    // Trava contra repetição, caso o navegador insista na cópia antiga.
    const { reloadedFor, reloadedAt = 0 } = await api.storage.local.get(["reloadedFor", "reloadedAt"]);
    if (reloadedFor === onDisk.version && Date.now() - reloadedAt < 10 * 60 * 1000) return false;
    await api.storage.local.set({ reloadedFor: onDisk.version, reloadedAt: Date.now(), reopen: tab ?? null });
    api.runtime.reload();
    return true;
}

// Depois de instalar ou atualizar, põe a versão nova nas abas do YouTube já abertas. O Firefox faz isso sozinho.
const youtubePages = ["https://www.youtube.com/*", "https://m.youtube.com/*"];
async function refreshTabs() {
    if (gecko) return;
    const { reopen, reloadedAt = 0 } = await api.storage.local.get(["reopen", "reloadedAt"]);
    await api.storage.local.remove("reopen");
    for (const tab of await api.tabs.query({ url: youtubePages })) {
        const target = { tabId: tab.id };
        try {
            // Até a 0.5.21 o script antigo não saía sozinho: a seta dele fica escondida.
            await api.scripting.insertCSS({ target, css: "#rbdm-video:not([data-rbdm]){display:none!important}" });
            await api.scripting.executeScript({ target, files: ["player-ui.js", "youtube.js"] });
            if (tab.id === reopen && Date.now() - reloadedAt < 15000) await api.tabs.sendMessage(tab.id, { command: "openMenu" });
        } catch { /* Aba suspensa ou ainda carregando: recebe a versão nova ao abrir. */ }
    }
}

// Sem a liberação da pessoa o Chromium nem carrega a extensão nas janelas anônimas, e lá não há como avisar.
// Então o aviso vem aqui, uma vez por perfil. O Firefox já pergunta na instalação.
async function offerPrivate() {
    if (gecko || await api.extension.isAllowedIncognitoAccess()) return;
    const { privateOffered } = await api.storage.local.get("privateOffered");
    if (privateOffered) return;
    await api.tabs.create({ url: api.runtime.getURL("liberar.html") });
    await api.storage.local.set({ privateOffered: true });
}

// O Firefox não concede a quem só atualizou o acesso aos sites que a versão nova passou a pedir, e só aceita o pedido
// com um clique. Abre o painel uma vez. No Chromium e nas instalações novas o acesso já vem concedido e nada se abre.
async function offerDetection() {
    if (await api.permissions.contains({ origins: mediaSites })) return;
    const { detection, detectionOffered } = await api.storage.local.get({ detection: true, detectionOffered: false });
    if (!detection || detectionOffered) return;
    await api.tabs.create({ url: api.runtime.getURL("popup.html") });
    await api.storage.local.set({ detectionOffered: true });
}

// Apresenta a extensão ao RBDM (navegador e versão em uso) e recebe de volta a versão do aplicativo.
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
        await followFolder();
    } catch {
        // Ponte ausente: a extensão continua funcionando com a versão carregada.
    }
}

api.runtime.onStartup.addListener(() => { void followApp(); });
// Com o navegador parado nada acorda a extensão: o alarme garante a atualização mesmo assim.
api.alarms.get("rbdm-versao").then(alarm => alarm?.periodInMinutes === 1 ? alarm :
    api.alarms.create("rbdm-versao", { periodInMinutes: 1 }));
api.alarms.onAlarm.addListener(alarm => {
    if (alarm.name !== "rbdm-versao") return;
    void followFolder().catch(() => {});
    void greetApp();
});
// A ponte é um processo à parte: consulta no máximo a cada 10 minutos.
async function greetApp() {
    const { versionCheckedAt } = await api.storage.local.get("versionCheckedAt");
    if (Date.now() - (versionCheckedAt ?? 0) < 10 * 60 * 1000) return;
    await api.storage.local.set({ versionCheckedAt: Date.now() });
    await followApp();
}
void greetApp();

api.runtime.onInstalled.addListener(() => {
    void followApp();
    void refreshTabs();
    void offerPrivate().catch(() => {});
    void offerDetection().catch(() => {});
    api.contextMenus.create({
        id: "rbdm-download",
        title: "Baixar com RB Download Manager",
        contexts: ["link"],
        targetUrlPatterns: ["http://*/*", "https://*/*"]
    });
});

api.contextMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId !== "rbdm-download") return;
    const reply = await send({ command: "add", url: info.linkUrl }, tab?.incognito);
    await feedback(reply);
});

api.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.tab && ["playerSources", "playerCapture"].includes(message?.command)) {
        playerRequest(message, sender).then(respond, () => respond({ ok: false, message: "Recarregue a página." }));
        return true;
    }
    if (sender.tab && message?.command === "fullscreen") {
        // Pergunta a todos os quadros da aba e conta aos players. Nada sai do navegador.
        api.scripting.executeScript({ target: { tabId: sender.tab.id, allFrames: true }, func: () => Boolean(document.fullscreenElement) })
            .then(frames => api.tabs.sendMessage(sender.tab.id, { command: "fullscreenNow", on: frames.some(frame => frame.result) })).catch(() => {});
        return false;
    }
    if (sender.tab && message?.command === "magnet") {
        if (!isMagnet(message.url)) return false;
        send({ command: "torrent", url: message.url }).then(async reply => {
            await feedback(reply);
            respond(reply);
        });
        return true;
    }
    if (sender.tab && sender.frameId === 0 && message?.command === "youtubeAccount") {
        // O navegador só aceita o pedido de permissão numa página da própria extensão.
        // De uma aba anônima, o Chromium abre a página da extensão na janela normal, e aí a aba de origem vai no endereço.
        const url = api.runtime.getURL("popup.html");
        api.tabs.create(sender.tab.incognito && !gecko ? { url: url + "?aba=" + sender.tab.id } : { url, openerTabId: sender.tab.id })
            .then(() => respond({ ok: true }), () => respond({ ok: false }));
        return true;
    }
    if (sender.tab?.incognito && sender.frameId === 0 && message?.command === "normalAccount") {
        if (!["https://www.youtube.com", "https://m.youtube.com"].includes(new URL(sender.url).origin)) return false;
        api.storage.session.set({ normalAccount: message.use === true }).then(() => respond({ ok: true }), () => respond({ ok: false }));
        return true;
    }
    if (sender.tab && sender.frameId === 0 &&
        ["pageFormats", "formats", "video", "youtubeFile", "captureStart", "capturePart", "captureReset", "captureWait", "captureTick", "captureDone", "captureDrop", "captured"].includes(message?.command)) {
        const page = new URL(sender.url);
        if (!["https://www.youtube.com", "https://m.youtube.com"].includes(page.origin)) return false;
        // YouTube replaces the visible URL without replacing the sender document.
        // Only the isolated top-frame script supplies the live ID. Never forward an arbitrary URL.
        const id = message.id;
        if (typeof id !== "string" || !/^[A-Za-z0-9_-]{11}$/.test(id)) {
            respond({ ok: false, message: "Abra a página de um vídeo do YouTube." });
            return false;
        }
        if (message.command === "pageFormats") {
            // Logo depois de o RBDM se atualizar, a extensão ainda é a antiga por até um minuto. Troca antes de baixar.
            followFolder(sender.tab.id).catch(() => false).then(leaving => { if (!leaving) pageFormats(sender.tab, id).then(respond); });
            return true;
        }
        if (/^[0-9a-f]{32}$/.test(message.capture)) {
            if (["captureDone", "captureDrop"].includes(message.command) || message.over) capturing.delete(message.capture);
            else capturing.set(message.capture, Date.now());
        }
        if (message.command === "captureStart") {
            const { token, size, language, from, to } = message;
            if (!/^[0-9a-f]{32}$/.test(token) || !Number.isInteger(size) || !/^[a-zA-Z0-9-]{1,35}$/.test(language) ||
                !(from >= 0) || to !== null && !(to > from)) return false;
            api.scripting.executeScript({ target: { tabId: sender.tab.id }, world: "MAIN", func: capturePlayer, args: [token, id, size, language, from, to] })
                .then(([{ result }]) => respond(result), () => respond({ ok: false, message: "A extensão não alcançou o player. Recarregue a página." }));
            return true;
        }
        if (message.command === "captureTick") {
            setTimeout(() => respond({ ok: true }), 200);
            return true;
        }
        if (message.command.startsWith("capture") && message.command !== "captured") {
            const { command, capture, track, offset, size, data } = message;
            if (!/^[0-9a-f]{32}$/.test(capture)) return false;
            deliver({ command, capture, track, offset, size, data }).then(respond);
            return true;
        }
        if (message.command === "captured") {
            // O item aparece no RBDM já no começo e acompanha a chegada das partes. Vai sem conta: o RBDM não pede nada ao YouTube.
            send({ command: "video", url: "https://www.youtube.com/watch?v=" + id, fileName: message.title, video: message.video }).then(respond);
            return true;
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
        // O formato escolhido precisa da mesma consulta, com ou sem conta, que o listou.
        youtubeSend({ command: message.command, url: "https://www.youtube.com/watch?v=" + id,
            fileName: message.title, video: message.video }, sender.tab,
            message.command === "formats" || message.account === true).then(respond);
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
        youtubeSend({ command: "playlist", url: "https://www.youtube.com/playlist?list=" + list }, sender.tab).then(respond);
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
    if (sender.url?.split("?")[0] !== api.runtime.getURL("popup.html")) return false;
    if (message?.command === "qualities" && Number.isInteger(message.tabId)) {
        readMedia(message.tabId).then(list => respond({ items: rbdmQuality.describe(list), message: list.length ? onlyParts : "" }),
            () => respond(null));
        return true;
    }
    if (!["add", "ping"].includes(message?.command)) return false;
    send({ command: message.command, url: message.url, fileName: message.fileName, size: message.size,
        audio: directLink(message.audio) ? message.audio : undefined }, message.incognito === true).then(respond);
    return true;
});

function eligible(item) {
    return item && item.state === "in_progress" && item.danger === "safe" &&
        directLink(item.finalUrl || item.url);
}

// Tamanho conhecido respeita o mínimo; desconhecido só passa sem mínimo escolhido.
function largeEnough(size, minimumMiB) {
    return size ? size >= minimumMiB * 1024 * 1024 : !(minimumMiB > 0);
}

function knownSize(item) {
    return Number.isSafeInteger(item.totalBytes) && item.totalBytes > 0 ? item.totalBytes : undefined;
}

async function handOff(item, size, fileName) {
    if (isTorrent(item)) {
        const torrent = await readTorrent(item.finalUrl || item.url, item.incognito);
        if (torrent) return send({ ...torrent, automatic: true, client: clientName() });
    }
    return send({ command: "add", url: item.finalUrl || item.url, size, fileName, automatic: true, client: clientName() });
}

// Chrome, Edge, Brave e Opera esperam esta decisão antes de mostrar "Salvar como". Se o RBDM aceita, o download
// é cancelado aqui e a janela nem aparece. Se não aceita, suggest() devolve tudo ao navegador.
async function takeOver(item) {
    let reply;
    try {
        const { automatic, minimumMiB } = await api.storage.local.get(defaults);
        const size = knownSize(item);
        if (!automatic || !eligible(item) || !isTorrent(item) && !largeEnough(size, minimumMiB)) return false;
        reply = await handOff(item, size, item.filename?.split(/[\\/]/).pop() || undefined);
        if (!reply.ok) return false;
        await api.downloads.cancel(item.id);
        return true;
    } catch {
        reply = { ok: false, message: "O navegador não concluiu a transferência para o RBDM. Confira as duas filas." };
        return false;
    } finally {
        if (reply && !reply.bypass) await feedback(reply);
    }
}

// Firefox não avisa antes de começar: o download segue até o RBDM aceitar. Pausar antes perderia o arquivo quando
// o servidor não permite retomar.
async function consider(id) {
    if (forwarding.has(id) || attempted.has(id)) return;
    forwarding.add(id);
    let reply;
    try {
        const { automatic, minimumMiB } = await api.storage.local.get(defaults);
        if (!automatic) return;
        // The first event may arrive before the browser supplies a size or filename.
        for (const delay of [0, 150, 400, 900]) {
            if (delay) await new Promise(resolve => setTimeout(resolve, delay));
            const [item] = await api.downloads.search({ id });
            // Um .torrent é tão pequeno que costuma terminar antes deste ponto.
            const torrent = item && isTorrent(item) && Date.now() - Date.parse(item.startTime) < 60000;
            if (!item || item.paused || item.state !== "in_progress" && !(torrent && item.state === "complete")) return;
            const size = knownSize(item);
            if (!eligible({ ...item, state: "in_progress" }) || !size && delay !== 900) continue;
            if (!torrent && !largeEnough(size, minimumMiB)) return;

            attempted.add(id);
            if (attempted.size > 512) attempted.delete(attempted.values().next().value);
            const name = (item.filename || "").split(/[\\/]/).pop();
            const temporary = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i.test(name) ||
                /\.(crdownload|part|tmp)$/i.test(name);
            reply = await handOff(item, size, name && !temporary ? name : undefined);
            if (!reply.ok) return;
            const [now] = await api.downloads.search({ id });
            // Arquivo pequeno pode terminar antes da resposta: sai a cópia que o navegador acabou de gravar.
            if (now?.state === "complete") await api.downloads.removeFile(id);
            else if (now?.state === "in_progress") await api.downloads.cancel(id);
            return;
        }
    } catch {
        reply = { ok: false, message: "O navegador não concluiu a transferência para o RBDM. Confira as duas filas." };
    } finally {
        forwarding.delete(id);
        if (reply && !reply.bypass) await feedback(reply);
    }
}

if (api.downloads.onDeterminingFilename) {
    api.downloads.onDeterminingFilename.addListener((item, suggest) => {
        void takeOver(item).then(taken => { if (!taken) suggest(); });
        return true;
    });
} else {
    api.downloads.onCreated.addListener(item => { void consider(item.id); });
    api.downloads.onChanged.addListener(change => {
        if (change.totalBytes || change.filename || change.danger) void consider(change.id);
    });
}
