# ملف التطبيق (1.4.2)

المصدر: `Naeem-Ba/HudhudNest`، الوسم `v1.4.2`، commit `16335ff`، مجلد `android/`. القيم من فحص APK المنشور نفسه.

| البند | القيمة |
|---|---|
| Application ID / Package | `com.hudhudnest.app` |
| الاسم | HudhudNest |
| versionName / versionCode | 1.4.2 / 9 |
| minSdk / targetSdk / compileSdk | 24 (Android 7.0) / 36 / 36 |
| AGP / Gradle / Java | 8.13.0 / 8.14.3 / 21 |
| Capacitor | 8.6 |
| المعماريات | arm64-v8a، armeabi-v7a، x86، x86_64 (ملف شامل واحد) |
| محاذاة 16 KB | ناجحة |
| debuggable / cleartext / allowBackup | لا / لا / لا |
| App Links | `https://hudhudnest.com` (انظر `deep-links.config.json`) |
| APK | 22,064,086 بايت؛ SHA-256 `9ef611712b4883da1aedbb628fa875057f3c18000d0a7ebd70de9ca1ba6179bc` |
| AAB | 18,588,925 بايت؛ SHA-256 `68fd1a95722aacae5ab6b3c3df2c4441aec8f17df1dde8cb0240b7ff916661ff` (من وصف إصدار `android-latest`، لم أنزّله) |

## الأذونات (لشرحها لمراجعي المتاجر)

| الإذن | لماذا |
|---|---|
| INTERNET، ACCESS_NETWORK_STATE | الاتصال بالخادم |
| ACCESS_COARSE/FINE_LOCATION | «المكاتب القريبة مني» والبحث بالموقع، بعد موافقة المستخدم |
| POST_NOTIFICATIONS، c2dm.RECEIVE، WAKE_LOCK | الإشعارات |
| FOREGROUND_SERVICE، USE_BIOMETRIC، USE_FINGERPRINT | أضافتها مكتبات (مهام الخلفية وتسجيل الدخول)؛ ليست في ملف التطبيق نفسه |

## خدمات Google المضمّنة

Firebase Cloud Messaging، تسجيل الدخول بـ Google (Credential Manager)، Google Mobile Ads (معطّلة: لا تُشغّل). الخرائط OpenStreetMap وليست Google Maps. لا يوجد أي تكامل Huawei.
