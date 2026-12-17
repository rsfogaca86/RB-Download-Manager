const fs = require('fs'), path = require('path'), http = require('http');
const { chromium } = require('playwright-core');
const root = process.env.RBDM_PACKAGE;
const temp = process.env.RBDM_TEST_ROOT;
if (!root || !temp) throw Error('Execute por Rbdm.TrayChecks com --edge.');
const ext=path.join(root,'extensions/chromium');
const id='fapkelgfnpgbociljhcomclibfhafbki';
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const data=Buffer.alloc(3*1024*1024,71);
const server=http.createServer((req,res)=>{
 if(req.url==='/'){res.end('<a href="/test.bin">Download</a>');return}
 let range=req.headers.range?.match(/bytes=(\d+)-(\d*)/);
 let a=Number(range?.[1]||0), b=range?.[2]?Number(range[2]):data.length-1;
 if(range){res.statusCode=206;res.setHeader('Content-Range','bytes '+a+'-'+b+'/'+data.length)}
 res.setHeader('Accept-Ranges','bytes');
 res.setHeader('Content-Disposition','attachment; filename="test.bin"');
 res.setHeader('Content-Type',req.url==='/refuse' && range ? 'text/html' : 'application/octet-stream');
 res.setHeader('Content-Length',b-a+1);
 res.setHeader('ETag','"local"');
 const timer=setInterval(()=>{
 let end=Math.min(b+1,a+65536);
 res.write(data.subarray(a,end));a=end;
 if(a>b){clearInterval(timer);res.end()}
 },55);
 res.once('close',()=>clearInterval(timer));
});
(async()=>{
 await new Promise(r=>server.listen(0,'127.0.0.1',r));
 const address='http://127.0.0.1:'+server.address().port;
 const env={...process.env,RBDM_DATA_DIR:path.join(temp,'state'),RBDM_DOWNLOAD_DIR:path.join(temp,'downloads')};
 const name = 'edge';
 const exe = 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
 let browser;
 try{
 browser=await chromium.launchPersistentContext(path.join(temp,name),{env,executablePath:exe,headless:true,acceptDownloads:true,args:['--headless=new','--disable-extensions-except='+ext,'--load-extension='+ext],ignoreDefaultArgs:['--disable-extensions'],timeout:12000});
 const p=await browser.newPage();
 p.setDefaultTimeout(5000);
 p.on('pageerror',e=>console.log(name,e.message));
 const web=await browser.newPage();
 await web.goto(address);
 await web.goto(address+'/test.bin').catch(e=>{if(!/Download is starting|ERR_ABORTED/.test(e.message))throw e});
 await wait(7500);
 await p.goto('chrome-extension://'+id+'/popup.html');
 console.log(name,await p.title());
 await p.locator('#check').click();
 await wait(3000);
 console.log(name,await p.locator('#status').innerText());
 if(!(await p.locator('#status').innerText()).includes('conectado')) throw Error('ping');
 if(!await p.locator('#automatic').isChecked() || await p.locator('#minimum').inputValue()!=='0') throw Error('config');
 await web.goto(address);
 const output=path.join(temp,'downloads','RBDM Downloads','Programas','test.bin');
 if(!fs.existsSync(output)||!fs.readFileSync(output).equals(data)) throw Error('arquivo ausente');
 console.log(name,'captura e bytes OK');
 await p.locator('#url').fill(address+'/test.bin');
 await p.locator('button[type=submit]').click();
 await wait(4200);
 if(!fs.readFileSync(path.join(temp,'downloads','RBDM Downloads','Programas','test (1).bin')).equals(data))throw Error('falha manual');
 console.log(name,'envio manual e colisão OK');
 await web.locator('a').evaluate(a=>a.href='/refuse');
 const [download]=await Promise.all([web.waitForEvent('download',{timeout:8000}),web.locator('a').click()]);
 const fallback=await download.path();
 if(!fs.readFileSync(fallback).equals(data))throw Error('fallback');
 const state=JSON.parse(fs.readFileSync(path.join(temp,'state/queue.json')));
 if(state.length!==2)throw Error('duplicado');
 console.log(name,'retomada após recusa OK');
 if (process.env.RBDM_VIDEO_TEST) {
   const page = await browser.newPage();
   await page.goto('https://www.youtube.com/watch?v=aqz-KE-bpKQ',{waitUntil:'domcontentloaded',timeout:35000});
   const trigger = page.locator('#rbdm-video #trigger');
   await trigger.click({timeout:25000});
   const choices = page.locator('#rbdm-video #choices button');
   await choices.first().waitFor({timeout:57000});
   console.log('YouTube',await choices.allTextContents());
   await choices.last().click({timeout:4000});
   const dir = path.join(temp,'downloads','RBDM Downloads','Videos');
   for (let i=0;i<130;i++) {
     const file=fs.readdirSync(dir).find(x=>/\.(mp4|mkv|webm)$/.test(x));
     if(file){
       const tracks = JSON.parse(require('child_process').execFileSync('ffprobe.exe',
         ['-v','error','-show_entries','stream=codec_type,width,height','-of','json',path.join(dir,file)],
         {encoding:'utf8',windowsHide:true})).streams;
       console.log('Faixas',tracks);
       if (!tracks.some(x=>x.codec_type==='audio') || !tracks.some(x=>x.codec_type==='video' && file.includes(x.height+'p.'))) throw Error('Faixas');
       return;
     }
     const last=JSON.parse(fs.readFileSync(path.join(temp,'state/queue.json'))).at(-1);
     if(last?.Error)throw Error(last.Error);
     await wait(500);
   }
   throw Error('Vídeo não entregue');
 }
 } finally {
   await browser?.close();
   server.close();
 }
})().catch(e => { console.error(e.message); process.exitCode = 1; });
