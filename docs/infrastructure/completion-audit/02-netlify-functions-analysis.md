# 02 — تحليل وظائف Netlify Edge

المصدر: `Naeem-Ba/HudhudNest` (master `4b0ea32`, 2026-12-03)، مجلد `netlify/edge-functions/`، و`netlify.toml`، و`public/_redirects`.
الاختبار الحي: `https://hudhudnest.com`، 2026-12-03، دون أي حساب حقيقي.

## تصحيح للعدد

الخطة الأصلية (RUNBOOK §8) ذكرت **4** وظائف. يوجد اليوم **5**: أُضيفت `download-latest` في 2026-12-02 (`10bbaf9`). كل وظيفة تعلن مساراتها في `export const config` داخل الملف نفسه (لا في netlify.toml).

| # | الوظيفة | المسارات | تتصل بالـ API؟ | الحالة الحية |
|---|---|---|---|---|
| 1 | auth-proxy | `/api/auth/*`، `/api/security/csrf-token` | نعم (`API_URL`) | ✅ csrf-token=200 مع cookieين منفصلين؛ login وهمي=401 INVALID_CREDENTIALS |
| 2 | social-crawler-meta | `/properties/*`، `/landing`، `/offices/*` | نعم | ✅ Facebook/WhatsApp UA = HTML بـ og:title/og:image حقيقي؛ متصفح = SPA؛ Googlebot لعقار غير موجود = 404 |
| 3 | sitemap | `/sitemap.xml` | نعم | ✅ 200، 27 رابطاً (2 عقار، 3 مكاتب، صفحات ثابتة) |
| 4 | geo-country | `/geo` | لا | ✅ `{"country":"DE"}`، `cache-control: private, no-store`، CORS `*` |
| 5 | download-latest | `/download`، `/download/`، `/download/android` | لا (GitHub) | ✅ `/download/android` = 302 إلى v1.4.1 (= أحدث إصدار)، `/download` = 200 |

## 1. auth-proxy

| العنصر | التفصيل |
|---|---|
| Purpose | جعل طلبات الدخول وCSRF **same-origin** مع hudhudnest.com، حتى تكون كوكيز `refresh_token` و`XSRF-TOKEN` كوكيز طرف أول. Safari يرفض كوكيز الطرف الثالث كلياً. ثلاث محاولات تصريحية (redirects) فشلت في Production لأن محرك Netlify لا يمرّر Set-Cookie موثوقاً. |
| Trigger | أي method على المسارين أعلاه، قبل محرك الـ redirects وقبل الملفات الثابتة. |
| Input | الطلب كما هو؛ يمرّر فقط: content-type، accept، accept-language، cookie، x-xsrf-token، authorization (allowlist). |
| Output | رد الـ API نفسه (status، body، headers) مع **كل Set-Cookie منفصلاً** عبر `getSetCookie()`؛ يحذف content-encoding/length. عند الفشل: 502 JSON `{"message":"Upstream request failed."}`. |
| Dependencies | الـ API (`API_URL`، افتراضياً api.hudhudnest.com/api)؛ `context.ip` من Netlify. |
| Secrets | `EDGE_PROXY_SECRET` (= `EdgeProxy__SharedSecret` في الـ API). يضيف `x-hn-client-ip` و`x-hn-edge-secret` حتى تعمل حدود الطلبات لكل IP. |
| Security | allowlist للرؤوس؛ لا يمرّر رؤوس IP قادمة من العميل؛ الـ API لا يثق بـ `x-hn-client-ip` إلا مع السر. |
| Timeout | 20 ثانية (AbortController)، ثم 502. |
| Netlify-specific | `Netlify.env`، `context.ip`، `context.next()`، وتشغيله قبل `_redirects`. |
| Current Status | يعمل. لم يُختبر دخول حقيقي في Safari في هذا التدقيق. |
| Tests | `lib/auth-proxy.test.mjs` (node --test). |

**الوجهة المقترحة: D الآن (الإبقاء على Netlify)، ثم C (Caddy) فقط إذا انتقلت الواجهة إلى VPS.**
السبب: وظيفته كلها أن يكون على **نفس origin الواجهة**. ما دامت الواجهة على Netlify، لا يمكن لأي بديل على VPS أن يكون same-origin مع hudhudnest.com. نقله إلى الـ API يلغي سبب وجوده ويعيد عطل Safari. إن انتقلت الواجهة إلى Caddy، يصبح البديل قاعدة `reverse_proxy` واحدة (`handle /api/auth/* /api/security/csrf-token`) لأن Caddy يمرّر Set-Cookie المتعدد بشكل صحيح، مع حقن `X-HN-Client-IP` من `{remote_host}` و`X-HN-Edge-Secret` من متغير بيئة.
**Test Strategy (للنقل لاحقاً):** csrf-token يعيد cookieين منفصلين؛ login/refresh/logout في Chrome وSafari وFirefox؛ إعادة تحميل الصفحة تحفظ الجلسة؛ حدّ المحاولات يُحسب لكل IP زائر لا لـ Caddy؛ مهلة الـ API ترجع 502 نظيف.

## 2. social-crawler-meta

| العنصر | التفصيل |
|---|---|
| Purpose | معاينات المشاركة (Open Graph/Twitter) لعقار ومكتب وعرض /landing، لأن الواجهة SPA بلا SSR وزواحف Facebook/WhatsApp لا تنفّذ JavaScript. ولمحركات البحث: نفس SPA لكن بحالة **404 حقيقية** لعقار محذوف (SEO). |
| Trigger | GET على المسارات؛ يقرر حسب User-Agent: زاحف اجتماعي (قائمة: facebookexternalhit، WhatsApp، telegrambot، twitterbot، linkedinbot، slackbot، discordbot، redditbot، applebot…) → HTML صغير؛ محرك بحث → SPA مع 404 عند الحاجة؛ غير ذلك → `context.next()` بلا تغيير. |
| Input | المسار (id/slug)، User-Agent، لغة المشاركة من الاستعلام. |
| Output | HTML كامل بالوسوم (صورة Cloudinary 1200×630)، `cache-control: public, max-age=300`. |
| Dependencies | `GET /api/properties/{id}`، `/api/offers/active`، `/api/agencies/{slug}` (من خلال `API_URL`). |
| Secrets | لا. |
| Timeout | 8 ث للمعاينة، 3 ث لفحص محرك البحث. عند فشل الـ API لا يعرض بطاقة "غير متاح" (حتى لا تخزّنها Facebook)، بل يمرّر الطلب للـ SPA. |
| Netlify-specific | `context.next()` لتمرير الطلب إلى الملف الثابت. |
| Current Status | يعمل (مختبر بـ UA لـ Facebook وWhatsApp وGooglebot ومتصفح). |
| Tests | `lib/social-crawler.test.mjs`، `lib/social-crawler-meta.test.mjs`. |

**الوجهة المقترحة: D الآن؛ إن انتقلت الواجهة: A + C** (endpoint في الـ API يولّد HTML المعاينة، وCaddy يوجّه الزواحف فقط إليه بمطابقة User-Agent، والباقي يُخدم كـ SPA).
لماذا A وليس خدمة Node مستقلة: المنطق يقرأ نفس بيانات الـ API، والـ API يستطيع قراءتها مباشرة من القاعدة دون رحلة HTTP إضافية، ودون حاوية جديدة تحتاج صيانة. الخطر: تكرار منطق `social-crawler.mjs` (666 سطراً) بـ C#؛ يُخفَّف بنقل اختبارات الـ fixtures نفسها ومقارنة HTML القديم والجديد لكل نوع صفحة.

## 3. sitemap

| العنصر | التفصيل |
|---|---|
| Purpose | `/sitemap.xml` حيّ لكل العقارات والإيجار القصير والمشاريع والمكاتب المنشورة + الصفحات الثابتة. |
| Trigger | GET `/sitemap.xml`. |
| Input/Output | لا مدخلات؛ XML، `cache-control: public, max-age=3600`. خارج Production: sitemap فارغ + `x-robots-tag: noindex`. |
| Dependencies | 4 قوائم عامة من الـ API بالصفحات (100 لكل صفحة، حد 50,000 رابط). |
| Secrets | لا. `SITE_URL` لتحديد Production. |
| Timeout | لا مهلة صريحة لكل صفحة؛ فشل قائمة لا يُفرغ الباقي. |
| Current Status | يعمل (27 رابطاً). |

**الوجهة المقترحة: A (endpoint في الـ API) + إعادة توجيه بسيطة، أو D.** هي الأنسب للنقل لأنها لا تعتمد على أي ميزة خاصة بـ Netlify سوى المسار. ولو بقيت الواجهة على Netlify يمكن جعل `/sitemap.xml` قاعدة proxy في `_redirects` إلى endpoint في الـ API (لا كوكيز هنا، فمشكلة Set-Cookie لا تنطبق). الفائدة: استعلام واحد من القاعدة بدل ~4+ طلبات HTTP مقسّمة. لا عجلة: الحالية تعمل.

## 4. geo-country

| العنصر | التفصيل |
|---|---|
| Purpose | اختيار لغة البداية للزائر الأول حسب بلده. يعيد رمز البلد فقط، ولا يقرأ الـ IP ولا يسجله. |
| Trigger | GET/HEAD/OPTIONS `/geo` (يُستدعى من الويب ومن تطبيقات Capacitor). |
| Output | `{"country":"DE"|null}`، لا كاش، CORS `*`. |
| Dependencies | **`context.geo` من Netlify فقط** (قاعدة GeoIP عند Netlify). |
| Secrets | لا. مفتاح إيقاف `GEO_LANGUAGE_ENABLED`. |
| Current Status | يعمل. |

**الوجهة المقترحة: D (الإبقاء على Netlify).** البديل على VPS يتطلب قاعدة GeoIP (مثل MaxMind GeoLite2: مجانية لكن تحتاج حساباً ومفتاح ترخيص وتحديثاً دورياً) داخل الـ API أو Caddy. أي أن مكوّناً جديداً للصيانة لميزة تحسينية صغيرة لها بديل آمن أصلاً (لغة الجهاز عند `null`). نقلها مبرر فقط إذا غادرت الواجهة Netlify كلياً، وعندها يمكن قبول `null` دائماً كبداية.

## 5. download-latest

| العنصر | التفصيل |
|---|---|
| Purpose | `/download` و`/download/android` يقدّمان دائماً أحدث APK منشور في `Naeem-Ba/HudhudNest-Releases` دون إعادة بناء الموقع. |
| Trigger | GET على المسارات الثلاثة؛ `onError: 'bypass'` (عند أي استثناء تُخدم الصفحة الثابتة). |
| Dependencies | GitHub: HEAD releases/latest، GET `.sha256`، HEAD الملف (مهلة 4 ث لكل طلب)؛ يتحقق من صيغة الإصدار والحجم ≤150 MB والبصمة. |
| Secrets | لا. مفتاح إيقاف `DOWNLOAD_ALWAYS_LATEST`. |
| Current Status | يعمل (302 إلى v1.4.1 = أحدث إصدار). |

**الوجهة المقترحة: D.** لا تتصل بالـ API ولا بالخادم، ولها رجوع آمن داخلي. نقلها لا يقلل أي تبعية مهمة.

## ملاحظات عامة (Headers / Redirects / SEO)

- `_redirects` يحتوي 301 للنطاق القديم realestateworld.world و`/wohnungen` و`/datenschutz` و`/imprint`، وrewrites لـ `/download` و`/survey/*`، وSPA catch-all. هذه **ليست** edge functions، لكنها جزء من السلوك الذي يجب نقله إن انتقلت الواجهة (كلها قابلة للتعبير في Caddy).
- netlify.toml: رؤوس أمان (X-Frame-Options DENY، nosniff، Referrer-Policy، Permissions-Policy، CSP **Report-Only**)، كاش immutable للملفات المرقّمة، JSON content-type لملفات deep-links في `/.well-known/`.
- CSP connect-src ما زال يحتوي `*.onrender.com` (بقايا).

## القرار المقترح باختصار

| الوظيفة | الآن | إذا انتقلت الواجهة إلى VPS |
|---|---|---|
| auth-proxy | D | C (Caddy reverse_proxy) |
| social-crawler-meta | D | A + C |
| sitemap | D، أو A مع proxy من Netlify | A + C |
| geo-country | D | D أو حذف (null) أو GeoLite2 |
| download-latest | D | A أو صفحة ثابتة + سكربت بناء |

**الخلاصة المعمارية:** نقل هذه الوظائف ليس مهمة مستقلة. إنه **نتيجة لقرار واحد: هل تنتقل الواجهة نفسها من Netlify؟** ما دامت على Netlify، فالإبقاء عليها هو الحل الصحيح، والتبعية على Netlify موثقة ومقصودة. يحتاج المؤسس أن يقرر هذا (انظر 04).
