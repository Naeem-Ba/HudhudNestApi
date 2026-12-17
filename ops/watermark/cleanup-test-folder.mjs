// Removes everything under a test folder prefix from the TEST cloud (all delivery types). Refuses the production cloud.
//   CLEAN_CLOUD_NAME / CLEAN_API_KEY / CLEAN_API_SECRET + --prefix hudhudnest-bf/<run> --confirm-cloud <name>
import { v2 as cloudinary } from 'cloudinary';
import { parseArgs } from 'node:util';
const { values: a } = parseArgs({ options: { prefix: { type: 'string' }, 'confirm-cloud': { type: 'string' } } });
const cloud = process.env.CLEAN_CLOUD_NAME;
if (!cloud || !a.prefix || a['confirm-cloud'] !== cloud || !/^hudhudnest-(bf|it)\//.test(a.prefix)) { console.error('Refused: needs CLEAN_* env, a hudhudnest-bf/ or hudhudnest-it/ prefix and a matching --confirm-cloud.'); process.exit(2); }
if (process.env.CLOUDINARY_PROD_CLOUD_NAME && cloud.toLowerCase() === process.env.CLOUDINARY_PROD_CLOUD_NAME.toLowerCase()) { console.error('Refused: production cloud.'); process.exit(2); }
cloudinary.config({ cloud_name: cloud, api_key: process.env.CLEAN_API_KEY, api_secret: process.env.CLEAN_API_SECRET, secure: true });
for (const type of ['authenticated', 'upload', 'private']) {
  try { const r = await cloudinary.api.delete_resources_by_prefix(a.prefix, { type, invalidate: true }); console.log(type, Object.keys(r.deleted ?? {}).length, 'deleted'); }
  catch (e) { console.log(type, 'error:', e?.error?.message ?? e?.message ?? 'unknown'); }
}
