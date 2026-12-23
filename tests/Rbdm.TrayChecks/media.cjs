// Uso: node tests/Rbdm.TrayChecks/media.cjs. Edge isolado, servidor local e ponte simulada.
const { chromium } = require("playwright-core");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const clip = require("./clip.cjs");

const clips = { "/a.mp4": clip(640, 360, 12), "/b.mp4": clip(1920, 1080, 12), "/c.mp4": clip(720, 1280, 65) };
const reads = [];

const server = http.createServer((req, res) => {
    const route = req.url.split("?")[0];
    if (clips[route]) {
        if (req.headers.range) reads.push(route);
        res.writeHead(200, { "Content-Type": "video/mp4", "Content-Length": clips[route].length, "Cache-Control": "no-store" });
        return res.end(clips[route]);
    }
    const types = {
        "/master.m3u8": "application/octet-stream", "/play": "application/dash+xml; charset=utf-8",
        "/file": "video/mp4", "/part.m4s": "video/mp4", "/init.mp4": "video/mp4",
        "/denied.mp4": "video/mp4", "/error.mp4": "text/html", "/movie.webm": "video/webm"
    };
    res.setHeader("Content-Type", types[route] || "text/html; charset=utf-8");
    res.setHeader("Cache-Control", "no-store");
    if (route === "/") return res.end('<title>Aula / 1</title><iframe src="http://localhost:' +
        server.address().port + '/embed"></iframe>');
    if (route === "/embed") return res.end('<video></video>');
    if (route === "/file") {
        res.statusCode = 206;
        res.setHeader("Content-Range", "bytes 0-3/1048576");
    }
    if (route === "/denied.mp4") res.statusCode = 403;
    if (route === "/master.m3u8") return res.end("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1,RESOLUTION=854x480\nb.m3u8\n" +
        "#EXT-X-STREAM-INF:BANDWIDTH=2,RESOLUTION=1280x720\na.m3u8\n");
    res.end("data");
});

(async () => {
    const ext = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-media-"));
    let browser;
    try {
        const root = path.resolve(__dirname, "../../extensions");
        fs.cpSync(path.join(root, "shared"), ext, { recursive: true });
        const manifest = require(path.join(root, "chromium/manifest.json"));
        const firefox = require(path.join(root, "firefox/manifest.json"));
        assert.deepEqual(firefox.host_permissions, manifest.host_permissions);
        assert.ok(firefox.permissions.includes("webRequest"));
        // O ID temporário não tem acesso à ponte real. As permissões são as publicadas: a detecção já vem ligada.
        delete manifest.key;
        fs.writeFileSync(path.join(ext, "manifest.json"), JSON.stringify(manifest));
        await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
        const origin = "http://127.0.0.1:" + server.address().port;
        browser = await chromium.launchPersistentContext("", {
            executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true,
            args: ["--headless=new", "--disable-extensions-except=" + ext, "--load-extension=" + ext],
            ignoreDefaultArgs: ["--disable-extensions"]
        });
        browser.setDefaultTimeout(6000);
        const worker = browser.serviceWorkers()[0] || await browser.waitForEvent("serviceworker");
        await worker.evaluate(() => {
            globalThis.sent = [];
            chrome.runtime.sendNativeMessage = async (_, command) => {
                if (command.command === "add") sent.push(JSON.parse(JSON.stringify(command)));
                return { ok: true, message: "enviado " + sent.length };
            };
        });
        const popup = await browser.newPage();
        const page = await browser.newPage();
        await page.goto(origin);
        await page.frames()[1].evaluate(async () => {
            const urls = ["/master.m3u8?sig=a%2Bb&x=1", "/play", "/file", "/part.m4s", "/init.mp4",
                "/denied.mp4", "/error.mp4"];
            await Promise.all(urls.map(url => fetch(url)));
            await fetch("/file");
        });
        const panel = new URL("popup.html", worker.url()).href;
        await popup.goto(panel);
        const rows = popup.locator(".video");
        await rows.nth(2).waitFor();
        assert.equal(await rows.count(), 3);
        await rows.filter({ hasText: "melhor de" }).waitFor();
        const shown = () => rows.evaluateAll(list => list.map(row => row.querySelector("strong").textContent + " | " + row.querySelector("small").textContent));
        const unknown = "Qualidade não informada | ";
        assert.deepEqual((await shown()).sort(), ["720p | 1280×720 · HLS · melhor de 720p, 480p", unknown + "DASH", unknown + "MP4 · 1 MB"]);
        assert.ok(!(await popup.locator("body").innerText()).includes("sig="));
        assert.deepEqual(await worker.evaluate(() => sent), []);
        await rows.filter({ hasText: "HLS" }).locator("button").click();
        await popup.getByText("enviado 1").waitFor();
        assert.deepEqual(await worker.evaluate(() => sent), [{
            command: "add", url: origin.replace("127.0.0.1", "localhost") + "/master.m3u8?sig=a%2Bb&x=1",
            fileName: "Aula - 1.mp4"
        }]);
        await rows.filter({ hasText: "MP4" }).locator("button").click();
        await popup.getByText("enviado 2").waitFor();
        assert.deepEqual(await worker.evaluate(() => sent[1]), {
            command: "add", url: origin.replace("127.0.0.1", "localhost") + "/file",
            fileName: "Aula - 1.mp4", size: 1048576
        });
        await page.evaluate(() => fetch("/movie.webm"));
        await rows.nth(3).waitFor();
        const player = page.frames()[1].locator("#rbdm-video");
        await player.locator("#trigger").click();
        assert.equal(await player.locator("#trigger svg").count(), 1);
        await player.getByText("1280×720 · HLS · melhor de 720p, 480p").waitFor();
        assert.equal(await player.locator("#choices button").count(), 3);
        assert.ok(!(await player.locator("#choices").innerText()).includes("WEBM"));
        await player.getByText("MP4 · 1 MB").click();
        await player.getByText("enviado 3").waitFor();
        assert.deepEqual(await worker.evaluate(() => sent[2]), await worker.evaluate(() => sent[1]));
        const other = await browser.newPage();
        await other.goto(origin + "/other");
        await popup.reload();
        await popup.getByText(/Reproduza o vídeo/).waitFor();
        assert.equal(await rows.count(), 0);
        await page.bringToFront();
        await popup.reload();
        await rows.nth(3).waitFor();
        await page.goto(origin + "/next");
        await rows.first().waitFor({ state: "detached" });
        await page.evaluate(() => fetch("/movie.webm"));
        await rows.first().waitFor();
        // Desligar limpa a lista e a seta e vale para os próximos vídeos; religar não pede nada ao navegador.
        const arrow = page.locator("#rbdm-video"), toggle = popup.locator("#detect");
        await page.goto(origin + "/embed");
        await rows.first().waitFor({ state: "detached" });
        await page.evaluate(() => fetch("/movie.webm"));
        await rows.first().waitFor();
        await arrow.waitFor({ state: "attached" });
        assert.equal(await toggle.textContent(), "Desativar");
        await toggle.click();
        await rows.first().waitFor({ state: "detached" });
        await popup.getByText("Detecção desligada").waitFor();
        await arrow.waitFor({ state: "detached" });
        await page.evaluate(() => fetch("/movie.webm?2"));
        await new Promise(resolve => setTimeout(resolve, 500));
        assert.deepEqual(await worker.evaluate(async () => Object.values(await chrome.storage.session.get(null)).flat()), []);
        await toggle.click();
        await popup.getByRole("button", { name: "Desativar" }).waitFor();
        await page.bringToFront();
        await popup.reload();
        await page.evaluate(() => fetch("/movie.webm?3"));
        await rows.first().waitFor();
        // Vários MP4 na mesma página: resolução, duração e ordem da melhor para a pior, na seta e no painel.
        await page.goto(origin + "/embed");
        await rows.first().waitFor({ state: "detached" });
        await popup.goto("about:blank");
        await page.evaluate(() => Promise.all(["/a.mp4", "/b.mp4", "/c.mp4"].map(url => fetch(url))));
        await arrow.waitFor({ state: "attached" });
        await page.addStyleTag({ content: "video{width:800px;height:450px;background:#111}" });
        assert.deepEqual(reads, [], "Leu os vídeos antes de a lista ser aberta");
        await arrow.locator("#trigger").click();
        await arrow.getByText("1080p").waitFor();
        const expected = ["1080p | 1920×1080 · MP4 · 0:12 · sem áudio · 0,1 MB", "720p | 720×1280 · MP4 · 1:05 · sem áudio · 0,1 MB",
            "360p | 640×360 · MP4 · 0:12 · sem áudio · 0,1 MB"];
        assert.deepEqual(await arrow.locator("#choices button").evaluateAll(list =>
            list.map(b => b.firstChild.textContent + " | " + b.querySelector("span").textContent.replaceAll("\u00a0", " "))), expected);
        if (process.argv[2]) await page.screenshot({ path: path.join(process.argv[2], "seta.png") });
        await page.bringToFront();
        await popup.goto(panel);
        await rows.filter({ hasText: "1080p" }).waitFor();
        assert.deepEqual(await shown(), expected);
        assert.deepEqual([...reads].sort(), ["/a.mp4", "/b.mp4", "/c.mp4"], "Releu o que já sabia");
        if (process.argv[2]) await popup.locator("body").screenshot({ path: path.join(process.argv[2], "painel.png") });
        await page.bringToFront();
        await arrow.getByText("720×1280").click();
        await arrow.getByText(/^enviado/).waitFor();
        assert.equal(await worker.evaluate(() => sent.at(-1).url), origin + "/c.mp4");
        await page.close();
        await rows.first().waitFor({ state: "detached" });
        console.log("Edge: detecção já ligada, desligar e religar, iframe, HLS, DASH, MP4 parcial, WebM, filtros, envio, qualidades na seta e no painel, isolamento e limpeza OK.");
    } finally {
        await browser?.close();
        server.close();
        fs.rmSync(ext, { recursive: true, force: true });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
