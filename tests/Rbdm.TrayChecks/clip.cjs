// Só o começo de um MP4: é o que a extensão lê para saber a qualidade.
const box = (type, ...parts) => {
    const data = Buffer.concat(parts), head = Buffer.alloc(8);
    head.writeUInt32BE(data.length + 8);
    head.write(type, 4, "latin1");
    return Buffer.concat([head, data]);
};
function clip(width, height, seconds) {
    const mvhd = Buffer.alloc(100), tkhd = Buffer.alloc(84), hdlr = Buffer.alloc(24);
    mvhd.writeUInt32BE(1000, 12);
    mvhd.writeUInt32BE(seconds * 1000, 16);
    tkhd.writeUInt32BE(65536, 40);
    tkhd.writeUInt16BE(width, 76);
    tkhd.writeUInt16BE(height, 80);
    hdlr.write("vide", 8);
    return Buffer.concat([box("ftyp", Buffer.from("isom")), box("moov", box("mvhd", mvhd),
        box("trak", box("tkhd", tkhd), box("mdia", box("hdlr", hdlr)))), box("mdat", Buffer.alloc(64))]);
}
module.exports = clip;
