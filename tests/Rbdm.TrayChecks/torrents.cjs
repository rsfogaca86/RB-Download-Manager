// Uso: node tests/Rbdm.TrayChecks/torrents.cjs, com playwright-core no NODE_PATH. Edge isolado, servidor local e ponte simulada.
// Clique em magnet (também dentro de iframe), .torrent de site com login, página de login no lugar do arquivo e captura desligada.
const { chromium } = require("playwright-core");
const assert = require("node:assert/strict");
const fs = require("node:fs"), http = require("node:http"), os = require("node:os"), path = require("node:path");

const magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Teste";
const torrent = Buffer.concat([Buffer.from("d8:announce3:abc4:infod6:lengthi1e4:name1:a12:piece lengthi16384e6:pieces20:"), Buffer.alloc(20, 200), Buffer.from("ee")]);
const server = http.createServer((req, res) => {
    const route = req.url.split("?")[0];
    if (route === "/baixar" || route === "/expirado") {
        const signed = req.headers.cookie?.includes("sessao=1") && route === "/baixar";
        res.setHeader("Content-Type", "application/x-bittorrent");
        res.setHeader("Content-Disposition", 'attachment; filename="lista.torrent"');
        return res.end(signed ? torrent : "<html>Entre na sua conta</html>");
    }
    res.setHeader("Content-Type", "text/html; charset=utf-8");
    if (route === "/") res.setHeader("Set-Cookie", "sessao=1; HttpOnly; SameSite=Lax; Path=/");
    res.end(route === "/quadro" ? `<a href="${magnet}&tr=quadro">No quadro</a>` :
        `<a id="m" href="${magnet}"><b>Magnet</b></a> <a id="t" href="/baixar?id=7">Arquivo</a> <a id="x" href="/expirado">Expirado</a><iframe src="/quadro"></iframe>`);
});

(async () => {
    const ext = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-torrents-"));
    const folders = [ext];
    let browser;
    try {
        const root = path.resolve(__dirname, "../../extensions");
        fs.cpSync(path.join(root, "shared"), ext, { recursive: true });
        const manifest = JSON.parse(fs.readFileSync(path.join(root, "chromium/manifest.json")));
        const firefox = JSON.parse(fs.readFileSync(path.join(root, "firefox/manifest.json")));
        assert.deepEqual(firefox.content_scripts, manifest.content_scripts);
        delete manifest.key;
        fs.writeFileSync(path.join(ext, "manifest.json"), JSON.stringify(manifest));
        await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
        const origin = "http://127.0.0.1:" + server.address().port;
        // Downloads do próprio navegador, sem o desvio do Playwright: só assim a extensão é consultada antes de salvar.
        const profile = path.join(ext, "../", path.basename(ext) + "-perfil"), saved = path.join(profile, "salvos");
        folders.push(profile);
        fs.mkdirSync(path.join(profile, "Default"), { recursive: true });
        fs.mkdirSync(saved);
        fs.writeFileSync(path.join(profile, "Default/Preferences"), JSON.stringify({ download: { default_directory: saved, prompt_for_download: false } }));
        browser = await chromium.launchPersistentContext(profile, {
            executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true,
            args: ["--headless=new", "--disable-extensions-except=" + ext, "--load-extension=" + ext], ignoreDefaultArgs: ["--disable-extensions"]
        });
        browser.setDefaultTimeout(6000);
        const worker = browser.serviceWorkers()[0] || await browser.waitForEvent("serviceworker");
        await worker.evaluate(() => {
            globalThis.sent = [];
            chrome.runtime.sendNativeMessage = async (_, command) => {
                if (!["add", "torrent"].includes(command.command)) return { ok: true, message: "" };
                sent.push(JSON.parse(JSON.stringify(command)));
                return command.command === "add" ? { ok: false, message: "recusado" } : { ok: true, message: "enviado" };
            };
        });
        const count = async n => { for (let i = 0; i < 60; i++) { if (await worker.evaluate(() => sent.length) >= n) break; await new Promise(r => setTimeout(r, 100)); }
            return worker.evaluate(() => sent); };
        await (await browser.browser().newBrowserCDPSession()).send("Browser.setDownloadBehavior", { behavior: "default" });
        const page = await browser.newPage();
        await page.goto(origin);
        await page.locator("#m b").click();
        assert.deepEqual(await count(1), [{ command: "torrent", url: magnet }]);
        await page.frameLocator("iframe").locator("a").click();
        assert.equal((await count(2))[1].url, magnet + "&tr=quadro");
        // Clique feito por um script da página não abre nada.
        await page.evaluate(() => {
            // Neste computador o magnet pode já ter dono: sem isto, o navegador perguntaria se abre o programa e travaria a página.
            addEventListener("click", event => event.preventDefault(), { once: true });
            document.querySelector("#m").click();
        });
        await page.waitForTimeout(300);
        assert.equal((await count(0)).length, 2, "clique simulado pela página");
        // Mínimo de tamanho não vale para .torrent; o arquivo chega com a sessão do site.
        await worker.evaluate(() => chrome.storage.local.set({ minimumMiB: 5 }));
        await page.locator("#t").click();
        const file = (await count(3))[2];
        assert.equal(file.command, "torrent");
        assert.deepEqual(Buffer.from(file.torrent, "base64"), torrent);
        // Página de login no lugar do torrent: nada de conteúdo errado; tenta pelo endereço e, recusado, fica com o navegador.
        await page.locator("#x").click();
        assert.equal((await count(4))[3].command, "add");
        for (let i = 0; i < 40 && !fs.existsSync(path.join(saved, "lista.torrent")); i++) await page.waitForTimeout(100);
        assert.equal(fs.readFileSync(path.join(saved, "lista.torrent"), "utf8"), "<html>Entre na sua conta</html>", "o navegador fica com o arquivo");
        assert.equal(fs.readdirSync(saved).length, 1, "o torrent enviado ao RBDM não fica salvo pelo navegador");
        const popup = await browser.newPage();
        await popup.goto(new URL("popup.html", worker.url()).href);
        await popup.locator("#url").fill(magnet);
        await popup.locator("#send button").click();
        assert.equal((await count(5))[4].command, "torrent");
        // Menu de contexto e painel: a sessão da janela normal vale só para ela, nunca para a anônima.
        const [own, hidden] = await worker.evaluate(async url => {
            await send({ command: "add", url, filename: "a.torrent" }, false);
            await send({ command: "add", url, filename: "a.torrent" }, true);
            return sent.splice(5).map(x => x.command);
        }, origin + "/baixar?x=.torrent");
        assert.deepEqual([own, hidden], ["torrent", "add"], "sessão na janela anônima");
        // Captura desligada: o clique é do navegador.
        await worker.evaluate(() => chrome.storage.local.set({ automatic: false }));
        await page.waitForTimeout(200);
        await page.locator("#m b").click();
        await page.waitForTimeout(400);
        assert.equal((await count(0)).length, 5, "captura desligada");
        console.log("Torrents no navegador: magnet, iframe, .torrent com login, resposta errada, painel e captura desligada OK.");
    } finally {
        await browser?.close();
        server.close();
        server.closeAllConnections();
        for (const folder of folders) fs.rmSync(folder, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
