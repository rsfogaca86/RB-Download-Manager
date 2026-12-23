// Uso: node captura.cjs [chrome|edge]. Exige playwright-core no NODE_PATH e o ffmpeg do RBDM ou do PATH.
// Vídeo do YouTube salvo pelo player, sem conta. Página e ponte simuladas; o player usa MediaSource de verdade, com um
// anúncio antes e uma troca de qualidade no meio da primeira tentativa. Confere que os bytes entregues são os do player.
const { chromium } = require("playwright-core");
const { execFileSync } = require("child_process");
const fs = require("fs"), os = require("os"), path = require("path");
const root = path.resolve(__dirname, "../.."), temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-captura-"));
const check = (ok, text) => { if (!ok) throw Error(text); };
const own = path.join(process.env.LOCALAPPDATA, "RBDM/tools/ffmpeg.exe"), ffmpeg = fs.existsSync(own) ? own : "ffmpeg";
const make = (file, ...args) => { execFileSync(ffmpeg, ["-v", "error", "-f", "lavfi", ...args, path.join(temp, file)]); return fs.readFileSync(path.join(temp, file)); };
const picture = (file, size, seconds) => make(file, "-i", `testsrc2=s=${size}:r=10:d=${seconds}`, "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-b:v", "1M", "-g", "10");
const files = { "/hd720": picture("a.webm", "1280x720", 12), "/large": picture("b.webm", "854x480", 12), "/anuncio": picture("c.webm", "320x180", 5),
    "/som": make("d.webm", "-i", "sine=440:d=12", "-c:a", "libopus") };
function fakePlayer() {
    const player = document.querySelector("#movie_player"), video = player.querySelector("video");
    const sound = 'audio/webm; codecs="opus"', image = 'video/webm; codecs="vp9"';
    let quality = "auto", loads = 0, muted = false, rate = 1;
    globalThis.state = () => ({ quality, muted, rate, loads, native: /native code/.test(SourceBuffer.prototype.appendBuffer.toString()) });
    const bytes = async name => new Uint8Array(await (await fetch(name)).arrayBuffer());
    async function feed(length, tracks) {
        const media = new MediaSource();
        video.src = URL.createObjectURL(media);
        await new Promise(resolve => media.addEventListener("sourceopen", resolve, { once: true }));
        media.duration = length;
        await Promise.all(tracks.map(async ([mime, pieces]) => {
            const buffer = media.addSourceBuffer(mime);
            for (const piece of pieces) {
                buffer.appendBuffer(piece);
                await new Promise(resolve => buffer.addEventListener("updateend", resolve, { once: true }));
                await new Promise(resolve => setTimeout(resolve, 40));
            }
        }));
        if (media.readyState === "open") media.endOfStream();
    }
    // O primeiro pedaço é só o cabeçalho da faixa, como no YouTube.
    const cut = all => { let head = 0; while (!(all[head] === 0x1f && all[head + 1] === 0x43 && all[head + 2] === 0xb6 && all[head + 3] === 0x75)) head++;
        const pieces = [all.slice(0, head)]; for (let i = head; i < all.length; i += 60000) pieces.push(all.slice(i, i + 60000)); return pieces; };
    Object.assign(player, {
        getPlayerResponse: () => ({ videoDetails: { videoId: "AAAAAAAAAAA", title: "Teste", lengthSeconds: "12" }, playabilityStatus: { status: "OK" },
            streamingData: { adaptiveFormats: [["hd720", 1280, 720], ["large", 854, 480]].map(([quality, width, height], i) => ({ itag: 247 - i, quality, width, height, fps: 10,
                bitrate: 1e6, mimeType: image, contentLength: "1000000", qualityLabel: height + "p" })).concat({ itag: 251, bitrate: 1e5, mimeType: sound, contentLength: "100000" }) } }),
        getCurrentTime: () => 3, getPlaybackRate: () => rate, setPlaybackRate: value => { rate = value; }, isMuted: () => muted, mute: () => { muted = true; }, unMute: () => { muted = false; },
        setPlaybackQualityRange: value => { quality = value; }, getVideoData: () => ({ video_id: "AAAAAAAAAAA" }), getPlayerState: () => 1, seekTo() {}, pauseVideo() {},
        loadVideoById: async () => {
            const [ad, low, high, audio] = await Promise.all(["/anuncio", "/large", "/" + quality, "/som"].map(bytes));
            if (++loads === 1) { await feed(5, [[image, cut(ad)]]); await feed(12, [[image, [...cut(low).slice(0, 3), ...cut(high)]], [sound, cut(audio)]]).catch(() => {}); }
            else await feed(12, [[image, cut(high)], [sound, cut(audio)]]);
        }
    });
}
(async () => {
    const extension = path.join(temp, "extensao");
    fs.cpSync(path.join(root, "extensions/shared"), extension, { recursive: true });
    fs.copyFileSync(path.join(root, "extensions/chromium/manifest.json"), path.join(extension, "manifest.json"));
    const browser = await chromium.launchPersistentContext(path.join(temp, "perfil"), { headless: true, ignoreDefaultArgs: ["--disable-extensions"],
        executablePath: process.argv[2] === "chrome" ? "C:/Program Files/Google/Chrome/Application/chrome.exe" : "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        args: ["--headless=new", "--enable-unsafe-extension-debugging"] });
    try {
        const cdp = await browser.browser().newBrowserCDPSession(), ready = browser.waitForEvent("serviceworker");
        await cdp.send("Extensions.loadUnpacked", { path: extension });
        const worker = await ready;
        await worker.evaluate(() => {
            globalThis.calls = [];
            chrome.runtime.sendNativeMessage = async (_, command) => {
                calls.push(command);
                return command.command === "formats" ? { ok: false, needsSignIn: true, message: "Confirme." } : { ok: true, message: "Confirme no RBDM." };
            };
        });
        const page = await browser.newPage();
        await page.route("https://www.youtube.com/**", route => {
            const file = files[new URL(route.request().url()).pathname];
            return route.fulfill(file ? { contentType: "video/webm", body: file } : { contentType: "text/html",
                body: `<!doctype html><div id="movie_player" style="position:relative;width:900px;height:600px"><video></video></div><script>(${fakePlayer})()</script>` });
        });
        await page.goto("https://www.youtube.com/watch?v=AAAAAAAAAAA");
        await page.bringToFront();
        await page.locator("#rbdm-video #trigger").click();
        await page.locator("#rbdm-video #choices").getByText("720p").click();
        await page.locator("#rbdm-video #choices").getByText("Confirme no RBDM.").waitFor({ timeout: 30000 });
        const calls = await worker.evaluate(() => calls), sent = calls.find(c => c.command === "video"), store = sent.video.capture;
        const joined = track => Buffer.concat(calls.filter(c => c.command === "capturePart" && c.capture === store && c.track === track)
            .map(c => ({ at: c.offset, data: Buffer.from(c.data, "base64") })).map((part, i, all) => {
                check(part.at === all.slice(0, i).reduce((n, p) => n + p.data.length, 0), "Trecho fora de ordem");
                return part.data;
            }));
        check(joined("video").equals(files["/hd720"]) && joined("audio").equals(files["/som"]), "Os bytes entregues não são os do player");
        check(sent.video.videoBytes === files["/hd720"].length && sent.video.bytes === files["/hd720"].length + files["/som"].length && sent.video.ext === "webm" &&
            sent.video.height === 720 && sent.video.format === "captured" && !sent.session, "Pedido: " + JSON.stringify(sent.video));
        const after = await page.evaluate(() => state());
        check(after.native && !after.muted && after.rate === 1 && after.quality === "auto" && after.loads === 2, "Player não voltou ao normal: " + JSON.stringify(after));
        console.log("Vídeo salvo pelo player sem conta: anúncio de fora, troca de qualidade refeita, bytes idênticos e player devolvido: OK.");
        await page.reload();
        await page.locator("#rbdm-video #trigger").click();
        await page.locator("#rbdm-video #choices").getByText("720p").click();
        await page.locator("#rbdm-video #choices").getByText("Cancelar").click({ timeout: 15000 });
        await page.waitForTimeout(600);
        const last = await worker.evaluate(() => calls.map(c => c.command));
        check(last.at(-1) === "captureDrop" && last.filter(c => c === "video").length === 1 && (await page.evaluate(() => state())).native, "Cancelar: " + last.slice(-3));
        console.log("Cancelar descarta as partes e solta o player: OK.");
    } finally { await browser.close(); fs.rmSync(temp, { recursive: true, force: true, maxRetries: 5 }); }
})().catch(error => { console.error(error); process.exitCode = 1; });
