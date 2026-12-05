# 06 — أدلة الاختبار

كل الاختبارات على Production (لا توجد بيئة staging على VPS، قرار Q7). القيم الحساسة لم تُطبع في أي وقت.

## 1. الكود

| الاختبار | النتيجة |
|---|---|
| `dotnet test tests/HudhudNestApi.Observability.Tests` (محلياً) | Passed 50، Failed 0 |
| CI على PR #488 | ناجح قبل الدمج (8 فحوص) |

## 2. تدفق Telemetry من المصدر إلى الوجهة

| الاختبار | الطريقة | النتيجة |
|---|---|---|
| Trace لطلب حقيقي | `traceparent: 00-7729b377…-…-01` على `/api/Lookups/currencies` و`/api/properties` | الـ trace موجود في Tempo بنفس المعرّف: spans `GET api/lookups/currencies`، `GET api/Properties`، `Application GetCurrenciesQuery`، `Application GetPropertiesListQuery`، 4 × `postgresql`؛ `service.name=hudhudnest-api`، `deployment.environment.name=Production` |
| Redis في الـ traces | trace الطلب الثاني | span `EVAL` من StackExchangeRedis (دون مفتاح) |
| مقاييس HTTP | `sum(rate(http_server_request_duration_seconds_count[5m]))` | قيمة حقيقية (0.16 طلب/ث) |
| مقاييس PostgreSQL (التطبيق) | أسماء المقاييس | `db_client_connection`، `db_client_connection_max`، `db_client_operation_duration_seconds`، `…pending_requests`، `…prepared_ratio` |
| مقاييس .NET | أسماء المقاييس | `dotnet_gc_*`، `dotnet_exceptions_total`، `dotnet_jit_*` … |
| Span metrics | `traces_span_metrics_calls_total` | 1.63/ث |
| الـ collector | `otelcol_receiver_accepted_spans` / `otelcol_exporter_send_failed_spans` | 478 / 0 |
| النظام | 15 لوحة في "HudhudNest Infrastructure (VPS)" | كل استعلام يعيد بيانات (الاستثناء: فشل تصدير spans قبل ربط الـ API، طبيعي) |
| الحاويات | `container_restarts_total`، `container_cpu_utilization_ratio`، `container_memory_usage_total_bytes` | 8 حاويات |
| Caddy | `caddy_http_request_duration_seconds_count{server="srv0"}` حسب code، و`caddy_reverse_proxy_upstreams_healthy{upstream="api:8080"}=1` | بيانات حقيقية |
| قواعد التنبيه | `/api/v1/rules` | 7 مجموعات، 27 قاعدة، 0 unhealthy، 0 firing |

## 3. الخصوصية (A7)

| الاختبار | النتيجة |
|---|---|
| طلب دخول وهمي مع قيم مميّزة: `Authorization: Bearer canary-…`، `Cookie: refresh_token=canary-…`، بريد وكلمة مرور canary، واستعلام `?search=canary-…` | 0 ظهور لأي قيمة canary في الـ trace |
| فحص 40 trace حديثاً (59 KB) | 0 بريد، 0 Bearer/JWT، 0 `db.statement`/`db.query.text`، 0 query string في سمات URL، 0 أرقام هواتف |
| كلمة مرور القاعدة الفعلية | 0 ظهور (بحث بالقيمة دون طباعتها) |
| `db.npgsql.data_source` | كان يحتوي Host وDatabase وUsername وPool وSSL، **دون** Password؛ حُذف بالـ collector بعد ذلك |

## 4. الصمود

| الاختبار | النتيجة |
|---|---|
| A5: إيقاف الـ collector 13:50:52–13:53:53 مع فحص عام كل ثانيتين + فحص تحكم لموقع ثالث | 123 فحصاً، 0 فشل للـ API، 0 فشل للتحكم. متوسط الزمن: قبل 0.258 ث، أثناء 0.234 ث، بعد 0.213 ث. 0 Error/Critical في سجل الـ API |
| إعادة إنشاء Caddy (تفعيل metrics) | 52 فحصاً كل ثانية، 0 فشل |
| نشر 02c4f302 عبر CI | 97 فحصاً، 0 فشل |
| ربط الـ API بالـ collector (`up -d api`) | 49 فحصاً، 0 فشل |
| المنافذ من الخارج | 22، 80، 443 فقط؛ 9180 و2019 مغلقان |

## 5. لم يُختبر بعد

- وصول بريد تنبيه فعلي (A6).
- عودة منظومة المراقبة بعد إعادة تشغيل VPS (A8).
- External Health Checks: cron-job.org لم يُعدّل، ولم يُقرأ سجله اليوم (انفصال امتداد Chrome).
