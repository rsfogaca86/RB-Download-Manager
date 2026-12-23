// Uso: node tests/Rbdm.TrayChecks/redes.cjs [captura.png], com ffmpeg no PATH e playwright-core no NODE_PATH.
// Facebook e Instagram simulados: cada faixa chega em intervalos (bytestart/byteend), com o som à parte e o vídeo seguinte
// carregado antes da troca de endereço. Edge isolado, servidor local no lugar da CDN e ponte simulada.
const { chromium } = require("playwright-core");
const { execFileSync } = require("node:child_process");
const assert = require("node:assert/strict");
const fs = require("node:fs"), http = require("node:http"), https = require("node:https"), os = require("node:os"), path = require("node:path");

const temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-redes-")), ext = path.join(temp, "ext");
const ffmpeg = (...args) => execFileSync("ffmpeg", ["-v", "error", "-y", ...args], { cwd: temp });
const split = ["-movflags", "frag_keyframe+empty_moov"], x264 = ["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "10"];
const picture = (name, size, seconds, ...extra) => ffmpeg("-f", "lavfi", "-i", `testsrc2=s=${size}:r=10:d=${seconds}`, ...x264, ...extra, ...split, name);
const files = {};
let port, cdn;
const track = (name, tag, asset, seconds) => {
    const efg = Buffer.from(JSON.stringify({ vencode_tag: tag, xpv_asset_id: asset, duration_s: seconds })).toString("base64");
    return `https://video.xx.fbcdn.net:${cdn.address().port}/o1/v/${name}?_nc_ht=x&efg=${encodeURIComponent(efg)}&oh=00_a&oe=6B`;
};
const answer = (req, res) => {
    const url = new URL(req.url, "http://x"), data = files[path.basename(url.pathname)];
    res.setHeader("Access-Control-Allow-Origin", "*");
    if (data) {
        let [from, to] = [url.searchParams.get("bytestart"), url.searchParams.get("byteend")].map(n => n === null ? null : Number(n));
        if (from === null) {
            const range = req.headers.range?.match(/bytes=(\d+)-(\d*)/);
            from = Number(range?.[1] ?? 0);
            to = Math.min(range?.[2] ? Number(range[2]) : data.length - 1, data.length - 1);
            if (range) { res.statusCode = 206; res.setHeader("Content-Range", `bytes ${from}-${to}/${data.length}`); }
        }
        const part = data.subarray(from, to + 1);
        res.setHeader("Content-Type", "video/mp4");
        res.setHeader("Content-Length", part.length);
        return res.end(part);
    }
    res.setHeader("Content-Type", "text/html; charset=utf-8");
    const inPage = JSON.stringify({ browser_native_hd_url: track("inteiro.mp4", "xpv_progressive.FACEBOOK..C3.720.hd", 11, 6),
        outro: track("outro.mp4", "dash_h264", 99, 6), fora: "https://a.example/x.mp4?efg=1" }).replaceAll("/", "\\/").replaceAll("&", "\\u0026");
    res.end(`<title>(3) Reels / teste</title><script type="application/json">${inPage}</script><style>video{width:360px;height:640px;background:#111}</style><video muted></video>`);
};
const server = http.createServer(answer);

(async () => {
    let browser;
    try {
        picture("a360.mp4", "360x640", 6);
        picture("a480.mp4", "480x852", 6);
        picture("a480b.mp4", "480x852", 6, "-crf", "5");
        picture("b.mp4", "640x360", 6);
        picture("c.mp4", "360x640", 14);
        ffmpeg("-f", "lavfi", "-i", "sine=d=6", "-c:a", "aac", ...split, "som.mp4");
        ffmpeg("-f", "lavfi", "-i", "testsrc2=s=720x1280:r=10:d=6", "-f", "lavfi", "-i", "sine=d=6", ...x264, "-c:a", "aac", "inteiro.mp4");
        for (const name of fs.readdirSync(temp).filter(f => f.endsWith(".mp4"))) files[name] = fs.readFileSync(path.join(temp, name));
        const root = path.resolve(__dirname, "../../extensions");
        fs.cpSync(path.join(root, "shared"), ext, { recursive: true });
        const manifest = JSON.parse(fs.readFileSync(path.join(root, "chromium/manifest.json")));
        delete manifest.key;
        fs.writeFileSync(path.join(ext, "manifest.json"), JSON.stringify(manifest));
        // O navegador só aceita fbcdn.net por HTTPS: certificado descartável.
        const openssl = ["C:/Program Files/Git/usr/bin/openssl.exe", "C:/Program Files/Git/mingw64/bin/openssl.exe"].find(fs.existsSync) ?? "openssl";
        execFileSync(openssl, ["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=teste", "-keyout", "k.pem", "-out", "c.pem"],
            { cwd: temp, stdio: "ignore", env: { ...process.env, MSYS_NO_PATHCONV: "1" } });
        cdn = https.createServer({ key: fs.readFileSync(path.join(temp, "k.pem")), cert: fs.readFileSync(path.join(temp, "c.pem")) }, answer);
        await new Promise(resolve => cdn.listen(0, "127.0.0.1", resolve));
        await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
        port = server.address().port;
        browser = await chromium.launchPersistentContext("", {
            executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true, viewport: { width: 1000, height: 800 },
            args: ["--headless=new", "--host-resolver-rules=MAP *.fbcdn.net 127.0.0.1", "--ignore-certificate-errors",
                "--disable-extensions-except=" + ext, "--load-extension=" + ext], ignoreDefaultArgs: ["--disable-extensions"]
        });
        browser.setDefaultTimeout(8000);
        const worker = browser.serviceWorkers()[0] || await browser.waitForEvent("serviceworker");
        await worker.evaluate(() => {
            globalThis.sent = [];
            chrome.runtime.sendNativeMessage = async (_, command) => {
                if (command.command === "add") sent.push(JSON.parse(JSON.stringify(command)));
                return { ok: true, message: "enviado " + sent.length };
            };
        });
        const page = await browser.newPage();
        await page.goto(`http://127.0.0.1:${port}/reel/1`);
        // O player toca por blob: e pede tudo em pedaços.
        const load = list => page.evaluate(async list => {
            for (const url of list) for (const [from, to] of [[0, 700], [701, 3000]]) await fetch(`${url}&bytestart=${from}&byteend=${to}`);
        }, list);
        const play = name => page.evaluate(async url => {
            const video = document.querySelector("video");
            video.src = URL.createObjectURL(await (await fetch(url)).blob());
            await new Promise(resolve => video.addEventListener("loadedmetadata", resolve, { once: true }));
        }, `http://127.0.0.1:${port}/${name}`);
        const a = [["a360.mp4", "dash_r2av1_q50"], ["a480.mp4", "dash_r2av1_q60"], ["a480b.mp4", "dash_r2av1_q90"], ["som.mp4", "dash_ln_heaac_vbr3_audio"]]
            .map(([name, tag]) => track(name, tag, 11, 6));
        const b = track("b.mp4", "ig-xpvds.dash_high_1_v1", 22, 6), c = track("c.mp4", "ig-xpvds.dash_high_1_v1", 33, 14);
        await load([...a, b, c]);
        const player = page.locator("#rbdm-video"), choices = player.locator("#choices button");
        const list = async () => {
            await player.waitFor({ state: "attached" });
            await page.waitForTimeout(1400);
            if (await player.locator("#panel").isVisible()) await player.locator("header button").click();
            await player.locator("#trigger").click();
            await choices.first().waitFor();
            return choices.evaluateAll(all => all.map(x => x.firstChild.textContent + " | " + x.querySelector("span").textContent.replaceAll("\u00a0", " ").replace(/ · [\d,]+ MB$/, "")));
        };
        const expected = ["720p | 720×1280 · MP4 · 0:06", "480p | 480×852 · MP4 · 0:06", "360p | 360×640 · MP4 · 0:06", "Só áudio | MP4 · 0:06"];
        await play("a480.mp4");
        assert.deepEqual(await list(), expected, "vídeo do player, com som e a melhor compressão de cada resolução");
        if (process.argv[2]) await page.screenshot({ path: process.argv[2] });
        await choices.nth(1).click();
        await player.getByText("enviado 1").waitFor();
        assert.deepEqual(await worker.evaluate(() => sent), [{ command: "add", url: a[2], fileName: "Reels - teste.mp4", audio: a[3] }]);
        await player.locator("header button").click();
        // A versão inteira que a página trouxe já tem som: vai sozinha.
        await list();
        await choices.first().click();
        await player.getByText("enviado 2").waitFor();
        const whole = await worker.evaluate(() => sent[1]);
        assert.ok(whole.url.includes("/inteiro.mp4?") && !("audio" in whole), JSON.stringify(whole));
        // Mesma duração, outra proporção; depois o próximo vídeo, carregado antes de o endereço mudar.
        await play("b.mp4");
        assert.deepEqual(await list(), ["360p | 640×360 · MP4 · 0:06 · sem áudio"]);
        await page.evaluate(() => history.pushState(null, "", "/reel/3"));
        await play("c.mp4");
        assert.deepEqual(await list(), ["360p | 360×640 · MP4 · 0:14 · sem áudio"], "troca de endereço sem recarregar");
        await page.goto(`http://127.0.0.1:${port}/outra`);
        await page.waitForTimeout(400);
        assert.deepEqual(await worker.evaluate(async () => Object.values(await chrome.storage.session.get(null)).flat()), [], "página nova começa vazia");
        console.log("Facebook e Instagram: faixa inteira, som pareado, vídeo certo da página, qualidades extras e troca de endereço OK.");
    } finally {
        await browser?.close();
        for (const each of [server, cdn]) { each?.close(); each?.closeAllConnections(); }
        fs.rmSync(temp, { recursive: true, force: true });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
