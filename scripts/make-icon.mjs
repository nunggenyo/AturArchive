// Generates src/AturArchive.App/Assets/atur.ico (256x256 PNG-in-ICO) without external dependencies.
import { deflateSync } from 'node:zlib';
import { writeFileSync, mkdirSync } from 'node:fs';
const S = 256, px = Buffer.alloc(S * S * 4);
const inRR = (x, y, x0, y0, x1, y1, r) => { const cx = Math.min(Math.max(x, x0 + r), x1 - r), cy = Math.min(Math.max(y, y0 + r), y1 - r); return (x - cx) ** 2 + (y - cy) ** 2 <= r * r && x >= x0 && x <= x1 && y >= y0 && y <= y1; };
for (let y = 0; y < S; y++) for (let x = 0; x < S; x++) {
  const i = (y * S + x) * 4; let c = [0, 0, 0, 0];
  if (inRR(x, y, 8, 8, 247, 247, 52)) { const t = (x + y) / (2 * S); c = [Math.round(20 + 30 * t), Math.round(110 + 60 * (1 - t)), Math.round(230 - 20 * t), 255]; }
  if (inRR(x, y, 56, 92, 199, 200, 12)) c = [255, 255, 255, 255];            // box body
  if (inRR(x, y, 48, 64, 207, 104, 12)) c = [226, 238, 255, 255];            // lid
  if (x >= 118 && x <= 138 && y >= 64 && y <= 140 && (Math.floor(y / 10) % 2 === 0)) c = [20, 110, 230, 255]; // zipper teeth
  if (x >= 112 && x <= 144 && y >= 140 && y <= 172 && inRR(x, y, 112, 140, 144, 172, 8)) c = [20, 110, 230, 255]; // pull
  px.set(c, i);
}
const raw = Buffer.alloc((S * 4 + 1) * S);
for (let y = 0; y < S; y++) { raw[y * (S * 4 + 1)] = 0; px.copy(raw, y * (S * 4 + 1) + 1, y * S * 4, (y + 1) * S * 4); }
const crcT = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (b) => { let c = 0xffffffff; for (const x of b) c = crcT[(c ^ x) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (t, d) => { const l = Buffer.alloc(4); l.writeUInt32BE(d.length); const td = Buffer.concat([Buffer.from(t), d]); const c = Buffer.alloc(4); c.writeUInt32BE(crc(td)); return Buffer.concat([l, td, c]); };
const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(S, 0); ihdr.writeUInt32BE(S, 4); ihdr[8] = 8; ihdr[9] = 6;
const png = Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
const dir = Buffer.alloc(22); dir.writeUInt16LE(1, 2); dir.writeUInt16LE(1, 4); dir[6] = 0; dir[7] = 0; dir.writeUInt16LE(1, 10); dir.writeUInt16LE(32, 12); dir.writeUInt32LE(png.length, 14); dir.writeUInt32LE(22, 18);
mkdirSync('src/AturArchive.App/Assets', { recursive: true });
writeFileSync('src/AturArchive.App/Assets/atur.ico', Buffer.concat([dir, png]));
writeFileSync('src/AturArchive.App/Assets/atur.png', png);
console.log('icon written', png.length, 'bytes');
