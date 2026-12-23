// Descobre a qualidade dos vídeos detectados. A resposta HTTP só traz formato e tamanho; a resolução está no começo do
// próprio arquivo (MP4, WebM) ou no índice (HLS, DASH). Lê só esse trecho, sem cookies, como o RBDM fará no download.
globalThis.rbdmQuality = (() => {
    const number = (data, at, bytes) => {
        let value = 0;
        for (let i = 0; i < bytes; i++) value = value * 256 + data[at + i];
        return value;
    };
    const word = (data, at) => String.fromCharCode(...data.subarray(at, at + 4));

    async function body(response, limit) {
        const reader = response.body.getReader(), chunks = [];
        let size = 0;
        while (size < limit) {
            const { done, value } = await reader.read();
            if (done) break;
            chunks.push(value);
            size += value.length;
        }
        void reader.cancel().catch(() => {});
        const data = new Uint8Array(size);
        let at = 0;
        for (const chunk of chunks) { data.set(chunk, at); at += chunk.length; }
        return data.subarray(0, limit);
    }

    // Lê trechos sob demanda: 64 KB no início e saltos curtos depois. Com menos bytes que o pedido, o arquivo acabou.
    function opener(url, signal) {
        const parts = [];
        const read = async (start, length) => {
            for (const { from, data, last } of parts)
                if (start >= from && (start + length <= from + data.length || last)) return data.subarray(start - from, start - from + length);
            if (parts.length >= 12 || !(length <= 65536)) throw Error("trechos demais");
            const size = Math.max(length, parts.length ? 16384 : 65536);
            const response = await fetch(url, { headers: { Range: `bytes=${start}-${start + size - 1}` }, credentials: "omit", signal });
            if (response.status === 416 && start) return new Uint8Array();
            // Servidor sem suporte a trechos: só vale a pena quando a informação está no começo.
            const whole = response.status === 200;
            if (!whole && response.status !== 206 || whole && start > 2097152) throw Error("sem acesso");
            const from = whole ? 0 : start, wanted = start - from + size, data = await body(response, wanted);
            read.total = Number(whole ? response.headers.get("content-length") : response.headers.get("content-range")?.split("/")[1]) || read.total;
            parts.push({ from, data, last: data.length < wanted });
            return data.subarray(start - from, start - from + length);
        };
        return read;
    }

    async function boxes(read, start, end, visit) {
        for (let at = start, i = 0; at + 8 <= end && i < 64; i++) {
            const head = await read(at, 16);
            if (head.length < 8) return;
            let size = number(head, 0, 4), skip = 8;
            const type = word(head, 4);
            if (!/^[\w ©-]{4}$/.test(type)) throw Error("não é MP4");
            if (size === 1) { size = number(head, 8, 8); skip = 16; }
            if (size === 0) size = end - at;
            if (size < skip) return;
            if (await visit(type, at + skip, at + size) === false) return;
            at += size;
        }
    }

    async function mp4(read) {
        if ((await read(0, 8)).length < 8) return null;
        const info = { audio: false, video: false };
        let movie = false, fragments = false, split = false, scale = 0;
        const seconds = async (at, units) => {
            const v1 = (await read(at, 1))[0] === 1, data = await read(at, 32);
            if (!units) scale = number(data, v1 ? 20 : 12, 4);
            const value = units ? number(data, 4, v1 ? 8 : 4) : v1 ? number(data, 24, 8) : number(data, 16, 4);
            if (scale && value && value / scale < 360000) info.seconds = Math.round(value / scale);
        };
        await boxes(read, 0, Infinity, async (type, start, end) => {
            if (type === "moof") { fragments = true; return false; }
            if (type !== "moov") return;
            movie = true;
            await boxes(read, start, end, async (type, start, end) => {
                if (type === "mvhd") await seconds(start);
                if (type === "mvex") {
                    split = true;
                    await boxes(read, start, end, async (type, start) => { if (type === "mehd") await seconds(start, true); });
                }
                if (type !== "trak") return;
                let width = 0, height = 0, kind;
                await boxes(read, start, end, async (type, start, end) => {
                    if (type === "tkhd") {
                        const data = await read(start, 96), at = data[0] === 1 ? 52 : 40;
                        width = number(data, at + 36, 2);
                        height = number(data, at + 40, 2);
                        // Matriz girada 90°: vídeo de celular gravado em pé.
                        if (!number(data, at, 4) && number(data, at + 4, 4)) [width, height] = [height, width];
                    }
                    if (type === "mdia") await boxes(read, start, end, async (type, start) => {
                        if (type !== "hdlr") return;
                        kind = word(await read(start, 12), 8);
                        return false;
                    });
                });
                if (kind === "soun") info.audio = true;
                if (kind !== "vide") return;
                info.video = true;
                if (width * height > (info.width ?? 0) * (info.height ?? 0)) Object.assign(info, { width, height });
            });
            return split;
        });
        // Sem índice, ou só com o índice de um vídeo dividido, é um pedaço: sozinho não toca.
        if (!movie || split && !fragments) return { part: true };
        return info;
    }

    async function webm(read) {
        const info = { audio: false, video: false };
        let at = 0, scale = 1e6, length = 0;
        const element = async () => {
            const head = await read(at, 12);
            if (head.length < 2 || !head[0]) return;
            const idSize = Math.clz32(head[0]) - 23, first = head[idSize], size = Math.clz32(first) - 23;
            if (idSize > 4 || size > 8 || head.length < idSize + size) return;
            // Tira a marca do primeiro byte antes de somar: em 8 bytes, o número com ela perderia precisão.
            const rest = head.slice(idSize, idSize + size), start = at + idSize + size;
            rest[0] -= 256 >> size;
            const known = number(rest, 0, size), unknown = known >= 2 ** (7 * size) - 1;
            return { id: number(head, 0, idSize), start, end: unknown ? Infinity : start + known };
        };
        const value = async ({ start, end }) => number(await read(start, end - start), 0, end - start);
        const first = await element();
        if (first?.id !== 0x1A45DFA3) return first?.id === 0x1F43B675 ? { part: true } : null;
        at = first.end;
        let track;
        for (let i = 0; i < 200; i++) {
            const item = await element();
            // Cluster: daqui em diante é o próprio vídeo.
            if (!item || item.id === 0x1F43B675) break;
            at = item.end;
            if ([0x18538067, 0x1549A966, 0x1654AE6B, 0xE0].includes(item.id)) at = item.start;
            if (item.id === 0xAE) { track = {}; at = item.start; }
            if (item.id === 0x2AD7B1) scale = await value(item);
            if (item.id === 0x4489) {
                const data = await read(item.start, item.end - item.start), view = new DataView(data.buffer, data.byteOffset, data.length);
                length = data.length === 8 ? view.getFloat64(0) : view.getFloat32(0);
            }
            if (item.id === 0x83) {
                const kind = await value(item);
                if (kind === 1) info.video = true;
                if (kind === 2) info.audio = true;
            }
            if (track && item.id === 0xB0) track.width = await value(item);
            if (track && item.id === 0xBA) track.height = await value(item);
            if (track?.width * track?.height > (info.width ?? 0) * (info.height ?? 0)) Object.assign(info, track);
            if (at === Infinity) break;
        }
        if (length) info.seconds = Math.round(length * scale / 1e9);
        return info.video || info.audio ? info : null;
    }

    async function text(url, signal) {
        const response = await fetch(url, { credentials: "omit", signal });
        if (!response.ok) throw Error("sem acesso");
        return { base: response.url || url, content: new TextDecoder().decode(await body(response, 2097152)) };
    }

    const side = ({ width, height }) => Math.min(width, height);
    const best = list => list.filter(x => x.width && x.height).sort((a, b) => b.width * b.height - a.width * a.height);

    async function hls(url, signal) {
        const { base, content } = await text(url, signal);
        if (!content.trimStart().startsWith("#EXTM3U")) return null;
        const lines = content.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
        const field = (line, name) => line.match(new RegExp(`[:,]${name}=(?:"([^"]*)"|([^,]*))`))?.slice(1).find(x => x !== undefined);
        const address = value => { try { return new URL(value, base).href; } catch { return null; } };
        const sounds = lines.filter(line => line.startsWith("#EXT-X-MEDIA:") && field(line, "TYPE") === "AUDIO" && field(line, "URI"));
        const variants = lines.flatMap((line, i) => {
            if (!line.startsWith("#EXT-X-STREAM-INF:")) return [];
            const [width, height] = (field(line, "RESOLUTION") ?? "").split("x").map(Number);
            const target = lines.slice(i + 1).find(next => !next.startsWith("#"));
            // Com o áudio numa faixa à parte, a variante sozinha sai muda.
            return target ? [{ url: address(target), width, height, codecs: field(line, "CODECS"), audio: !sounds.some(s => field(s, "GROUP-ID") === field(line, "AUDIO")) }] : [];
        });
        if (variants.length) {
            // Faixa só de som: à parte ou publicada como variante sem imagem.
            const soundOnly = new Set(sounds.map(s => address(field(s, "URI"))));
            for (const v of variants) if (!v.width && /^(mp4a|ac-3|ec-3|opus)[^,]*$/i.test(v.codecs ?? "")) soundOnly.add(v.url);
            const sorted = best(variants);
            return { video: true, audio: true, width: sorted[0]?.width, height: sorted[0]?.height, heights: [...new Set(sorted.map(side))],
                index: true, variants: variants.filter(v => !soundOnly.has(v.url)), sounds: [...soundOnly] };
        }
        if (!content.includes("#EXTINF")) return null;
        if (!content.includes("#EXT-X-ENDLIST")) return { live: true };
        return { seconds: Math.round(lines.reduce((sum, line) => sum + (line.startsWith("#EXTINF:") ? parseFloat(line.slice(8)) || 0 : 0), 0)) };
    }

    async function dash(url, signal) {
        const { content } = await text(url, signal);
        if (!/<MPD\b/.test(content)) return null;
        const sorted = best([...content.matchAll(/<(?:Representation|AdaptationSet)\b[^>]*>/g)].map(([tag]) => ({
            width: Number(tag.match(/\swidth="(\d+)"/)?.[1]), height: Number(tag.match(/\sheight="(\d+)"/)?.[1]) })));
        const [, h, m, s] = content.match(/mediaPresentationDuration="PT(?:(\d+)H)?(?:(\d+)M)?(?:([\d.]+)S)?"/) ?? [];
        return { video: true, audio: true, width: sorted[0]?.width, height: sorted[0]?.height, heights: [...new Set(sorted.map(side))], index: true,
            live: /<MPD\b[^>]*\stype="dynamic"/.test(content),
            seconds: Math.round((Number(h) || 0) * 3600 + (Number(m) || 0) * 60 + (Number(s) || 0)) || undefined };
    }

    async function read({ url, format }) {
        const signal = AbortSignal.timeout(5000);
        try {
            if (format === "hls") return await hls(url, signal);
            if (format === "dash") return await dash(url, signal);
            const file = opener(url, signal);
            const info = ["webm", "mkv"].includes(format) ? await webm(file) :
                ["mp4", "m4v", "mov", "3gp"].includes(format) ? await mp4(file) : null;
            return info && { ...info, total: file.total };
        } catch { return null; }
    }

    // Só quando o arquivo não pôde ser lido: muitos sites escrevem a resolução no endereço.
    function fromAddress(url) {
        const { pathname } = new URL(url);
        const [, width, height] = pathname.match(/(?<!\d)(\d{3,4})x(\d{3,4})(?!\d)/) ?? [];
        if (width) return { width: Number(width), height: Number(height) };
        const [, lines] = pathname.match(/(?<![a-z0-9])(144|240|360|480|540|576|720|1080|1440|2160|4320)p(?![a-z0-9])/i) ?? [];
        return lines ? { lines: Number(lines) } : {};
    }

    function size(bytes) {
        const mb = bytes / 1048576;
        return mb >= 1024 ? (mb / 1024).toLocaleString("pt-BR", { maximumFractionDigits: 1 }) + " GB" :
            Math.max(mb, .1).toLocaleString("pt-BR", { maximumFractionDigits: mb < 10 ? 1 : 0 }) + " MB";
    }
    const clock = s => (s >= 3600 ? Math.floor(s / 3600) + ":" + String(Math.floor(s / 60) % 60).padStart(2, "0") : Math.floor(s / 60)) +
        ":" + String(s % 60).padStart(2, "0");

    // Pronto para mostrar, da melhor qualidade para a pior. "720p" é o lado menor, como no RBDM: vídeo em pé de 720×1280 é 720p.
    function describe(items) {
        // Facebook e Instagram: imagem e som do mesmo vídeo vêm em faixas separadas, que o RBDM junta.
        const soundOf = ({ asset }) => asset && items.find(other => other.asset === asset && !other.info?.part &&
            (other.track === "audio" || other.info?.audio && other.info.video === false));
        const indexes = items.map(item => item.info).filter(info => info?.variants);
        // Endereço que só apareceu no texto da página e não pôde ser lido: já expirou.
        return items.filter(item => !item.info?.part && !(item.page && !item.info)).map(item => {
            const variant = indexes.flatMap(info => info.variants).find(v => v.url === item.url);
            const info = { ...item.info, ...(variant?.width && variant), ...(variant && { audio: variant.audio, video: true }) };
            const sound = item.track === "audio" || !variant && indexes.some(info => info.sounds.includes(item.url)) || info.audio === true && info.video === false;
            if (!(info.width && info.height) && !sound) Object.assign(info, fromAddress(item.url));
            const lines = sound ? 0 : info.width && info.height ? side(info) : info.lines ?? 0;
            const extra = !sound && (info.audio === false || info.audio === undefined && item.track !== "whole") ? soundOf(item) : undefined;
            const mute = !sound && !extra && info.video === true && info.audio === false;
            const bytes = (item.size || info.total || 0) + (extra ? extra.size || extra.info?.total || 0 : 0);
            return { ...item, lines, mute, sound, bytes, audio: extra?.url, index: Boolean(info.index),
                title: sound ? "Só áudio" : lines ? lines + "p" : "Qualidade não informada",
                detail: [info.width && !sound && info.width + "×" + info.height, item.format.toUpperCase(),
                    info.heights?.length > 1 && "melhor de " + info.heights.map(h => h + "p").join(", "), info.live && "ao vivo",
                    (info.seconds || item.seconds) && clock(info.seconds || item.seconds), mute && "sem áudio",
                    bytes > 0 && size(bytes)].filter(Boolean).join(" · ") };
        }).filter((item, i, all) => !item.asset ||
            // O mesmo vídeo na mesma resolução: fica o que já vem com som (H.264, toca em qualquer player) ou o de melhor compressão.
            !all.some((other, j) => other.asset === item.asset && other.sound === item.sound && other.lines === item.lines &&
                ((other.track === "whole") - (item.track === "whole") || other.bytes - item.bytes || i - j) > 0)).sort((a, b) => a.sound - b.sound || b.lines - a.lines || a.mute - b.mute || b.index - a.index || (b.size ?? 0) - (a.size ?? 0));
    }

    // Uma linha do tempo carrega dezenas de vídeos: só os últimos interessam.
    function recent(list, count = 3) {
        const assets = [...new Set(list.toReversed().map(item => item.asset).filter(Boolean))].slice(0, count);
        return list.filter(item => !item.asset || assets.includes(item.asset));
    }
    return { read, describe, recent };
})();
