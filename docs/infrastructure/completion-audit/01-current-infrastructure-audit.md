# 01 — تدقيق البنية الحالية (قراءة فقط)

التاريخ: 2026-12-03. المنفّذ: Claude (جلسة على جهاز المؤسس). لم يُغيَّر أي شيء في Production أثناء هذا التدقيق.
لا يحتوي هذا الملف أي سر أو connection string.

## 1. الخلاصة

| المجال | الحالة | الدليل |
|---|---|---|
| الـ API على VPS | يعمل بثبات | `api.hudhudnest.com/health/ready` = 200، صفر Error/Critical في آخر ساعة، الحاوية Up 3 أيام بلا إعادة تشغيل |
| موارد الخادم | فائض كبير | RAM مستخدم 1.0 من 7.7 GB، القرص 6%، load 0.00، 2 vCPU |
| الإقلاع بعد إعادة تشغيل VPS | يعمل | Docker و containerd `enabled`، الحاويتان `restart=unless-stopped`، أُثبت بإعادة تشغيل فعلية في 2026-11-23 |
| المراقبة الداخلية (OTLP) | **متوقفة كلياً** | لا يوجد `Observability__Otlp__Endpoint` في api.env؛ السجل يحذّر "Observability is not exporting" |
| فحص الصحة الخارجي | يعمل | cron-job.org كل 10 دقائق على `/health/ready` مع بريد إلى عنوانين؛ GitHub "Uptime keepalive" (hudhudnest) |
| وظائف Netlify | **5 وظائف لا 4**، كلها تعمل حالياً | مختبرة حياً، انظر `02-netlify-functions-analysis.md` |
| النسخ الاحتياطية | تعمل | قاعدة البيانات: workflow يومي في `hudhudnest/HudhudNestApi` (نجاح يومي منذ 25.11) + تجربة استعادة أسبوعية؛ إعدادات الخادم: ملف مشفّر يومي + سحب إلى جهاز المؤسس |
| Render | Production وخدمات المراقبة الأربع موقوفة يدوياً (Suspended by you) | Staging باقٍ على Render بقرار المؤسس |

## 2. الخريطة المعمارية الحالية

```
                         ┌──────────────── Netlify (hudhudnest.com, www) ────────────────┐
 متصفح ─────────────────►│ Angular SPA (static)                                           │
                         │ Edge: auth-proxy  /api/auth/*, /api/security/csrf-token ───────┼──┐
                         │ Edge: social-crawler-meta  /properties/*, /landing, /offices/* ┼──┤ HTTPS
                         │ Edge: sitemap  /sitemap.xml ───────────────────────────────────┼──┤ (API_URL)
                         │ Edge: geo-country  /geo   (Netlify geo, لا يتصل بالـ API)       │  │
                         │ Edge: download-latest  /download, /download/android ── GitHub ─┼─►│ Releases
                         └────────────────────────────────────────────────────────────────┘  │
 تطبيق الجوال ─────────────────────────────────────────────────────────────┐                  │
                                                                            ▼                  ▼
                  ┌──────────────── VPS Hostinger 179.198.203.81 (hudhudnest-prod) ─────────────┐
                  │ UFW: 22/tcp, 80/tcp, 443/tcp, 443/udp فقط · fail2ban(sshd)                  │
                  │ ┌ Docker network hudhudnest_edge 172.30.10.0/24 ───────────────────────────┐ │
                  │ │ caddy:2.10.2  (80,443,443/udp منشورة) ──reverse_proxy──► api:8080 (expose) │ │
                  │ │  TLS: Let's Encrypt لـ api.hudhudnest.com (volume caddy_data)             │ │
                  │ │ api (ghcr.io/hudhudnest/hudhudnestapi:<sha>, mem 1.5 GB)                  │ │
                  │ └───────────────────────────────────────────────────────────────────────────┘ │
                  └──────┬───────────────┬──────────────┬──────────────┬───────────────┬─────────┘
                         ▼               ▼              ▼              ▼               ▼
                 Supabase PostgreSQL  Upstash Redis  Cloudinary   Resend/SMS/FCM   DeepL/Telegram
                 (session pooler 5432, (TLS)          (صور)        (بريد/OTP/إشعارات)
                  Max Pool Size=10)
 CI/CD: GitHub hudhudnest/HudhudNestApi ─ VPS Release ─► GHCR (public) ─ ssh مقيّد (ci-deploy.sh <sha>) ─► deploy.sh
 مرآة: Naeem-Ba/HudhudNestApi ─ "Mirror to hudhudnest" (fast-forward) ─► hudhudnest/HudhudNestApi
```

ملاحظة على نطاق المهمة: **لا يوجد PostgreSQL ولا Redis ولا Nginx على الخادم.** القاعدة مُدارة (Supabase)، والكاش مُدار (Upstash)، والـ reverse proxy هو **Caddy** لا Nginx. أي متطلب "مراقبة PostgreSQL/Redis/Nginx" يجب ترجمته إلى ما هو موجود فعلاً (انظر 03).

## 3. الخدمات والحاويات على الخادم

| الحاوية | الصورة | المنافذ | Restart | حد الذاكرة | الاستهلاك الحالي | Healthcheck |
|---|---|---|---|---|---|---|
| hudhudnest-caddy-1 | caddy:2.10.2-alpine | 80, 443, 443/udp (منشورة) | unless-stopped | 256 MB | 14 MB | لا (Caddy يفحص الـ API عبر `health_uri /health/live`) |
| hudhudnest-api-1 | ghcr.io/hudhudnest/hudhudnestapi:<sha> | 8080 (داخلي فقط) | unless-stopped | 1.5 GB | 425 MB | لا (الصورة chiseled بلا shell)؛ `deploy.sh` يفحص `/health/ready` |
| migrator (profile migrate) | ghcr.io/hudhudnest/hudhudnestapi-migrator:<sha> | لا شيء | no | — | يعمل عند الطلب فقط | — |

Volumes: `hudhudnest_caddy_data` (حساب ACME والشهادات)، `hudhudnest_caddy_config`. لا volumes لبيانات التطبيق (البيانات خارج الخادم).
Docker: سجلات json-file بحد 10 MB × 3، `live-restore: true`، صور: 1.29 GB منها 330 MB قابلة للتنظيف (تنظيف أسبوعي مجدول).

## 4. الشبكة والحماية

| البند | القيمة |
|---|---|
| منافذ مفتوحة للخارج (فحص من خارج الخادم) | 22، 80، 443 فقط؛ 2019/5432/8080/6379 مغلقة |
| SSH | `PermitRootLogin no`، `PasswordAuthentication no`، `MaxAuthTries 3`؛ 3 مفاتيح: إدارة (بعبارة مرور)، `gha-deploy` مقيّد بـ `ci-deploy.sh`، مفتاح سحب النسخ مقيّد بـ `backup-pull-only.sh` |
| fail2ban | فعّال، sshd jail |
| تحديثات أمنية | unattended-upgrades، أمنية فقط، بلا إعادة تشغيل تلقائية |
| قاعدة ذهبية | لا `ports:` لأي خدمة غير Caddy (منافذ Docker المنشورة تتجاوز UFW) |

## 5. DNS و TLS

| السجل | القيمة | المزوّد |
|---|---|---|
| hudhudnest.com / www | NETLIFY → hudhudnest.netlify.app | Netlify DNS (NS1) |
| api | A 179.198.203.81، AAAA 2a02:4780:7e:c3cb::1، TTL 300 | Netlify DNS |
| staging-api | CNAME → propertyapi-staging-api.onrender.com | Netlify DNS |
| MX / SPF / DMARC / Resend DKIM | ImprovMX + Resend | Netlify DNS |

TLS على الخادم: Let's Encrypt (YE2) لـ api.hudhudnest.com، تجديد تلقائي بواسطة Caddy.

## 6. متغيرات البيئة (أسماء فقط)

`/opt/hudhudnest/.env` (بلا أسرار): `API_IMAGE`، `MIGRATOR_IMAGE`، `API_DOMAINS`.
`/opt/hudhudnest/api.env` (600): 55 مفتاحاً، منها: `DATABASE_URL` و`ConnectionStrings__DefaultConnection` (key=value مع `Maximum Pool Size=10`)، Redis (3 مفاتيح)، JWT، OTP، `EdgeProxy__SharedSecret`، Cloudinary، Resend، SMS/Twilio/Telegram، FCM، DeepL، `DataProtection__KeyEncryptionCertificate(+Password)`، `Geocoding__*` (أُضيفت بعد 25.11).
**لا يوجد أي مفتاح `Observability__Otlp__*`** — هذا سبب توقف التصدير (القسم 8).

## 7. CI/CD

| Workflow | المستودع | الحالة | ملاحظة |
|---|---|---|---|
| VPS Release | hudhudnest | يعمل (deploy=true مُثبت، 0 فشل من 131 فحصاً أثناء نشر) | البيئة `vps-production` |
| Mirror to hudhudnest | Naeem-Ba | يعمل | fast-forward فقط |
| Database Backup / Restore Drill | hudhudnest | يعمل يومياً / أسبوعياً | المكرر في Naeem-Ba يفشل بسبب الفوترة (مقترح تعطيله، ينتظر الموافقة) |
| Observability Static Validation | Naeem-Ba | ينجح | يتحقق من صلاحية الـ compose/الإعدادات، **لا** من تشغيل حي |
| Production Gate / rollback-production | Naeem-Ba | ما زالت تحتوي مراجع Render (deploy hooks, RENDER_API_KEY) | لا تنشر إلى VPS؛ موثقة كتبعية قديمة، لم تُعدَّل |
| Uptime keepalive | كلاهما | hudhudnest ينجح؛ Naeem-Ba يفشل (فوترة) | يفحص api.hudhudnest.com |

## 8. Staging مقابل Production

- Production: VPS (API) + Netlify (واجهة) + Supabase/Upstash للإنتاج.
- Staging: كلياً على Render (staging-api + 4 خدمات مراقبة staging + hudhudnest-redis) + فرع Netlify `staging`. قاعدة staging منفصلة (`STAGING_DATABASE_URL` في GitHub).
- الفصل قائم. لكن **لا توجد بيئة staging على الخادم**، فالمرحلة "نفّذ على Staging أولاً" لا يمكن تحقيقها حرفياً لمكونات الخادم (انظر 04 للبديل).

## 9. انحرافات وتبعيات قديمة وجدها التدقيق (موثقة، لم تُعالج)

1. `/opt/hudhudnest/scripts/migrate.sh` على الخادم أقدم من نسخة المستودع (ينقصه فحص `ConnectionStrings__DefaultConnection` الذي أُضيف في #458). docker-compose.yml وCaddyfile وبقية السكربتات مطابقة للمستودع (اختلاف Caddyfile في نهايات الأسطر فقط).
2. متغير المستودع `PRODUCTION_BASE_URL` = `https://wohnungen-api.onrender.com` في المستودعين.
3. CSP في netlify.toml ما زال يسمح بـ `*.onrender.com`؛ وconnect-src لا يحتاجه بعد التحويل. (Report-Only، لا أثر وظيفي.)
4. `src/app/core/auth/auth-api-base-url.ts` و`csrf-token.service.ts` في الواجهة يذكران onrender (للتحقق في مرحلة لاحقة).
5. Production Gate وrollback-production مرتبطان بـ Render.
6. خدمة Render القديمة: DATABASE_URL أُبطلت، لكنها لا تسري إلا بإعادة نشر؛ الحماية الفعلية هي الإيقاف اليدوي.

## 10. ما لم يُتحقق منه

- لم تُقرأ سجلات Render أو Netlify الداخلية.
- لم تُختبر Notfallmodus (طريق الطوارئ في hPanel).
- لم تُختبر وظيفة auth-proxy بتسجيل دخول حقيقي في Safari (اختُبرت بحساب وهمي فقط: 401 صحيح، وSet-Cookie يُمرَّر بشكل منفصل).
