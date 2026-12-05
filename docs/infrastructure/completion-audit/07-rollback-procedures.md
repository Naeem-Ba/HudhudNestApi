# 07 — إجراءات الرجوع

كل الإجراءات من جلسة SSH على الخادم (`ssh deploy@179.198.203.81`)، مرتبة من الأخف إلى الأثقل.

## 1. فصل الـ API عن المراقبة (دقيقة، دون انقطاع)

```bash
cd /opt/hudhudnest
sed -i '/^Observability__Otlp__Endpoint=/d; /^Observability__Otlp__Protocol=/d; /^Observability__Environment=/d' api.env
docker compose up -d api        # Caddy يحجز الطلبات حتى 30 ث أثناء إعادة التشغيل
```
نسخة api.env قبل الربط: `api.env.bak-before-otlp`. **مُختبر جزئياً**: الإضافة والإزالة تستخدمان نفس `up -d api` الذي قيس بـ 0 فشل.

## 2. إيقاف منظومة المراقبة كلها (لا أثر على الـ API)

```bash
cd /opt/hudhudnest/observability
docker compose down            # يحفظ volumes (البيانات)؛ أضف -v لحذفها نهائياً (غير قابل للتراجع)
```
**مُختبر**: إيقاف الـ collector 3 دقائق = 0 فشل.

## 3. إلغاء مقاييس Caddy

```bash
cd /opt/hudhudnest
cat Caddyfile.bak-before-metrics > Caddyfile      # في المكان نفسه (نفس inode)
docker compose exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
```
إن لم يتغير شيء (inode مختلف): `docker compose up -d --force-recreate --no-deps caddy` (قيس: 0 فشل).

## 4. الرجوع بإصدار الـ API

```bash
cd /opt/hudhudnest
scripts/rollback.sh            # إلى الإصدار السابق في .deployed-tags (ad8cdd43 قبل 02c4f302)
```
ملاحظة: الإصدار السابق يرفض عنوان OTLP غير HTTPS. **نفّذ الخطوة 1 أولاً** وإلا رفض الإقلاع، وسيتراجع deploy.sh تلقائياً. لا يعيد الهجرات (لم تُضف هجرات في هذا العمل).

## 5. إعادة المستودع hudhudnest/HudhudNestApi خاصاً

```bash
gh repo edit hudhudnest/HudhudNestApi --visibility private --accept-visibility-change-consequences
```
الأثر: Actions يعود لاستهلاك الدقائق المدفوعة. مع مشكلة الفوترة الحالية سيتوقف VPS Release **ونسخة قاعدة البيانات اليومية**.

## 6. الرجوع بالكود (PR #488)

`git revert 02c4f302` في Naeem-Ba/HudhudNestApi، ثم VPS Release. لازم فقط إن ظهر خلل في قاعدة التحقق نفسها.
