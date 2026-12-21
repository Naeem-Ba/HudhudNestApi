# عملية الإصدار الموحدة

الأساس موجود: [دليل الإصدار](../operations/android-release-guide-AR.md) (وسم `vX.Y.Z` يبني ويوقّع ويرفع إلى Play Internal وينشر APK). لا نظام جديد. مصدر الإصدار الوحيد: `android/app/build.gradle`؛ بيان الملف: `downloads/android-release.json`؛ حالات المتاجر: `deep-links.config.json`.

## الإضافة للمتاجر

بعد نجاح الوسم:

1. نزّل APK من `HudhudNest-Releases` وجرّبه على هاتف: [device-test.ps1](device-test.ps1).
2. ارفع **الملف نفسه** إلى Palm ثم Uptodown. Huawei يرفعه CI بعد دمج HudhudNest#381 وإضافة أسرار AppGallery.
3. حدّث سجل الإصدارات أدناه وملف [store-submission-status.md](store-submission-status.md).
4. غيّر حالة المتجر في `deep-links.config.json` فقط بعد رؤية الدليل.

## ترتيب اعتماد التعديلات الحالية

1. دمج طلب الواجهة [HudhudNest#351](https://github.com/Naeem-Ba/HudhudNest/pull/351) (commit `e41f92d`) في `main`.
2. دمج طلب الخادم [HudhudNestApi#496](https://github.com/Naeem-Ba/HudhudNestApi/pull/496) (commit `bca1811a`) في `master` ← نشر الخادم.
3. الموقع: `main` ← `release` ← **Publish deploy** في Netlify (عندها يظهر إصلاح التركية).
4. إصدار **1.4.3** (أول نسخة تفتح `/download` من زر التحديث). **لا تنتظره للمتاجر:** أول إرسال إلى Huawei وPalm يكون بملف 1.4.2 الحالي فور قبول التحقق (قرار 2026-12-07)، ثم يُرفع 1.4.3 كتحديث.
5. حين ينتشر 1.4.3: أنشئ في لوحة التحديثات إصدار Android برابط `https://hudhudnest.com/download`، وأبقِ الحد الأدنى **1.0.0**: كل حد أعلى يحبس من لا تفتح نسخته هذا الرابط (1.4.2 وما قبله).

## التحديث لكل قناة

| القناة | كيف يتحدث المستخدم |
|---|---|
| Play | تلقائياً من Play |
| Huawei / Palm / Uptodown | من المتجر بعد رفع النسخة فيه |
| APK مباشر | من `/download`؛ Android يطلب موافقة المستخدم. لا تثبيت صامت |

## ملاحظات الإصدار 1.4.2

- **ar:** بطاقات ذكية في الصفحة الرئيسية، طلبات شراء واستئجار وصندوق طلبات للمكاتب، تفاصيل أوسع لصفحات المكاتب، وترتيب أوضح للقائمة.
- **en:** Smart cards on the home page, buy/rent requests with an inbox for agencies, richer agency pages and a tidier menu.
- **de:** Smart-Karten auf der Startseite, Kauf- und Mietgesuche mit Postfach für Büros, ausführlichere Büroseiten und ein aufgeräumtes Menü.
- **tr:** Ana sayfada akıllı kartlar, ofisler için gelen kutulu satın alma/kiralama talepleri, daha ayrıntılı ofis sayfaları ve daha düzenli menü.

## ملاحظات الإصدار 1.4.4

- **ar:** واجهة رئيسية جديدة تبدأ بالبحث، طلب خدمة من صفحة العقار وتقييم مزوّدي الخدمات، متابعة أوضح لطلبات الشراء والاستئجار، تحسين تفاصيل العقار ودعوة الأصدقاء، وإصلاح الخروج المفاجئ من الحساب.
- **en:** New home page with search first, request a service from the property page and rate providers, clearer tracking of buy/rent requests, better property details and invitations, fixed unexpected sign-outs.
- **de:** Neue Startseite mit Suche zuerst, Service von der Objektseite anfragen und Anbieter bewerten, klarere Verfolgung der Kauf- und Mietgesuche, bessere Objektdetails und Einladungen, unerwartetes Abmelden behoben.
- **tr:** Aramayla başlayan yeni ana sayfa, ilan sayfasından hizmet talebi ve sağlayıcı puanlama, satın alma/kiralama taleplerinde daha net takip, daha iyi ilan ayrıntıları ve davetler, beklenmedik oturum kapanması düzeltildi.

## سجل الإصدارات

| الإصدار | build | التاريخ | مباشر | Play | Huawei | Palm | Uptodown |
|---|---|---|---|---|---|---|---|
| 1.4.4 | 11 | 2026-12-14 | منشور (Latest) | Internal + Alpha (أُرسل للمراجعة) | رُفع يدوياً وأُرسل للمراجعة | — | — |
| 1.4.3 | 10 | 2026-12-10 | متاح | Internal + Alpha (منشور) | — | — | — |
| 1.4.2 | 9 | 2026-12-07 | منشور (Latest) | Internal + Alpha (أُرسل للمراجعة) | — | — | — |
| 1.4.1 | 8 | 2026-12-02 | متاح | Closed Alpha | — | — | — |
| 1.4.0 | 7 | 2026-11-23 | متاح | — | — | — | — |

رقم `versionCode` لا يظهر في الصفحة الحية حين تأخذ الإصدار من GitHub مباشرة (قبل نشر الموقع بعد دمج طلب الاعتماد)؛ هذا سلوك قائم لم أغيّره.
