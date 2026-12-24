const {chromium} = require("playwright-core");
const path = require("path");
(async () => {
  const ext = path.resolve(process.argv[2]);
  const browser = await chromium.launchPersistentContext("", {
    executablePath:"C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
    headless:true, args:["--headless=new","--disable-extensions-except="+ext,"--load-extension="+ext],
    ignoreDefaultArgs:["--disable-extensions"]
  });
  try {
    const p = await browser.newPage();
    await p.route("https://www.youtube.com/**", r => r.fulfill({
      contentType:"text/html",body:'<div id="movie_player"><video></video></div><script>(' + (() => {
        const refused = {status:"ERROR",reason:"Confirme o acesso."};
        const id = () => new URL(location.href).searchParams.get("v") || location.pathname.slice(-11);
        Object.assign(document.querySelector("#movie_player"), {loadVideoById(){}, getPlayerResponse:() => ({
          videoDetails:{videoId:id(),title:"Teste " + id()}, playabilityStatus:window === top ? {status:"OK"} : refused,
          streamingData:{adaptiveFormats:[{itag:134,quality:"medium",mimeType:'video/mp4; codecs="avc1"',width:640,height:360,contentLength:"5000000"},
            {itag:140,mimeType:'audio/mp4; codecs="mp4a"',contentLength:"500000"}]}})});
        window.quadros = [];
        new MutationObserver(list => list.forEach(m => m.addedNodes.forEach(n => n.tagName === "IFRAME" && quadros.push(n.src)))).observe(document.body, {childList:true});
      }) + ')()</script>'
    }));
    await p.goto("https://www.youtube.com/watch?v=AAAAAAAAAAA");
    const worker = browser.serviceWorkers()[0] || await browser.waitForEvent("serviceworker");
    await worker.evaluate(() => {
      globalThis.requests = [];
      chrome.runtime.sendNativeMessage = async (_, command) => {
        requests.push([command.command,command.url]);
        return {ok:true,message:"ok",formats:[{format:"18",height:360,width:640,ext:"mp4",language:"pt"}]};
      };
    });
    for (const route of ["/watch?v=BBBBBBBBBBB","/shorts/CCCCCCCCCCC","/watch?v=DDDDDDDDDDD"]) {
      await p.evaluate(url => {
        history.pushState({}, "", url);
        document.dispatchEvent(new Event("yt-navigate-finish"));
      },route);
      // Na aba de trás o navegador quase para as animações, e o painel demoraria a assentar.
      await p.bringToFront();
      await p.locator("#rbdm-video #trigger").click();
      await p.waitForTimeout(250);
      console.log(route,await p.locator("#rbdm-video #choices").innerText());
      await p.locator("#rbdm-video #choices button").first().click({timeout:2000});
      await p.waitForTimeout(200);
      const frames=await p.evaluate(()=>quadros.splice(0)), calls=await worker.evaluate(()=>requests.filter(r=>["formats","video","add"].includes(r[0])).length);
      if (frames.length!==1 || !frames[0].endsWith("/watch?v="+route.slice(-11)) || calls) throw Error("ID incorreto: "+frames+" "+calls);
    }
    const icon = p.locator("#rbdm-video #trigger");
    // A extensão abre a página de liberação de janelas anônimas à frente; tela cheia exige a aba ativa.
    await p.bringToFront();
    await p.evaluate(() => document.querySelector("#movie_player").requestFullscreen());
    await icon.waitFor({state:"detached",timeout:2000});
    await p.waitForTimeout(1400);
    if (await icon.count()) throw Error("Ícone reapareceu durante tela cheia");
    await p.evaluate(() => document.exitFullscreen());
    await icon.waitFor({state:"visible",timeout:2000});
    if (await p.locator("#rbdm-video #panel").isVisible()) throw Error("Menu permaneceu aberto");
    for (const enabled of [true,false]) {
      await p.evaluate(on => document.querySelector("#movie_player").classList.toggle("ytp-fullscreen",on), enabled);
      await icon.waitFor({state:enabled ? "detached" : "visible", timeout:1000});
    }
    console.log("Tela cheia nativa e do player ocultam o RBDM e restauram apenas a seta.");
    await worker.evaluate(() => {
      chrome.runtime.sendNativeMessage = async (_, command) => {
        requests.push([command.command, command.url]);
        return command.command === "formats"
          ? {ok:false,needsSignIn:true,message:"Confirme o acesso."}
          : {ok:true,message:"Confirme no RBDM."};
      };
    });
    await p.evaluate(() => {
      const script = document.createElement("script");
      script.type = "text/plain";
      const file = {height:360, mimeType:"video/mp4", audioQuality:"AUDIO_QUALITY_MEDIUM",
        url:"https://example.googlevideo.com/videoplayback?test=1"};
      script.textContent = "var ytInitialPlayerResponse = " + JSON.stringify({
        videoDetails:{videoId:"DDDDDDDDDDD"},playabilityStatus:{status:"OK"},
        streamingData:{formats:[file,{...file,signatureCipher:"ignored"},{...file,url:"https://invalid.example/file"}]}
      }) + ";";
      document.body.append(script);
    });
    await icon.click();
    const choices = p.locator("#rbdm-video #choices");
    await choices.getByText("360p").click();
    await choices.getByText("Tentar de novo").waitFor({timeout:2500});
    if (await choices.getByText(/MP4 do player/).count() !== 1) throw Error("Fonte inválida ou ausente");
    await choices.getByText(/MP4 do player/).click();
    await choices.getByText("Confirme no RBDM.").waitFor({timeout:2500});
    const [cmd, link] = await worker.evaluate(() => requests.at(-1));
    if (cmd !== "add" || link !== "https://example.googlevideo.com/videoplayback?test=1") throw Error("URL divergente");
    console.log("YouTube: recusa explicada, nova tentativa e MP4 direto sem assinatura cifrada OK.");
  } finally { await browser.close(); }
})().catch(e=>{console.error(e.message);process.exitCode=1});
