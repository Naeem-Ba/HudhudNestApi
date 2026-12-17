// Operational smoke test of the watermark delivery (design A'). Uploads two tiny SYNTHETIC images (one authenticated,
// one public), checks the protection rules, and deletes both. Exit code 0 = all checks passed, 1 = a check failed.
//   node smoke.mjs --version v1 [--expect-strict on|off|any]   (cloud credentials from SMOKE_CLOUD_NAME / SMOKE_API_KEY / SMOKE_API_SECRET)
// Strict Transformations is NOT required by the design (the originals are authenticated) and, while the app still builds f_auto,q_auto,w_N
// URLs for public images (legacy listing photos, avatars, logos), switching it on makes those answer 401 (post-implementation review M1b).
// So check 8 reports the observed state; it only fails when --expect-strict says otherwise. The shared Staging/Production cloud: off.
// What it can and cannot prove: Strict Transformations cannot be read through the API, so check 8 observes it: a
// transformation that nobody approved, requested without a signature on a public asset, must be refused (401).
import { v2 as cloudinary } from 'cloudinary';
import { deflateSync } from 'node:zlib';
import { parseArgs } from 'node:util';
import { randomBytes } from 'node:crypto';

const { values: a } = parseArgs({ options: { version: { type: 'string', default: 'v1' }, prefix: { type: 'string', default: 'hudhudnest/_smoke' }, 'expect-strict': { type: 'string', default: 'any' } } });
if (!['on', 'off', 'any'].includes(a['expect-strict'])) { console.error('--expect-strict must be on, off or any.'); process.exit(2); }
const cloud = process.env.SMOKE_CLOUD_NAME;
if (!cloud || !process.env.SMOKE_API_KEY || !process.env.SMOKE_API_SECRET) { console.error('Missing SMOKE_CLOUD_NAME / SMOKE_API_KEY / SMOKE_API_SECRET.'); process.exit(2); }
cloudinary.config({ cloud_name: cloud, api_key: process.env.SMOKE_API_KEY, api_secret: process.env.SMOKE_API_SECRET, secure: true });
const msg = (e) => e?.error?.message ?? e?.message ?? 'unknown';

// 320x240 gradient PNG, made in memory (no real photo ever).
function png(w, h) {
  const crc = (buf) => { let c, t = []; for (let n = 0; n < 256; n++) { c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; t[n] = c >>> 0; }
    let x = 0xffffffff; for (const b of buf) x = t[(x ^ b) & 0xff] ^ (x >>> 8); return (x ^ 0xffffffff) >>> 0; };
  const chunk = (type, data) => { const len = Buffer.alloc(4); len.writeUInt32BE(data.length); const td = Buffer.concat([Buffer.from(type), data]); const c = Buffer.alloc(4); c.writeUInt32BE(crc(td)); return Buffer.concat([len, td, c]); };
  const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(w, 0); ihdr.writeUInt32BE(h, 4); ihdr[8] = 8; ihdr[9] = 2;
  const raw = Buffer.alloc((w * 3 + 1) * h); for (let y = 0; y < h; y++) { raw[y * (w * 3 + 1)] = 0; for (let x = 0; x < w; x++) { const o = y * (w * 3 + 1) + 1 + x * 3; raw[o] = x % 256; raw[o + 1] = y % 256; raw[o + 2] = 128; } }
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
}

const results = []; const check = (name, ok, detail = '') => { results.push({ name, ok, detail }); console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  ' + detail : ''}`); };
const get = async (url, headers = {}) => { const r = await fetch(url, { headers, redirect: 'manual' }); const b = Buffer.from(await r.arrayBuffer()); return { status: r.status, type: r.headers.get('content-type'), buf: b }; };
const id = `${a.prefix}/${randomBytes(6).toString('hex')}`;
const authId = `${id}_a`, pubId = `${id}_p`; const named = (w) => `wm_${a.version}_w${w}`;
const dataUri = 'data:image/png;base64,' + png(320, 240).toString('base64');

try {
  const au = await cloudinary.uploader.upload(dataUri, { public_id: authId, type: 'authenticated', overwrite: false, transformation: [{ flags: 'force_strip' }] });
  check('1 original is stored as authenticated', au.type === 'authenticated', `type=${au.type}`);
  const sign = (t) => cloudinary.url(authId, { type: 'authenticated', sign_url: true, format: 'jpg', transformation: t });
  const plain = cloudinary.url(authId, { type: 'authenticated', format: 'jpg' });
  check('2 original without signature -> 401', (await get(plain)).status === 401);
  const ok800 = await get(sign([{ transformation: named(800) }]));
  check('3 approved named transformation, signed -> 200 image', ok800.status === 200 && /^image\//.test(ok800.type ?? ''), `status=${ok800.status}`);
  check('4 same without signature -> 401', (await get(cloudinary.url(authId, { type: 'authenticated', format: 'jpg', transformation: [{ transformation: named(800) }] }))).status === 401);
  const tampered = sign([{ transformation: named(800) }]).replace(/s--[A-Za-z0-9_-]{8}--/, 's--AAAAAAAA--');
  check('5 tampered signature -> 401', (await get(tampered)).status === 401);
  const noWm = sign([{ transformation: named(800) }]).replace(`t_${named(800)}`, 't_wm_v0_w800');
  check('6 signed path edited to drop/alter the watermark -> not 200', (await get(noWm)).status !== 200);
  const auto = await get(sign([{ transformation: named(800) }, { fetch_format: 'auto', quality: 'auto' }]), { Accept: 'image/avif,image/webp,image/*' });
  check('7 f_auto,q_auto in the signed chain works', auto.status === 200, `type=${auto.type}`);
  // 8 observe Strict on a public asset: an unapproved transformation without signature must be refused.
  await cloudinary.uploader.upload(dataUri, { public_id: pubId, type: 'upload', overwrite: false });
  const w = 300 + Math.floor(Math.random() * 400);   // an unrequested width so a cached answer cannot hide the result
  const strict = await get(cloudinary.url(pubId, { type: 'upload', format: 'jpg', transformation: [{ crop: 'limit', width: w }] }));
  const strictOn = strict.status === 401;
  const want = a['expect-strict'];
  check(`8 Strict Transformations observed ${strictOn ? 'ON' : 'OFF'} (unapproved transformation of a public asset answered ${strict.status})`, want === 'any' || (want === 'on') === strictOn, `expected: ${want}`);
  // 9 no metadata in the derivative (the synthetic upload has none, so this checks the derivative carries no EXIF/XMP marker)
  check('9 derivative carries no EXIF/XMP marker', !ok800.buf.includes(Buffer.from('Exif')) && !ok800.buf.includes(Buffer.from('<x:xmpmeta')));
} catch (e) { check('smoke run', false, msg(e)); }
finally {
  for (const [pid, type] of [[authId, 'authenticated'], [pubId, 'upload']]) { try { await cloudinary.uploader.destroy(pid, { type, invalidate: true }); } catch { /* best effort */ } }
}
const failed = results.filter((r) => !r.ok).length;
console.log(failed === 0 ? 'ALL CHECKS PASSED' : `${failed} CHECK(S) FAILED`);
process.exit(failed === 0 ? 0 : 1);
