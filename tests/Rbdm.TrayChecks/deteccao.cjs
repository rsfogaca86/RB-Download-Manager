// Uso: node tests/Rbdm.TrayChecks/deteccao.cjs chrome|edge, com playwright-core no NODE_PATH.
// Parte da extensão publicada na 0.5.28, em que a detecção era opcional e nunca foi ativada, e troca os arquivos da pasta
// como o RBDM faz. A detecção precisa entrar ligada, sem clique e sem o navegador desativar a extensão pela permissão nova.
// A troca com o navegador fechado não dá para testar aqui: o Chromium descarta ao fechar o que foi carregado por depuração.
// Nesse caso vale a regra dele para extensão de pasta (CheckPermissionsIncrease): local confiável, sem bloqueio.
const { chromium } = require("playwright-core");
const { execFileSync } = require("node:child_process");
const assert = require("node:assert/strict");
const fs = require("node:fs"), http = require("node:http"), os = require("node:os"), path = require("node:path");

const name = process.argv[2], root = path.resolve(__dirname, "../..");
const executablePath = name === "chrome" ? "C:/Program Files/Google/Chrome/Application/chrome.exe" :
    "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe";
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-deteccao-"));
const server = http.createServer((req, res) => {
    res.setHeader("Content-Type", req.url.startsWith("/v.mp4") ? "video/mp4" : "text/html");
    res.end(req.url.startsWith("/v.mp4") ? "data" : "<video></video>");
});
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

function place(folder, read) {
    fs.mkdirSync(folder, { recursive: true });
    for (const file of read("")) fs.writeFileSync(path.join(folder, file), read(file));
    // Sem ponte nestes testes: o perfil descartável não pode falar com o RBDM da pessoa.
    const code = path.join(folder, "background.js");
    fs.writeFileSync(code, fs.readFileSync(code, "utf8").replaceAll("api.runtime.sendNativeMessage(", "(async () => ({ ok: false, message: '' }))("));
}
const git = (...args) => execFileSync("git", args, { cwd: root });
const old = file => !file ? [...git("ls-tree", "--name-only", "v0.5.28:extensions/shared").toString().trim().split("\n"), "manifest.json"] :
    git("show", "v0.5.28:extensions/" + (file === "manifest.json" ? "chromium/" : "shared/") + file);
const current = file => {
    if (!file) return [...fs.readdirSync(path.join(root, "extensions/shared")), "manifest.json"];
    if (file !== "manifest.json") return fs.readFileSync(path.join(root, "extensions/shared", file));
    // Antes de nova-versao.ps1 o número ainda é o antigo; aqui a troca precisa ser vista como versão nova.
    return JSON.stringify({ ...JSON.parse(fs.readFileSync(path.join(root, "extensions/chromium/manifest.json"))), version: "9.9.9" });
};

async function open(profile) {
    const context = await chromium.launchPersistentContext(profile, { executablePath, headless: true,
        args: ["--headless=new", "--enable-unsafe-extension-debugging"], ignoreDefaultArgs: ["--disable-extensions"] });
    context.setDefaultTimeout(8000);
    return context;
}
async function install(context, folder) {
    const settings = await context.newPage();
    await settings.goto("chrome://extensions");
    await settings.evaluate(() => chrome.developerPrivate.updateProfileConfiguration({ inDeveloperMode: true }));
    await settings.close();
    const loaded = context.waitForEvent("serviceworker");
    const cdp = await context.browser().newBrowserCDPSession();
    await cdp.send("Extensions.loadUnpacked", { path: folder });
    return loaded;
}
async function state(context) {
    const settings = await context.newPage();
    await settings.goto("chrome://extensions");
    const list = await settings.evaluate(() => chrome.developerPrivate.getExtensionsInfo({ includeDisabled: true }));
    await settings.close();
    const own = list.find(item => item.name === "RB Download Manager");
    return { version: own.version, state: own.state, location: own.location, reasons: Object.entries(own.disableReasons).filter(([, v]) => v === true).map(([k]) => k) };
}
async function arrow(context) {
    const page = await context.newPage();
    await page.goto(`http://127.0.0.1:${server.address().port}/`);
    await page.evaluate(() => fetch("/v.mp4"));
    const shown = await page.locator("#rbdm-video").waitFor({ state: "attached", timeout: 4000 }).then(() => true, () => false);
    await page.close();
    return shown;
}
const enabled = { version: "9.9.9", state: "ENABLED", location: "UNPACKED", reasons: [] };

(async () => {
    try {
        await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
        // Instalação nova.
        let folder = path.join(temp, "nova"), context = await open(path.join(temp, "perfil-nova"));
        place(folder, current);
        try {
            await install(context, folder);
            await wait(600);
            assert.deepEqual(await state(context), enabled);
            assert.ok(await arrow(context), "Instalação nova sem a seta");
        } finally { await context.close(); }
        console.log(name, "instalação nova: detecção ligada sem clique: OK");

        // Atualização com o navegador aberto: a extensão se recarrega.
        folder = path.join(temp, "aberta");
        context = await open(path.join(temp, "perfil-aberta"));
        place(folder, old);
        try {
            const worker = await install(context, folder);
            await wait(600);
            assert.equal((await state(context)).version, "0.5.28");
            assert.ok(!await arrow(context), "A 0.5.28 não deveria detectar sem o clique");
            place(folder, current);
            const reloaded = context.waitForEvent("serviceworker");
            await worker.evaluate(() => { void followFolder(); });
            await reloaded;
            await wait(1000);
            assert.deepEqual(await state(context), enabled);
            assert.ok(await arrow(context), "Atualização com o navegador aberto sem a seta");
        } finally { await context.close(); }
        console.log(name, "0.5.28 atualizada com o navegador aberto: OK");

        // Firefox atualizado: o acesso novo não é concedido. Simulado com a permissão ainda opcional.
        folder = path.join(temp, "sem-acesso");
        context = await open(path.join(temp, "perfil-sem-acesso"));
        place(folder, current);
        const file = path.join(folder, "manifest.json"), { host_permissions, ...manifest } = JSON.parse(fs.readFileSync(file));
        fs.writeFileSync(file, JSON.stringify({ ...manifest, optional_host_permissions: host_permissions }));
        try {
            const worker = await install(context, folder);
            await wait(1200);
            const panels = () => context.pages().filter(page => page.url().endsWith("/popup.html"));
            assert.equal(panels().length, 1, "O painel não abriu para pedir o acesso");
            await panels()[0].getByText("Falta permitir o acesso aos sites").waitFor();
            await panels()[0].getByRole("button", { name: "Ativar detecção" }).waitFor();
            await worker.evaluate(() => offerDetection());
            await wait(500);
            assert.equal(panels().length, 1, "O painel abriu mais de uma vez");
        } finally { await context.close(); }
        console.log(name, "sem o acesso aos sites: painel aberto uma única vez: OK");
    } finally {
        server.close();
        await wait(500);
        fs.rmSync(temp, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
