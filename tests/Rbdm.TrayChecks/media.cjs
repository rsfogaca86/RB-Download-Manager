// Uso: node tests/Rbdm.TrayChecks/media.cjs. Edge isolado, servidor local e ponte simulada.
const { chromium } = require("playwright-core");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");

const server = http.createServer((req, res) => {
    const route = req.url.split("?")[0];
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
        assert.deepEqual((await rows.locator("strong").allTextContents()).sort(), ["DASH", "HLS", "MP4 · 1.0 MiB"]);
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
        await player.getByText("Baixar HLS · Principal").waitFor();
        assert.equal(await player.locator("#choices button").count(), 3);
        assert.ok(!(await player.locator("#choices").innerText()).includes("WEBM"));
        await player.getByText("Baixar MP4").click();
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
        await page.close();
        await rows.first().waitFor({ state: "detached" });
        console.log("Edge: detecção já ligada, desligar e religar, iframe, HLS, DASH, MP4 parcial, WebM, filtros, envio, isolamento e limpeza OK.");
    } finally {
        await browser?.close();
        server.close();
        fs.rmSync(ext, { recursive: true, force: true });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
