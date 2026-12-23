// Uso: node tests/Rbdm.TrayChecks/qualidade.cjs, com ffmpeg no PATH. Sem navegador e sem internet.
// Gera vídeos reais e confere a qualidade que extensions/shared/quality.js lê do começo de cada arquivo ou índice.
const { execFileSync } = require("node:child_process");
const assert = require("node:assert/strict");
const fs = require("node:fs"), http = require("node:http"), os = require("node:os"), path = require("node:path");
require("../../extensions/shared/quality.js");

const temp = fs.mkdtempSync(path.join(os.tmpdir(), "rbdm-qualidade-"));
const ffmpeg = (...args) => execFileSync("ffmpeg", ["-v", "error", "-y", ...args], { cwd: temp });
const picture = (size, seconds = 3) => ["-f", "lavfi", "-i", `testsrc2=s=${size}:r=10:d=${seconds}`];
const sound = (seconds = 3) => ["-f", "lavfi", "-i", `sine=d=${seconds}`];
const x264 = ["-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p"], both = ["-map", "0:v", "-map", "1:a", "-c:a", "aac"];

let sent = 0;
const server = http.createServer((req, res) => {
    const name = path.basename(new URL(req.url, "http://x").pathname), file = path.join(temp, name);
    if (req.url.includes("/negado/")) { res.statusCode = 403; return res.end(); }
    const data = fs.readFileSync(file), range = /bytes=(\d+)-(\d+)/.exec(req.headers.range);
    assert.equal(req.headers.cookie, undefined);
    if (!range || req.url.includes("/inteiro/")) { res.setHeader("Content-Length", data.length); return res.end(data); }
    const start = Number(range[1]), end = Math.min(Number(range[2]), data.length - 1);
    if (start >= data.length) { res.statusCode = 416; return res.end(); }
    sent += end - start + 1;
    res.writeHead(206, { "Content-Range": `bytes ${start}-${end}/${data.length}`, "Content-Length": end - start + 1 });
    res.end(data.subarray(start, end + 1));
});

(async () => {
    try {
        ffmpeg(...picture("1280x720"), ...sound(), ...both, ...x264, "-movflags", "+faststart", "inicio.mp4");
        // Índice no fim, depois de muitos dados, e com a faixa de áudio (longa) antes da de vídeo.
        ffmpeg(...picture("1920x800", 1), ...sound(900), "-map", "1:a", "-map", "0:v", "-c:a", "aac", ...x264, "fim.mp4");
        ffmpeg(...picture("1280x720"), ...x264, "-an", "deitado.mp4");
        ffmpeg("-display_rotation", "90", "-i", "deitado.mp4", "-c", "copy", "girado.mp4");
        ffmpeg(...picture("720x1280"), ...x264, "-an", "em-pe.mp4");
        ffmpeg(...sound(), "-c:a", "aac", "-f", "mp4", "som.mp4");
        ffmpeg(...picture("640x360"), ...sound(), ...both, ...x264, "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "dividido.mp4");
        ffmpeg(...picture("1920x1080"), ...sound(), "-map", "0:v", "-map", "1:a", "-c:v", "libvpx", "-deadline", "realtime", "-c:a", "libopus", "video.webm");
        ffmpeg(...picture("854x480"), ...sound(), ...both, ...x264, "video.mkv");
        // HLS com áudio à parte e DASH, como os sites publicam.
        ffmpeg(...picture("1280x720"), ...picture("640x360"), ...sound(), "-map", "0:v", "-map", "1:v", "-map", "2:a", ...x264, "-c:a", "aac",
            "-f", "hls", "-hls_playlist_type", "vod", "-master_pl_name", "master.m3u8", "-var_stream_map", "v:0,agroup:a v:1,agroup:a a:0,agroup:a", "v%v.m3u8");
        ffmpeg(...picture("1280x720"), ...picture("640x360"), ...sound(), "-map", "0:v", "-map", "1:v", "-map", "2:a", ...x264, "-c:a", "aac", "-f", "dash", "video.mpd");
        const whole = fs.readFileSync(path.join(temp, "dividido.mp4")), cut = whole.indexOf("moof") - 4;
        fs.writeFileSync(path.join(temp, "abertura.mp4"), whole.subarray(0, cut));
        fs.writeFileSync(path.join(temp, "pedaco.mp4"), whole.subarray(cut));
        fs.writeFileSync(path.join(temp, "lixo.mp4"), "data");
        // Tamanhos absurdos no cabeçalho não podem prender a extensão.
        fs.writeFileSync(path.join(temp, "ruim.webm"), Buffer.from("1a45dfa380185380670100000000ffffff1549a966882ad7b10800ffffffffff", "hex"));
        fs.writeFileSync(path.join(temp, "ruim.mp4"), Buffer.from("000000016d6f6f7600ffffffffffffff000000086d766864", "hex"));
        assert.ok(fs.statSync(path.join(temp, "fim.mp4")).size > 1e6);

        await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
        const origin = "http://127.0.0.1:" + server.address().port + "/";
        const load = names => Promise.all(names.map(async name => {
            const item = { id: name, url: origin + name, format: { m3u8: "hls", mpd: "dash" }[name.split(".").pop()] || name.split(".").pop() };
            return { ...item, info: await rbdmQuality.read(item) };
        }));
        const show = async (...names) => rbdmQuality.describe(await load(names)).map(x => x.title + " | " + x.detail.replace(/ · [\d.,]+ MB$/, ""));
        const one = async (name, expected) => assert.deepEqual(await show(name), expected ? [expected] : [], name);

        await one("inicio.mp4", "720p | 1280×720 · MP4 · 0:03");
        sent = 0;
        await one("fim.mp4", "800p | 1920×800 · MP4 · 15:00");
        assert.ok(sent < 250000, "leu demais: " + sent);
        await one("girado.mp4", "720p | 720×1280 · MP4 · 0:03 · sem áudio");
        await one("em-pe.mp4", "720p | 720×1280 · MP4 · 0:03 · sem áudio");
        await one("som.mp4", "Só áudio | MP4 · 0:03");
        await one("video.webm", "1080p | 1920×1080 · WEBM · 0:03");
        await one("video.mkv", "480p | 854×480 · MKV · 0:03");
        assert.match((await show("dividido.mp4"))[0], /^360p \| 640×360 · MP4/);
        await one("abertura.mp4");
        await one("pedaco.mp4");
        await one("inteiro/inicio.mp4", "720p | 1280×720 · MP4 · 0:03");
        await one("inteiro/pedaco.mp4");
        // Sem leitura possível, vale o que o endereço diz; sem isso, a lista admite que não sabe.
        await one("lixo.mp4", "Qualidade não informada | MP4");
        const start = Date.now();
        await one("ruim.webm", "Qualidade não informada | WEBM");
        await one("ruim.mp4", "Qualidade não informada | MP4");
        assert.ok(Date.now() - start < 2000);
        await one("negado/720x1280/a.mp4", "720p | 720×1280 · MP4");
        await one("negado/filme-1080p.mp4", "1080p | MP4");
        await one("negado/12345678.mp4", "Qualidade não informada | MP4");
        await one("video.mpd", "720p | 1280×720 · DASH · melhor de 720p, 360p · 0:03");
        assert.deepEqual(await show("v2.m3u8", "v1.m3u8", "v0.m3u8", "master.m3u8"), [
            "720p | 1280×720 · HLS · melhor de 720p, 360p", "720p | 1280×720 · HLS · 0:03 · sem áudio",
            "360p | 640×360 · HLS · 0:03 · sem áudio", "Só áudio | HLS · 0:03"]);
        // Da melhor para a pior, sem os pedaços.
        assert.deepEqual((await show("som.mp4", "pedaco.mp4", "lixo.mp4", "em-pe.mp4", "video.webm", "inicio.mp4", "video.mkv"))
            .map(x => x.split(" | ")[0] + (x.includes("sem áudio") ? "*" : "")), ["1080p", "720p", "720p*", "480p", "Qualidade não informada", "Só áudio"]);
        console.log("Qualidade: MP4 (índice no início e no fim, girado, em pé, sem áudio, só áudio, dividido), WebM, MKV, HLS, DASH, pedaços e acesso negado OK.");
    } finally {
        server.close();
        server.closeAllConnections();
        fs.rmSync(temp, { recursive: true, force: true });
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
