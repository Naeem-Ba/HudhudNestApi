# 03 — تصميم المراقبة الداخلية (Observability)

> فحص الصحة يخبرك **أن** الخدمة تعمل أو لا. المراقبة الداخلية تخبرك **لماذا** هي بطيئة أو تفشل، وأين. يبقى الاثنان معاً: cron-job.org لا يُستبدل.

## 1. تدقيق OTLP: ما كان، وما بقي، وما توقف

| المكوّن | قبل إيقاف Render | الآن | الحالة |
|---|---|---|---|
| OpenTelemetry SDK في الـ API | مفعّل (traces + metrics، بلا logs) | **موجود ومفعّل في الكود** (`HudhudNestApiObservabilityExtensions`): AspNetCore، HttpClient، Npgsql، StackExchange.Redis، Runtime، مقاييس التطبيق الخاصة | ✅ صالح، يُعاد استخدامه |
| OTLP Exporter | يرسل إلى collector على Render (HTTPS عام) | **لا عنوان**: أُزيل `Observability__Otlp__Endpoint/Protocol` من api.env في 2026-11-24 لأنه كان يشير إلى Render الموقوف | ⛔ متوقف عمداً |
| أثر التوقف على الـ API | — | لا أثر: تحذير واحد عند الإقلاع "Observability is not exporting"، والـ API يعمل منذ أيام دون أخطاء | ✅ الفشل لا يوقف الـ API (مُثبت عملياً) |
| OTel Collector | خدمة Render `hudhudnest-production-otel-collector` (otlphttp → Tempo، remote_write → Prometheus) | الخدمة موقوفة؛ الإعدادات في `observability/render/otel-collector/` و`observability/otel-collector/` | ⛔ لا يعمل؛ الإعدادات صالحة |
| Prometheus + القواعد | خدمة Render | موقوفة؛ `observability/prometheus/` مع **22 قاعدة تنبيه** (5xx، p95، SLO burn، Redis، OTP/SMS، بريد، AI، اجتماعي، TelemetryMissing…) | ⛔ / الإعدادات صالحة |
| Tempo | خدمة Render (خلف nginx) | موقوفة؛ `observability/tempo/tempo.yml` (`block_retention: 24h`) | ⛔ / صالح |
| Alertmanager | خدمة Render (بريد عبر Resend SMTP) | موقوفة؛ `observability/alertmanager/render-config.sh` | ⛔ / صالح |
| Grafana | **لم يكن على Render** (محلي فقط) | `observability/grafana/` مع لوحتين (Production، Redis) | جاهز للاستخدام |
| Logs | stdout (JSON console) | stdout في سجل Docker (10 MB × 3) مع TraceId/correlation.id في الـ scope | ✅ بلا نظام تخزين مركزي |
| Staging | 4 خدمات مراقبة staging على Render | ما زالت على Render (لم تُفحص من الداخل) | خارج النطاق (قرار: staging يبقى على Render) |
| التحقق في CI | Observability Static Validation | ينجح، لكنه يتحقق من صحة الملفات فقط لا من تدفق بيانات حي | ⚠️ ليس دليلاً على عمل المراقبة |

### عائق تقني مهم (يحدد التصميم)

الـ API في **Production يرفض الإقلاع** إذا كان `Observability:Otlp:Endpoint` غير HTTPS (`HudhudNestApiObservabilityValidator.IsValidProductionConfiguration`). القاعدة صُممت لـ Render حيث كان الـ collector على الإنترنت. على VPS، الـ collector داخل شبكة Docker خاصة، فالعنوان الطبيعي `http://otel-collector:4317` **سيوقف الـ API عن الإقلاع**. لذلك يجب اختيار أحد:

| الخيار | ما يتطلبه | التقييم |
|---|---|---|
| **أ (موصى به)** تعديل صغير في الكود: السماح بـ `http://` فقط لعناوين داخلية (اسم مضيف بلا نقطة مثل `otel-collector`، أو loopback، أو شبكة خاصة RFC1918)، وإبقاء HTTPS إلزامياً لأي عنوان عام | PR في الـ API (~15 سطراً + اختبارات وحدة)، ثم إصدار عبر VPS Release | الأبسط والأوضح، والأمان لا يقل: الحركة لا تغادر الخادم |
| ب TLS داخلي للـ collector بشهادة CA خاصة | توليد CA، وتركيبها داخل صورة chiseled، و`SSL_CERT_FILE`، وتجديد | أجزاء متحركة كثيرة لفائدة ضئيلة |
| ج collector عام عبر Caddy على `otel.hudhudnest.com` مع Bearer header | سجل DNS جديد، وفتح استقبال OTLP للإنترنت، وسر جديد | يعمل دون تغيير كود، لكنه يكشف نقطة استقبال للعالم ويحتاج DNS (يتطلب موافقة) |

## 2. البنية المستهدفة

```
 VPS (نفس الخادم)                                   ┌──────────── شبكة obs (internal: true) ────────────┐
 ┌ شبكة hudhudnest_edge ─────────────┐             │                                                     │
 │ caddy ── :9180/metrics (داخلي) ◄──┼──scrape─────┤ prometheus:9090  ◄── scrape ── otel-collector:8889   │
 │ api ──OTLP gRPC──► otel-collector ┼─────────────┤ tempo:3200/4317  ◄── traces ── otel-collector         │
 └───────────────────────────────────┘             │ alertmanager:9093 ◄── alerts ── prometheus           │
   (otel-collector متصل بالشبكتين)                  │ grafana:3000 ── bind 127.0.0.1 فقط (SSH tunnel)     │
                                                    │ docker-socket-proxy (قراءة فقط) ◄── docker_stats    │
 /proc /sys / (قراءة فقط) ──► otel-collector hostmetrics                                                 │
                                                    └──────────────────────────────────────────────────────┘
 خارجياً: cron-job.org (كل 10 دقائق، بريد) يبقى كما هو.  Alertmanager → بريد (Resend SMTP).
```

- مشروع Compose **منفصل** (`hudhudnest-observability` في `/opt/hudhudnest/observability/`)، حتى لا يمس `docker compose up` الخاص بالإنتاج. والعكس: إيقاف المراقبة كلها لا يلمس الـ API.
- **لا منفذ منشور** لأي مكوّن. Grafana مربوط على `127.0.0.1:3000` في الخادم، ويُفتح من جهازك بـ `ssh -L 3000:127.0.0.1:3000 deploy@179.198.203.81`. لا DNS جديد، ولا تعريض للإنترنت.
- الـ API يتصل بالـ collector عبر اسم الخدمة في `hudhudnest_edge` (الـ collector ينضم للشبكتين).

## 3. المكوّنات: إعادة استخدام الموجود

| المكوّن | الصورة | المصدر | تعديل مطلوب |
|---|---|---|---|
| otel-collector | otel/opentelemetry-collector-contrib:0.132.0 | `observability/otel-collector/config.yaml` | إضافة receivers: `hostmetrics` (cpu، memory، disk، filesystem، network، load) و`docker_stats` و`prometheus` (scrape لـ Caddy)؛ الإبقاء على redaction + spanmetrics |
| prometheus | prom/prometheus:v3.5.0 | `observability/prometheus/` + القواعد الـ 22 | `--storage.tsdb.retention.time=15d --storage.tsdb.retention.size=3GB`، scrape كل 15s بدل 5s، وتفعيل alertmanager |
| tempo | grafana/tempo:2.8.1 | `observability/tempo/tempo.yml` | `block_retention` من 24h إلى 72h |
| grafana | grafana/grafana:12.1.0 | `observability/grafana/` (datasources + لوحتان) | كلمة مرور admin تُولَّد على الخادم (ملف 600)، 127.0.0.1 فقط، بلا تسجيل مجهول |
| alertmanager | prom/alertmanager | `observability/alertmanager/render-config.sh` | يحتاج SMTP (Resend) والمستلمين: hudhudnest@gmail.com (+ البريد الحالي) |
| docker-socket-proxy | tecnativa/docker-socket-proxy | جديد | `CONTAINERS=1` فقط، قراءة فقط، حتى لا يحصل الـ collector على مقبس Docker الكامل (المقبس الكامل = صلاحية root) |
| Caddy metrics | نفس Caddy | `deploy/Caddyfile` | `metrics` في الإعدادات العامة + موقع داخلي `:9180` غير منشور (لا تعريض لـ admin API على 2019) |

**لا Loki ولا Jaeger ولا cAdvisor ولا node_exporter**: الـ collector يغطي النظام والحاويات، وTempo يغطي التتبع، والسجلات تبقى في Docker (حجم المشروع لا يبرر نظام سجلات مركزياً الآن). معرّف التتبع موجود في كل سطر سجل، فالربط اليدوي ممكن (`docker compose logs api | grep <traceId>`).

## 4. ما يمكن مراقبته فعلاً (ترجمة المتطلبات إلى الواقع)

| المطلوب | المصدر الفعلي | ملاحظة |
|---|---|---|
| API: Request rate، Error rate، Status codes، p50/p95/p99، Active requests | `http.server.request.duration`، `http.server.active_requests` من AspNetCore | لوحة Production الحالية تغطي معظمها |
| Exceptions | traces (`RecordExceptions=true`) + مقاييس التطبيق | |
| Database query duration، Dependency failures | Npgsql traces/metrics، HttpClient، Redis instrumentation | لوحة Production: PostgreSQL p95، Redis p95، Outbound HTTP p95 |
| VPS: CPU، RAM، Disk، Disk I/O، Network | collector `hostmetrics` | |
| Container health/restarts/CPU/RAM | collector `docker_stats` عبر socket proxy | |
| PostgreSQL: Connections، Pool | Npgsql meter (`db.client.connections.*`) من جهة التطبيق | **مُدار (Supabase)**: لا وصول للخادم |
| PostgreSQL: Slow/Active queries، Locks، DB size، Failed connections | لوحة Supabase (Query Performance/Reports)، أو مرحلة اختيارية: Supabase Metrics endpoint (Prometheus) | يحتاج مفتاح service_role (سر حساس جداً) → قرار المؤسس، غير موصى به الآن |
| Redis: latency، errors، reconnects، degraded features | StackExchange.Redis instrumentation + مقاييس التطبيق؛ لوحة Redis الحالية | **مُدار (Upstash)** |
| Redis: memory، evictions، hit/miss على الخادم | لوحة Upstash فقط | لا يُتحقق من وجود تصدير Prometheus في خطتك الحالية |
| Reverse proxy: requests، status، upstream errors، latency | Caddy `metrics` (`caddy_http_requests_total`، `caddy_http_request_duration_seconds`، `caddy_reverse_proxy_upstreams_healthy`) | المتطلب ذكر Nginx؛ الموجود Caddy |

## 5. التنبيهات

- القائمة الحالية (22) تُستخدم كما هي، مع **تعطيل** القواعد التي لا تملك مصدراً بعد (مثل replication health لـ Redis HA الذي لم يُثبت وجوده).
- إضافة 5 قواعد بنية: القرص >85% لـ 15 دقيقة، الذاكرة >90% لـ 10 دقائق، إعادة تشغيل حاوية، Caddy upstream غير سليم >2 دقيقة، و`TelemetryMissing` (موجودة) لاكتشاف انقطاع المراقبة نفسها.
- تجنب الإنذار الكاذب: `for:` لا يقل عن 5 دقائق، وتجميع في Alertmanager، وتكرار كل 4 ساعات.
- الـ API down يُغطى أصلاً بـ cron-job.org (مستقل عن الخادم). لا نكرره من الداخل.

## 6. الموارد والاحتفاظ

| المكوّن | حد الذاكرة | التخزين | الاحتفاظ |
|---|---|---|---|
| otel-collector | 256 MB (memory_limiter 200) | — | — |
| prometheus | 768 MB | volume، سقف 3 GB | 15 يوماً |
| tempo | 512 MB | volume، ~1 GB متوقع | 72 ساعة |
| grafana | 256 MB | volume صغير | — |
| alertmanager | 64 MB | volume صغير | — |
| socket-proxy | 32 MB | — | — |
| **المجموع** | **~1.9 GB كسقف، ~0.8 GB متوقع** | **~4–5 GB** | |

المتاح: ~6.7 GB RAM و91 GB قرص. الـ API محمي بحدّه الخاص (1.5 GB)، وحدود المراقبة تمنعها من خنقه.

## 7. الفشل والحماية

| الحالة | السلوك |
|---|---|
| الـ collector متوقف | الـ SDK يسقط الدفعات بعد مهلة التصدير (10 ث) في خيط خلفي؛ الطلبات لا تنتظر. **يجب إثباته باختبار** (إيقاف الـ collector وقياس /health/ready والزمن). |
| Grafana/Prometheus/Tempo متوقف | لا أثر على الـ API إطلاقاً (لا يتصل بها). |
| امتلاء التخزين | سقوف الاحتفاظ بالحجم والوقت + disk-check الحالي (80%) + قاعدة 85%. |
| إعادة تشغيل VPS | `restart: unless-stopped` لكل المكوّنات. |
| بيانات حساسة | redaction في الـ API (`TelemetryRedactionProcessor`) وفي الـ collector (`transform/redaction`): authorization، cookie، set-cookie، connection string، db.statement، url.query/full، email، phone، token، otp، redis.key. **يُتحقق بالبحث في Tempo بعد التشغيل.** |
| الوصول | لا منافذ منشورة؛ Grafana عبر SSH tunnel فقط. |

## 8. النسخ الاحتياطي

- اللوحات والقواعد والإعدادات في Git (المستودع هو النسخة الاحتياطية).
- بيانات Prometheus/Tempo بيانات مؤقتة (15 يوماً/72 ساعة): لا تُنسخ.
- كلمة مرور Grafana وأسرار SMTP تُضاف إلى `config-backup.sh` الحالي (مشفّر).
