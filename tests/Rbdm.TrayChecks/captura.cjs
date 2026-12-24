// Uso: node captura.cjs [chrome|edge]. Exige playwright-core no NODE_PATH e o ffmpeg do RBDM ou do PATH.
// Vídeo do YouTube sem conta e sem programa externo. Página e ponte simuladas; o player invisível usa MediaSource de verdade
// e só recebe alguns segundos à frente, como o real. Erra de propósito: anúncio antes e no meio, qualidade menor no começo,
// trecho partido e repetido, trecho que falta e outro idioma: o que volta ao padrão depois do anúncio e o que o player diz ter trocado. Confere que o arquivo tem cada trecho uma vez, em ordem.
const { chromium } = require("playwright-core");
const { execFileSync, execFile } = require("child_process");
const fs = require("fs"), os = require("os"), path = require("path");
const root = path.resolve(__dirname, "../.."), temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-captura-"));
const check = (ok, text) => { if (!ok) throw Error(text); };
const own = path.join(process.env.LOCALAPPDATA, "RBDM/tools/ffmpeg.exe"), ffmpeg = fs.existsSync(own) ? own : "ffmpeg";
const seconds = 24, lasting = 400;
const make = (file, ...args) => new Promise((resolve, reject) => execFile(ffmpeg, ["-v", "error", "-f", "lavfi", ...args, path.join(temp, file)],
    error => error ? reject(error) : resolve(fs.readFileSync(path.join(temp, file)))));
const vp9 = (rate, ...more) => ["-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-row-mt", "1", "-threads", "8", "-b:v", rate, "-g", "10", ...more];
const fragments = ["-movflags", "frag_keyframe+empty_moov+default_base_moof"];
const making = {
    // Ruído de propósito: seis segundos passam de 9 MB, mais que o limite da ponte, como em 4K.
    "/hd720": make("a.webm", "-i", `testsrc2=s=1280x720:r=10:d=${seconds},noise=alls=60:allf=t`, ...vp9("14M", "-minrate", "14M", "-maxrate", "14M")),
    "/large": make("b.mp4", "-i", `testsrc2=s=854x480:r=10:d=${seconds}`, "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "20", ...fragments),
    // Vídeo longo, dividido entre três players.
    "/medium": make("l.mp4", "-i", `testsrc2=s=640x360:r=5:d=${lasting}`, "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "25", ...fragments),
    "/longo-en": make("m.webm", "-i", `sine=660:d=${lasting}`, "-c:a", "libopus", "-b:a", "24k", "-cluster_time_limit", "5000"),
    "/anuncio": make("c.webm", "-i", "testsrc2=s=320x180:r=10:d=2", ...vp9("300k")),
    "/som-pt": make("d.webm", "-i", `sine=440:d=${seconds}`, "-c:a", "libopus", "-cluster_time_limit", "2000"),
    "/som-en": make("e.webm", "-i", `sine=880:d=${seconds}`, "-c:a", "libopus", "-cluster_time_limit", "2000")
};
const files = {};
let maps;
// Cabeçalho e trechos com o tempo de cada um, achados pela assinatura e não pelo leitor da extensão.
function split(all) {
    const webm = all[0] === 0x1a, mark = webm ? Buffer.from([0x1f, 0x43, 0xb6, 0x75]) : Buffer.from("moof"), at = [];
    for (let i = all.indexOf(mark); i >= 0; i = all.indexOf(mark, i + 4)) at.push(webm ? i : i - 4);
    const timescale = webm ? 1000 : all.readUInt32BE(all.indexOf("mdhd") + 16);
    // ffmpeg fecha o arquivo com um índice, que o YouTube não manda.
    const tail = webm ? all.indexOf(Buffer.from([0x1c, 0x53, 0xbb, 0x6b]), at.at(-1)) : all.indexOf("mfra") - 4;
    return { head: [0, at[0]], parts: at.map((from, i) => {
        const to = at[i + 1] ?? (tail > 0 ? tail : all.length), clock = webm ? all.indexOf(0xe7, from) : all.indexOf("tfdt", from);
        const time = webm ? all.readUIntBE(clock + 2, all[clock + 1] & 0x7f) : Number(all.readBigUInt64BE(clock + 8));
        return { from, to, time: time / timescale };
    }) };
}
const expected = name => { const { head, parts } = maps[name], all = files[name];
    // O cabeçalho termina na descrição das faixas; o que vem depois dela, antes do primeiro trecho, é enchimento.
    return { all, head, parts, body: Buffer.concat(parts.map(p => all.subarray(p.from, p.to))) }; };

function fakePlayer(maps, seconds, lasting) {
    const player = document.querySelector("#movie_player"), video = player.querySelector("video"), hidden = window !== top;
    const mimes = { "/hd720": 'video/webm; codecs="vp9"', "/anuncio": 'video/webm; codecs="vp9"', "/large": 'video/mp4; codecs="avc1.42c01f"', "/medium": 'video/mp4; codecs="avc1.42c01f"', "/longo-en": 'audio/webm; codecs="opus"',
        "/som-pt": 'audio/webm; codecs="opus"', "/som-en": 'audio/webm; codecs="opus"' };
    const watched = new URL(location.href).searchParams.get("v"), liar = /^D/.test(watched), slow = /^G/.test(watched), long = /^[EF]/.test(watched);
    if (long) seconds = lasting;
    // Três players no vídeo longo. No F, o segundo fica preso num anúncio e o terceiro recebe outro formato.
    const turn = window === top ? 0 : (top.turns = (top.turns ?? 0) + 1), stuck = /^F/.test(watched) && turn === 2, odd = /^F/.test(watched) && turn === 3;
    let quality = "auto", loads = 0, began, language = "en", asks = 0, run = 0, midroll = false, refused = false;
    const spoken = { en: { id: "en.4" }, pt: { id: "pt.3" } }, log = top.log ??= [];
    localStorage.setItem("yt-player-volume", localStorage.getItem("yt-player-volume") ?? "da pessoa");
    if (!hidden) top.state = () => ({ loads: top.mainLoads ?? 0, native: /native code/.test(top.SourceBuffer.prototype.appendBuffer.toString()),
        frames: top.document.querySelectorAll("iframe").length, volume: localStorage.getItem("yt-player-volume"), quality: localStorage.getItem("yt-player-quality") });
    const cache = {}, bytes = async name => cache[name] ?? new Uint8Array(await (await fetch(name)).arrayBuffer());
    const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
    async function source(length, from) {
        const media = new MediaSource();
        video.src = URL.createObjectURL(media);
        await new Promise(resolve => media.addEventListener("sourceopen", resolve, { once: true }));
        media.duration = length;
        if (from) video.currentTime = from;
        void video.play().catch(() => {});
        return media;
    }
    async function append(buffer, data) {
        buffer.appendBuffer(data);
        await new Promise(resolve => buffer.addEventListener("updateend", resolve, { once: true }));
    }
    async function ad(mine) {
        player.classList.add("ad-showing");
        const media = await source(2, 0), buffer = media.addSourceBuffer(mimes["/anuncio"]);
        await append(buffer, await bytes("/anuncio"));
        media.endOfStream();
        await wait(900);
        player.classList.remove("ad-showing");
        return mine === run;
    }
    async function feed(media, name, mine, faults) {
        const all = cache[name].slice(), { head, parts } = maps[name], buffer = media.addSourceBuffer(mimes[name]);
        const inside = t => [...Array(buffer.buffered.length).keys()].some(i => buffer.buffered.start(i) <= t + .1 && buffer.buffered.end(i) > t + .1);
        const starting = t => Math.max(0, parts.findLastIndex(p => p.time <= t + .01));
        let next = starting(video.currentTime);
        const seek = () => { if (mine === run && !inside(video.currentTime)) next = starting(video.currentTime); };
        video.addEventListener("seeking", seek);
        // Um cabeçalho com outro bit: a taxa de exibição preferida, que não muda a leitura.
        if (odd && name === "/medium") all[all.subarray(...head).findIndex((_, i) => String.fromCharCode(...all.subarray(i, i + 4)) === "mvhd") + 23] ^= 1;
        await append(buffer, all.slice(...head));
        while (mine === run) {
            let last = next;
            while (last < parts.length && parts[last].time < video.currentTime + 6) last++;
            if (last === next) { if (next >= parts.length) return; await wait(20); continue; }
            const from = next;
            next = last;
            if (faults && from > 0 && !refused) {
                // Um trecho começa a chegar, é abandonado e volta inteiro, junto do anterior, que já tinha vindo.
                refused = true;
                await append(buffer, all.slice(parts[from].from, parts[from].from + 5000));
                buffer.abort();
                await append(buffer, all.slice(...head));
                await append(buffer, all.slice(parts[from - 1].from, parts[from].to));
                // E o seguinte some: só volta se alguém pedir de novo aquele ponto.
                next = Math.min(from + 2, last);
                continue;
            }
            const data = all.slice(parts[from].from, parts[last - 1].to), cut = Math.floor(data.length * .6);
            await append(buffer, data.slice(0, cut));
            // Em 4K o resto de um trecho pode levar mais de um segundo.
            if (name === "/hd720") await wait(400);
            await append(buffer, data.slice(cut));
            log.push([name, data.length]);
        }
        video.removeEventListener("seeking", seek);
    }
    async function load(from) {
        const mine = ++run;
        if (!hidden) top.mainLoads = (top.mainLoads ?? 0) + 1;
        // Como o player real: carregar esquece a qualidade pedida antes. Vale a pedida logo depois.
        quality = "auto";
        localStorage.setItem("yt-player-quality", "do quadro");
        if (stuck) return player.classList.add("ad-showing");
        if (++loads <= 2 && !slow && !(long && turn > 1)) {
            if (!await ad(mine)) return;
            // Como o player real: depois do anúncio, volta ao idioma padrão.
            if (!liar) language = "en";
        }
        const sound = long ? "/longo-en" : "/som-" + (liar && asks < 2 ? "en" : language);
        await wait(20);
        // No G ele teima por 2,5 s na qualidade baixa.
        const low = quality === "auto" || quality === "hd720" && loads <= 3 || slow && performance.now() - (began ??= performance.now()) < 2500;
        const picture = low ? "/large" : "/" + quality;
        for (const name of [picture, sound]) cache[name] = await bytes(name);
        let media = await source(seconds, from);
        if (mine !== run) return;
        const both = Promise.all([feed(media, picture, mine, picture === "/hd720"), feed(media, sound, mine, false)]);
        if (picture === "/hd720" && !midroll) {
            // Anúncio no meio: outra fonte entra, e o vídeo volta numa terceira, de onde estava.
            while (mine === run && video.currentTime < 9) await wait(20);
            if (mine !== run) return;
            midroll = true;
            const at = video.currentTime, again = ++run;
            if (!await ad(again)) return;
            media = await source(seconds, at);
            await Promise.all([feed(media, picture, again, false), feed(media, sound, again, false)]);
            if (again === run && media.readyState === "open") media.endOfStream();
            return;
        }
        await both;
        if (mine === run && media.readyState === "open") media.endOfStream();
    }
    Object.assign(player, {
        getPlayerResponse: () => ({ videoDetails: { videoId: watched, title: "Teste", lengthSeconds: String(seconds) }, playabilityStatus: { status: "OK" },
            streamingData: { adaptiveFormats: [["hd720", 1280, 720], ["large", 854, 480], ["medium", 640, 360]].map(([quality, width, height], i) => ({ itag: 247 - i, quality, width, height, fps: 10,
                bitrate: 1e6, mimeType: mimes["/" + quality], contentLength: "1000000", qualityLabel: height + "p" })).concat(["en", "pt"].map(id => ({ itag: 251, bitrate: 1e5,
                mimeType: mimes["/som-en"], contentLength: String(maps[long ? "/longo-en" : "/som-" + id].parts.reduce((n, p) => n + p.to - p.from, 3000)), indexRange: { start: "259", end: "2999" }, audioTrack: spoken[id] }))) } }),
        getCurrentTime: () => video.currentTime, isMuted: () => video.muted, mute: () => { video.muted = true; localStorage.setItem("yt-player-volume", "mudo"); },
        setPlaybackQualityRange: value => { quality = value; }, getVideoData: () => ({}), getPlayerState: () => 1, playVideo() {}, seekTo: time => { video.currentTime = time; },
        getAvailableAudioTracks: () => Object.values(spoken), getAudioTrack: () => spoken[language],
        setAudioTrack: track => { asks++; language = track.id.split(".")[0]; }, loadVideoById: ({ startSeconds }) => void load(startSeconds).catch(error => log.push(String(error)))
    });
    if (hidden) { video.muted = false; top.leaked = !video.muted; }
}
(async () => {
    await Promise.all(Object.entries(making).map(async ([name, work]) => { files[name] = await work; }));
    maps = Object.fromEntries(Object.entries(files).map(([name, all]) => [name, split(all)]));
    const extension = path.join(temp, "extensao");
    fs.cpSync(path.join(root, "extensions/shared"), extension, { recursive: true });
    fs.copyFileSync(path.join(root, "extensions/chromium/manifest.json"), path.join(extension, "manifest.json"));
    const browser = await chromium.launchPersistentContext(path.join(temp, "perfil"), { headless: true, ignoreDefaultArgs: ["--disable-extensions"],
        executablePath: process.argv[2] === "chrome" ? "C:/Program Files/Google/Chrome/Application/chrome.exe" : "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        args: ["--headless=new", "--enable-unsafe-extension-debugging"] });
    try {
        // Condição de uso real: sem o Modo do desenvolvedor, o Chrome desativa a extensão quando ela se recarrega.
        const settings = await browser.newPage();
        await settings.goto("chrome://extensions");
        await settings.evaluate(() => chrome.developerPrivate.updateProfileConfiguration({ inDeveloperMode: true }));
        await settings.close();
        const cdp = await browser.browser().newBrowserCDPSession(), ready = browser.waitForEvent("serviceworker");
        await cdp.send("Extensions.loadUnpacked", { path: extension });
        const worker = await ready;
        await worker.evaluate(() => {
            globalThis.calls = [];
            chrome.runtime.sendNativeMessage = async (_, command) => {
                calls.push({ ...command, data: command.data?.length > 100 ? command.data : undefined });
                await new Promise(resolve => setTimeout(resolve, 60));
                // Mesma regra de PlayerCapture.Append na ponte.
                if (command.command === "capturePart" && !(command.data?.length > 0 && command.data.length * .75 <= 8 * 1024 * 1024)) return { ok: false, message: "Pedaço fora do tamanho." };
                if (globalThis.refuse && command.command === "capturePart") return { ok: false, message: "Download cancelado no RBDM." };
                return { ok: true, message: "Confirme no RBDM." };
            };
            // A ponte atende um trecho de cada vez na mesma conexão. A antiga respondia a um só e saía.
            globalThis.opened = 0;
            chrome.runtime.connectNative = () => {
                const heard = [], gone = [], event = list => ({ addListener: item => list.push(item) });
                let last = Promise.resolve(), closed = false, served = 0;
                opened++;
                return { onMessage: event(heard), onDisconnect: event(gone), disconnect: () => { closed = true; }, postMessage(command) {
                    if (closed) throw Error("Porta fechada");
                    last = last.then(async () => {
                        if (closed || globalThis.old && served++) return;
                        const reply = await chrome.runtime.sendNativeMessage("", command);
                        if (closed) return;
                        heard.forEach(item => item(reply));
                        if (globalThis.old) setTimeout(() => { closed = true; gone.forEach(item => item()); }, 20);
                    });
                } };
            };
        });
        const page = await browser.newPage();
        await page.addInitScript(() => { if (window === top) try { localStorage.setItem("yt-player-quality", "auto"); } catch { /* Página em branco. */ } });
        await page.route("https://www.youtube.com/**", route => {
            const file = files[new URL(route.request().url()).pathname];
            return route.fulfill(file ? { contentType: "video/webm", body: file } : { contentType: "text/html",
                body: `<!doctype html><body><div id="movie_player" style="position:relative;width:900px;height:600px"><video></video></div><script>(${fakePlayer})(${JSON.stringify(maps)},${seconds},${lasting})</script>` });
        });
        const choices = page.locator("#rbdm-video #choices");
        async function run(id, label, name, language) {
            await page.goto("https://www.youtube.com/watch?v=" + id);
            await page.bringToFront();
            await worker.evaluate(() => { calls.length = 0; });
            await page.locator("#rbdm-video #trigger").click();
            await choices.locator("select").selectOption(language);
            const started = Date.now();
            await choices.getByText(label).click();
            await choices.getByText("Cancelar").waitFor();
            // Trocar de vídeo na mesma aba não interrompe o download.
            await page.evaluate(() => { history.pushState({}, "", "/watch?v=OUTROVIDEO1"); document.dispatchEvent(new Event("yt-navigate-finish")); });
            for (const until = Date.now() + 60000; !(await worker.evaluate(() => calls.some(c => c.command === "captureDone")));) {
                if (Date.now() > until || await worker.evaluate(() => calls.some(c => c.command === "captureDrop")))
                    throw Error("Não terminou: " + JSON.stringify([await page.evaluate(() => [log.slice(-6), state()]), await worker.evaluate(() => calls.map(c => c.command + (c.track ?? "")).slice(-8))]));
                await page.waitForTimeout(100);
            }
            const took = (Date.now() - started) / 1000, calls = await worker.evaluate(() => calls);
            check(!calls.some(c => ["formats", "add"].includes(c.command)), "Consulta externa: " + calls.map(c => c.command));
            // Vale o que cada player gravou depois do último recomeço dele. Juntos, na ordem, formam a faixa.
            const pieces = track => ["", "1", "2"].map(n => Buffer.concat(calls.slice(calls.findLastIndex(c => c.command === "captureReset" && c.track === (n || "0")) + 1)
                .filter(c => c.command === "capturePart" && c.track === track + n).map(c => ({ at: c.offset, data: Buffer.from(c.data, "base64") }))
                .map((part, i, all) => { check(part.at === all.slice(0, i).reduce((sum, p) => sum + p.data.length, 0), "Parte fora de ordem"); return part.data; })));
            const long = name === "/medium", lanes = pieces("video").filter(piece => piece.length).length;
            for (const [track, file] of [["video", name], ["audio", long ? "/longo-en" : "/som-" + language]]) {
                const joined = Buffer.concat(pieces(track));
                const { all, body } = expected(file), size = joined.length - body.length;
                check(size > 0 && joined.subarray(size).equals(body), `${file}: trechos diferentes (${joined.length} de ${body.length})`);
                check(joined.subarray(0, size).equals(all.subarray(0, size)), file + ": cabeçalho diferente");
                fs.writeFileSync(path.join(temp, "saida-" + track), joined);
                const frames = JSON.parse(execFileSync(ffmpeg.replace(/ffmpeg(\.exe)?$/, "ffprobe$1"), ["-v", "quiet", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "json", path.join(temp, "saida-" + track)]));
                check(track === "audio" || Number(frames.streams[0].nb_read_packets) === (long ? lasting * 5 : seconds * 10), "Quadros: " + JSON.stringify(frames));
                check(calls.at(-1)[track === "video" ? "size" : "offset"] === joined.length, "Tamanho informado no fim");
            }
            const sent = calls.filter(c => c.command === "video");
            check(sent.length === 1 && calls.indexOf(sent[0]) < calls.findIndex(c => c.command === "capturePart") && !sent[0].session && sent[0].url.endsWith(id) &&
                sent[0].video.format === "captured" && sent[0].video.capture === calls.at(-1).capture && sent[0].video.language === language, "Pedido: " + JSON.stringify(sent));
            const after = await page.evaluate(() => ({ ...state(), leaked: top.leaked }));
            check(after.native && !after.loads && !after.frames && after.volume === "da pessoa" && after.quality === "auto" && !after.leaked, "A página não ficou como estava: " + JSON.stringify(after));
            return { took, lanes, calls, sent: sent[0].video };
        }
        const high = await run("AAAAAAAAAAA", "720p", "/hd720", "pt");
        check(high.sent.height === 720 && high.sent.ext === "webm" && high.took < seconds * .9, "720p: " + high.took);
        console.log(`Vídeo sem conta em WebM: anúncios, qualidade errada, trechos repetidos e perdidos, idioma; ${seconds} s de vídeo em ${high.took.toFixed(1)} s: OK.`);
        const stubborn = await run("GGGGGGGGGGG", "720p", "/hd720", "pt");
        console.log(`Player que insiste na qualidade baixa por 2,5 s: a pedida vem do mesmo jeito em ${stubborn.took.toFixed(1)} s: OK.`);
        await worker.evaluate(() => { globalThis.old = true; });
        const low = await run("BBBBBBBBBBB", "480p", "/large", "en");
        check(low.sent.height === 480 && low.sent.ext === "mkv", "480p: " + low.took);
        console.log(`Vídeo sem conta em MP4, página intacta e troca de vídeo no meio; ${seconds} s em ${low.took.toFixed(1)} s: OK.`);
        // Com a ponte antiga, que respondia a um trecho e saía, tudo chega do mesmo jeito.
        check(await worker.evaluate(() => { globalThis.old = false; const many = opened > 2; opened = 0; return many; }), "Ponte antiga");
        check(expected("/som-pt").body.length !== expected("/som-en").body.length, "As faixas de teste precisam ter tamanhos diferentes");
        const wrong = await run("DDDDDDDDDDD", "480p", "/large", "pt");
        console.log(`Player que diz ter trocado o idioma sem trocar: descoberto pelo tamanho da faixa e baixado de novo em ${wrong.took.toFixed(1)} s: OK.`);
        const shared = await run("EEEEEEEEEEE", "360p", "/medium", "en");
        check(await worker.evaluate(() => opened) === 2, "Uma conexão por vídeo");
        check(shared.lanes === 3 && shared.took < 30, "Três players: " + shared.lanes + " em " + shared.took);
        console.log(`Vídeo longo dividido entre três players: ${lasting} s em ${shared.took.toFixed(1)} s, sem emenda nem repetição: OK.`);
        const helped = await run("FFFFFFFFFFF", "360p", "/medium", "en");
        check(helped.lanes === 1, "Um player assume tudo: " + helped.lanes);
        console.log(`Um player preso em anúncio e outro com formato diferente: o primeiro assume tudo em ${helped.took.toFixed(1)} s: OK.`);
        // Cancelar na página e no RBDM: os dois lados param e o quadro some.
        for (const side of ["página", "RBDM"]) {
            await page.goto("https://www.youtube.com/watch?v=CCCCCCCCCCC");
            await page.bringToFront();
            await worker.evaluate(refuse => { calls.length = 0; globalThis.refuse = refuse; }, side === "RBDM");
            await page.locator("#rbdm-video #trigger").click();
            await choices.getByText("480p").click();
            if (side === "RBDM") await choices.getByText("Download cancelado no RBDM.").waitFor({ timeout: 30000 });
            else { await choices.getByText(/Baixando 480p… [1-9]/).waitFor({ timeout: 30000 }); await choices.getByText("Cancelar").click(); }
            await page.waitForTimeout(600);
            const last = await worker.evaluate(() => calls.map(c => c.command)), after = await page.evaluate(() => state());
            check(last.at(-1) === "captureDrop" && !last.includes("captureDone") && after.native && !after.frames, "Cancelar: " + last.slice(-3) + JSON.stringify(after));
        }
        console.log("Cancelar pela página ou pelo RBDM encerra o player invisível: OK.");
        // O andamento chega aos poucos, também no meio de um trecho grande, e nunca volta nem passa do que foi baixado.
        const told = high.calls.filter(c => c.command === "captureWait").map(c => c.size), whole = high.calls.at(-1).size + high.calls.at(-1).offset;
        const ahead = high.calls.filter((call, at) => call.command === "captureWait" && call.size > high.calls.slice(high.calls.findLastIndex((c, i) => i < at && c.command === "captureReset") + 1, at)
            .reduce((sum, c) => sum + (c.command === "capturePart" ? c.data.length * .75 : 0), 0) + 1e5);
        check(told.length > 4 && ahead.length > 1 && told.every(size => size >= 0 && size <= whole * 1.6) && told.at(-1) <= whole, "Andamento avisado: " + told + " de " + whole + ", à frente " + ahead.length);
        console.log(`Andamento avisado ${told.length} vezes em ${high.took.toFixed(1)} s, sem esperar o trecho terminar: OK.`);
        // O RBDM se atualizou e a extensão ainda é a antiga. Com um download em andamento ela espera. Ao abrir o menu, troca
        // de versão na hora e o menu volta sozinho, já na nova: sem isso o primeiro download saía pela extensão antiga.
        const file = path.join(extension, "manifest.json"), manifest = JSON.parse(fs.readFileSync(file));
        fs.writeFileSync(file, JSON.stringify({ ...manifest, version: "9.9.9" }));
        await worker.evaluate(() => { calls.length = 0; });
        await page.goto("https://www.youtube.com/watch?v=CCCCCCCCCCC");
        await page.bringToFront();
        await worker.evaluate(() => { capturing.set("a".repeat(32), Date.now()); });
        check(await worker.evaluate(() => followFolder()) === false, "Recarregou no meio de um download");
        await page.locator("#rbdm-video #trigger").click();
        await choices.getByText("480p").waitFor();
        check(await page.locator("#rbdm-video").getAttribute("data-rbdm") === manifest.version, "Trocou de versão no meio de um download");
        await page.locator("#rbdm-video header button").click();
        await worker.evaluate(() => { capturing.clear(); });
        const swapped = Date.now(), newer = browser.waitForEvent("serviceworker");
        await page.locator("#rbdm-video #trigger").click();
        await newer;
        await page.locator('#rbdm-video[data-rbdm="9.9.9"] #choices').getByText("480p").waitFor({ timeout: 10000 });
        check(await page.locator("#rbdm-video").count() === 1, "Dois botões depois da troca");
        console.log(`Extensão antiga trocada ao abrir o menu, que voltou sozinho em ${((Date.now() - swapped) / 1000).toFixed(1)} s, e nunca no meio de um download: OK.`);
    } finally { await browser.close(); fs.rmSync(temp, { recursive: true, force: true, maxRetries: 5 }); }
})().catch(error => { console.error(error); process.exitCode = 1; });
