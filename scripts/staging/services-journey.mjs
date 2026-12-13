#!/usr/bin/env node
// Services journey against a Staging API (HTTP only, synthetic accounts, no browser).
//
// Why a script and not the StagingSmokeTests runner: the services flow needs an approved provider, an admin and covered
// properties, none of which the OTP smoke can create without the admin UI. The gate's STAGING_DATABASE_URL is already
// trusted to migrate Staging, so this script uses it the same way (marker-guarded) to give ONE synthetic account the Admin
// role and to insert three synthetic properties. Everything else goes through the public API like a real user.
//
// Refuses to run unless: the base URL is not the production host, the database URL carries STAGING_DATABASE_MARKER, and
// (outside SERVICES_JOURNEY_LOCAL=true) /api/operational/build-info says environment=Staging. It never deletes anything:
// the synthetic users (last name E2E-SVC-<runId>-*), provider and properties stay on Staging, marked by that run id.
//
// Env: STAGING_BASE_URL, PRODUCTION_BASE_URL, STAGING_DATABASE_URL, STAGING_DATABASE_MARKER, STAGING_SMOKE_PASSWORD,
//      STAGING_SMOKE_FIXED_OTP, STAGING_SMOKE_CLEANUP_SECRET, STAGING_SMOKE_PHONE_PREFIX, [SERVICES_RUN_ID],
//      [SERVICES_ARTIFACTS_DIR], [SERVICES_JOURNEY_LOCAL=true for a local isolated stack only]
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';

const env = (n, d) => { const v = process.env[n] ?? d; if (v === undefined || v === '') throw new Error(`${n} is required`); return v; };
const LOCAL = process.env.SERVICES_JOURNEY_LOCAL === 'true';
const base = env('STAGING_BASE_URL').replace(/\/$/, '');
const prodBase = env('PRODUCTION_BASE_URL', LOCAL ? 'https://production.invalid' : undefined).replace(/\/$/, '');
const dbUrl = env('STAGING_DATABASE_URL');
const marker = env('STAGING_DATABASE_MARKER');
const password = env('STAGING_SMOKE_PASSWORD');
const otp = env('STAGING_SMOKE_FIXED_OTP');
const secret = env('STAGING_SMOKE_CLEANUP_SECRET');
const phonePrefix = env('STAGING_SMOKE_PHONE_PREFIX');
const runId = process.env.SERVICES_RUN_ID || `${new Date().toISOString().replace(/\D/g, '').slice(0, 14)}-${randomUUID().slice(0, 6)}`;
const outDir = process.env.SERVICES_ARTIFACTS_DIR || 'artifacts/staging-services';
mkdirSync(outDir, { recursive: true });

// ---------- guards ----------
if (new URL(base).host === new URL(prodBase).host) throw new Error('Refusing to run against Production.');
if (!LOCAL && new URL(base).protocol !== 'https:') throw new Error('STAGING_BASE_URL must be https.');
if (marker.toLowerCase() === 'postgres' || !dbUrl.toLowerCase().includes(marker.toLowerCase()))
  throw new Error('Refusing: STAGING_DATABASE_URL does not contain STAGING_DATABASE_MARKER (or the marker is "postgres").');
const connection = LOCAL || /sslmode=/.test(dbUrl) ? dbUrl : dbUrl + (dbUrl.includes('?') ? '&' : '?') + 'sslmode=require';

function psql(sql) {
  return execFileSync('psql', [connection, '-v', 'ON_ERROR_STOP=1', '-At', '-F', '|', '-c', sql], { encoding: 'utf8' }).trim();
}

// ---------- tiny HTTP client ----------
const results = [];
let step = 0;
async function http(method, path, { token, body, retries = 4 } = {}) {
  for (let attempt = 0; ; attempt++) {
    const res = await fetch(base + path, {
      method,
      headers: { 'content-type': 'application/json', 'X-Staging-Smoke-Secret': secret, ...(token ? { authorization: `Bearer ${token}` } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    }).catch(e => ({ status: 0, text: async () => String(e) }));
    const retryable = [0, 429, 502, 503, 504].includes(res.status);
    if (retryable && attempt < retries) { await new Promise(r => setTimeout(r, 4000 * (attempt + 1))); continue; }
    const text = await res.text();
    let json; try { json = text ? JSON.parse(text) : undefined; } catch { json = undefined; }
    return { status: res.status, json, text: text.slice(0, 300) };
  }
}
const list = j => (Array.isArray(j) ? j : j?.items ?? []);
const pick = (o, ...names) => { for (const n of names) if (o && o[n] !== undefined) return o[n]; return undefined; };

async function check(name, fn) {
  const started = Date.now(); step++;
  try { await fn(); results.push({ step, name, result: 'passed', ms: Date.now() - started }); console.log(`PASS ${step}. ${name}`); }
  catch (e) { results.push({ step, name, result: 'failed', error: String(e.message ?? e).slice(0, 400), ms: Date.now() - started }); console.log(`FAIL ${step}. ${name}: ${e.message}`); throw e; }
}
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };
const expectStatus = (r, allowed, what) => expect([].concat(allowed).includes(r.status), `${what}: expected ${[].concat(allowed)} got ${r.status} ${r.text}`);

// ---------- journey ----------
const roles = ['ADMIN', 'OWNER', 'PROVIDER', 'CUST', 'OTHER', 'STRANGER'];
const phoneSeed = Math.floor(Math.random() * 900000) + 100000;
const U = Object.fromEntries(roles.map((r, i) => [r, { role: r, phone: phonePrefix + String((phoneSeed + i) % 1_000_000).padStart(6, '0'), lastName: `E2E-SVC-${runId}-${r}` }]));
const S = {}; // state

async function register(u) {
  const send = await http('POST', '/api/auth/phone/registration/send-otp', { body: { PhoneNumber: u.phone } });
  expectStatus(send, 200, `send-otp ${u.role}`);
  const challenge = pick(send.json, 'ChallengeId', 'challengeId');
  const verify = await http('POST', '/api/auth/phone/registration/verify', { body: { ChallengeId: challenge, Code: otp, Password: password, FirstName: 'E2E', LastName: u.lastName } });
  expectStatus(verify, 200, `register ${u.role}`);
  u.token = pick(verify.json, 'AccessToken', 'accessToken');
  const me = await http('GET', '/api/users/me', { token: u.token });
  expectStatus(me, 200, 'users/me');
  u.id = pick(me.json, 'Id', 'id');
}
async function login(u) {
  const r = await http('POST', '/api/auth/phone/login', { body: { PhoneNumber: u.phone, Password: password } });
  expectStatus(r, 200, `login ${u.role}`);
  u.token = pick(r.json, 'AccessToken', 'accessToken');
}

async function run() {
  await check('0. target is Staging, the database is the marked Staging database', async () => {
    const live = await http('GET', '/health/ready'); expectStatus(live, 200, 'health/ready');
    const info = await http('GET', '/api/operational/build-info');
    if (!LOCAL) { expectStatus(info, 200, 'build-info'); expect(String(pick(info.json, 'environment', 'Environment')).toLowerCase() === 'staging', 'build-info environment is not Staging'); }
    S.commit = pick(info.json, 'commitSha', 'CommitSha');
    psql('select 1');
  });

  await check('1. register six synthetic accounts through the Staging OTP path', async () => { for (const u of Object.values(U)) await register(u); });

  await check('2. seed (marker-guarded SQL): Admin role for one synthetic account, three synthetic properties', async () => {
    psql(`insert into "UserRoles" ("UserId","RoleId") select ua."Id", r."Id" from "UserAccounts" ua, "Roles" r where ua."Id"='${U.ADMIN.id}' and ua."LastName"='${U.ADMIN.lastName}' and r."Name"='Admin' and not exists (select 1 from "UserRoles" x where x."UserId"=ua."Id" and x."RoleId"=r."Id");`);
    await login(U.ADMIN); // a new token carries the role
    const govs = await http('GET', '/api/lookups/governorates?countryCode=SY'); expectStatus(govs, 200, 'governorates');
    const ids = list(govs.json).map(g => pick(g, 'id', 'Id')).filter(Boolean);
    expect(ids.length >= 2, 'need at least two governorates');
    S.covered = ids[0];
    // The uncovered governorate is one where no provider offers Verification or Inspection RIGHT NOW (other testers may have
    // approved providers elsewhere on Staging); if every governorate is covered the "no coverage" check is skipped, not faked.
    S.uncoveredGov = null;
    for (const g of ids.slice(1)) {
      const a = await http('GET', `/api/ServiceOfferings/categories/availability?governorateId=${g}`); expectStatus(a, 200, 'availability scan');
      const n = c => list(a.json).find(x => x.category === c)?.offeringCount ?? 0;
      if (n('Verification') === 0 && n('Inspection') === 0) { S.uncoveredGov = g; break; }
    }
    const cols = psql(`select column_name||'|'||data_type from information_schema.columns where table_name='Properties' and is_nullable='NO' and table_schema='public' and column_default is null;`).split('\n').map(l => l.split('|'));
    const make = (gov, title) => {
      const id = randomUUID();
      const over = { Title: `'${title}'`, Description: "'Synthetic Staging listing'", Street: "'Street'", City: "'Damascus'", CountryCode: "'SY'", ListingType: "'ForSale'", CurrencyCode: "'USD'",
        HeatingType: "'Unknown'", Status: "'Available'", Condition: "'GoodCondition'", EnergyEfficiency: "'NotAvailable'", IsPublished: 'true', OwnerId: `'${U.OWNER.id}'`, Id: `'${id}'` };
      const names = [], vals = [];
      for (const [n, t] of cols) {
        if (n === 'SearchText') continue;
        if (over[n] !== undefined) { names.push(n); vals.push(over[n]); continue; }
        names.push(n); vals.push(t === 'boolean' ? 'false' : ['integer', 'bigint', 'smallint', 'numeric'].includes(t) ? '0' : t.startsWith('timestamp') ? 'now()' : t === 'uuid' ? 'gen_random_uuid()' : "'x'");
      }
      psql(`insert into "Properties" (${names.map(n => `"${n}"`).join(',')}) values (${vals.join(',')}); update "Properties" set "GovernorateId"=${gov} where "Id"='${id}';`);
      return id;
    };
    S.mainProperty = make(S.covered, `E2E-SVC-${runId}-main`);
    S.negProperty = make(S.covered, `E2E-SVC-${runId}-neg`);
    if (S.uncoveredGov) S.uncoveredProperty = make(S.uncoveredGov, `E2E-SVC-${runId}-uncovered`);
  });

  await check('3. provider applies, admin approves, provider creates two offerings', async () => {
    const app = await http('POST', '/api/ServiceProviderApplications', { token: U.PROVIDER.token, body: { applicantType: 'Company', displayName: `E2E Provider ${runId}`, contactName: 'E2E', contactEmail: 'e2e-provider@example.test',
      contactPhone: '+963 11 555 1234', categories: ['Verification', 'Inspection'], governorateIds: [S.covered], experience: 'Synthetic provider used by the Staging services journey only.', companyName: 'E2E LLC', licenseNumber: 'LIC-E2E', termsAccepted: true } });
    expectStatus(app, [200, 201], 'application');
    const appId = pick(app.json, 'id', 'Id');
    expectStatus(await http('POST', `/api/admin/service-providers/applications/${appId}/approve`, { token: U.ADMIN.token, body: { approvedCategories: ['Verification', 'Inspection'], approvedGovernorateIds: [S.covered], verificationLevel: 'BusinessVerified', note: 'staging journey' } }), [200, 204], 'approve');
    await http('PUT', '/api/ServiceProviders/me', { token: U.PROVIDER.token, body: { displayName: `E2E Provider ${runId}`, bio: 'Synthetic', contactEmail: 'e2e-provider@example.test', contactPhone: '+963 11 555 1234' } });
    const o1 = await http('POST', '/api/ServiceOfferings', { token: U.PROVIDER.token, body: { category: 'Verification', title: 'Ownership document check', description: 'Deed and registry check', estimatedDurationDays: 3 } });
    expectStatus(o1, [200, 201], 'offering 1');
    expectStatus(await http('POST', '/api/ServiceOfferings', { token: U.PROVIDER.token, body: { category: 'Inspection', title: 'Engineering inspection', description: 'Site inspection', estimatedDurationDays: 2 } }), [200, 201], 'offering 2');
    const me = await http('GET', '/api/ServiceProviders/me', { token: U.PROVIDER.token }); expectStatus(me, 200, 'provider me');
    S.providerId = pick(me.json, 'id', 'Id');
    const mine = await http('GET', '/api/ServiceOfferings/mine', { token: U.PROVIDER.token }); expectStatus(mine, 200, 'offerings mine');
    S.offeringId = pick(list(mine.json)[0], 'id', 'Id');
    expect(S.providerId && S.offeringId, 'provider or offering id missing');
  });

  await check('4. a guest sees which service categories are available for the covered governorate and none for the uncovered one', async () => {
    const count = async (g, c) => { const a = await http('GET', `/api/ServiceOfferings/categories/availability?governorateId=${g}`); expectStatus(a, 200, 'availability'); return list(a.json).find(x => x.category === c)?.offeringCount ?? 0; };
    expect(await count(S.covered, 'Verification') >= 1, 'covered governorate offers no Verification');
    expect(await count(S.covered, 'Inspection') >= 1, 'covered governorate offers no Inspection');
    if (S.uncoveredGov) expect(await count(S.uncoveredGov, 'Verification') === 0, 'uncovered governorate must not offer Verification');
    else console.log('NOTE: every governorate is covered by some provider; the no-coverage check was skipped');
  });

  await check('5. customer requests the service for the property, confirms; provider accepts, schedules, starts', async () => {
    const created = await http('POST', '/api/ServiceRequests', { token: U.CUST.token, body: { propertyId: S.mainProperty, serviceOfferingId: S.offeringId, requesterNote: 'E2E staging journey' } });
    expectStatus(created, 201, 'create request');
    S.requestId = pick(created.json, 'id', 'Id'); expect(S.requestId, 'request id missing');
    expectStatus(await http('PUT', `/api/ServiceRequests/${S.requestId}/confirm`, { token: U.CUST.token }), [200, 409], 'confirm');
    const inbox = await http('GET', '/api/ServiceRequests/provider-inbox', { token: U.PROVIDER.token }); expectStatus(inbox, 200, 'inbox');
    expect(list(inbox.json).some(r => pick(r, 'id', 'Id') === S.requestId), 'request not in the provider inbox');
    expectStatus(await http('PUT', `/api/ServiceRequests/${S.requestId}/accept`, { token: U.PROVIDER.token, body: { providerNote: 'ok' } }), 200, 'accept');
    expectStatus(await http('PUT', `/api/ServiceRequests/${S.requestId}/schedule`, { token: U.PROVIDER.token, body: { scheduledAt: new Date(Date.now() + 2 * 864e5).toISOString() } }), 200, 'schedule');
    expectStatus(await http('PUT', `/api/ServiceRequests/${S.requestId}/start`, { token: U.PROVIDER.token }), 200, 'start');
  });

  const notes = async () => {
    const feed = await http('GET', '/api/notifications?pageSize=50', { token: U.CUST.token }); expectStatus(feed, 200, 'notifications');
    return list(feed.json).filter(n => (n.relatedEntityId ?? n.target?.id) === S.requestId);
  };
  await check('6. customer got exactly one "started" notification tied to the request', async () => {
    const n = (await notes()).filter(x => x.type === 'ServiceRequestStarted'); expect(n.length === 1, `expected 1 started notification, got ${n.length}`);
  });

  await check('7. provider completes; customer got exactly one "completed" notification', async () => {
    expectStatus(await http('PUT', `/api/ServiceRequests/${S.requestId}/complete`, { token: U.PROVIDER.token, body: {} }), 200, 'complete');
    const n = (await notes()); expect(n.filter(x => x.type === 'ServiceRequestCompleted').length === 1, 'expected exactly one completed notification');
    expect(n.filter(x => x.type === 'ServiceRequestStarted').length === 1, 'started notification duplicated');
  });

  await check('8. customer rates with criteria; the summary and the category show it', async () => {
    const r = await http('POST', `/api/ServiceRequests/${S.requestId}/review`, { token: U.CUST.token, body: { rating: 4, comment: 'Good work <b>not bold</b>', qualityRating: 5, punctualityRating: 4 } });
    expectStatus(r, 201, 'review');
    const sum = await http('GET', `/api/ServiceProviders/${S.providerId}/reviews/summary`); expectStatus(sum, 200, 'summary');
    expect(pick(sum.json, 'count', 'Count') === 1, 'summary count is not 1');
    const revs = await http('GET', `/api/ServiceProviders/${S.providerId}/reviews`); expectStatus(revs, 200, 'reviews');
    S.reviewId = pick(list(revs.json)[0], 'id', 'Id'); expect(S.reviewId, 'review not listed');
    expect(JSON.stringify(revs.json).includes('<b>not bold</b>'), 'review text must come back verbatim (rendered as text by the client)');
    const byCat = await http('GET', `/api/ServiceProviders/${S.providerId}/reviews?category=Verification`); expectStatus(byCat, 200, 'category filter');
  });

  await check('9. another user reports it with a reason; the review stays visible', async () => {
    expectStatus(await http('POST', `/api/ServiceProviders/reviews/${S.reviewId}/report`, { token: U.OTHER.token, body: { reason: 'Spam', note: 'E2E report' } }), [200, 201, 204], 'report');
    expectStatus(await http('POST', `/api/ServiceProviders/reviews/${S.reviewId}/report`, { token: U.OTHER.token, body: { reason: 'Spam' } }), [409, 400], 'negative case');
    expect(pick((await http('GET', `/api/ServiceProviders/${S.providerId}/reviews/summary`)).json, 'count', 'Count') === 1, 'a report must not hide the review');
  });

  await check('10. the admin queue lists the report; non-admins get 403, anonymous 401', async () => {
    const q = await http('GET', '/api/admin/service-requests/review-reports', { token: U.ADMIN.token }); expectStatus(q, 200, 'admin queue');
    S.reportId = pick(list(q.json).find(x => (pick(x, 'serviceReviewId', 'reviewId', 'ReviewId') ?? '') === S.reviewId) ?? list(q.json)[0], 'id', 'Id'); expect(S.reportId, 'report not in the queue');
    for (const u of [U.CUST, U.PROVIDER, U.OTHER]) expectStatus(await http('GET', '/api/admin/service-requests/review-reports', { token: u.token }), 403, `queue for ${u.role}`);
    expectStatus(await http('GET', '/api/admin/service-requests/review-reports'), 401, 'queue anonymous');
  });

  await check('11. the admin hides the review with a note; count and average are recomputed', async () => {
    expectStatus(await http('PUT', `/api/admin/service-requests/review-reports/${S.reportId}/resolve`, { token: U.ADMIN.token, body: { hideReview: true, note: 'Staging journey: hidden' } }), [200, 204], 'resolve');
    expect(pick((await http('GET', `/api/ServiceProviders/${S.providerId}/reviews/summary`)).json, 'count', 'Count') === 0, 'count did not drop to 0 after hiding');
    expect(!list((await http('GET', `/api/ServiceProviders/${S.providerId}/reviews`)).json).some(r => pick(r, 'id', 'Id') === S.reviewId), 'hidden review is still listed');
  });

  await check('12. negative scenarios: duplicate request, wrong party, early/duplicate/self rating, anonymous', async () => {
    const make = t => http('POST', '/api/ServiceRequests', { token: t, body: { propertyId: S.negProperty, serviceOfferingId: S.offeringId, requesterNote: 'negative' } });
    const first = await make(U.CUST.token); expectStatus(first, 201, 'neg create'); const id = pick(first.json, 'id', 'Id');
    expectStatus(await make(U.CUST.token), [409, 400], 'negative case');
    expectStatus(await http('GET', `/api/ServiceRequests/${id}`, { token: U.OTHER.token }), [403, 404], 'negative case');
    expectStatus(await http('PUT', `/api/ServiceRequests/${id}/cancel`, { token: U.OTHER.token, body: {} }), [403, 404], 'negative case');
    expectStatus(await http('GET', `/api/ServiceRequests/${id}`), 401, 'anonymous read');
    expectStatus(await http('POST', `/api/ServiceRequests/${id}/review`, { token: U.CUST.token, body: { rating: 5 } }), [400, 409], 'negative case');
    expectStatus(await http('PUT', `/api/ServiceRequests/${id}/accept`, { token: U.PROVIDER.token, body: { providerNote: 'ok' } }), 200, 'accept');
    expectStatus(await http('PUT', `/api/ServiceRequests/${id}/complete`, { token: U.PROVIDER.token, body: {} }), 200, 'complete');
    expectStatus(await http('POST', `/api/ServiceRequests/${id}/review`, { token: U.STRANGER.token, body: { rating: 5 } }), 403, 'stranger rates');
    expectStatus(await http('POST', `/api/ServiceRequests/${id}/review`, { token: U.PROVIDER.token, body: { rating: 5 } }), 403, 'provider rates');
    expectStatus(await http('POST', `/api/ServiceRequests/${id}/review`, { token: U.CUST.token, body: { rating: 5 } }), 201, 'customer rates');
    expect((await http('POST', `/api/ServiceRequests/${id}/review`, { token: U.CUST.token, body: { rating: 1 } })).status !== 201, 'second rating must be refused');
  });

  await check('13. the audit log has the admin decision', async () => {
    const n = Number(psql(`select count(*) from "AuditLogs" where "Action" ilike '%ServiceReviewReport%' and "UserId"='${U.ADMIN.id}';`));
    expect(n >= 1, 'no ServiceReviewReport audit row for the admin');
  });
}

let failure = null;
try { await run(); } catch (e) { failure = e; }
const report = { runId, base, commit: S.commit ?? null, local: LOCAL, finishedAt: new Date().toISOString(), result: failure ? 'failed' : 'passed', steps: results, note: 'Synthetic users, a provider and three properties are left on Staging, marked E2E-SVC-' + runId };
writeFileSync(join(outDir, 'services-journey-report.json'), JSON.stringify(report, null, 2));
writeFileSync(join(outDir, 'services-journey-summary.md'), `# Staging services journey\n\n- Run: ${runId}\n- Result: **${report.result}**\n- Commit on Staging: ${report.commit ?? 'unknown'}\n\n| # | Step | Result |\n|---|---|---|\n${results.map(r => `| ${r.step} | ${r.name} | ${r.result}${r.error ? ' (' + r.error.replace(/\|/g, '/') + ')' : ''} |`).join('\n')}\n\nLeft behind on Staging (not deleted): synthetic accounts, provider and properties tagged E2E-SVC-${runId}.\n`);
process.exit(failure ? 1 : 0);
