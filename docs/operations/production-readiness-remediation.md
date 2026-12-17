# Production readiness remediation (2026-12-17)

التدقيق والإصلاح محليان فقط: لا نشر، لا هجرات، لا اتصال بالإنتاج أو Staging، لا تغيير أسرار. كل تغيير هنا على فرع `claude/project-thread-nqpj3m` في المستودعين، وPR مسودة لكل مستودع.

## 1. ما تم تدقيقه

| المستودع | الفرع | SHA المرجعي عند البدء | تاريخ التدقيق |
|---|---|---|---|
| Naeem-Ba/HudhudNestApi | master | `05db2d91` (2026-12-15) | 2026-12-17 |
| Naeem-Ba/HudhudNest | main | `14ad1b30` (2026-12-16) | 2026-12-17 |

PR #521 (حذف استثناء libc6) كان مفتوحًا، رأسه `7a8e3e41`، يغيّر ملفًا واحدًا (`ci/vulnerability-exceptions.json`). أُعيد تطبيق التغيير نفسه حرفيًا في أول commit هنا (cherry-pick) ليختبر الفرع بدونه؛ عند دمج #521 أولًا لن يحدث تعارض لأن التغيير متطابق.

PR التطبيق المفتوح الوحيد (#399، لون زر «إضافة عقار») لا علاقة له بهذه المهمة.

## 2. حالة كل مشكلة

| # | المشكلة | الحالة بعد الإصلاح | الدليل |
|---|---|---|---|
| H1 | استثناء libc6 منتهٍ يُفشل بوابة الإنتاج | **مُصلحة محليًا** (الاستثناء محذوف + سياسة الاستثناءات مشدَّدة) | تشغيل `generate-release-security-manifest.py` على ملف Trivy المحفوظ 12-17: ملف master الحالي = `failed` (expired on 2026-12-16)، الملف المعدّل = `passed`. 19 اختبار Python |
| H2 | `check:legal` يفشل بـ 8 بنود | **لم تُغلق عمدًا**: بيانات المالك ناقصة. الأداة أُحكمت وصارت تُفشل «Promote to production» | `npm run check:legal` يعطي exit 1 بالبنود الثمانية نفسها؛ لا قيمة اختُلقت |
| M1 | 500 بدل 413 | **مُصلحة** | اختبار Kestrel حقيقي: اختبارات 413 تفشل قبل الإصلاح (500 فعليًا) وتنجح بعده (14 اختبارًا) |
| M2 | VPS Release بلا حارس | **مُصلحة في الكود**؛ حماية البيئة `vps-production` غير قابلة للفحص من المستودع | `verify_release_source.py` + 10 اختبارات + اختبارات سياسة الـ workflow |
| M3 | التراجع/البوابة موجهة إلى Render | **مُصلحة**: workflow تراجع VPS جديد، القديم معطّل ما لم `PRODUCTION_DEPLOY_TARGET=render`، فحوص Render في البوابة مشروطة بالمتغير نفسه | 20 اختبار سكربتات النشر (docker وهمي) |
| M4 | SHA غير معروف على VPS | **مُصلحة** | `DeploymentBuildInfo` (15 اختبار) + `ARG BUILD_COMMIT_SHA` في Dockerfile + فحص label/digest في deploy.sh |
| M5 | أصول Capacitor في CORS | **ثابتة الحاجة، مُصلحة في القالب**؛ الحي بيد المالك | اختبارات preflight على Kestrel حقيقي (10) |
| L1 | CSP | **جرد + مسار موثّق**، لا تغيير في الرأس | `npm run csp:inline-report` (4 اختبارات) |
| L2 | حجم الحزمة | **مسار موثّق فقط** (انظر §5) | تحليل stats.json |
| L3 | ملف pyc متتبَّع | **مُصلحة** | `git ls-files` فارغ + فحص CI + `.gitignore` |
| L4 | مهلة النسخ الاحتياطي 1440 | **مُصلحة**: 60 دقيقة (مشتقة من RPO) | اختبار سياسة |
| L5 | android-release من أي فرع | **مُصلحة** | 6 اختبارات على الخطوة نفسها |
| L6 | EdgeProxy secret فارغ | **تصحيح للتقرير السابق**: الحماية من التزوير موجودة أصلًا؛ ما أُضيف: تحذير عند الإقلاع واختبارات | 8 اختبارات جديدة |

تصحيح مهم لتقرير 12-17: وُصف سر EdgeProxy الفارغ بأنه يتيح انتحال IP. هذا غير صحيح؛ بدون سر تُتجاهل الرؤوس وتُحذف. الأثر الفعلي هو دلو rate-limit واحد لكل مستخدمي الويب.

## 3. التغييرات الجوهرية

**API** (`claude/project-thread-nqpj3m`)
- `ci/vulnerability-exceptions.json`: حذف استثناء CVE-2026-136270.
- `scripts/generate-release-security-manifest.py`: يطابق الاستثناء على الحزمة والإصدار، يرفض التكرار، يرفض بلا rationale، يرفض أكثر من 30 يومًا (`MAX_WAIVER_DAYS`)، التاريخ UTC.
- `HudhudNestApi/Middleware/ExceptionHandlingMiddleware.cs`: معالج `BadHttpRequestException` بحالة 413 فقط ← `PAYLOAD_TOO_LARGE` بدون تسجيل الجسم وبدون ERROR.
- `.github/workflows/vps-release.yml`: job `verify-source` (master + Production Gate على نفس الـ SHA) قبل البناء؛ تسجيل digest؛ النشر يرسل `<sha> <digest>`.
- `deploy/scripts/{ci-deploy,deploy,rollback,verify-image}.sh`: SHA كامل فقط، فحص label وdigest قبل التبديل، التراجع لوسوم سبق نشرها سليمة فقط.
- `.github/workflows/vps-rollback.yml` (جديد)، `rollback-production.yml` (قديم معطّل)، `production-gate.yml` (فحوص Render مشروطة).
- `HudhudNestApi/Configuration/DeploymentBuildInfo.cs` + `OperationalController`: SHA من الصورة، `commitShaSource`، `imageDigest`.
- `deploy/api.env.example`: أصول Capacitor. `EdgeClientIpMiddleware`: تحذير عند الإقلاع.
- `database-backup.yml`: timeout 60.
- `.gitignore` + فحص CI لـ bytecode؛ اختبارات Python في CI.

**التطبيق**
- `tools/check-legal.mjs` + `tools/lib/legal-content.mjs`: تواريخ حقيقية وترتيبها، قيم بديلة، تطابق بنية اللغات الأربع.
- `.github/workflows/promote-release.yml`: بوابة `check:legal` قبل نقل `release`.
- `.github/workflows/frontend-ci.yml`: حارس مرجع للبناء المنشور على Android.
- `tools/csp-inline-report.mjs`، تعليق CSP في `netlify.toml`.

## 4. نتائج الاختبارات (منفَّذة فعليًا محليًا، Postgres 16 + PostGIS + Redis)

| الاختبار | النتيجة |
|---|---|
| API: Application / Architecture / Infrastructure / Observability / Auth | 2931 / 220 / 827 / 50 / 540 ناجحة |
| API: Integration (49 د 53 ث) | **1969 من 1969** ناجحة (كانت 1919 قبل هذا العمل؛ +50 جديدة) |
| API: `dotnet build` Release، `dotnet format --verify-no-changes` | 0 أخطاء، بلا فروقات |
| Python (`scripts/tests`) | 58 ناجحة |
| التطبيق: typecheck، typecheck:strict، audit:frontend، check:env، check:i18n، version:check | ناجحة |
| التطبيق: `test:tools` | 268 + 155 (edge) ناجحة |
| التطبيق: `build:prod` | ينجح؛ تحذير الحزمة 615.53 kB كما هو |
| التطبيق: Karma | 2956 من 2956 |
| `npm run check:legal` | exit 1 بالبنود الثمانية (متوقع، بيانات المالك) |

لم يُنفَّذ: Docker build وفحص label على صورة حقيقية (لا daemon)، `verify-production-gate.ps1` (لا pwsh؛ شُغّلت اختبارات Architecture التي تقرأ الملفات نفسها)، أي Actions (فوترة)، Staging/Production، أجهزة Android/iOS.

## 5. حجم الحزمة الأولية (615.53 kB مقابل تحذير 600)

تحليل `stats.json` للبناء الإنتاجي: JS الأولي 566.8 kB + CSS 48.7 kB. الأكبر: `@angular/core` 142.6، `@angular/router` 77.3، **`navbar.component` 68.5**، `@angular/common` 46.4، `zone.js` 33.8، `rxjs` 23.1، `app.routes` 14.2.
المسار الموصى به: استخراج درج الجوال (نحو نصف قالب الـ navbar، 500 سطر) إلى مكوّن standalone مستقل يُحمَّل بـ `@defer` (على التفاعل أو idle). تنبيه: `@defer` يؤجّل التبعيات لا كود القالب نفسه، فلا يفيد لف HTML خام بـ `@defer`؛ يلزم مكوّن منفصل. لم يُنفَّذ الآن لأن الدرج مقترن بمصيدة التركيز وزر الرجوع وحالة الدخول، ويحتاج مراجعة واجهة حقيقية. الميزانية لم تُرفع.

## 6. المخاطر المتبقية

- الصورة التي مرّت عبر Production Gate والصورة المنشورة تُبنيان بشكل منفصل من الـ SHA نفسه (لا "build once, promote the same digest"). الربط بالـ SHA وlabel وdigest المسجَّل لكن ليس بتطابق digest البوابة.
- صورة الأساس `aspnet:10.0-noble-chiseled-extra` غير مثبتة بـ digest (قرار موازنة بين التصحيحات التلقائية وإمكانية إعادة البناء).
- شرط "Production Gate ناجحة" يُقرأ من المستودع الذي يعمل فيه VPS Release (توكن Actions يقرأ مستودعه فقط). إن كانت البوابة تعمل في مستودع آخر (المرآة) فيجب أن تعمل البوابة في المستودع نفسه الذي يشغّل VPS Release.
- حماية `vps-production` (مراجعون مطلوبون، فروع مسموحة) وحماية `master` تُضبط من إعدادات GitHub فقط.
- أسرار توقيع Android مستوى المستودع: الحارس يمنع الخطأ لا العبث بملف الـ workflow نفسه.
- الإنتاج الحي لم يُفحص: `api.env` (أصول CORS، EdgeProxy)، ترتيب الهجرات، حالة النسخ الاحتياطي.

## 7. قرارات وإجراءات المالك

1. بيانات المشغّل القانونية (الشكل القانوني، الممثل، العنوان، الرمز البريدي) وتواريخ النشر والسريان؛ ثم مراجعة محامٍ. **حتى ذلك الحين لن ينجح «Promote to production»** (هذا مقصود، انظر §3).
2. دمج #521 أو هذا الفرع، ثم نسخ `deploy/scripts/*.sh` و`docker-compose.yml` إلى `/opt/hudhudnest/` على الـ VPS.
3. إضافة `https://localhost` و`capacitor://localhost` إلى `Cors__AllowedOrigins__2/3` في `api.env` الحي، وضبط `EdgeProxy__SharedSecret` (32 حرفًا فأكثر) هناك وفي Netlify.
4. ضبط حماية البيئة `vps-production` وحماية `master`، ونقل أسرار توقيع Android إلى بيئة مقيَّدة بـ main و`v*`.
5. الموافقة على انتقال CSP إلى Enforcement (لم يُفعَّل).
6. تثبيت صورة الأساس بـ digest أم لا.
