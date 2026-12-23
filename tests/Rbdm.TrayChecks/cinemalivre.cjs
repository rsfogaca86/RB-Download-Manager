// Uso: node cinemalivre.cjs <pasta da extensão montada>. Página simulada; nada vai ao site.
const { chromium } = require("playwright-core");
const path = require("path");
const film = "https://api-files.sproutvideo.com/file/aa/bb/";
const page = (mode, { host = film, expires = 4102444800 } = {}) => `<title>Filme: A/B (1946) FILME ONLINE | Cinema Livre</title>
<script>window.CL_REDIRECT_APOS_PLAY = window.CL_REDIRECT_APOS_PLAY || "";</script>
<script>function nao_pago() {}</script>
${mode === "nao_pago" ? "<script>nao_pago()</script>" : mode ? `<script>window.CL_REDIRECT_APOS_PLAY="${mode}";</script>` : ""}
<div class="plyr-container" style="position:relative;width:800px;height:600px"><video id="plyr-player">
${[480, 1080, 240, 720].map(s => `<source src="${host}${s}.mp4?expires=${expires}&signature=x%3D" size="${s}">`).join("")}</video></div>
<script>{ const v = document.querySelector("#plyr-player"); v.replaceChildren(); v.removeAttribute("id"); } // como o Plyr faz</script>`;
(async () => {
  const ext = path.resolve(process.argv[2]);
  const browser = await chromium.launchPersistentContext("", {
    executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true,
    args: ["--headless=new", "--disable-extensions-except=" + ext, "--load-extension=" + ext],
    ignoreDefaultArgs: ["--disable-extensions"]
  });
  const check = (ok, text) => { if (!ok) throw Error(text); console.log("OK", text); };
  try {
    const p = await browser.newPage();
    p.setDefaultTimeout(5000);
    let body;
    await p.route("https://cinemalivre.com.br/**", r => r.fulfill({ contentType: "text/html; charset=utf-8", body }));
    await p.route("https://*.sproutvideo.com/**", r => r.abort());
    const worker = browser.serviceWorkers()[0] || await browser.waitForEvent("serviceworker");
    await worker.evaluate(() => {
      globalThis.requests = [];
      chrome.runtime.sendNativeMessage = async (_, command) => { requests.push(command); return { ok: true, message: "enviado" }; };
    });
    const sent = () => worker.evaluate(() => requests.filter(r => r.command === "add"));
    const choices = p.locator("#rbdm-video #choices");
    const open = async html => {
      body = html;
      await p.goto("https://cinemalivre.com.br/filmes/teste.php");
      await p.locator("#rbdm-video #trigger").click();
    };
    for (const mode of ["guest", "gratis", "gratis_245", "nao_pago"]) {
      await open(page(mode));
      check(await choices.locator("button").count() === 0 && /conta/.test(await choices.innerText()), "sem download para " + mode);
    }
    await open(page("", { expires: 1000 }));
    await choices.locator("button").first().click();
    await choices.getByText("expirou").waitFor();
    check(true, "link expirado avisado");
    await open(page("", { host: "https://example.com/" }));
    await choices.locator("button").first().click();
    await choices.getByText("não reconhece").waitFor();
    check((await sent()).length === 0, "outro servidor recusado");
    await open(page(""));
    const labels = await choices.locator("button").allTextContents();
    check(labels.join() === "720pMP4,480pMP4,240pMP4", "resoluções até 720p em ordem");
    await choices.locator("button").nth(1).click();
    await choices.getByText("enviado").waitFor();
    const [add, ...rest] = await sent();
    check(!rest.length && add.url === film + "480.mp4?expires=4102444800&signature=x%3D", "URL assinada intacta");
    check(add.fileName === "Filme: A-B (1946) - 480p.mp4", "nome do arquivo");
    // A extensão abre a página de liberação de janelas anônimas à frente; tela cheia exige a aba ativa.
    await p.bringToFront();
    await p.evaluate(() => document.querySelector(".plyr-container").requestFullscreen());
    await p.locator("#rbdm-video #trigger").waitFor({ state: "hidden" });
    await p.evaluate(() => document.exitFullscreen());
    await p.locator("#rbdm-video #trigger").waitFor();
    check(true, "seta oculta em tela cheia");
  } finally { await browser.close(); }
})().catch(e => { console.error(e.message); process.exitCode = 1; });
