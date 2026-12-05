# 08 — دليل التشغيل والمراقبة

يكمّل `deploy/RUNBOOK.md` و`deploy/observability/README.md` ولا يكررهما.

## الدخول

```bash
ssh-add "$env:USERPROFILE\.ssh\hudhud_admin"                 # مرة بعد كل إعادة تشغيل للجهاز
ssh -L 3000:127.0.0.1:3000 deploy@179.198.203.81             # Grafana: http://localhost:3000 (admin)
sudo cat /opt/hudhudnest/observability/grafana-admin-password  # على الخادم، لقراءة كلمة المرور
```

## اللوحات

| اللوحة | للإجابة عن |
|---|---|
| HudhudNestApi Production Observability | هل الـ API بطيء أو يفشل؟ أي اعتماد (PostgreSQL، Redis، HTTP خارجي) هو السبب؟ SLO |
| HudhudNestApi Redis Resilience | هل Redis بطيء أو منقطع؟ هل تعمل ميزات التدهور؟ |
| HudhudNest Infrastructure (VPS) | المعالج والذاكرة والقرص والشبكة، والحاويات وإعادة تشغيلها، وطلبات Caddy وزمنها، وصحة الـ API خلف Caddy |
| Explore → Tempo | تتبع طلب واحد: ابحث بالـ TraceId (موجود في كل سطر سجل للـ API) |

## من "الموقع بطيء" إلى السبب

1. لوحة البنية: هل المعالج أو الذاكرة أو القرص ممتلئ؟ هل أعيد تشغيل حاوية؟
2. لوحة Production: p95 حسب المسار، ونسبة 5xx، وزمن PostgreSQL/Redis/HTTP الخارجي.
3. Explore → Tempo: `{ resource.service.name = "hudhudnest-api" && duration > 1s }` لأبطأ الطلبات، ثم افتح الـ trace لترى أي span استهلك الوقت.
4. السجل المرتبط: `docker compose logs api | grep <traceId>`.

## التنبيهات

- 27 قاعدة (22 تطبيق + 5 بنية). تذهب إلى Alertmanager، ومنه إلى البريد بعد تهيئة SMTP (A6).
- "الـ API لا يرد من الخارج" ليس هنا: cron-job.org (كل 10 دقائق، بريدان) يبقى المصدر المستقل.

## الصيانة

| المهمة | الأمر | التكرار |
|---|---|---|
| حالة المراقبة | `cd /opt/hudhudnest/observability && docker compose ps` | عند الشك |
| حجم التخزين | `docker system df -v \| grep observability` | شهرياً؛ سقوف تلقائية (Prometheus 3 GB / 15 يوماً، Tempo 72 ساعة) |
| تحديث القواعد | انسخ الملف إلى `rules/` ثم `docker compose restart prometheus` | عند التغيير |
| تحديث الإعدادات | انسخ من `deploy/observability/` ثم `docker compose up -d` | عند التغيير |

## الفوترة وحساب hudhudnest (مهم)

مستودع hudhudnest/HudhudNestApi يشغّل: VPS Release، و**نسخة قاعدة البيانات اليومية**، وتجربة الاستعادة الأسبوعية، وkeepalive. كمستودع خاص، يحتاج دقائق Actions مدفوعة. في 2026-12-03 رُفض تشغيله بسبب الفوترة. وهو الآن عام مؤقتاً بقرار المؤسس. قبل إعادته خاصاً: يجب إصلاح الفوترة، وإلا تتوقف النسخ الاحتياطية للقاعدة.
