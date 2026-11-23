# دليل تشغيل خادم HudhudNest (VPS هوستنجر)

آخر تحديث: 2026-11-23. هذا الدليل يكفي لإعادة بناء الخادم من الصفر دون مساعدة.
القيم السرية تُذكر بأسمائها فقط، ولا تُكتب في هذا الملف أبدًا.

## 1. الحقائق الأساسية

| البند | القيمة |
|---|---|
| المزوّد | Hostinger KVM 2، لوحة hPanel رقم 2190442 |
| العنوان | IPv4 `179.198.203.81`، IPv6 `2a02:4780:7e:c3cb::1` |
| النظام | Ubuntu 26.04 LTS، 2 vCPU، 8 GB RAM، 100 GB |
| اسم الخادم | `hudhudnest-prod` |
| الدخول | `ssh deploy@179.198.203.81`، بالمفتاح فقط. root وكلمات المرور مغلقة |
| بصمة الخادم | `SHA256:MgaC64WKNGPWMFJmupJ8NFvQozIAf+q8qg5prHbauaI` (ED25519) |
| مجلد التطبيق | `/opt/hudhudnest` (ملك `deploy`) |
| قاعدة البيانات | Supabase (الوضع A)، ليست على هذا الخادم |
| Redis | Upstash، ليس على هذا الخادم |
| الصور | Cloudinary |

**طريق الطوارئ إن انقطع SSH:** طرفية hPanel تدخل غالبًا عبر SSH كـ root، وهذا الآن مرفوض.
استخدم hPanel ← Notfallmodus (وضع الإنقاذ)، فهو يقلع نظامًا مؤقتًا ويضع قرص الخادم على `/mnt`،
ومنه يمكن إصلاح `/mnt/etc/ssh/sshd_config.d/` أو `/mnt/home/deploy/.ssh/authorized_keys`.

## 2. إعادة البناء من الصفر

### المرحلة 1: التحصين (مرة واحدة كـ root من طرفية hPanel أو SSH بمفتاح)

```bash
apt update && DEBIAN_FRONTEND=noninteractive apt full-upgrade -y
hostnamectl set-hostname hudhudnest-prod
timedatectl set-timezone UTC

# مستخدم deploy بمفتاحك
id deploy || adduser --disabled-password --gecos "" deploy
usermod -aG sudo deploy
echo 'deploy ALL=(ALL) NOPASSWD:ALL' > /etc/sudoers.d/90-deploy && chmod 440 /etc/sudoers.d/90-deploy && visudo -cf /etc/sudoers.d/90-deploy
install -d -m 700 -o deploy -g deploy /home/deploy/.ssh
cp /root/.ssh/authorized_keys /home/deploy/.ssh/ && chown deploy:deploy /home/deploy/.ssh/authorized_keys && chmod 600 /home/deploy/.ssh/authorized_keys
# اختبر الآن من حاسوبك في نافذة أخرى: ssh deploy@IP sudo -n true

# SSH: أول ملف يطابق يفوز، لذلك اسم 00- يسبق 50-cloud-init.conf
cat > /etc/ssh/sshd_config.d/00-hardening.conf <<'C'
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
PubkeyAuthentication yes
MaxAuthTries 3
C
sshd -t && systemctl reload ssh
# لا تغلق الجلسة الحالية قبل نجاح دخول deploy في جلسة جديدة.

# الجدار
ufw default deny incoming && ufw default allow outgoing
ufw allow 22/tcp && ufw allow 80/tcp && ufw allow 443/tcp && ufw allow 443/udp
ufw --force enable

# fail2ban + التحديثات الأمنية التلقائية (دون إعادة تشغيل تلقائية)
apt install -y fail2ban unattended-upgrades
cat > /etc/fail2ban/jail.d/sshd.local <<'C'
[sshd]
enabled = true
backend = systemd
maxretry = 5
findtime = 10m
bantime = 1h
C
systemctl enable --now fail2ban
echo 'Unattended-Upgrade::Automatic-Reboot "false";' > /etc/apt/apt.conf.d/52-no-auto-reboot

# swap 2 GB
[ -f /swapfile ] || { fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile && echo '/swapfile none swap sw 0 0' >> /etc/fstab; }
swapon -a; echo 'vm.swappiness=10' > /etc/sysctl.d/99-swappiness.conf && sysctl --system >/dev/null
```

هل يحتاج الخادم إعادة تشغيل؟ `ls /var/run/reboot-required` (إن وُجد الملف فنعم).

### المرحلة 2: Docker

اتبع دليل Docker الرسمي لـ Ubuntu (مستودع `download.docker.com`، وليس snap)، ثم:

```bash
sudo usermod -aG docker deploy
sudo tee /etc/docker/daemon.json >/dev/null <<'C'
{ "log-driver": "json-file", "log-opts": { "max-size": "10m", "max-file": "3" }, "live-restore": true }
C
sudo systemctl restart docker
sudo install -d -o deploy -g deploy /opt/hudhudnest /opt/hudhudnest/frontend /opt/hudhudnest/backups /opt/hudhudnest/scripts
```

### المرحلة 3 و4: ملفات التطبيق

انسخ من مجلد `deploy/` في مستودع الـ API إلى `/opt/hudhudnest/`:
`docker-compose.yml` و`Caddyfile` و`scripts/*.sh`. ثم أنشئ:

- `/opt/hudhudnest/.env` من `.env.example` (إعدادات Compose وCaddy، بلا أسرار).
- `/opt/hudhudnest/api.env` من `api.env.example` (أسرار الـ API، منسوخة من Render).

```bash
chmod 600 /opt/hudhudnest/.env /opt/hudhudnest/api.env
chmod +x /opt/hudhudnest/scripts/*.sh
# دخول GHCR بقراءة فقط (رمز PAT بصلاحية read:packages فقط، يُكتب من لوحة المفاتيح ولا يُحفظ في أي ملف مشروع)
docker login ghcr.io -u <github-user>
```

**قاعدة ذهبية:** لا تضف `ports:` لأي خدمة غير Caddy. منافذ Docker المنشورة تتجاوز UFW.

## 3. النشر اليومي

1. GitHub ← Actions ← "VPS Release" ← Run workflow. يبني صورتَي الـ API والـ Migrator ويرفعهما إلى GHCR بوسم الـ SHA.
2. إن كان الإصدار يحتوي هجرات: خذ نسخة احتياطية من القاعدة، ثم على الخادم:
   `cd /opt/hudhudnest && scripts/migrate.sh <sha>` (يطلب كتابة yes).
3. النشر: إما خيار `deploy=true` في الـ workflow، أو يدويًا: `scripts/deploy.sh <sha>`.
   السكربت يسحب الصورة، ويشغّلها، ويفحص `/health/ready` حتى دقيقتين ونصف، ويرجع للإصدار السابق تلقائيًا إن فشل.

الهجرات لا تعمل تلقائيًا أبدًا، لأن بعضها إصلاحات بيانات لا رجعة فيها.

## 4. التراجع

```bash
cd /opt/hudhudnest
scripts/rollback.sh            # الإصدار السابق من .deployed-tags
scripts/rollback.sh <sha>      # أو إصدار محدد
```

التراجع لا يعكس هجرات قاعدة البيانات. للعودة إلى Render أثناء فترة الـ 48 ساعة: أعد سجل DNS لـ `api` إلى Render.

## 5. السجلات وإعادة التشغيل

```bash
cd /opt/hudhudnest
docker compose ps
docker compose logs -f --tail 200 api
docker compose logs -f --tail 200 caddy
docker compose restart api
docker compose up -d            # بعد تعديل .env أو Caddyfile
docker compose exec caddy caddy reload --config /etc/caddy/Caddyfile
```

## 6. DNS وTLS

- قبل التحويل نختبر على اسم تجريبي فقط: `API_DOMAINS=api-vps.hudhudnest.com` مع سجل A جديد يشير إلى الخادم.
  هذا لا يمسّ الإنتاج.
- اختبر أولًا بشهادة Let's Encrypt التجريبية (`ACME_CA=` بعنوان staging)، ثم احذف السطر وأعد تشغيل Caddy.
- التحويل (بموافقة صريحة فقط): خفّض TTL لسجل `api` إلى 300 قبل يوم، ثم غيّره إلى `179.198.203.81`
  (و AAAA إلى `2a02:4780:7e:c3cb::1`)، وضع `API_DOMAINS=api.hudhudnest.com, api-vps.hudhudnest.com`.
- تطبيق الجوال يستخدم `api.hudhudnest.com`، فلا يحتاج نسخة جديدة.

## 7. تدوير الأسرار

1. ولّد القيمة الجديدة (مثلًا `openssl rand -base64 48`).
2. عدّل `/opt/hudhudnest/api.env` (بمحرر، لا بـ echo يحفظها في سجل الأوامر).
3. `docker compose up -d api` ثم افحص `/health/ready`.
4. `Jwt__Key` يُخرج كل المستخدمين. `Security__PhoneLookupHmacKey` لا يُدوَّر دون خطة إعادة حساب.

## 8. الواجهة (لم تُنقل بعد)

الواجهة باقية على Netlify بقرار 2026-11-23، لأنها تعتمد على 4 وظائف حافة يجب نقلها أولًا:
وكيل الدخول `/api/auth/*` و`/api/security/csrf-token` (إصلاح كوكيز Safari)، ومعاينات المشاركة،
و`/sitemap.xml`، و`/geo`. وكيل Netlify يتصل بـ `api.hudhudnest.com` بـ `EdgeProxy__SharedSecret`،
لذلك يجب نسخ هذا السر إلى `api.env` حتى يبقى عنوان العميل صحيحًا بعد نقل الـ API.

## 9. حوادث شائعة

| العرض | الفحص | العلاج |
|---|---|---|
| 502 من Caddy | `docker compose logs api` | غالبًا متغير بيئة ناقص؛ الـ API يرفض الإقلاع ويذكر الاسم |
| الـ API لا يقلع: Forwarded Headers | السجل يذكر allowlist | تأكد أن الشبكة `172.30.10.0/24` لم تتغير |
| فشل الشهادة | `docker compose logs caddy` | DNS لا يشير للخادم بعد، أو حدّ Let's Encrypt؛ استخدم staging |
| القرص ممتلئ | `df -h /` و `docker system df` | `docker image prune -a` (يبقي الصور المستخدمة) |
| حظر عنوانك بـ fail2ban | `sudo fail2ban-client status sshd` | `sudo fail2ban-client set sshd unbanip <IP>` من وضع الإنقاذ أو شبكة أخرى |
