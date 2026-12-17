// Visual review of the watermark on REAL property photos, on the SEPARATE test cloud only (never Staging or Production).
//
//   SPIKE_CONFIRM_NOT_PROD=yes CLOUDINARY_SPIKE_CLOUD_NAME=... CLOUDINARY_SPIKE_API_KEY=... CLOUDINARY_SPIKE_API_SECRET=... \
//   node review-real-photos.mjs --dir ~/real-photos --out ~/watermark-real-review --confirm-cloud <test cloud name>
//     [--old v1] [--new v3] [--width 1280]
//
// What it does, in this order, and nothing else:
//   1. refuses to run unless the cloud is the declared test cloud (not the Production cloud name, confirmed by typing it) and the
//      photos and the output folder are OUTSIDE any git work tree (a real photo must never end up in a commit);
//   2. checks that both named transformations exist on that cloud (provision.mjs creates them);
//   3. uploads each photo (5 to 12 files, jpg/png/webp, <= 15 MB) as an AUTHENTICATED asset with metadata stripped, under a throw-away folder;
//   4. downloads the signed watermarked derivative of each version into --out (old = lighter logo, new = the adopted heavier logo);
//   5. deletes every asset it created, always, also when a step failed (signed URLs never expire, so nothing is left behind);
//   6. prints only counts and file names. The photos are never printed, logged or copied anywhere but the test cloud and --out.
// Then run compose-review-sheet.py on --out to build the side-by-side sheet and the zoomed corners.
import { v2 as cloudinary } from 'cloudinary';
import { parseArgs } from 'node:util';
import { randomBytes } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const { values: a } = parseArgs({ options: {
  dir: { type: 'string' }, out: { type: 'string' }, 'confirm-cloud': { type: 'string' },
  old: { type: 'string', default: 'v1' }, new: { type: 'string', default: 'v3' }, width: { type: 'string', default: '1280' },
} });
const die = (m) => { console.error('Refused: ' + m); process.exit(2); };
const msg = (e) => e?.error?.message ?? e?.message ?? 'unknown';

const cloud = process.env.CLOUDINARY_SPIKE_CLOUD_NAME;
if (process.env.SPIKE_CONFIRM_NOT_PROD !== 'yes') die('set SPIKE_CONFIRM_NOT_PROD=yes (this tool is for the separate test cloud only).');
if (!cloud || !process.env.CLOUDINARY_SPIKE_API_KEY || !process.env.CLOUDINARY_SPIKE_API_SECRET) die('CLOUDINARY_SPIKE_CLOUD_NAME / _API_KEY / _API_SECRET are required.');
if (process.env.CLOUDINARY_PROD_CLOUD_NAME && cloud.toLowerCase() === process.env.CLOUDINARY_PROD_CLOUD_NAME.toLowerCase()) die('that is the Production cloud.');
if (a['confirm-cloud'] !== cloud) die('--confirm-cloud must equal the configured test cloud name (type it yourself).');
if (!a.dir || !a.out) die('--dir and --out are required.');
if (!/^v[0-9A-Za-z]{1,15}$/.test(a.old) || !/^v[0-9A-Za-z]{1,15}$/.test(a.new)) die('invalid watermark version.');
const width = Number(a.width); if (![480, 800, 1280, 1920].includes(width)) die('--width must be 480, 800, 1280 or 1920.');

const inGitTree = (p) => { try { execFileSync('git', ['-C', fs.existsSync(p) ? p : path.dirname(p), 'rev-parse', '--is-inside-work-tree'], { stdio: 'pipe' }); return true; } catch { return false; } };
const dir = path.resolve(a.dir.replace(/^~/, os.homedir())), out = path.resolve(a.out.replace(/^~/, os.homedir()));
if (!fs.existsSync(dir) || !fs.statSync(dir).isDirectory()) die('photo folder not found.');
fs.mkdirSync(out, { recursive: true });
if (inGitTree(dir) || inGitTree(out)) die('the photos and the output folder must be outside any git repository.');

const files = fs.readdirSync(dir).filter((f) => /\.(jpe?g|png|webp)$/i.test(f)).sort();
if (files.length < 5 || files.length > 12) die(`expected 5 to 12 photos, found ${files.length}.`);
for (const f of files) if (fs.statSync(path.join(dir, f)).size > 15 * 1024 * 1024) die(`${f} is larger than 15 MB.`);

cloudinary.config({ cloud_name: cloud, api_key: process.env.CLOUDINARY_SPIKE_API_KEY, api_secret: process.env.CLOUDINARY_SPIKE_API_SECRET, secure: true });
for (const v of [a.old, a.new]) {
  try { await cloudinary.api.transformation(`wm_${v}_w${width}`); }
  catch (e) { die(`named transformation wm_${v}_w${width} does not exist on the test cloud (${msg(e)}). Run provision.mjs first.`); }
}

const run = `hudhudnest-real-review/${randomBytes(5).toString('hex')}`;
const created = [];
let failed = 0;
try {
  for (const [i, f] of files.entries()) {
    const n = String(i + 1).padStart(2, '0');
    const id = `${run}/${n}`;
    const up = await cloudinary.uploader.upload(path.join(dir, f), { public_id: id, type: 'authenticated', overwrite: false, transformation: [{ flags: 'force_strip' }] });
    created.push(id);
    for (const [label, v] of [['old', a.old], ['new', a.new]]) {
      const url = cloudinary.url(id, { type: 'authenticated', sign_url: true, format: 'jpg', transformation: [{ transformation: `wm_${v}_w${width}` }] });
      const r = await fetch(url, { headers: { Accept: 'image/jpeg' } });
      if (r.status !== 200) { failed++; console.error(`photo ${n} ${label}: delivery answered ${r.status}`); continue; }
      fs.writeFileSync(path.join(out, `${n}-${label}-${v}.jpg`), Buffer.from(await r.arrayBuffer()));
    }
    console.log(`photo ${n}: ${up.width}x${up.height} done`);
  }
} catch (e) { failed++; console.error('run failed: ' + msg(e)); }
finally {
  let left = created.length;
  for (const id of created) { try { const r = await cloudinary.uploader.destroy(id, { type: 'authenticated', invalidate: true }); if (r.result === 'ok' || r.result === 'not found') left--; } catch { /* reported below */ } }
  console.log(left === 0 ? `cleanup: all ${created.length} uploaded assets deleted from the test cloud` : `cleanup INCOMPLETE: ${left} asset(s) remain under ${run} on the test cloud; delete them with cleanup-test-folder.mjs`);
  if (left !== 0) failed++;
}
console.log(failed === 0 ? `OK: derivatives written to ${out}. Next: python3 compose-review-sheet.py "${out}" --old ${a.old} --new ${a.new}` : `${failed} problem(s), see above`);
process.exit(failed === 0 ? 0 : 1);
