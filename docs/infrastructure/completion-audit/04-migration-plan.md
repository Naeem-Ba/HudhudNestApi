# 04 — خطة التنفيذ ونقاط موافقة المؤسس

لا يبدأ أي تغيير في Production قبل موافقة صريحة على البنود في القسم 1.

## 1. قرارات تحتاج موافقة المؤسس

| # | القرار | التوصية | البديل |
|---|---|---|---|
| Q1 | معالجة شرط HTTPS لعنوان OTLP في Production | **أ: PR صغير يسمح بـ http لعناوين داخلية فقط** | ج: نقطة استقبال عامة `otel.hudhudnest.com` (DNS + كشف للإنترنت)، أو ب: TLS داخلي |
| Q2 | تشغيل منظومة المراقبة على VPS نفسه | **نعم** (مستقلة، compose منفصل، بلا منافذ) | Grafana Cloud المجاني (تكلفة صفر، لكن البيانات تخرج لمزوّد ثالث وحدود مجانية) |
| Q3 | قناة بريد التنبيهات | **Resend SMTP بمفتاح API جديد خاص بالتنبيهات** إلى hudhudnest@gmail.com والبريد الحالي | إعادة استخدام مفتاح Resend الحالي (أبسط، لكن تدويره يكسر البريد والتنبيهات معاً) |
| Q4 | مراقبة Supabase من الداخل (DB size، locks، slow queries) | **لا الآن**: الاكتفاء بمقاييس Npgsql + لوحة Supabase | Supabase Metrics endpoint، يتطلب وضع مفتاح service_role على الخادم |
| Q5 | الواجهة الأمامية: تبقى على Netlify أم تنتقل إلى VPS؟ | **تبقى على Netlify الآن**؛ الوظائف الخمس تبقى كما هي (D) لأنها تعمل وتعتمد على نفس الـ origin | نقل الواجهة إلى Caddy (مشروع مستقل كبير: بناء في CI، نقل auth-proxy وsocial وsitemap، قرار geo، تغيير DNS للنطاق الرئيسي) |
| Q6 | sitemap إلى الـ API حتى لو بقيت الواجهة | **اختياري، منخفض الأولوية** | الإبقاء |
| Q7 | Staging للمراقبة | **لا توجد بيئة staging على VPS**. البديل: التحقق الكامل محلياً/في CI بـ `observability/docker-compose.observability.yml`، ثم Production مع مفتاح إيقاف فوري | إنشاء staging على VPS (رفضته سابقاً: staging يبقى على Render) |
| Q8 | تحديث `migrate.sh` على الخادم إلى نسخة المستودع (فحص أمان إضافي فقط) | نعم، ضمن نفس النافذة | تركه |

## 2. خطة التنفيذ (بعد الموافقة)

### المرحلة A — المراقبة (لا تغيير في سلوك الـ API قبل A4)

| الخطوة | العمل | معيار النجاح | الرجوع |
|---|---|---|---|
| A1 | PR في الـ API: استثناء العناوين الداخلية من شرط HTTPS + اختبارات وحدة (يُرفض عنوان http عام، يُقبل `http://otel-collector:4317`) | CI أخضر، مراجعة، دمج | revert PR |
| A2 | PR: `deploy/observability/` (compose منفصل + إعدادات collector مع hostmetrics/docker_stats/caddy + retention + alertmanager) + `metrics` في Caddyfile | `docker compose config` + تشغيل محلي ناجح في CI مع تدفق بيانات حقيقي (traces في Tempo، metrics في Prometheus) | revert |
| A3 | نشر منظومة المراقبة على VPS **دون** ربط الـ API بعد؛ Grafana عبر SSH tunnel | كل الحاويات healthy؛ hostmetrics وdocker_stats وCaddy ظاهرة في Grafana | `docker compose -p hudhudnest-observability down` |
| A4 | نشر إصدار A1، ثم إضافة 3 مفاتيح فقط في api.env: `Observability__Otlp__Endpoint=http://otel-collector:4317`، `Observability__Otlp__Protocol=grpc`، `Observability__Environment=Production`؛ `docker compose up -d api` (دون انقطاع بفضل #459) | traces لطلبات حقيقية تُرى في Tempo؛ مقاييس HTTP في Prometheus؛ اختفاء تحذير "not exporting" | حذف المفاتيح الثلاثة + `up -d api` (دقيقة واحدة) |
| A5 | اختبار فشل: إيقاف الـ collector 5 دقائق أثناء فحص /health/ready كل ثانيتين | 0 فشل، وزمن الاستجابة دون تغيير يُذكر | `start` |
| A6 | تنبيهات: تفعيل Alertmanager + قاعدة اختبار مُتحكم بها (`hudhudnest-controlled-alert-test.yml` موجودة) | وصول بريد التنبيه ثم بريد الحل | تعطيل القاعدة |
| A7 | تدقيق الخصوصية: البحث في Tempo عن authorization/cookie/email/phone/token و`?` في URLs | لا شيء | تعديل redaction |
| A8 | إعادة تشغيل VPS في نافذة متفق عليها | كل الحاويات (الإنتاج والمراقبة) تعود تلقائياً | — |

### المرحلة B — وظائف Netlify

حسب Q5. التوصية الحالية: **لا نقل**. العمل المطلوب فقط:
- B1: توثيق التبعية المقصودة على Netlify (تم في 02).
- B2: إضافة فحص خارجي لوظيفتي auth-proxy وsocial preview في cron-job.org (csrf-token = 200، ومعاينة Facebook لعقار ثابت تحتوي og:title) حتى يُكتشف تعطلها، فهي اليوم بلا أي مراقبة.
- B3 (اختياري، Q6): endpoint `/sitemap.xml` في الـ API + proxy من Netlify، مع مقارنة الناتج رابطاً برابط.
إن قرر المؤسس نقل الواجهة، تُكتب خطة منفصلة (ترتيب: الواجهة الثابتة وrewrites في Caddy على اسم تجريبي ← auth-proxy ← social ← sitemap ← download ← geo ← DNS آخراً).

### المرحلة C — تنظيف (كل بند بموافقة منفصلة)

إزالة `*.onrender.com` من CSP، وتصحيح `PRODUCTION_BASE_URL`، وتعطيل Production Gate/rollback-production المرتبطين بـ Render أو تحديثهما، وتعطيل نسخ Naeem-Ba المكررة، وحذف `observability/render/` بعد ثبات البديل شهراً.

## 3. المخاطر

| الخطر | الاحتمال | الأثر | التخفيف |
|---|---|---|---|
| الـ API يرفض الإقلاع بإعداد OTLP خاطئ | متوسط بدون A1 | عالٍ | A1 أولاً؛ تجربة الإعداد على حاوية مؤقتة قبل الإنتاج؛ deploy.sh يتراجع تلقائياً |
| المراقبة تستهلك موارد الـ API | منخفض | متوسط | حدود ذاكرة لكل حاوية؛ retention بالحجم |
| تسريب بيانات حساسة في traces | منخفض | عالٍ | redaction مزدوج + A7 |
| مقبس Docker يمنح صلاحيات root | — | عالٍ | socket proxy للقراءة فقط بنطاق containers |
| إنذارات كاذبة كثيرة | متوسط | منخفض | `for:` ≥5 دقائق، تجميع |

## 4. الاختبارات المطلوبة (تُوثق في 06)

تدفق trace من طلب حقيقي إلى Tempo بالـ traceId؛ ظهور مقاييس HTTP وNpgsql وRedis والنظام والحاويات وCaddy في Grafana؛ تنبيه مُتحكم به يصل بالبريد؛ إيقاف الـ collector دون أثر؛ إعادة تشغيل VPS؛ عدم وجود أسرار في Tempo؛ وما يزال cron-job.org يعمل.
