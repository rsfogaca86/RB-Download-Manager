// Confere o pacote da Chrome Web Store num Edge isolado, com a ponte simulada.
// Uso: node tests/Rbdm.TrayChecks/loja-chrome.cjs <pasta extraída do ZIP da loja>
const fs = require("fs"), os = require("os"), path = require("path"), http = require("http"), assert = require("assert");
const { chromium } = require("playwright-core");
const ext = path.resolve(process.argv[2]);
const data = Buffer.alloc(3 * 1024 * 1024, 71);

const server = http.createServer((req, res) => {
    if (!req.url.endsWith(".bin")) { res.setHeader("Content-Type", "text/html"); res.end("<p>ok</p>"); return; }
    res.setHeader("Content-Type", "application/octet-stream");
    res.setHeader("Content-Disposition", 'attachment; filename="test.bin"');
    res.setHeader("Content-Length", data.length);
    // Dura uns 2,5 s: mais que as tentativas de captura da extensão.
    let sent = 0;
    const timer = setInterval(() => {
        res.write(data.subarray(sent, sent += 65536));
        if (sent >= data.length) { clearInterval(timer); res.end(); }
    }, 50);
    res.once("close", () => clearInterval(timer));
});

async function until(what, check) {
    const limit = Date.now() + 20000;
    while (Date.now() < limit) {
        if (await check()) return;
        await new Promise(resolve => setTimeout(resolve, 100));
    }
    throw new Error("Tempo esgotado: " + what);
}

(async () => {
    const manifest = JSON.parse(fs.readFileSync(path.join(ext, "manifest.json"), "utf8"));
    assert(!manifest.content_scripts && !manifest.key && !/youtube/i.test(manifest.description), "manifesto");
    assert.deepStrictEqual(fs.readdirSync(ext).sort(),
        ["background.js", "icon.png", "manifest.json", "popup.css", "popup.html", "popup.js"]);

    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    const port = server.address().port;
    const profile = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-loja-"));
    let browser;
    try {
        browser = await chromium.launchPersistentContext(profile, {
            executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true, acceptDownloads: true,
            ignoreDefaultArgs: ["--disable-extensions"],
            args: ["--headless=new", "--disable-extensions-except=" + ext, "--load-extension=" + ext,
                "--host-resolver-rules=MAP *.googlevideo.com 127.0.0.1"]
        });
        const worker = browser.serviceWorkers()[0] ?? await browser.waitForEvent("serviceworker");
        await worker.evaluate(() => {
            globalThis.calls = [];
            chrome.runtime.sendNativeMessage = async (_, command) => { calls.push(command); return { ok: true, message: "recebido" }; };
        });
        const adds = () => worker.evaluate(() => calls.filter(c => c.command === "add"));

        const popup = await browser.newPage();
        const errors = [];
        popup.on("pageerror", error => errors.push(error.message));
        await popup.goto("chrome-extension://" + new URL(worker.url()).host + "/popup.html");
        const enviar = async url => {
            await popup.locator("#status").evaluate(s => { s.textContent = ""; });
            await popup.locator("#url").fill(url);
            await popup.locator("#send button").click();
            await until("resposta do popup", async () => !["", "Conectando…"].includes(await popup.locator("#status").innerText()));
            return popup.locator("#status").innerText();
        };
        for (const url of ["https://www.youtube.com/watch?v=aqz-KE-bpKQ", "https://youtu.be/aqz-KE-bpKQ",
            "https://m.youtube.com/playlist?list=PL123", "https://YOUTUBE.com./watch?v=aqz-KE-bpKQ"])
            assert.match(await enviar(url), /não baixa conteúdo deste site/, url);
        assert.strictEqual((await adds()).length, 0, "link do YouTube chegou à ponte");
        assert.strictEqual(await enviar("https://notyoutube.com/a.zip"), "recebido");
        assert.strictEqual((await adds()).length, 1);
        console.log("Popup OK");

        // O menu de contexto usa este mesmo envio.
        assert.strictEqual((await worker.evaluate(() => send({ command: "add", url: "https://youtu.be/aqz-KE-bpKQ" }))).ok, false);
        console.log("Envio do menu de contexto OK");

        const web = await browser.newPage();
        const baixar = url => web.goto(url).catch(error => {
            if (!/Download is starting|ERR_ABORTED/.test(error.message)) throw error;
        });
        await baixar(`http://r1.googlevideo.com:${port}/video.bin`);
        await until("download recusado", () => worker.evaluate(async () => {
            const [item] = await chrome.downloads.search({ orderBy: ["-startTime"], limit: 1 });
            return item?.url.includes("googlevideo") && item.state === "complete" && forwarding.size === 0;
        }));
        assert.strictEqual((await adds()).length, 1, "mídia do YouTube foi capturada");
        console.log("Mídia do YouTube fica no navegador OK");

        await baixar(`http://127.0.0.1:${port}/arquivo.bin`);
        await until("captura comum", async () => (await adds()).length === 2);
        const captured = (await adds())[1];
        assert.strictEqual(captured.url, `http://127.0.0.1:${port}/arquivo.bin`);
        assert.strictEqual(captured.size, data.length);
        console.log("Captura comum OK");
        assert.deepStrictEqual(errors, []);
    } finally {
        await browser?.close();
        server.close();
        fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5 });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
