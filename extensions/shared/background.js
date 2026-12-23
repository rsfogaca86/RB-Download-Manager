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

// Roda dentro da página quando a pessoa pede para salvar pelo player. Toca o vídeo do início, na resolução e no idioma
// escolhidos, sem som e em 2x, e copia os trechos que o próprio player recebe. Não faz nenhum pedido ao YouTube.
function capturePlayer(token, id, size, language) {
    const player = document.querySelector("#movie_player"), info = player?.getPlayerResponse?.();
    const refuse = message => ({ ok: false, message });
    if (info?.videoDetails?.videoId !== id || info.playabilityStatus?.status !== "OK" || !player.loadVideoById)
        return refuse("O vídeo não está tocando nesta página. Recarregue e tente de novo.");
    if (info.videoDetails.isLive) return refuse("Aguarde o fim da transmissão ao vivo.");
    const picture = (info.streamingData?.adaptiveFormats ?? []).find(f => f.mimeType?.startsWith("video/") && f.quality &&
        !f.drmFamilies?.length && !f.drmTrackType && Math.min(f.width, f.height) === size);
    if (!picture) return refuse("O player não oferece esta resolução.");
    const length = Number(info.videoDetails.lengthSeconds), batch = 3 * 1024 * 1024;
    const say = (type, data = {}, move = []) => window.postMessage({ rbdm: token, type, ...data }, location.origin, move);
    const before = { time: player.getCurrentTime(), rate: player.getPlaybackRate(), muted: player.isMuted() };
    const { addSourceBuffer, endOfStream } = MediaSource.prototype, { appendBuffer } = SourceBuffer.prototype;
    const known = new WeakMap();
    let current = null, tracks = {}, restarts = 0, over = false;
    const starts = u => u[0] === 0x1a && u[1] === 0x45 && u[2] === 0xdf && u[3] === 0xa3 ||
        u[4] === 0x66 && u[5] === 0x74 && u[6] === 0x79 && u[7] === 0x70;
    const same = (a, b) => a.length === b.length && a.every((x, i) => x === b[i]);
    function flush(kind) {
        const track = tracks[kind];
        if (!track.waiting.length) return;
        const all = new Uint8Array(track.held);
        let at = 0;
        for (const part of track.waiting) { all.set(part, at); at += part.length; }
        track.waiting = [];
        track.held = 0;
        say("part", { track: kind, data: all.buffer }, [all.buffer]);
    }
    function play() {
        current = null;
        tracks = {};
        player.setPlaybackQualityRange?.(picture.quality, picture.quality);
        player.mute();
        player.loadVideoById({ videoId: id, startSeconds: 0, suggestedQuality: picture.quality });
        player.setPlaybackRate(2);
    }
    // O player trocou de qualidade ou de idioma no meio: as partes não combinam. Recomeça, agora já na escolha certa.
    function again() {
        if (++restarts > 3) return stop("O player trocou de qualidade durante o download. Tente de novo.");
        say("reset");
        current = null;
        tracks = {};
        setTimeout(() => { if (!over) play(); }, 0);
    }
    function take(buffer, data) {
        const { source, kind, mime } = known.get(buffer) ?? {};
        // O anúncio tem fonte própria, com outra duração.
        if (over || !kind || !(Math.abs(source.duration - length) <= 2)) return;
        const bytes = ArrayBuffer.isView(data) ? new Uint8Array(data.buffer, data.byteOffset, data.byteLength).slice() : new Uint8Array(data.slice(0));
        const first = starts(bytes);
        if (source !== current) {
            if (!first) return;
            if (current) say("reset");
            current = source;
            tracks = {};
        }
        let track = tracks[kind];
        if (first && track) return same(track.head, bytes) ? undefined : again();
        if (!track) {
            if (!first) return;
            track = tracks[kind] = { head: bytes, mime, waiting: [], held: 0, reached: 0 };
        }
        track.waiting.push(bytes);
        track.held += bytes.length;
        if (track.held >= batch) flush(kind);
    }
    function reach(buffer) {
        const { source, kind } = known.get(buffer), track = source === current && tracks[kind];
        if (over || !track) return;
        try {
            for (let i = 0; i < buffer.buffered.length; i++)
                if (buffer.buffered.start(i) <= track.reached + .3) track.reached = Math.max(track.reached, buffer.buffered.end(i));
        } catch { /* Fonte já encerrada. */ }
    }
    MediaSource.prototype.addSourceBuffer = function (mime) {
        const buffer = addSourceBuffer.call(this, mime);
        known.set(buffer, { source: this, mime, kind: /^(video|audio)\//.exec(mime)?.[1] });
        buffer.addEventListener("updateend", () => reach(buffer));
        return buffer;
    };
    SourceBuffer.prototype.appendBuffer = function (data) {
        const result = appendBuffer.call(this, data);
        take(this, data);
        return result;
    };
    MediaSource.prototype.endOfStream = function (...reason) {
        const result = endOfStream.apply(this, reason);
        if (!over && this === current && !reason.length) finish();
        return result;
    };
    function finish() {
        const { video, audio } = tracks;
        if (!video || !audio || Math.min(video.reached, audio.reached) < length - 3) return again();
        flush("video");
        flush("audio");
        say("done", { video: video.mime, audio: audio.mime });
        stop();
    }
    function stop(problem) {
        if (over) return;
        over = true;
        clearInterval(pulse);
        window.removeEventListener("message", listen);
        Object.assign(MediaSource.prototype, { addSourceBuffer, endOfStream });
        SourceBuffer.prototype.appendBuffer = appendBuffer;
        if (problem) say("failed", { message: problem });
        try {
            player.setPlaybackQualityRange?.("auto", "auto");
            player.setPlaybackRate(before.rate);
            if (!before.muted) player.unMute();
            // Se a pessoa já foi para outro vídeo, a posição é dele.
            if (player.getVideoData?.().video_id === id) { player.seekTo(before.time, true); player.pauseVideo(); }
        } catch { /* O player foi trocado: nada a devolver. */ }
    }
    function listen(event) {
        if (event.source === window && event.data?.rbdm === token && event.data.type === "cancel") stop();
    }
    window.addEventListener("message", listen);
    const pulse = setInterval(() => {
        if (player.getVideoData?.().video_id !== id) return stop("O vídeo mudou antes de terminar o download.");
        // O idioma só pode ser pedido depois que o vídeo carrega. Se trocar a faixa, o começo é refeito.
        if (language !== "und" && current) {
            const code = track => String(track?.getLanguageInfo?.().getId?.() ?? track?.id ?? "").split(".")[0];
            const wanted = (player.getAvailableAudioTracks?.() ?? []).find(track => code(track) === language);
            if (wanted && code(player.getAudioTrack?.()) !== language) player.setAudioTrack(wanted);
        }
        const reached = Math.min(tracks.video?.reached ?? 0, tracks.audio?.reached ?? 0);
        say("progress", { done: length ? Math.min(1, reached / length) : 0, ad: player.classList.contains("ad-showing"), paused: player.getPlayerState?.() === 2 });
    }, 700);
    play();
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
        if (formats.some(x => x.height === f.height)) continue;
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

function clientName() {
    if (!navigator.userAgentData) return "firefox";
    const brands = navigator.userAgentData.brands.map(b => b.brand).join();
    return /Edge/.test(brands) ? "edge" : /Brave/.test(brands) ? "brave" : /Opera/.test(brands) ? "opera" : "chrome";
}

// O RBDM atualiza a pasta da extensão ao abrir (o manifesto por último). A cada minuto a extensão compara o disco com
// a versão em uso e se recarrega sozinha: ninguém precisa abrir Navegadores nem clicar em Atualizar.
async function followFolder() {
    const current = api.runtime.getManifest().version;
    const self = await api.management?.getSelf?.().catch(() => null);
    if (self && self.installType !== "development") return;
    const onDisk = await (await fetch(api.runtime.getURL("manifest.json"), { cache: "no-store" })).json();
    if (onDisk.version === current) return;
    // Trava contra repetição, caso o navegador insista na cópia antiga.
    const { reloadedFor, reloadedAt = 0 } = await api.storage.local.get(["reloadedFor", "reloadedAt"]);
    if (reloadedFor === onDisk.version && Date.now() - reloadedAt < 10 * 60 * 1000) return;
    await api.storage.local.set({ reloadedFor: onDisk.version, reloadedAt: Date.now() });
    api.runtime.reload();
}

// Depois de instalar ou atualizar, põe a versão nova nas abas do YouTube já abertas. O Firefox faz isso sozinho.
const youtubePages = ["https://www.youtube.com/*", "https://m.youtube.com/*"];
async function refreshTabs() {
    if (gecko) return;
    for (const tab of await api.tabs.query({ url: youtubePages })) {
        const target = { tabId: tab.id };
        try {
            // Até a 0.5.21 o script antigo não saía sozinho: a seta dele fica escondida.
            await api.scripting.insertCSS({ target, css: "#rbdm-video:not([data-rbdm]){display:none!important}" });
            await api.scripting.executeScript({ target, files: ["player-ui.js", "youtube.js"] });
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
        ["pageFormats", "formats", "video", "youtubeFile", "captureStart", "capturePart", "captureDrop", "captured"].includes(message?.command)) {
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
            pageFormats(sender.tab, id).then(respond);
            return true;
        }
        if (message.command === "captureStart") {
            const { token, size, language } = message;
            if (!/^[0-9a-f]{32}$/.test(token) || !Number.isInteger(size) || !/^[a-zA-Z0-9-]{1,35}$/.test(language)) return false;
            api.scripting.executeScript({ target: { tabId: sender.tab.id }, world: "MAIN", func: capturePlayer, args: [token, id, size, language] })
                .then(([{ result }]) => respond(result), () => respond({ ok: false, message: "A extensão não alcançou o player. Recarregue a página." }));
            return true;
        }
        if (message.command === "capturePart" || message.command === "captureDrop") {
            const { command, capture, track, offset, data } = message;
            send({ command, capture, track, offset, data }).then(respond);
            return true;
        }
        if (message.command === "captured") {
            // O RBDM confere o tamanho das faixas recebidas antes de juntar. Vai sem conta: não há mais nada a pedir ao YouTube.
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
