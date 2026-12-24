// Uso: node navegadores.cjs chrome|edge|firefox [pasta para capturas de tela] [--anonima]
// Com --anonima, o roteiro roda numa janela anônima de verdade, com a extensão liberada como a pessoa faria.
// Perfil descartável, ponte simulada, página do YouTube simulada e cookies falsos. Chrome e Edge usam playwright-core;
// o Firefox usa WebDriver BiDi direto. Cobre: lista imediata sem conta, conta opcional, Premium, captura, Alt + clique e,
// no Chrome e no Edge, a troca de versão sozinha com o YouTube aberto (leva cerca de um minuto).
const fs = require("fs"), http = require("http"), os = require("os"), path = require("path");
const { spawn } = require("child_process");
const clip = require("./clip.cjs");
const hidden = process.argv.includes("--anonima");
const [name, shots] = process.argv.slice(2).filter(a => a !== "--anonima");
const root = path.resolve(__dirname, "../..");
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-" + name + "-"));
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const check = (ok, text) => { if (!ok) throw Error(text); };
// O que o player do YouTube informa à página: resoluções, idiomas e um formato Premium que só a conta consegue baixar.
function fakePlayer() {
    const picture = (itag, height, codec, label = height + "p") => ({ itag, height, width: height * 16 / 9, fps: 30, bitrate: height * 1000,
        mimeType: `video/${codec.startsWith("avc1") ? "mp4" : "webm"}; codecs="${codec}"`, contentLength: "200000000", qualityLabel: label });
    const sound = (itag, language, tags, type = "mp4") => ({ itag, bitrate: 128000, contentLength: "1000000", xtags: btoa(tags).replace(/=+$/, ""),
        mimeType: `audio/${type}; codecs="${type === "mp4" ? "mp4a.40.2" : "opus"}"`, audioTrack: { id: language } });
    const adaptiveFormats = [picture(356, 1080, "vp9", "1080p Premium"), picture(248, 1080, "vp9"), picture(137, 1080, "avc1.640028"), picture(136, 720, "avc1.4d401f")];
    for (const [id, tags] of [["en.4", "acont original lang en"], ["pt-BR.3", "acont dubbed lang pt-BR"], ["ja.3", "acont dubbed lang ja"]])
        adaptiveFormats.push(sound(140, id, tags), sound(251, id, tags, "webm"));
    // O download em si é conferido em captura.cjs. Aqui o player invisível recusa, para conferir o aviso e a nova tentativa.
    const refused = { status: "LOGIN_REQUIRED", reason: "Confirme que você não é um robô" };
    Object.assign(document.querySelector("#movie_player"), { loadVideoById() {}, getPlayerResponse: () => ({ videoDetails: { videoId: "AAAAAAAAAAA", title: "Teste" },
        playabilityStatus: window === top ? { status: "OK" } : refused, streamingData: { adaptiveFormats } }) });
}
const video = "https://www.youtube.com/watch?v=AAAAAAAAAAA";
const page = '<!doctype html><body style="margin:0"><div id="movie_player" style="position:relative;width:900px;height:600px;background:#222"><video></video></div><script>(' + fakePlayer + ')()</script>';
const cookies = ["LOGIN_INFO", "SAPISID", "ST-abc"];

// Substitui só a chamada à ponte. O restante da extensão é o código publicado.
async function stub(host, command) {
    // A lista da página precisa aparecer antes desta resposta.
    if (command.command === "formats") await new Promise(resolve => setTimeout(resolve, 1200));
    if (command.command === "add") {
        const last = new URL(command.url).pathname;
        (globalThis.asked ??= []).push(last);
        return last === "/take.bin" && command.automatic && command.client ? { ok: true, message: "Confirme." } :
            last === "/alt.bin" ? { ok: false, bypass: true, message: "Baixando pelo navegador." } : { ok: false, message: "Recusado." };
    }
    const names = (command.session || []).map(c => c.name + "@" + c.domain).sort().join();
    if (command.command === "video") return { ok: true, message: JSON.stringify({ ...command, session: names }) };
    if (command.command !== "formats") return { ok: false, message: "" };
    if (!names) return { ok: false, needsSignIn: true, message: "Confirme." };
    const item = (height, format, ext, premium) => ({ height, width: height * 16 / 9, fps: 30, format, ext, bytes: 3e8,
        language: "pt-BR", videoBytes: 2e8, videoExt: ext, premium });
    return { ok: true, account: true, title: "Teste", formats: [item(1080, "137+140-1", "mp4", false),
        item(1080, "356+251-1", "webm", true), item(720, "136+140-1", "mp4", false)],
        tracks: [["pt-BR", false, 1], ["en", true, 2], ["ja", false, 3]].flatMap(([language, original, n]) => [
            { language, original, id: "140-" + n, ext: "m4a", bytes: 1e6 }, { language, original, id: "251-" + n, ext: "webm", bytes: 1e6 }]) };
}

function build(family, account) {
    const target = path.join(temp, account ? "com-conta" : "sem-conta");
    fs.cpSync(path.join(root, "extensions/shared"), target, { recursive: true });
    const manifest = JSON.parse(fs.readFileSync(path.join(root, "extensions", family, "manifest.json")));
    if (account) {
        manifest.permissions.push("cookies");
        delete manifest.optional_permissions;
        if (family === "firefox")
            manifest.browser_specific_settings.gecko.data_collection_permissions = { required: ["authenticationInfo"] };
    }
    fs.writeFileSync(path.join(target, "manifest.json"), JSON.stringify(manifest));
    const file = path.join(target, "background.js"), code = fs.readFileSync(file, "utf8");
    const changed = code.replaceAll("await api.runtime.sendNativeMessage(", "await stub(");
    check(changed !== code, "ponte não simulada");
    fs.writeFileSync(file, changed + "\n" + stub);
    // A página de controle recebe do RBDM simulado o pedido de liberar janelas anônimas.
    const control = path.join(target, "controle.js");
    fs.writeFileSync(control, fs.readFileSync(control, "utf8").replace('await native("checkin")', '{ ok: true, order: "private", message: version }'));
    return target;
}

const data = Buffer.alloc(3 * 1024 * 1024, 71), cut = new Set();
const server = http.createServer((req, res) => {
    if (req.url === "/v.mp4") return res.setHeader("content-type", "video/mp4").end(clip(720, 1280, 65));
    if (req.url === "/player") return res.setHeader("content-type", "text/html").end("<video></video>");
    if (!req.url.endsWith(".bin")) return res.setHeader("content-type", "text/html").end(["take", "alt", "refuse"]
        .map(id => `<a id="${id}" href="/${id}.bin" style="display:block;height:40px">${id}</a>`).join(""));
    res.writeHead(200, { "content-type": "application/octet-stream", "content-length": data.length,
        "content-disposition": `attachment; filename="${req.url.slice(1)}"` });
    let sent = 0;
    const timer = setInterval(() => {
        res.write(data.subarray(sent, sent += 131072));
        if (sent >= data.length) { clearInterval(timer); res.end(); }
    }, 60);
    res.once("close", () => { clearInterval(timer); if (sent < data.length) cut.add(req.url); });
});

// O mesmo roteiro nos três navegadores: eval roda na página e click produz um clique real.
const panel = 'document.querySelector("#rbdm-video")?.shadowRoot';
async function until(driver, expression, text) {
    for (let i = 0; i < 60; i++) {
        const value = await driver.eval(expression).catch(() => null);
        if (value) return value;
        await wait(150);
    }
    throw Error(text + ": " + await driver.eval(panel + "?.querySelector('#choices').innerText").catch(() => ""));
}
async function press(driver, element) {
    const [x, y] = JSON.parse(await until(driver, `(() => { const r = (${element})?.getBoundingClientRect();
        return r?.width ? JSON.stringify([r.x + r.width / 2, r.y + r.height / 2]) : null; })()`, "Sem " + element));
    await driver.click(Math.round(x), Math.round(y));
}
const button = text => `[...${panel}.querySelectorAll("#choices button")].find(b => b.textContent.includes(${JSON.stringify(text)}))`;

const labels = `[...${panel}.querySelectorAll("#choices div button")].map(b => b.textContent).join("|")`;
const footer = `${panel}.querySelector("#extra").innerText`;
async function immediate(driver) {
    await driver.goto(video);
    await press(driver, panel + '?.querySelector("#trigger")');
    const first = await until(driver, labels, "Lista imediata");
    check(/^1080pAté [^|]*\|720pAté [^|]*$/.test(first), "Resoluções da página: " + first);
    const languages = await driver.eval(`[...${panel}.querySelectorAll("option")].map(o => o.textContent).join("|")`);
    check(languages === "Português (Brasil)|Inglês · Original|Japonês", "Idiomas da página: " + languages);
}
async function withoutAccount(driver) {
    // Recém-instalada, sem nenhum clique no painel: a seta já aparece em outros sites.
    await driver.goto(`http://127.0.0.1:${server.address().port}/player`);
    await driver.eval(`fetch("/v.mp4").then(() => true)`);
    await until(driver, `Boolean(document.querySelector("#rbdm-video"))`, "Detecção não veio ligada");
    await press(driver, panel + '?.querySelector("#trigger")');
    const quality = await until(driver, `${panel}.querySelector("#choices button")?.innerText`, "Qualidade do vídeo");
    check(/^720p\s*720×1280 · MP4 · 1:05 · sem\sáudio/.test(quality), "Qualidade: " + quality);
    console.log(name, "detecção em outros sites ligada desde a instalação, com a resolução na lista: OK");
    await immediate(driver);
    await until(driver, `/^Opcional: conecte sua conta/.test(${footer})`, "Convite opcional");
    if (shots) await driver.shot(path.join(shots, name + "-sem-conta.png"));
    for (const text of ["720p", "Tentar de novo"]) {
        await press(driver, button(text));
        await until(driver, `/não liberou este vídeo: Confirme/.test(${panel}.querySelector("#choices").innerText) && Boolean(${button("Tentar de novo")})`, "Recusa do YouTube");
    }
    check(!await driver.eval(`Boolean(${button("conta")}) || document.querySelectorAll("iframe").length > 0`), "Conta oferecida sem ajudar, ou quadro esquecido");
    await immediate(driver);
    await press(driver, `${panel}.querySelector("#extra button")`);
    await driver.popup();
    await dragging(driver);
    console.log(name, "resoluções e idiomas na hora, sem conta; conectar é opcional: OK");
}
// Arrastar o ícone: segue o mouse, não abre a lista ao soltar, não sai do player e continua no lugar depois de recarregar.
async function dragging(driver) {
    const spot = async () => JSON.parse(await until(driver, `(() => { const r = ${panel}?.querySelector("#trigger").getBoundingClientRect();
        return r?.width ? JSON.stringify([r.x + r.width / 2, r.y + r.height / 2]) : null; })()`, "Ícone"));
    const near = ([x, y], [a, b], text) => check(Math.hypot(x - a, y - b) < 4, text + ": " + [x, y, a, b].map(Math.round));
    const closed = () => driver.eval(`${panel}.querySelector("#panel").hidden`);
    async function opens(right, bottom, text) {
        await press(driver, panel + '.querySelector("#trigger")');
        await until(driver, `${panel}.querySelector("#choices button")?.innerText`, text + ": lista");
        await wait(350);
        const [left, top, r, b, w, h] = JSON.parse(await driver.eval(`(() => { const p = ${panel}.querySelector("#panel").getBoundingClientRect();
            return JSON.stringify([p.left, p.top, p.right, p.bottom, p.width, p.height]); })()`));
        const [x, y] = await spot();
        check(left >= 0 && top >= 0 && r <= right && b <= bottom && w > 200 && h > 100, text + ": lista fora do player " + [left, top, r, b].map(Math.round));
        check(r <= x - 21 || left >= x + 21 || b <= y - 21 || top >= y + 21, text + ": lista por cima do ícone");
    }
    await driver.goto(video);
    near(await spot(), [865, 75], "Lugar de sempre");
    await driver.drag([865, 75], [200, 520]);
    near(await spot(), [200, 520], "Ícone arrastado");
    check(await closed(), "Soltar abriu a lista");
    await opens(900, 600, "Embaixo, à esquerda");
    if (shots) await driver.shot(path.join(shots, name + "-arrastado.png"));
    await driver.drag([200, 520], [450, 300]);
    await wait(350);
    near(await spot(), [450, 300], "Arrastado com a lista aberta");
    await press(driver, panel + '.querySelector("header button")');
    await driver.drag([450, 300], [451, 302]);
    check(!await closed(), "Clique com a mão tremida não abriu a lista");
    await press(driver, panel + '.querySelector("header button")');
    await driver.drag([450, 300], [990, 690]);
    near(await spot(), [873, 573], "Limite do player");
    await wait(200);
    await driver.goto(video);
    await wait(400);
    near(await spot(), [873, 573], "Lugar guardado");
    await opens(900, 600, "Canto de baixo");
    await driver.goto(`http://127.0.0.1:${server.address().port}/player`);
    await driver.eval(`Object.assign(document.querySelector("video").style, { width: "800px", height: "500px" }); fetch("/v.mp4").then(() => true)`);
    await until(driver, `Boolean(document.querySelector("#rbdm-video"))`, "Ícone em outro site");
    await wait(1500);
    const [x, y] = await spot();
    check(x > 740 && x < 808 && y > 440 && y < 508, "Mesmo lugar em outro site: " + [x, y].map(Math.round));
    await driver.drag([x, y], [100, 250]);
    near(await spot(), [100, 250], "Arrastado em outro site");
    await opens(1000, 700, "Outro site");
    console.log(name, "ícone arrastado com o mouse no YouTube e em outro site, sem abrir a lista e com o lugar guardado: OK");
}
async function listing(driver) {
    await driver.cookies();
    await immediate(driver);
    const all = await until(driver, `(t => t.includes("Premium") && t)(${labels})`, "Premium com conta");
    check(/^1080pAté [^|]*\|1080p PremiumWEBM[^|]*\|720pAté /.test(all), "Resoluções: " + all);
    check(/Formatos Premium incluídos/.test(await driver.eval(footer)), "Rodapé");
    if (shots) await driver.shot(path.join(shots, name + "-lista.png"));
    await driver.eval(`(() => { const s = ${panel}.querySelector("select"); s.value = "en"; s.dispatchEvent(new Event("change")); })()`);
    await press(driver, button("1080p Premium"));
    const reply = `(t => t.startsWith("{") && t)(${panel}.querySelector("#choices p").textContent)`;
    const sent = JSON.parse(await until(driver, reply, "Envio"));
    check(sent.video.format === "356+251-2" && sent.video.premium && sent.video.language === "en" && sent.video.ext === "webm" &&
        sent.session === "LOGIN_INFO@.youtube.com,SAPISID@.youtube.com", "Pedido: " + JSON.stringify(sent));
    // Resolução comum, mesmo com conta: segue na hora pelo player, sem esperar a consulta dos formatos Premium.
    await immediate(driver);
    await press(driver, button("720p"));
    await until(driver, `/não liberou este vídeo: Confirme/.test(${panel}.querySelector("#choices").innerText)`, "Resolução comum com conta");
    console.log(name, "Premium com conta, idioma e sessão só do YouTube; resolução comum sem consulta: OK");
}

async function chromium(family) {
    const playwright = require("playwright-core").chromium;
    const executablePath = family === "chrome" ? "C:/Program Files/Google/Chrome/Application/chrome.exe" :
        "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe";
    async function run(account, prompt, steps) {
        const profile = path.join(temp, "perfil-" + account), saved = path.join(temp, "baixados-" + account);
        fs.mkdirSync(path.join(profile, "Default"), { recursive: true });
        fs.mkdirSync(saved);
        fs.writeFileSync(path.join(profile, "Default/Preferences"), JSON.stringify({
            download: { prompt_for_download: prompt, default_directory: saved }, savefile: { default_directory: saved } }));
        const context = await playwright.launchPersistentContext(profile, { executablePath, headless: true, viewport: { width: 1000, height: 700 },
            args: ["--headless=new", "--enable-unsafe-extension-debugging"], ignoreDefaultArgs: ["--disable-extensions"] });
        try {
            const cdp = await context.browser().newBrowserCDPSession();
            // O Playwright troca o comportamento de download; volta ao do navegador para valer a preferência do perfil.
            await cdp.send("Browser.setDownloadBehavior", { behavior: "default" });
            // Condição de uso real: sem o Modo do desenvolvedor, o Chrome desativa a extensão quando ela se recarrega.
            const settings = await context.newPage();
            await settings.goto("chrome://extensions");
            await settings.evaluate(() => chrome.developerPrivate.updateProfileConfiguration({ inDeveloperMode: true }));
            await settings.close();
            const loaded = context.waitForEvent("serviceworker");
            await cdp.send("Extensions.loadUnpacked", { path: build("chromium", account) });
            let worker = await loaded;
            await wait(600);
            if (hidden) {
                const { driver, find } = await anonymous(context, cdp, worker, account);
                await steps(driver, find, saved, { context });
                return;
            }
            const tab = await context.newPage();
            await tab.route("https://www.youtube.com/**", r => r.fulfill({ contentType: "text/html", body: page }));
            const driver = {
                goto: url => tab.goto(url), eval: code => tab.evaluate(code), click: (x, y) => tab.mouse.click(x, y),
                drag: async (from, to) => { await tab.mouse.move(...from); await tab.mouse.down(); await tab.mouse.move(...to, { steps: 8 }); await tab.mouse.up(); },
                shot: file => tab.screenshot({ path: file }),
                cookies: () => context.addCookies(cookies.map(name => ({ name, value: "falso", domain: ".youtube.com", path: "/", secure: true }))),
                popup: async () => {
                    let opened;
                    for (let i = 0; i < 40 && !opened; i++, await wait(100)) opened = context.pages().find(p => p.url().endsWith("/popup.html"));
                    check(opened, "Painel não abriu");
                    await opened.getByRole("button", { name: "Conectar conta do YouTube" }).waitFor({ timeout: 4000 });
                    if (shots) await opened.screenshot({ path: path.join(shots, name + "-painel.png") });
                    // A permissão real exige uma pessoa: daqui em diante é o que o painel faz depois do aceite.
                    await Promise.all([opened.waitForEvent("close"), opened.evaluate(() => { void backToVideo(); })]);
                    await until(driver, `!${panel}.querySelector("#panel").hidden && ${labels}.includes("720p")`, "Volta ao vídeo");
                }
            };
            const find = async file => (await worker.evaluate(() => chrome.downloads.search({}))).find(d => d.url.endsWith("/" + file));
            await steps(driver, find, saved, { worker, context, tab });
        } finally { await context.close(); }
    }
    const site = `http://127.0.0.1:${server.address().port}/`;
    // Libera a extensão pela página do navegador e conduz uma janela anônima. O Playwright não enxerga essa janela.
    async function anonymous(context, cdp, worker, account) {
        check(!await worker.evaluate(() => chrome.extension.isAllowedIncognitoAccess()), "Já estava liberada");
        const id = new URL(worker.url()).host, normal = await context.newPage();
        await normal.route("https://www.youtube.com/**", r => r.fulfill({ contentType: "text/html", body: page }));
        await normal.goto(video);
        await normal.locator("#rbdm-video").waitFor({ state: "attached" });
        const calls = new Map(), events = [];
        let next = 0;
        cdp.on("Target.receivedMessageFromTarget", ({ message }) => {
            const reply = JSON.parse(message);
            if (reply.id) { calls.get(reply.id)?.(reply); calls.delete(reply.id); } else events.forEach(run => run(reply));
        });
        await worker.evaluate(() => chrome.windows.create({ incognito: true, url: "about:blank#anonima", width: 1000, height: 800 }));
        await wait(800);
        const target = (await cdp.send("Target.getTargets")).targetInfos.find(t => t.url === "about:blank#anonima");
        check(target, "Janela anônima não abriu");
        const { sessionId } = await cdp.send("Target.attachToTarget", { targetId: target.targetId, flatten: false });
        const call = async (method, params = {}) => {
            const reply = await new Promise(resolve => {
                calls.set(++next, resolve);
                void cdp.send("Target.sendMessageToTarget", { sessionId, message: JSON.stringify({ id: next, method, params }) });
            });
            if (reply.error) throw Error(method + ": " + reply.error.message);
            return reply.result;
        };
        events.push(({ method, params }) => {
            if (method === "Fetch.requestPaused") void call("Fetch.fulfillRequest", { requestId: params.requestId, responseCode: 200,
                responseHeaders: [{ name: "content-type", value: "text/html; charset=utf-8" }], body: Buffer.from(page).toString("base64") });
        });
        await call("Fetch.enable", { patterns: [{ urlPattern: "https://www.youtube.com/*" }] });
        await call("Page.enable");
        const driver = {
            goto: async url => { await call("Page.navigate", { url }); await until(driver, `location.href === ${JSON.stringify(url)} && document.readyState === "complete"`, "Página"); },
            eval: async code => {
                const reply = await call("Runtime.evaluate", { expression: code, awaitPromise: true, returnByValue: true });
                if (reply.exceptionDetails) throw Error(reply.exceptionDetails.text);
                return reply.result.value;
            },
            click: async (x, y) => { for (const type of ["mousePressed", "mouseReleased"])
                await call("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount: 1 }); },
            drag: async ([x, y], [a, b]) => { for (const [type, step] of [["mousePressed", 0], ["mouseMoved", .5], ["mouseMoved", 1], ["mouseReleased", 1]])
                await call("Input.dispatchMouseEvent", { type, x: x + (a - x) * step, y: y + (b - y) * step, button: "left", buttons: type === "mouseReleased" ? 0 : 1, clickCount: 1 }); },
            shot: async file => fs.writeFileSync(file.replace(".png", "-anonima.png"), Buffer.from((await call("Page.captureScreenshot")).data, "base64")),
            cookies: async () => { for (const id of cookies) await call("Network.setCookie", { name: id, value: "falso", domain: ".youtube.com", path: "/", secure: true }); },
            popup: async () => {
                let opened;
                for (let i = 0; i < 40 && !opened; i++, await wait(100)) opened = context.pages().find(p => p.url().includes("/popup.html?aba="));
                check(opened, "Painel não abriu");
                await opened.getByRole("button", { name: "Conectar conta do YouTube" }).waitFor({ timeout: 4000 });
                check(await opened.locator("#private").isHidden(), "Painel ainda pede liberação");
                await Promise.all([opened.waitForEvent("close"), opened.evaluate(() => { void backToVideo(); })]);
                await until(driver, `!${panel}.querySelector("#panel").hidden && ${labels}.includes("720p")`, "Volta ao vídeo");
            }
        };
        // Caso relatado pelo usuário: a janela anônima já está no vídeo quando a extensão é liberada.
        await driver.goto(video);
        await wait(700);
        check(await driver.eval(`document.querySelectorAll("#rbdm-video").length`) === 0, "Seta sem liberação");
        // Os dois caminhos até a opção: a página que a extensão abre sozinha e Navegadores > Liberar.
        const opened = context.waitForEvent("page", { predicate: p => /:\/\/extensions\/\?id=/.test(p.url()) || p.waitForURL(/:\/\/extensions\/\?id=/, { timeout: 5000 }).then(() => true, () => false) });
        if (account) {
            const control = await context.newPage();
            await control.goto(`chrome-extension://${id}/controle.html`).catch(() => {});
        } else {
            const guide = context.pages().find(p => p.url().endsWith("/liberar.html"));
            check(guide, "A página de liberação não abriu sozinha");
            if (shots) await guide.screenshot({ path: path.join(shots, name + "-liberar.png") });
            await guide.getByRole("button", { name: "Abrir a opção" }).click();
        }
        const settings = await opened;
        check(settings.url().endsWith("?id=" + id), "Página da opção: " + settings.url());
        const reloaded = context.waitForEvent("serviceworker");
        await settings.evaluate(id => chrome.developerPrivate.updateExtensionConfiguration({ extensionId: id, incognitoAccess: true }), id);
        worker = await reloaded;
        await wait(1500);
        check(await worker.evaluate(() => chrome.extension.isAllowedIncognitoAccess()), "Não liberou");
        // Liberar recarrega a extensão: a aba normal que já estava aberta continua com uma seta que funciona.
        await normal.locator("#rbdm-video").locator("#trigger").click();
        await normal.waitForFunction(() => document.querySelectorAll("#rbdm-video").length === 1 &&
            document.querySelector("#rbdm-video").shadowRoot.querySelector("#choices").innerText.includes("720p"), null, { timeout: 5000 });
        await normal.close();
        await worker.evaluate(() => {
            const cancel = chrome.downloads.cancel.bind(chrome.downloads);
            globalThis.canceled = [];
            chrome.downloads.cancel = id => { globalThis.canceled.push(id); return cancel(id); };
        });
        check(!context.pages().some(p => p.url().endsWith("/liberar.html")), "A página de liberação continuou aberta");
        await until(driver, `document.querySelectorAll("#rbdm-video").length === 1`, "Seta na janela anônima já aberta");
        return { driver, find: async file => (await worker.evaluate(async () => (await chrome.downloads.search({})).map(d => ({ ...d,
            asked: (globalThis.asked ?? []).includes(new URL(d.url).pathname), byUs: globalThis.canceled.includes(d.id) }))))
            .find(d => d.url.endsWith("/" + file)) };
    }
    if (hidden) {
        await run(false, true, async (driver, find) => {
            await withoutAccount(driver);
            await driver.goto(site);
            await press(driver, 'document.querySelector("#take")');
            await wait(2500);
            const taken = await find("take.bin");
            check(taken?.incognito && taken.error === "USER_CANCELED" && taken.byUs, "Captura: " + JSON.stringify(taken));
            console.log(name, "janela anônima: liberação guiada, conta opcional e captura com Salvar como ligado: OK");
        });
        await run(true, false, async (driver, find, saved, { context }) => {
            // Janela anônima sem login e conta só na janela normal: nada é enviado antes da escolha.
            await context.addCookies(cookies.map(name => ({ name, value: "falso", domain: ".youtube.com", path: "/", secure: true })));
            await immediate(driver);
            await until(driver, `/^Opcional: use a conta da janela normal/.test(${footer}) && !${labels}.includes("Premium")`, "Aviso antes da escolha");
            if (shots) await driver.shot(path.join(shots, name + "-conta-normal.png"));
            await press(driver, `${panel}.querySelector("#extra button")`);
            await press(driver, button("1080p Premium"));
            const borrowed = JSON.parse(await until(driver, `(t => t.startsWith("{") && t)(${panel}.querySelector("#choices p").textContent)`, "Envio com a conta normal"));
            check(borrowed.video.format === "356+251-1" && borrowed.session === "LOGIN_INFO@.youtube.com,SAPISID@.youtube.com", "Conta normal: " + JSON.stringify(borrowed));
            await immediate(driver);
            await until(driver, `/Formatos Premium incluídos/.test(${footer})`, "Premium com a conta normal");
            await press(driver, `${panel}.querySelector("#extra button")`);
            await until(driver, `/^Opcional: use a conta da janela normal/.test(${footer}) && !${labels}.includes("Premium")`, "Parar de usar");
            console.log(name, "janela anônima: usa a conta da janela normal só depois da escolha e para quando pedido: OK");
            await listing(driver);
            await driver.goto(site);
            for (const id of ["alt", "refuse"]) {
                await press(driver, `document.querySelector("#${id}")`);
                await wait(2600);
                const item = await find(id + ".bin");
                check(item?.incognito && item.asked && !item.byUs, id + ": " + JSON.stringify(item));
                // Sem tela, o próprio Chrome cancela qualquer download anônimo, até sem extensão: ali só dá para conferir que o RBDM devolveu.
                if (name !== "chrome") check(item.state === "complete" && fs.readFileSync(path.join(saved, id + ".bin")).equals(data), id + ": " + JSON.stringify(item));
            }
            console.log(name, "janela anônima: conta só dessa janela; Alt + clique e recusa " +
                (name === "chrome" ? "devolvidos ao navegador (gravação não conferida sem tela): OK" : "concluem no navegador: OK"));
        });
        return;
    }
    await run(false, true, async (driver, find, saved, { worker, context, tab }) => {
        await withoutAccount(driver);
        check(await worker.evaluate(() => capturing.size) === 0, "Download recusado ficou como em andamento e adiaria a troca de versão");
        // Página abrindo junto com a atualização: a segunda cópia substitui a primeira.
        await worker.evaluate(() => refreshTabs());
        await wait(2600);
        check(await driver.eval(`document.querySelectorAll("#rbdm-video").length`) === 1, "Mais de uma seta");
        // A captura de downloads não depende da detecção de vídeos.
        check(await worker.evaluate(() => detecting()), "A detecção não veio ligada");
        await worker.evaluate(() => chrome.storage.local.set({ detection: false }));
        await driver.goto(site);
        await press(driver, 'document.querySelector("#take")');
        await wait(2500);
        const taken = await find("take.bin");
        check(taken?.state === "interrupted" && taken.error === "USER_CANCELED", "Captura: " + JSON.stringify(taken));
        console.log(name, "Salvar como ligado: RBDM assume e o navegador cancela antes da janela: OK");
        // Atualização: o RBDM só troca os arquivos da pasta. Nenhum clique no navegador.
        await driver.goto(video);
        await until(driver, `document.querySelector("#rbdm-video")?.dataset.rbdm`, "Seta antes da troca");
        const manifest = path.join(temp, "sem-conta/manifest.json"), started = Date.now();
        fs.writeFileSync(manifest, JSON.stringify({ ...JSON.parse(fs.readFileSync(manifest)), version: "9.9.9" }));
        let swapped = false;
        while (!swapped && Date.now() - started < 100000) {
            await wait(1000);
            swapped = await driver.eval(`(a => a.length === 1 && a[0].dataset.rbdm === "9.9.9")([...document.querySelectorAll("#rbdm-video")])`);
        }
        check(swapped, "A versão nova não entrou sozinha: " + await driver.eval(`JSON.stringify([...document.querySelectorAll("#rbdm-video")].map(h => h.dataset.rbdm))`));
        const seconds = Math.round((Date.now() - started) / 1000);
        await immediate({ ...driver, goto: async () => {} });
        console.log(name, "versão nova entrou sozinha em", seconds, "s, com a aba do YouTube aberta: OK");
    });
    await run(true, false, async (driver, find, saved) => {
        await listing(driver);
        await driver.goto(site);
        for (const id of ["alt", "refuse"]) {
            await press(driver, `document.querySelector("#${id}")`);
            await wait(2600);
            const item = await find(id + ".bin");
            check(item?.state === "complete" && fs.readFileSync(path.join(saved, id + ".bin")).equals(data), id + ": " + JSON.stringify(item));
        }
        console.log(name, "Alt + clique e recusa: o navegador conclui o arquivo: OK");
    });
}

async function firefox() {
    async function run(account, steps) {
        const profile = path.join(temp, "perfil-" + account), saved = path.join(temp, "baixados-" + account);
        fs.mkdirSync(profile); fs.mkdirSync(saved);
        fs.writeFileSync(path.join(profile, "user.js"), Object.entries({ "browser.download.folderList": 2, "browser.download.dir": saved,
            "browser.download.useDownloadDir": true, "browser.shell.checkDefaultBrowser": false, "app.update.enabled": false,
            "datareporting.policy.dataSubmissionEnabled": false, "browser.aboutwelcome.enabled": false,
            "browser.download.always_ask_before_handling_new_types": false, "browser.privatebrowsing.autostart": hidden, "intl.accept_languages": "pt-BR" })
            .map(([key, value]) => `user_pref(${JSON.stringify(key)}, ${JSON.stringify(value)});`).join("\n"));
        // O registro que o Firefox grava quando a pessoa escolhe Permitir em janelas privativas.
        if (hidden) fs.writeFileSync(path.join(profile, "extension-preferences.json"), JSON.stringify({
            "rbdm@rbdownloadmanager.local": { permissions: ["internal:privateBrowsingAllowed"], origins: [], data_collection: [] } }));
        const child = spawn("C:/Program Files/Mozilla Firefox/firefox.exe", ["--headless", "--no-remote", "--profile", profile,
            "--remote-debugging-port", "0", "about:blank"], { stdio: ["ignore", "ignore", "pipe"] });
        let socket;
        try {
            const address = await new Promise((resolve, reject) => {
                let text = "";
                child.stderr.on("data", part => { const m = (text += part).match(/WebDriver BiDi listening on (ws:\S+)/); if (m) resolve(m[1]); });
                setTimeout(() => reject(Error("Firefox não abriu o BiDi: " + text.slice(-300))), 25000).unref();
            });
            socket = new WebSocket(address + "/session");
            await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = () => reject(Error("BiDi")); });
            let next = 0;
            const waiting = new Map();
            const send = (method, params) => new Promise((resolve, reject) => {
                waiting.set(++next, { resolve, reject, method });
                socket.send(JSON.stringify({ id: next, method, params }));
            });
            socket.onmessage = ({ data: raw }) => {
                const reply = JSON.parse(raw);
                if (reply.method === "network.beforeRequestSent" && reply.params.isBlocked)
                    return void send("network.provideResponse", { request: reply.params.request.request, statusCode: 200, reasonPhrase: "OK",
                        headers: [{ name: "content-type", value: { type: "string", value: "text/html; charset=utf-8" } }],
                        body: { type: "string", value: page } }).catch(() => {});
                const call = waiting.get(reply.id);
                if (!call) return;
                waiting.delete(reply.id);
                if (reply.type === "error") call.reject(Error(call.method + ": " + reply.message)); else call.resolve(reply.result);
            };
            await send("session.new", { capabilities: {} });
            await send("session.subscribe", { events: ["network.beforeRequestSent"] });
            await send("network.addIntercept", { phases: ["beforeRequestSent"], urlPatterns: [{ type: "pattern", protocol: "https", hostname: "www.youtube.com" }] });
            await send("webExtension.install", { extensionData: { type: "path", path: build("firefox", account) } });
            await wait(800);
            const context = (await send("browsingContext.getTree", {})).contexts[0].context;
            await send("browsingContext.setViewport", { context, viewport: { width: 1000, height: 700 } });
            const driver = {
                goto: url => send("browsingContext.navigate", { context, url, wait: "complete" }),
                eval: async code => {
                    const reply = await send("script.evaluate", { expression: code, target: { context }, awaitPromise: true });
                    if (reply.type === "exception") throw Error(reply.exceptionDetails.text);
                    return reply.result.value;
                },
                click: (x, y) => send("input.performActions", { context, actions: [{ type: "pointer", id: "mouse", actions: [
                    { type: "pointerMove", x, y }, { type: "pointerDown", button: 0 }, { type: "pointerUp", button: 0 }] }] }),
                drag: ([x, y], [a, b]) => send("input.performActions", { context, actions: [{ type: "pointer", id: "mouse", actions: [
                    { type: "pointerMove", x: Math.round(x), y: Math.round(y) }, { type: "pointerDown", button: 0 },
                    { type: "pointerMove", x: Math.round((x + a) / 2), y: Math.round((y + b) / 2), duration: 60 },
                    { type: "pointerMove", x: a, y: b, duration: 60 }, { type: "pointerUp", button: 0 }] }] }),
                shot: async file => fs.writeFileSync(file, Buffer.from((await send("browsingContext.captureScreenshot", { context })).data, "base64")),
                cookies: async () => {
                    // O BiDi grava fora da janela privativa; ali a própria página grava, como num login.
                    if (hidden) {
                        await driver.goto(video);
                        return driver.eval(cookies.map(id => `document.cookie = "${id}=falso; domain=.youtube.com; path=/; secure"`).join(";"));
                    }
                    for (const id of cookies) await send("storage.setCookie", { cookie: { name: id, value: { type: "string", value: "falso" },
                        domain: ".youtube.com", path: "/", secure: true } });
                },
                popup: async () => {
                    for (let i = 0; i < 40; i++, await wait(100))
                        if ((await send("browsingContext.getTree", {})).contexts.some(c => c.url.endsWith("/popup.html"))) return;
                    throw Error("Painel não abriu");
                }
            };
            await steps(driver, saved);
        } finally {
            socket?.close();
            child.kill();
            await wait(1200);
        }
    }
    await run(false, withoutAccount);
    await run(true, async (driver, saved) => {
        await listing(driver);
        await driver.goto(`http://127.0.0.1:${server.address().port}/`);
        for (const id of ["take", "alt", "refuse"]) {
            await press(driver, `document.querySelector("#${id}")`);
            await wait(3800);
            const file = path.join(saved, id + ".bin"), whole = fs.existsSync(file) && fs.readFileSync(file).equals(data);
            check(id === "take" ? !whole && cut.has("/take.bin") : whole, "Download " + id + ": " + fs.readdirSync(saved));
        }
        console.log(name, hidden ? "janela privativa:" : "", "captura cancela no navegador; Alt + clique e recusa concluem nele: OK");
    });
}

(async () => {
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    try { await (name === "firefox" ? firefox() : chromium(name)); }
    finally {
        server.closeAllConnections();
        server.close();
        // Só a pasta criada por este teste.
        try { fs.rmSync(temp, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 }); } catch { console.log("Sobrou", temp); }
    }
})().then(() => process.exit(0), error => { console.error(name, "FALHOU:", error.message); process.exit(1); });
