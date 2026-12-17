// Creates (or refreshes) the logo layer and the approved named transformations of one watermark version.
//   (a negative angle needs the = form: --angle=-30; gravity/angle/opacity/relative-width/margin default to the approved design: centre, -28 degrees, 48 % wide, 22 % opacity)
//   node provision.mjs --version v1 --logo ./watermark-logo-v1.png --layer hudhudnest/watermark/logo_v1 [--dry-run]
// Credentials come from the environment, never from arguments or files:
//   PROVISION_CLOUD_NAME, PROVISION_API_KEY, PROVISION_API_SECRET
// Safety: the target cloud name must be repeated with --confirm-cloud <name>. Without it, or with --dry-run, nothing
// is sent. Named transformations are cloud-wide, so on a cloud shared by Staging and Production a new version
// (wm_v2_*) is created beside the old one; nothing is deleted or overwritten here.
import { v2 as cloudinary } from 'cloudinary';
import { parseArgs } from 'node:util';

const { values: a } = parseArgs({ options: {
  version: { type: 'string', default: 'v1' }, logo: { type: 'string' }, layer: { type: 'string' },
  opacity: { type: 'string', default: '22' }, 'relative-width': { type: 'string', default: '0.48' }, margin: { type: 'string', default: '0' },
  gravity: { type: 'string', default: 'center' }, angle: { type: 'string', default: '-28' },
  'confirm-cloud': { type: 'string' }, 'dry-run': { type: 'boolean', default: false } } });

const WIDTHS = [480, 800, 1280, 1920];
if (!/^[A-Za-z0-9]{1,16}$/.test(a.version)) { console.error('Invalid --version (letters and digits, up to 16).'); process.exit(2); }
if (!a.layer || !a.logo) { console.error('--layer (public id of the logo layer) and --logo (png file) are required.'); process.exit(2); }

for (const [k, re] of [['gravity', /^(south_east|south_west|north_east|north_west|south|north|east|west|center)$/], ['angle', /^-?\d{1,3}$/], ['opacity', /^\d{1,3}$/], ['relative-width', /^0?\.\d{1,3}$|^1$/], ['margin', /^0?\.\d{1,3}$|^0$/]]) {
  if (!re.test(a[k])) { console.error(`Invalid --${k}.`); process.exit(2); } }
const layerId = a.layer.replaceAll('/', ':');          // folders in a layer id use ':'
const angle = a.angle === '0' ? '' : `,a_${a.angle}`;   // rotation is applied to the layer only
const definition = (w) =>
  `c_limit,w_${w}/l_${layerId},w_${a['relative-width']},fl_relative,o_${a.opacity}${angle}/fl_layer_apply,g_${a.gravity},x_${a.margin},y_${a.margin}/fl_force_strip`;
const named = (w) => `wm_${a.version}_w${w}`;

if (a['dry-run']) { for (const w of WIDTHS) console.log(`${named(w)} = ${definition(w)}`); console.log(`layer asset: ${a.layer} <- ${a.logo}`); process.exit(0); }

const cloud = process.env.PROVISION_CLOUD_NAME;
if (!cloud || !process.env.PROVISION_API_KEY || !process.env.PROVISION_API_SECRET) { console.error('Missing PROVISION_CLOUD_NAME / PROVISION_API_KEY / PROVISION_API_SECRET.'); process.exit(2); }
if (a['confirm-cloud'] !== cloud) { console.error('Refusing: --confirm-cloud must repeat the target cloud name exactly.'); process.exit(2); }
cloudinary.config({ cloud_name: cloud, api_key: process.env.PROVISION_API_KEY, api_secret: process.env.PROVISION_API_SECRET, secure: true });

const msg = (e) => e?.error?.message ?? e?.message ?? 'unknown';   // never print the raw error: SDK errors can embed the credentials
try {
  // The layer is a public asset by design (it is the logo itself); it is not overwritten if it already exists.
  const parts = a.layer.split('/'); const publicId = parts.pop(); const folder = parts.join('/');
  try { await cloudinary.api.resource(a.layer, { type: 'upload' }); console.log(`layer exists: ${a.layer}`); }
  catch { const r = await cloudinary.uploader.upload(a.logo, { public_id: publicId, folder, type: 'upload', overwrite: false }); console.log(`layer uploaded: ${r.public_id}`); }

  for (const w of WIDTHS) {
    const name = named(w);
    try { await cloudinary.api.create_transformation(name, definition(w)); console.log(`created ${name}`); }
    catch (e) { if (/already exists/i.test(msg(e))) console.log(`exists  ${name} (left unchanged)`); else throw e; }
    await cloudinary.api.update_transformation(name, { allowed_for_strict: true });
  }
  console.log('done. Strict transformations is a manual dashboard setting (Settings > Security); verify it with smoke.mjs.');
} catch (e) { console.error('FAILED: ' + msg(e)); process.exit(1); }
