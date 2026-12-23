const api = globalThis.browser ?? chrome;
const host = "com.rbdownloadmanager.bridge";
const forwarding = new Set();
const attempted = new Set();
const defaults = { automatic: true, minimumMiB: 0 };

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
    if (sender.tab && sender.frameId === 0 &&
        ["formats", "video"].includes(message?.command)) {
        const page = new URL(sender.url);
        if (!["https://www.youtube.com", "https://m.youtube.com"].includes(page.origin)) return false;
        // YouTube replaces the visible URL without replacing the sender document.
        // Only the isolated top-frame script supplies the live ID. Never forward an arbitrary URL.
        const id = message.id;
        if (typeof id !== "string" || !/^[A-Za-z0-9_-]{11}$/.test(id)) {
            respond({ ok: false, message: "Abra a página de um vídeo do YouTube." });
            return false;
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
    send({ command: message.command, url: message.url }).then(respond);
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
