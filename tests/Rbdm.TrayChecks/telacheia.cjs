// Uso: node telacheia.cjs [chrome|edge]. Exige playwright-core no NODE_PATH.
// A seta some com o vídeo em tela cheia e volta depois: pedido pelo próprio vídeo, ou pela página que contém um player de
// outro endereço, caso em que o quadro não fica sabendo pelo document.fullscreenElement.
const { chromium } = require("playwright-core");
const fs = require("fs"), http = require("http"), os = require("os"), path = require("path");
const clip = require("./clip.cjs");
const root = path.resolve(__dirname, "../.."), temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-cheia-"));
const server = http.createServer((req, res) => {
    if (req.url === "/v.mp4") return res.setHeader("content-type", "video/mp4").end(clip(1280, 720, 65));
    res.setHeader("content-type", "text/html").end(req.url === "/fora"
        ? `<iframe id="quadro" src="http://localhost:${server.address().port}/player" allow="fullscreen" style="width:800px;height:500px"></iframe>`
        : `<video src="/v.mp4" style="width:640px;height:360px"></video><script>fetch("/v.mp4")</script>`);
});
(async () => {
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    const extension = path.join(temp, "extensao");
    fs.cpSync(path.join(root, "extensions/shared"), extension, { recursive: true });
    fs.copyFileSync(path.join(root, "extensions/chromium/manifest.json"), path.join(extension, "manifest.json"));
    const browser = await chromium.launchPersistentContext(path.join(temp, "perfil"), { headless: true, ignoreDefaultArgs: ["--disable-extensions"],
        executablePath: process.argv[2] === "chrome" ? "C:/Program Files/Google/Chrome/Application/chrome.exe" : "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        args: ["--headless=new", "--enable-unsafe-extension-debugging"] });
    try {
        const cdp = await browser.browser().newBrowserCDPSession(), ready = browser.waitForEvent("serviceworker");
        await cdp.send("Extensions.loadUnpacked", { path: extension });
        await ready;
        await new Promise(resolve => setTimeout(resolve, 600));
        const page = await browser.newPage(), site = `http://127.0.0.1:${server.address().port}`;
        async function round(text, frame, enter) {
            const icon = frame.locator("#rbdm-video #trigger");
            await icon.waitFor({ state: "visible", timeout: 8000 });
            await page.bringToFront();
            await enter();
            await icon.waitFor({ state: "hidden", timeout: 2500 }).catch(() => { throw Error(text + ": a seta continuou em tela cheia"); });
            await page.waitForTimeout(1500);
            if (await icon.isVisible()) throw Error(text + ": a seta voltou durante a tela cheia");
            await page.evaluate(() => document.exitFullscreen());
            await icon.waitFor({ state: "visible", timeout: 2500 });
            console.log(text + ": some em tela cheia e volta depois: OK");
        }
        await page.goto(site + "/player");
        await round("Vídeo da página", page, () => page.evaluate(() => document.querySelector("video").requestFullscreen()));
        await page.goto(site + "/fora");
        await round("Player incorporado", page.frameLocator("#quadro"), () => page.evaluate(() => document.querySelector("#quadro").requestFullscreen()));
    } finally { await browser.close(); server.close(); fs.rmSync(temp, { recursive: true, force: true, maxRetries: 5 }); }
})().catch(error => { console.error(error.message); process.exitCode = 1; server.close(); });
