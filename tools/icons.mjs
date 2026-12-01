// Draws the extension icons (a light "e" on the dark sidebar colour) and writes them as PNG files.
// No dependencies: the shapes are computed per pixel and encoded with zlib. Run: node tools/icons.mjs
import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, "..", "extension", "icons");
const dark = [28, 28, 28];
const light = [246, 246, 244];

function covered(x, y) {
  // Unit square with rounded corners.
  const r = 0.18;
  const cx = Math.min(Math.max(x, r), 1 - r);
  const cy = Math.min(Math.max(y, r), 1 - r);
  if ((x - cx) ** 2 + (y - cy) ** 2 > r * r) return null;
  // The "e": a ring, a bar through its middle, and the ring opened below the bar on the right.
  const dx = x - 0.5;
  const dy = y - 0.52;
  const distance = Math.hypot(dx, dy);
  const ring = distance > 0.2 && distance < 0.3;
  const bar = Math.abs(dy) < 0.045 && Math.abs(dx) < 0.27;
  const angle = Math.atan2(dy, dx);
  const opening = angle > 0.05 && angle < 0.85;
  return (ring && !opening) || bar ? light : dark;
}

function png(size) {
  const samples = 4;
  const rows = [];
  for (let y = 0; y < size; y++) {
    const row = Buffer.alloc(1 + size * 4);
    for (let x = 0; x < size; x++) {
      let red = 0, green = 0, blue = 0, alpha = 0;
      for (let sy = 0; sy < samples; sy++) {
        for (let sx = 0; sx < samples; sx++) {
          const colour = covered((x + (sx + 0.5) / samples) / size, (y + (sy + 0.5) / samples) / size);
          if (!colour) continue;
          red += colour[0]; green += colour[1]; blue += colour[2]; alpha++;
        }
      }
      const offset = 1 + x * 4;
      if (alpha > 0) {
        row[offset] = Math.round(red / alpha);
        row[offset + 1] = Math.round(green / alpha);
        row[offset + 2] = Math.round(blue / alpha);
      }
      row[offset + 3] = Math.round((alpha / (samples * samples)) * 255);
    }
    rows.push(row);
  }
  const chunk = (type, data) => {
    const length = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    const body = Buffer.concat([Buffer.from(type, "ascii"), data]);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(zlib.crc32(body));
    return Buffer.concat([length, body, crc]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(size, 0);
  header.writeUInt32BE(size, 4);
  header[8] = 8; // bit depth
  header[9] = 6; // RGBA
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk("IHDR", header),
    chunk("IDAT", zlib.deflateSync(Buffer.concat(rows))),
    chunk("IEND", Buffer.alloc(0))
  ]);
}

fs.mkdirSync(out, { recursive: true });
for (const size of [16, 32, 48, 128]) {
  fs.writeFileSync(path.join(out, `icon${size}.png`), png(size));
  console.log(`extension/icons/icon${size}.png`);
}
