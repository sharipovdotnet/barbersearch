# DEPLOY.md — выкат BarberSearch на один VPS

Этот документ — эксплуатационный runbook: как поднять production на чистом VPS, как его
обновлять, бэкапить, ротировать секреты и что делать, когда что-то сломалось. Он написан
под **один** сервер: один экземпляр API, одна база, Caddy как единственная точка входа.
Горизонтального масштабирования и оркестратора здесь нет — это отдельные срезы (§11).
Выкат автоматизирован не полностью: CI/CD поднимает API, миграции и SPA. `backend-ci`
собирает образы `api` и `migrations`, `frontend-ci` — `frontend/dist`; релизные workflow
(`deploy` и `frontend-deploy`) запускают выкат после подтверждения (§6a). Первичный bootstrap
сервера, TLS, секретов и базы, а также Caddy, администратор и справочники — по-прежнему шаги
оператора (§2–§5).

Документ описывает backend-контур и выкат SPA. Код приложения он не меняет: всё, что нужно
приложению, приходит переменными окружения, а всё, что нужно серверу, — файлами из `deploy/`
(backend) и `frontend/deploy/` (SPA).

Артефакты, на которые опирается runbook:

| Файл | Роль |
|---|---|
| [deploy/compose.prod.yml](deploy/compose.prod.yml) | production compose: `api`, `db`, `caddy` + one-shot `migrate` (профиль `tools`) |
| [deploy/.env.production.example](deploy/.env.production.example) | шаблон всех переменных; копируется в `deploy/.env.production` |
| [deploy/Caddyfile](deploy/Caddyfile) | TLS, SPA, reverse proxy, security-заголовки |
| [deploy/postgresql.conf](deploy/postgresql.conf) | тюнинг PostgreSQL 18 под 8 GB |
| [deploy/backup.sh](deploy/backup.sh) | ежедневный дамп в S3; его же запускает `release.sh` перед выкатом |
| [deploy/release.sh](deploy/release.sh) | выкат и откат на VPS: `backup → migrate → api → telegram → verify` |
| [deploy/verify.sh](deploy/verify.sh) | read-only проверки после выката: health, HSTS, заголовки, 401; при настроенном Telegram — только предупреждения по `getWebhookInfo` |
| [deploy/telegram-webhook.sh](deploy/telegram-webhook.sh) | идемпотентные setWebhook/deleteWebhook и проверка Telegram-вебхука; его вызывают `release.sh` и `verify.sh` |
| [deploy/bootstrap-admin.sql](deploy/bootstrap-admin.sql) | повышение первого пользователя до администратора |
| [deploy/smoke.ps1](deploy/smoke.ps1) | 105 проверок живого хоста; Windows, для разработки и CI |
| [Dockerfile](Dockerfile) | образ API, контекст сборки — `backend/` |
| [Dockerfile.migrations](Dockerfile.migrations) | образ миграций: self-contained `efbundle` на `runtime-deps`, user 1654 |
| [.config/dotnet-tools.json](.config/dotnet-tools.json) | локальный `dotnet-ef` (10.0.10); `dotnet tool restore` в CI |
| [.github/workflows/backend-ci.yml](../.github/workflows/backend-ci.yml) | CI: сборка, тесты, проверка модели миграций, образы в GHCR, efbundle |
| [.github/workflows/deploy.yml](../.github/workflows/deploy.yml) | выкат по подтверждению: Environment, SSH, `deploy/release.sh` |
| [.github/workflows/frontend-ci.yml](../.github/workflows/frontend-ci.yml) | CI SPA: `npm ci`, lint, тесты, сборка `frontend/dist`; на main загружает артефакт `frontend-dist` (retention 90 дней), PR его не загружает |
| [.github/workflows/frontend-deploy.yml](../.github/workflows/frontend-deploy.yml) | выкат SPA: `workflow_run` после успешного `frontend-ci` на main или `workflow_dispatch`; скачивает артефакт `frontend-dist` и запускает `frontend/deploy/release.sh` на VPS |
| [frontend/deploy/release.sh](../frontend/deploy/release.sh) | выкат и откат SPA на VPS: проверка sha256 архива и безопасных путей tar, распаковка в `releases/<sha>`, двухфазная публикация, `verify.sh`, retention и `.release.*`; `--rollback` |
| [frontend/deploy/verify.sh](../frontend/deploy/verify.sh) | проверки SPA после публикации: `/` и deep route отдают выпущенный `index.html`, упомянутые ассеты — 200 с совпадающим sha256 |
| [docker-compose.yml](docker-compose.yml) | dev-стенд (db + mailpit + minio); в production не используется |
| [AGENT.md](AGENT.md) | правила и справочник по коду |
| [appsettings.json](BarberSearch/src/BarberSearch.Web/appsettings.json) | значения по умолчанию, которые переопределяет `.env.production` |

Соглашения документа:

- домен-заглушка — `barbersearch.example`, почта администратора — `admin@barbersearch.example`,
  ACME-аккаунт Let's Encrypt — та же почта. Реальных доменов и секретов в документе нет;
- ручной layout: git-корень на сервере — `/opt/barbersearch`, backend —
  `/opt/barbersearch/backend`; команды выполняются из `/opt/barbersearch/backend`;
- CI/CD layout (§6a): репозиторий на VPS не клонируется — workflow синхронизирует
  `backend/deploy/` в `/srv/barbersearch/deploy`, а compose запускается из `/srv/barbersearch`.
  Пути внутри `deploy/compose.prod.yml` относительны (`./Caddyfile`, `./postgresql.conf`), а
  bind mount'ы абсолютны (`/srv/barbersearch/...`), поэтому оба layout'а работают с одними и
  теми же данными и секретами; различается только каталог запуска и место `.env.production`;
- команда, приведённая из `/opt/barbersearch/backend`, в CI/CD layout выполняется из
  `/srv/barbersearch`: относительные пути `deploy/...` совпадают;
- значения в угловых скобках (`<...>`) — то, что владелец подставляет сам (§4);
- в §5 заводится переменная `COMPOSE`, дальше она используется для краткости. Полная форма
  (`docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ...`) показана
  в каждом разделе хотя бы один раз и всегда эквивалентна;
- команды с `sudo` — шаги, которым нужен root; команды `docker compose` — от пользователя
  `deploy` (он в группе `docker`, §2).

`AGENT.md` ссылается на этот документ по старой нумерации разделов; соответствие ссылок
переведено в таблице в конце файла.

---

## 1. Топология и требования

### Сервер

| Параметр | Значение | Зачем именно столько |
|---|---|---|
| CPU | 4 vCPU | API + PostgreSQL + Caddy на одном хосте; сборка образа на сервере тоже ест CPU |
| RAM | 8 GB | `mem_limit` из compose: db 3500 MB + api 2048 MB + Caddy; остальное — page cache и запас |
| Диск | 160 GB NVMe | образы, `pgdata`, WAL, json-логи `db`/`caddy`. Фото, бэкапы и логи API на диске **не** лежат — они в S3 |
| Виртуализация | KVM | Docker нужен настоящий kernel; OpenVZ и подобное не подходят |
| Канал | 100 Mbit/s | трафик сайта, выгрузка дампов в S3, загрузка образов |
| ОС | Ubuntu 24.04 LTS | инструкции §2 написаны под неё |
| Часовой пояс | UTC | метки в логах, `timestamptz`, имена дампов должны совпадать |

NVMe важен не «для скорости вообще»: `deploy/postgresql.conf` ставит `random_page_cost = 1.1`
и `effective_io_concurrency = 200` именно в расчёте на отсутствие seek-штрафа.

### Что где запущено

```
интернет
   │  80/tcp, 443/tcp
   ▼
┌─────────────────────────────┐
│ caddy  (barbersearch-caddy) │  TLS, SPA из /srv/barbersearch/web, proxy /api,/health,/openapi
└──────────────┬──────────────┘
               │ сеть barbersearch-prod 172.28.0.0/16
               ▼
┌─────────────────────────────┐        ┌─────────────────────────────┐
│ api    (barbersearch-api)   │───────▶│ db     (barbersearch-db)    │
│ UID 1654, :8080, без портов │  5432  │ postgres:18, порт не publ.  │
└─────────────────────────────┘        └─────────────────────────────┘
        │              │
        │              └── /run/secrets (ro) ← /srv/barbersearch/secrets
        └── /var/lib/barbersearch/data-protection ← /srv/barbersearch/data-protection
```

| Сервис | Контейнер | Порты | Тома |
|---|---|---|---|
| `api` | `barbersearch-api` | нет (только внутри сети, 8080) | bind `/srv/barbersearch/data-protection`, bind `/srv/barbersearch/secrets` (ro) |
| `db` | `barbersearch-db` | нет | `barbersearch-prod-pgdata` |
| `caddy` | `barbersearch-caddy` | `80:80`, `443:443` | `barbersearch-prod-caddy-data`, `barbersearch-prod-caddy-config`, bind `/srv/barbersearch/web` (ro) |
| `migrate` | имя генерирует compose (`run --rm`) | нет | нет; one-shot в профиле `tools`, UID 1654 |

Сеть — `barbersearch-prod`, подсеть `172.28.0.0/16`, зафиксирована намеренно: приложение
доверяет forwarded-заголовкам ровно от этой сети (`ForwardedHeaders__KnownNetworks__0`).
Смена подсети без смены переменной тихо превратит реальный IP клиента в адрес контейнера
Caddy и сломает лимиты по IP.

Журнала API на диске VPS нет: Serilog пишет его в отдельный S3-бакет, а у контейнера `api`
logging driver `none` (§4.11). `docker logs barbersearch-api` и `$COMPOSE logs api` не
работают; json-file остаются только у `db`, `caddy` и `migrate`.

Публично опубликованы только 80/443 Caddy. У API и БД `ports` нет вообще, даже на
loopback. Для отладки API есть отдельная форма запуска (не меняет файл):

```bash
cd /opt/barbersearch/backend
# одноразовый контейнер с публикацией ТОЛЬКО на loopback; после отладки — Ctrl+C
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  run --rm --publish 127.0.0.1:8080:8080 api
```

### Чего в production нет

- `mailpit` и `minio` — только dev-стенд ([docker-compose.yml](docker-compose.yml));
  письма уходят через внешний SMTP, фото — в S3;
- файлового хранилища фото: `Storage__Provider=Local` в бою означал бы фото на диске
  контейнера и потерю при `docker compose up --force-recreate`;
- применения миграций на старте: приложение **не** вызывает `Database.Migrate()`, миграции
  накатывает отдельный one-shot контейнер `migrate` (образ с `efbundle`) в составе релиза
  (§6a.6) или вручную (§5, §6);
- локального журнала API: файловый sink выключен, а контейнер `api` использует Docker
  logging driver `none`; постоянная копия журнала — только в S3 (§4.11);
- edge rate limiting: лимиты живут в памяти приложения (auth 10/мин на IP, чтение 120/мин
  на IP, запись 30/мин на пользователя, подсказки адреса 60/мин на пользователя). Caddy
  ничего не ограничивает.

### Проверка живости

`GET /health/live` — процесс жив, БД не трогает: 200 даже при недоступной базе.
`GET /health/ready` — проверка PostgreSQL: 503, когда база недоступна. Оба эндпоинта
анонимны и выведены из 30-секундного таймаута запроса, поэтому «плохая» база даёт 503
готовности, а не 504 таймаута. Таймаут проверки — `HealthChecks__DatabaseTimeoutSeconds`
(5 с).

`deploy/smoke.ps1` — Windows PowerShell-скрипт на 105 проверок; он гоняется по живому хосту
в разработке и CI, **не на VPS**. Эквивалент на сервере:

```bash
curl -fsS "https://$DOMAIN/health/live"
curl -fsS "https://$DOMAIN/health/ready"
```

---

## 2. Подготовка VPS

Всё в этом разделе — один раз на чистой машине, от root (или через `sudo`).

### 2.1 Время и swap

```bash
sudo timedatectl set-timezone UTC
sudo fallocate -l 2G /swapfile
sudo chmod 600 /swapfile
sudo mkswap /swapfile
sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
free -h
```

Swap — страховка от OOM при пике (сборка образа рядом с работающей базой), а не часть
производительности. `mem_limit` в compose уже не даёт контейнерам съесть всю память.

### 2.2 Пакеты и Docker

```bash
sudo apt-get update
sudo apt-get install -y ca-certificates curl gnupg fail2ban unattended-upgrades git rsync
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo "$VERSION_CODENAME") stable" | sudo tee /etc/apt/sources.list.d/docker.list > /dev/null
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
sudo systemctl enable --now docker
docker --version
docker compose version
```

Нужен именно плагин `docker-compose-plugin`: в документе везде `docker compose`, не
`docker-compose`.

### 2.3 Пользователь deploy и checkout

```bash
sudo adduser --disabled-password --gecos '' deploy
sudo usermod -aG docker deploy
sudo install -d -o deploy -g deploy -m 0755 /opt/barbersearch
sudo -u deploy git clone <git-url> /opt/barbersearch
```

Членство в группе `docker` эквивалентно root на хосте — это осознанный компромисс
односерверного контура. `deploy` нужен, чтобы не работать в root-шелле и чтобы владельцем
checkout'а был обычный пользователь.

Checkout выше — **ручной** layout. CI/CD-путь (§6a) репозиторий на VPS не клонирует: workflow
синхронизирует только `backend/deploy/` в `/srv/barbersearch/deploy` (rsync от того же
пользователя), а `release.sh` запускается по SSH от него же. Поэтому пользователь `deploy` и
членство в группе `docker` нужны в обоих случаях, а исходники — только для ручного пути.

Проверка:

```bash
ls -la /opt/barbersearch
ls -la /opt/barbersearch/backend/deploy
```

### 2.4 Каталоги и права

Создаются **до** первого `docker compose up`: если каталога нет, Docker создаст его сам —
от root, — и API (UID 1654) не сможет писать.

```bash
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch/deploy
sudo install -d -o 1654 -g 1654 -m 700 /srv/barbersearch/data-protection
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch/web
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch/frontend
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch/backups
sudo install -d -o root  -g root  -m 755 /srv/barbersearch/secrets
ls -ld /srv/barbersearch /srv/barbersearch/*
```

| Каталог | Владелец | Права | Почему так |
|---|---|---|---|
| `/srv/barbersearch` | `deploy:deploy` | `755` | корень релиза: `release.sh` пишет сюда `deploy.log`, `.deploy.lock`, `.release.current`/`.release.previous`, а `rsync` создаёт `deploy/`. Root-owned каталог сломал бы и rsync, и релиз (`deploy root ... is not writable by ...`) |
| `/srv/barbersearch/deploy` | `deploy:deploy` | `755` | compose, `Caddyfile`, `postgresql.conf`, `backup.sh`, `verify.sh`, `release.sh`, `telegram-webhook.sh`; сюда же workflow кладёт обновления. `.env.production` живёт здесь и в git-ignore |
| `/srv/barbersearch/data-protection` | `1654:1654` | `700` | API пишет key ring от UID 1654. **Named volume здесь не годится**: Docker создаст его root-owned, write-probe на старте не пройдёт, и контейнер уйдёт в restart loop |
| `/srv/barbersearch/frontend` | `deploy:deploy` | `755` | корень релизов SPA: `frontend-deploy` создаёт его на первом выкате (`mkdir -p deploy incoming releases`) и дальше пишет сюда `deploy.log`, `.deploy.lock`, `.release.current`/`.release.previous`; здесь же `deploy/` (скрипты `release.sh`/`verify.sh`), `incoming/` (архивы) и `releases/<sha>/`. Root-owned сломал бы публикацию (`deploy root ... is not writable by ...`) |
| `/srv/barbersearch/web` | `deploy:deploy` | `755` | живой корень SPA: Caddy читает (в контейнере — root), `frontend/deploy/release.sh` публикует (двухфазно, без `rsync --delete`; ручной `rsync` — запасной путь, §5, шаг 7). `.well-known/` не трогается, файлы текущего и предыдущего релизов сохраняются; файлы внутри — `644` |
| `/srv/barbersearch/backups` | `deploy:deploy` | `755` | сюда пишет `backup.sh`: дамп, `.backup.lock` и локальный retention. Cron может идти от root, но `release.sh` вызывает тот же скрипт от `deploy`, поэтому root-owned каталог сломал бы обязательный бэкап перед каждым релизом. Сами дампы — `600` |
| `/srv/barbersearch/secrets` | `root:root` | `755` | монтируется в API как `/run/secrets:ro`. Каталог root-owned — нормально, но **права должны позволять чтение** UID 1654: файл FCM — `644`. При `700` API файл не прочитает и тихо останется без push |

`/srv/barbersearch/secrets` — только для файлов-секретов (FCM service account, при
необходимости `.pfx` для Data Protection). В git они не попадают; в бэкап БД — тоже (§7).

Каталога для логов API на хосте нет: журнал уходит в S3-бакет (§4.11), а не на диск VPS.

### 2.5 Firewall и fail2ban

```bash
sudo ufw default deny incoming
sudo ufw default allow outgoing
sudo ufw allow 22/tcp
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw enable
sudo ufw status verbose
```

80/tcp обязателен не «для красоты»: Caddy получает сертификат Let's Encrypt по HTTP-01
(§3). 443 нужен для TLS-ALPN-01 и для трафика.

```bash
sudo systemctl enable --now fail2ban
sudo fail2ban-client status sshd
```

### 2.6 Автообновления

```bash
sudo dpkg-reconfigure -plow unattended-upgrades
```

Ядро и Docker обновляются с перезагрузкой — перезагрузку планируйте вручную (после ребута
проверьте `docker compose ps` и readiness, §9).

### 2.7 Docker daemon и логи

Проверьте, что compose видит файл и что переменных хватает. `deploy/.env.production` на
этом шаге ещё нет (он появится в §5), поэтому валидируется шаблон:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production.example config >/dev/null \
  && echo 'compose и файл разбираются'
```

Для `db`, `caddy` и `migrate` логирование задано в compose (`json-file`, 50 MB × 5), поэтому
править `/etc/docker/daemon.json` не нужно. У `api` logging driver `none`: Docker не хранит
его stdout на диске, журнал API пишется приложением в S3 (§4.11). Проверьте, что диск не
занят посторонними образами:

```bash
docker system df
df -h / /var/lib/docker
```

---

## 3. DNS и TLS

### 3.1 Записи

До первого старта Caddy в DNS должны существовать:

| Тип | Имя | Значение |
|---|---|---|
| `A` | `barbersearch.example` | публичный IPv4 сервера |
| `AAAA` | `barbersearch.example` | IPv6, если он есть у провайдера; если IPv6 нет — записи быть не должно |

TTL на время переезда — 300 с, после стабилизации можно поднять. Проверка с сервера:

```bash
dig +short A barbersearch.example
dig +short AAAA barbersearch.example
```

Домен должен указывать на этот сервер **до** `up -d caddy`. Если A-записи ещё нет, ACME
не пройдёт, Caddy будет повторять попытки и писать ошибки в журнал — сертификата не будет,
пока DNS не починится.

### 3.2 Как Caddy получает сертификат

- аккаунт Let's Encrypt — на `ACME_EMAIL` из `.env.production`;
- по умолчанию Caddy пробует HTTP-01 (порт 80) и TLS-ALPN-01 (порт 443). Если 80 закрыт,
  но 443 открыт, issuance обычно проходит по TLS-ALPN-01;
- если закрыты оба порта, сертификата не будет: DNS-01 требует плагина провайдера, а в
  образе `caddy:2-alpine` его нет. Варианты — открыть 443 либо собрать Caddy с нужным
  DNS-плагином (отдельный срез);
- сертификаты и состояние ACME лежат в томе `barbersearch-prod-caddy-data`. **Не удаляйте
  этот том**: каждый повторный выпуск расходует лимиты Let's Encrypt (порядка пяти
  одинаковых сертификатов в неделю и пятидесяти на домен), и после нескольких
  пересозданий вы упрётесь в них на неделю.

HSTS присылает приложение (`UseHsts` в Production), Caddy его намеренно не дублирует.
Caddy добавляет `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin-when-cross-origin`,
`Permissions-Policy` и убирает `Server`.

### 3.3 Первый выпуск и проверка

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d caddy
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs -f caddy
```

В журнале ищите `certificate obtained successfully`. Проверка снаружи:

```bash
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"
curl -sS -o /dev/null -w '%{http_code} %{ssl_verify_result}\n' "https://$DOMAIN/health/live"
openssl s_client -connect "$DOMAIN:443" -servername "$DOMAIN" </dev/null 2>/dev/null \
  | openssl x509 -noout -subject -issuer -dates
curl -sSI "https://$DOMAIN/health/live" | grep -iE 'strict-transport-security|x-frame-options|referrer-policy'
curl -sSI "https://$DOMAIN/" | grep -iE 'x-frame-options|referrer-policy|^server' || true
```

Ожидается: код `200` и `0` (сертификат проверен), `issuer=... Let's Encrypt ...`,
`X-Frame-Options` и `Referrer-Policy` на обоих ответах, отсутствие `Server`. HSTS
(`Strict-Transport-Security`) отдаёт приложение, поэтому он виден на `/health/live` и на
любом `/api/*`, а на статике SPA его нет: браузер запоминает заголовок с первого же
обращения к API и дальше открывает сайт только по HTTPS. Caddy HSTS намеренно не дублирует
(§3.2).

### 3.4 Правка Caddyfile

`admin off` в Caddyfile выключает admin-API, а `caddy reload` работает именно через него.
Поэтому после правки [deploy/Caddyfile](deploy/Caddyfile) конфигурацию проверяют и
перезапускают контейнер, а не «reload»:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  exec caddy caddy validate --config /etc/caddy/Caddyfile
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production restart caddy
```

Проверка перед перезапуском обязательна: сломанный Caddyfile без `validate` даст контейнер
в restart loop и 100% недоступность сайта. Если контейнер уже упал из-за правки, `exec` не
сработает — верните файл из git и перезапустите:

```bash
cd /opt/barbersearch
git checkout -- backend/deploy/Caddyfile
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production restart caddy
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 50 caddy
```

Caddy в любом случае разбирает конфигурацию при старте и пишет ошибку в журнал — это
последняя линия проверки, а не первая.

---

## 4. Секреты и переменные

### 4.1 Правила

```bash
cd /opt/barbersearch/backend
cp deploy/.env.production.example deploy/.env.production
chmod 600 deploy/.env.production
```

- файл `deploy/.env.production` в git-ignore; в тикеты, чаты и скриншоты он не попадает;
- комментарии — только отдельными строками, значения — без кавычек (compose передаёт их
  в контейнер как есть);
- пустое значение — либо «фича выключена», либо падение на старте; что именно, сказано в
  комментарии над блоком в шаблоне;
- `ForwardedHeaders__*`, `ASPNETCORE_ENVIRONMENT`, `DataProtection__KeysPath`,
  `Push__ServiceAccountPath` заданы в `compose.prod.yml`, дублировать их в `.env.production`
  не нужно (дубликат в `environment:` победил бы `env_file`, и копии разъехались бы);
- `Auth__PreviousSigningKeys__0` при отсутствии ротации должен **отсутствовать**, а не быть
  пустым: пустой элемент массива `AuthOptions` отвергает с
  `Auth:PreviousSigningKeys contains an empty key.`;
- `AllowedHosts` обязан быть равен `DOMAIN` (без схемы, порта и пути). Пустой список и `*`
  в Production роняют старт, чужой `Host` получает 400 от host filtering.

Генерация секретов:

```bash
cd /opt/barbersearch/backend
openssl rand -base64 48      # Auth__SigningKey: минимум 32 символа, печатать без кавычек
openssl rand -base64 48      # App__PinPepper: минимум 32 символа, только в env-файле
openssl rand -hex 24         # POSTGRES_PASSWORD
```

Алфавит base64 и hex не содержит `#`, `$` и пробелов, поэтому значения безопасно вставлять
в env-файл без кавычек.

Проверка, что заглушек не осталось (строки-комментарии не считаются):

```bash
cd /opt/barbersearch/backend
grep -nE '^[A-Za-z0-9_]+=$|^[A-Za-z0-9_]+=CHANGE' deploy/.env.production \
  && echo 'FAIL: empty values or template placeholders left' || echo 'no placeholders'
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production config >/dev/null && echo 'compose config OK'
```

### 4.2 Compose-интерполяция (читает compose, не приложение)

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `API_IMAGE` | да | `ghcr.io/sharipovdotnet/barbersearch-api:sha-<sha>` | без значения `:?`-guard останавливает compose; тег, которого нет локально, даёт `image not found`; повторная сборка под тем же тегом не пересоздаст контейнер — деплой идёт по `sha`-тегу (§6a.3) |
| `MIGRATIONS_IMAGE` | да | `ghcr.io/sharipovdotnet/barbersearch-migrations:sha-<sha>` | образ one-shot `migrate` (профиль `tools`); compose интерполирует весь файл, поэтому переменная нужна и api-only командам, а без значения `:?`-guard останавливает любой запуск (§6a.6) |
| `DOMAIN` | да | `barbersearch.example` | адрес сайта в Caddy и имя в сертификате; ошибка — сертификат на чужое имя и 404/ошибка TLS; должен совпадать с `AllowedHosts` |
| `ACME_EMAIL` | да | `admin@barbersearch.example` | аккаунт Let's Encrypt; письма об истечении и отзыве уходят сюда. Пусто — compose не стартует |
| `POSTGRES_USER` | да (default `barbersearch`) | `barbersearch` | применяется только при initdb; расхождение с реальной ролью ломает API (ошибка аутентификации) и `pg_dump` в бэкапе (роль не найдена) |
| `POSTGRES_PASSWORD` | да | результат `openssl rand -hex 24` | только initdb; расхождение с паролем в connection string — API не подключится, readiness 503 |
| `POSTGRES_DB` | да (default `barbersearch`) | `barbersearch` | только initdb; чужое имя — приложение подключается к несуществующей БД |
| `DATA_PROTECTION_DIR` | нет | `/srv/barbersearch/data-protection` | путь bind mount; опечатка — Docker создаст каталог root-owned, API упадёт на write-probe |
| `SECRETS_DIR` | нет | `/srv/barbersearch/secrets` | каталог с FCM-файлом; опечатка — push тихо выключится |

### 4.3 Приложение

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `AllowedHosts` | да | `barbersearch.example` | пусто или `*` — падение на старте (`AllowedHosts='*' is not allowed ...`); чужое имя — 400 на все запросы |
| `ConnectionStrings__Postgres` | да | `Host=db;Port=5432;Database=barbersearch;Username=barbersearch;Password=...;Maximum Pool Size=50;Timeout=5;Command Timeout=30` | пусто — падение на старте; неверный хост/пароль — контейнер жив, readiness 503, все запросы 5xx |
| `App__PublicUrl` | да для писем | `https://barbersearch.example` | без схемы/хоста ссылки в письмах ведут в никуда, а запросы подтверждения и сброса отвечают 409 |

`Host=db` — имя сервиса compose, не `localhost`. `Timeout=5` и `Command Timeout=30` — часть
контракта: первый даёт быстрый отказ при мёртвой базе, второй срабатывает раньше
30-секундного таймаута запроса.

### 4.4 Аутентификация и CORS

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `Auth__SigningKey` | да | результат `openssl rand -base64 48` | пусто/короче 32 символов — падение на старте; смена без `PreviousSigningKeys` — все выданные bearer-токены перестают проверяться |
| `App__PinPepper` | да | результат `openssl rand -base64 48` | пусто/короче 32 символов — падение на старте; смена — все привязки устройств для входа по 4-значному коду инвалидируются (клиент регистрирует устройство заново). В базе его нет: дамп без перца бесполезен |
| `Auth__PreviousSigningKeys__0` | только на время ротации | предыдущий ключ | при отсутствии ротации строки быть не должно (пустая — падение с «contains an empty key»); при ротации без неё — обрыв сессий у мобильных клиентов |
| `Auth__CookieSameSite` | нет | `Lax` | `None` без `Cors__AllowedOrigins__0` — падение на старте; в same-origin топологии оставьте `Lax` |
| `Cors__AllowedOrigins__0` | только cross-origin | `https://app.barbersearch.example` | `*` запрещён (политика включает credentials); в single-origin не задаётся |

Значения, которые обычно не трогают (живут в [appsettings.json](BarberSearch/src/BarberSearch.Web/appsettings.json)):
`Auth__Issuer=BarberSearch`, `Auth__Audience=BarberSearch.Api`, `Auth__AccessTokenMinutes=15`
(1..1440), `Auth__RefreshTokenDays=14` (7..30), `Auth__CookieHours=8` (1..168),
`Auth__ClockSkewSeconds=30` (0..300). Выход за диапазон — падение на старте.

Про cookie: в Production приложение ставит `__Host-barbersearch` (сессия) и refresh-cookie с
тем же префиксом; `__Host-` требует `Secure`, `Path=/` и отсутствия `Domain`, поэтому в
браузере они видны только по HTTPS. `SameSite=Lax` корректен, потому что SPA и API — один
origin.

**CORS в этой топологии не настраивается.** Caddy отдаёт и SPA, и `/api/*` с одного хоста,
cookie first-party, preflight-запросов нет. Вариант с отдельным origin (например,
`app.barbersearch.example` на другом сервере) поддержан, но не является основным: нужно
задать `Cors__AllowedOrigins__0=https://app.barbersearch.example` **и**
`Auth__CookieSameSite=None` (приложение принудительно включает `Secure`), а также
обеспечить HTTPS на обоих origin. Это второй домен в сертификате, второй сайт в Caddy,
cross-site cookie и зависимость от политики браузера к third-party cookie — поэтому по
умолчанию топология одноorigin'ная.

### 4.5 Data Protection

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `DataProtection__KeysPath` | да, задана в compose | `/var/lib/barbersearch/data-protection` | каталог не пишется — падение на старте; смена пути — новый key ring, все сессии и antiforgery-токены недействительны |
| `DataProtection__CertificatePath` | нет | `/run/secrets/data-protection.pfx` | указан, а файла нет — падение на старте; файл должен читаться UID 1654 |
| `DataProtection__CertificatePassword` | нет | пароль `.pfx` | пароль без пути — падение на старте (`CertificatePassword is set, but CertificatePath is empty`) |

Пара «путь + пароль» задаётся только вместе. Пустой путь — нормальное состояние: ключи
защищены правами файловой системы (каталог `700`, владелец 1654).

### 4.6 Почта

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `Email__Enabled` | да | `true` | `false` — регистрация работает, но подтверждение email и сброс пароля отвечают 409 (`auth.emailVerification.unavailable`, `auth.passwordReset.unavailable`) |
| `Email__Host` | да при Enabled | `smtp.example.com` | пусто — `IsConfigured=false`, те же 409 |
| `Email__Port` | да | `587` | 587 (STARTTLS). **465 не поддерживается**: `System.Net.Mail` не умеет implicit TLS, нужен MailKit — отдельный срез |
| `Email__UseTls` | да | `true` | `true` = STARTTLS на 587; `false` — открытый SMTP, только для локального Mailpit |
| `Email__UserName` | да | `<SMTP_USER>` | неверные учётные данные — письма копятся в outbox с ошибкой авторизации |
| `Email__Password` | да | `<SMTP_PASSWORD>` | то же; секрет, в логи не попадает |
| `Email__FromAddress` | да | `no-reply@barbersearch.example` | невалидный `MailAddress` — `IsConfigured=false`, 409; адрес должен быть разрешён провайдером |
| `Email__FromName` | нет | `BarberSearch` | отображаемое имя отправителя |
| `Email__TimeoutSeconds` | нет | `5` | больше — регистрация ждёт SMTP дольше (по умолчанию у `SmtpClient` 100 с) |
| `EmailOutbox__Enabled` | да | `true` | `false` — воркер стоит, строки копятся в `email_outbox` до перезапуска с флагом |

`EmailOutbox__BatchSize=20`, `EmailOutbox__IntervalSeconds=30`, `EmailOutbox__MaxAttempts=5`,
`EmailOutbox__RetentionDays=7` — значения по умолчанию, менять не нужно. Воркер шлёт письма пачками,
ретраит с backoff 1 мин / 5 мин / 15 мин / 1 ч / 6 ч; после `MaxAttempts` строка получает
`failed_at` и больше не отправляется.

Провайдер, который требует 465, в этом контуре не заработает — это ограничение транспорта,
а не настройки.

### 4.7 Фото: S3

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `Storage__Provider` | да | `S3` | `Local` — фото на диске контейнера, теряются при пересоздании; в production не используется |
| `Storage__S3__ServiceUrl` | да | `https://storage.yandexcloud.net` | не абсолютный http(s) URL — падение на старте; недоступный эндпоинт — падение на старте при проверке бакета |
| `Storage__S3__Bucket` | да | `barbersearch-media-prod` | бакета нет — падение на старте (`the configured bucket does not exist`); создаётся один раз владельцем |
| `Storage__S3__Region` | да | `ru-central1` | неверный регион — ошибки подписи запросов |
| `Storage__S3__ForcePathStyle` | да | `true` | `true` для S3-совместимых провайдеров и MinIO; `false` — только для virtual-hosted AWS |
| `Storage__S3__EnsureBucket` | да | `false` | `true` в бою заставит API создавать бакет на старте; ключ без права CreateBucket уронит старт |
| `Storage__S3__AccessKey` | да | `<S3_ACCESS_KEY>` | пусто — падение на старте с перечислением отсутствующих ключей |
| `Storage__S3__SecretKey` | да | `<S3_SECRET_KEY>` | то же |

Проверка бакета выполняется на старте (`DoesS3BucketExistV2Async`) и требует сети. Если S3
недоступен в момент рестарта, API не стартует и уходит в restart loop — это осознанный
fail-fast: лучше узнать о мёртвом хранилище сразу, чем на первой загрузке барбера. Пока
процесс уже работает, недоступность S3 ломает только загрузку фото (5xx), остальной API
живёт.

### 4.8 Push, напоминания, Telegram

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `Push__Enabled` | нет | `true` | `false` — канал выключен, приложение работает без FCM |
| `Push__ProjectId` | да при Enabled | `<FCM_PROJECT_ID>` | без него FCM-запросы не сформируются, строки останутся `Pending` |
| `Push__ServiceAccountPath` | да при Enabled, задана в compose | `/run/secrets/fcm-service-account.json` | файла нет — push тихо выключен (vendor читает файл лениво, отсутствие = «нет учётных данных»); старт не падает |
| `Reminders__Enabled` | да | `true` | `false` — напоминания не создаются; с включённым флагом и без каналов воркер работает, но ничего не доставляет |
| `Telegram__BotToken` | нет | `<TELEGRAM_BOT_TOKEN>` | пусто — вебхук не регистрируется, канал выключен |
| `Telegram__BotUsername` | нет | `barbersearch_bot` | нужен для ссылки привязки чата |
| `Telegram__UpdateMode` | нет | `webhook` | `webhook` (по умолчанию при пустом/отсутствующем) или `polling` (регистр не важен); в polling приложение вызывает `deleteWebhook` и `getUpdates` по исходящему HTTPS; неверное значение — ошибка |
| `Telegram__WebhookSecret` | нет | `<TELEGRAM_WEBHOOK_SECRET>` | webhook mode: без секрета вебхук не ставится; polling mode: не нужен |
| `Telegram__ApiIpAddress` | нет | `149.154.167.220` | пусто — обычный DNS; IPv4/IPv6 literal закрепляет исходящие соединения Bot API на этот IP (TLS всё ещё проверяется для `api.telegram.org`); неверный литерал — падение на старте |
| `Support__TelegramChatId` | нет | `-1001234567890` | пусто/`0` — пинг выключен; отрицательный id — группа Telegram; нечисловое значение — падение на старте |
| `Support__RetentionDays` | нет | `365` | 1..3650; закрытые обращения старше срока удаляются, активные — нет; вне диапазона — падение на старте |
| `Support__CleanupIntervalMinutes` | нет | `60` | 1..1440; интервал фоновой очистки; вне диапазона — падение на старте |

**Чат поддержки.** `Support__TelegramChatId` задаёт группу операторов (не секрет; пусто или
`0` — пинг выключен). Пинг использует существующий `Telegram__BotToken`, бот должен быть
участником группы; привязка барберов (`barber_notification_settings`, `/start {code}`) не
меняется. Пинг уходит только на новое сообщение клиента после коммита, содержит факт, тему и
ссылку `App__PublicUrl` + `/admin/support/{id}`, без текста сообщения, email и имени; при пустом
`App__PublicUrl` пинг пропускается с предупреждением, сообщение сохраняется. Ошибка или таймаут
Telegram (10 с) ответ клиенту не ломают. Фоновая очистка удаляет только закрытые обращения с
`closed_at` старше `Support__RetentionDays` (сообщения уходят каскадом), активные и
переоткрытые не трогает; первый прогон — на старте, далее раз в
`Support__CleanupIntervalMinutes`; ошибки БД логируются и повторяются на следующем тике.
Подробности — [AGENT.md](AGENT.md) §22.

Регистрация/удаление вебхука автоматизированы. В webhook mode (по умолчанию) приложение
проверяет `X-Telegram-Bot-Api-Secret-Token` и отвечает на `POST /api/telegram/webhook`;
адрес `https://<DOMAIN>/api/telegram/webhook` регистрирует `deploy/telegram-webhook.sh`.
В polling mode входящий вебхук не нужен: приложение на старте вызывает `deleteWebhook` и
получает обновления через `getUpdates` по исходящему HTTPS (с `Telegram__ApiIpAddress`,
если он задан); `Telegram__WebhookSecret` в этом режиме не требуется.

URL запроса Bot API содержит токен бота, поэтому категория `System.Net.Http.HttpClient.telegram` в
`Logging:LogLevel` закреплена на `Critical` (в Serilog это `Fatal`): иначе исходящие запросы
пишут в журнал полный URL с токеном. Не понижайте этот уровень.

- `release.sh` (шаг 5/7, после `up -d --no-deps api` и до `verify.sh`) вызывает
  `telegram-webhook.sh register`: в webhook mode — `setWebhook`, в polling mode —
  `deleteWebhook`. В webhook mode обязательны `Telegram__BotToken`, `Telegram__BotUsername`
  и `Telegram__WebhookSecret`; в polling — только token и username. Если обязательные для
  режима ключи пусты — `skipped/disabled`, релиз идёт дальше; частично заполненный блок —
  ошибка с именами отсутствующих ключей; необязательный `Telegram__ApiIpAddress` на пропуск
  не влияет;
- `verify.sh` при настроенном Telegram вызывает `telegram-webhook.sh check` и показывает
  его проблемы как предупреждения: они не меняют код возврата и счётчик упавших проверок
  `verify.sh` и не запускают откат API. В webhook mode проверяется ожидаемый URL,
  `pending_update_count` не выше `TELEGRAM_PENDING_MAX` (по умолчанию 100), а непустой
  `last_error_message` — предупреждение (Telegram хранит исторические ошибки). В polling
  mode проверяется только отсутствие зарегистрированного вебхука. Строгая отдельная
  проверка — `bash deploy/telegram-webhook.sh check` (в webhook mode секрет эндпоинта
  дополнительно проверяет `--endpoint`; в polling mode `--endpoint` не используется);
- регистрация/удаление идемпотентны: `setWebhook` с тем же URL и секретом и `deleteWebhook`
  можно повторять на каждом релизе. Токен и секрет не попадают в аргументы процессов
  (`curl --config -` читает конфигурацию из stdin), не печатаются и не пишутся скриптом на
  диск; env-файл читается построчно, без `source`.

Ошибка шага 5/7 (неполная конфигурация для выбранного `Telegram__UpdateMode`, неверный
токен, недоступность Bot API) останавливает релиз с кодом 1 до `verify.sh`: API может
остаться запущенным, но непроверенным, `.release.current` не двигается, автоматического
отката нет — откат не лечит Telegram. Исправьте конфигурацию/сеть и повторите релиз.

Если с VPS не открывается `api.telegram.org` по DNS-адресу, задайте `Telegram__ApiIpAddress`
— IPv4/IPv6 literal без скобок. И приложение, и `deploy/telegram-webhook.sh` (`register` и
`check`) подключаются к этому IP, сохраняя хост `api.telegram.org` для Host/SNI и
TLS-проверки; пустое значение — обычный DNS. Неверный литерал роняет старт приложения и
даёт ошибку в скрипте. URL вебхука `https://<DOMAIN>/api/telegram/webhook` и публичный
приёмный путь не меняются; в polling mode публичный вебхук не используется, а `getUpdates`
приложения тоже идёт на закреплённый IP. Проверка эндпоинта в `verify.sh`/`--endpoint` идёт
по `DOMAIN` и закрепление не использует.

Ручной запасной запуск (env-файл по умолчанию лежит рядом со скриптом; путь можно передать
аргументом или через `ENV_FILE`):

```bash
cd /srv/barbersearch                 # ручной layout: /opt/barbersearch/backend
bash deploy/telegram-webhook.sh register
bash deploy/telegram-webhook.sh check
# дополнительно (только webhook mode): end-to-end проверка эндпоинта
# (403 без/с неверным секретом, 200 с настроенным)
bash deploy/telegram-webhook.sh check --endpoint
```

В webhook mode `Telegram__WebhookSecret` должен состоять из 1–256 символов `[A-Za-z0-9_-]`
(требование Bot API), например `openssl rand -hex 32`. `getWebhookInfo` секрет не
возвращает, поэтому `check` проверяет только регистрацию; `--endpoint` дополнительно
сверяет секрет с живым API (отправляет пустое JSON-обновление, состояние не меняет).

FCM service account лежит **только на хосте**: `/srv/barbersearch/secrets/fcm-service-account.json`,
владелец root, режим `644` (файл должен читаться UID 1654), монтируется в контейнер
read-only как `/run/secrets`. В git, в `.env.production` и в образ он не попадает. Формат
файла — обычный JSON сервисного аккаунта Google.

### 4.9 Подсказки адреса

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `AddressSuggestions__Enabled` | нет | `false` | `false` — поля города/адреса остаются обычным текстом, платных запросов нет |
| `AddressSuggestions__BaseUrl` | да при Enabled | `https://suggestions.dadata.ru/suggestions/api/4_1/rs/suggest/address` | в Production требуется `https`; иначе старт падает |
| `AddressSuggestions__ApiKey` | да при Enabled | `<ADDRESS_SUGGESTIONS_API_KEY>` | без ключа эндпоинты отвечают 409, внешний провайдер не вызывается |

Ключ остаётся на сервере: клиент ходит через backend, в ответы и в браузер ключ не попадает.

**Включение на продакшене.** Переменные задаются в
`/opt/barbersearch/backend/deploy/.env.production` — файл git-ignored и содержит секреты,
ключ в git не коммитится:

```
AddressSuggestions__Enabled=true
AddressSuggestions__ApiKey=<ключ>
AddressSuggestions__BaseUrl=https://suggestions.dadata.ru/suggestions/api/4_1/rs/suggest/address
```

Значения берутся с локального dev-сервера. Ключ хранится в user-secrets и в репозиторий не
попадает:

```bash
dotnet user-secrets list --project BarberSearch/src/BarberSearch.Web
```

Хранилище — `barbersearch-web`, на Windows файл лежит в
`%APPDATA%\Microsoft\UserSecrets\barbersearch-web\secrets.json`. Нужные ключи —
`AddressSuggestions:Enabled` и `AddressSuggestions:ApiKey`.

Применение без полного релиза:

```bash
cd /opt/barbersearch/backend
cp deploy/.env.production "deploy/.env.production.bak.$(date -u +%Y%m%dT%H%M%SZ)"
# прописать три переменные выше в deploy/.env.production
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production config
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --no-deps api
```

`up -d --no-deps api` пересоздаёт только `api`, чтобы он подхватил новые переменные; полный
`release.sh` и миграции не нужны. Резервная копия `.env.production.bak.*` содержит все
секреты — храните её с теми же правами, что и `.env.production`.

Проверка:

```bash
curl -fsS https://klipp.pro/health/ready
curl -sS -G --data-urlencode 'query=Москва' https://klipp.pro/api/v1/addresses/cities
```

Ожидается HTTP 200 от readiness и JSON-массив подсказок от второго запроса. Ответ
`409 addressSuggestions.unavailable` означает, что фича не настроена или провайдер недоступен.

### 4.10 Лимиты, таймауты, логи

| Переменная | Обяз. | Пример | Если неверно |
|---|---|---|---|
| `HealthChecks__DatabaseTimeoutSeconds` | нет | `5` | 1..60; больше — readiness дольше висит при мёртвой базе |
| `Deployment__ShutdownTimeoutSeconds` | нет | `30` | 5..300 и **меньше** `stop_grace_period: 45s`; больше — Docker прибьёт процесс до окончания drain |
| `RateLimiting__WritePermitLimit` | нет | `30` | записей в минуту на пользователя; 30 — production-значение, поднимать только осознанно |
| `RefreshTokens__CleanupIntervalMinutes` | нет | `60` | 1..1440; влияет только на частоту уборки истёкших refresh-токенов |
| `Logging__LogLevel__Default` | нет | `Information` | `Debug` в бою — объём логов и PII |
| `Logging__LogLevel__Microsoft.AspNetCore` | нет | `Warning` | `Information` — строка на каждый фреймворковый запрос |
| `Logging__LogLevel__Microsoft.EntityFrameworkCore` | нет | `Warning` | `Information` пишет SQL-текст |
| `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command` | нет | `Warning` | то же, отдельно для команд |
| `Logging__S3__Enabled` | да в production | `true` | в `appsettings.json` по умолчанию `false`; `false` в Production — падение на старте: у `api` Docker driver `none`, и без S3 журнал пропал бы целиком; консольный sink при этом остаётся |
| `Logging__S3__ServiceUrl` | да при Enabled | `https://storage.yandexcloud.net` | не абсолютный http/https URL — падение на старте; недоступный эндпоинт — батчи не уходят, после ретраев отбрасываются |
| `Logging__S3__Bucket` | да при Enabled | `barbersearch-logs-prod` | отдельный бакет для логов (не бакет фото); приложение его не создаёт, без бакета объекты не пишутся |
| `Logging__S3__Region` | да при Enabled | `ru-central1` | неверный регион — ошибки подписи запросов |
| `Logging__S3__AccessKey` | да при Enabled | `<S3_LOGS_ACCESS_KEY>` | пусто — падение на старте; ключу достаточно `PutObject` на бакет/префикс (§4.11) |
| `Logging__S3__SecretKey` | да при Enabled | `<S3_LOGS_SECRET_KEY>` | то же |
| `Logging__S3__ForcePathStyle` | нет | `true` | `true` для S3-совместимых провайдеров и MinIO; `false` — только для virtual-hosted AWS |
| `Logging__S3__Prefix` | нет | `logs/backend` | префикс ключей объектов (ведущий/замыкающий слэш отбрасывается, пустое значение → `logs/backend`); с ним должно совпадать lifecycle-правило бакета |
| `Logging__S3__FlushIntervalSeconds` | нет | `300` | 1..3600; интервал отправки батча; больше — логи появляются в S3 позже, но меньше объектов и мелких PUT при низком объёме; меньше — больше объектов |
| `Logging__S3__MaxBatchBytes` | нет | `5242880` | 1024..104857600; предел несжатого батча (5 MiB); при достижении лимита батч уходит раньше интервала |
| `Logging__S3__MaxQueueSize` | нет | `10000` | 10..1000000; сколько событий буфер держит в памяти; при переполнении новые события отбрасываются, запросы не блокируются |
| `Logging__S3__MaxAttempts` | нет | `3` | 1..10; попытки на батч; после исчерпания батч отбрасывается |
| `Logging__S3__RetryDelayMilliseconds` | нет | `1000` | 1..60000; базовая задержка ретраев (далее экспоненциально: ×2, ×4, …, но не больше 60 с) |
| `Logging__S3__ShutdownFlushTimeoutSeconds` | нет | `10` | 1..60; сколько ждать финального сброса при остановке; держите меньше `stop_grace_period: 45s` |

Файловый sink в production выключен (`Logging__File__Enabled=false` в compose), консольный
sink остаётся. Но у контейнера `api` logging driver `none`, поэтому stdout никуда не
сохраняется: `docker logs barbersearch-api` и `$COMPOSE logs api` журнал больше не показывают.
Единственный постоянный sink — S3: Serilog отправляет батчи NDJSON + gzip в отдельный бакет;
объекты лежат по ключу `{Prefix}/{yyyy}/{MM}/{dd}/{yyyyMMddTHHmmssfffZ}-{guid:N}.ndjson.gz`
(время UTC, GUID — 32 hex-символа без дефисов). В Production при `Logging__S3__Enabled=false`
приложение падает на старте.
Ретенцию задаёт lifecycle-правило бакета, а не приложение. Настройка, проверка и чтение
журнала — §4.11.

### 4.11 Логи API в S3

`docker logs barbersearch-api` и `$COMPOSE logs api` в production не работают: у сервиса `api`
стоит `logging: driver: none`, Docker не пишет для него json-file на диск VPS. Консольный sink
приложения остаётся, файловый выключен (`Logging__File__Enabled=false`), а постоянная копия
журнала — только в S3 (`Logging:S3`). Журналы `db` и `caddy` по-прежнему видны через
`docker logs`/`$COMPOSE logs`.

Бакет и ключи для логов **отдельные** от `Storage__S3__*` (фото): потеря или компрометация
ключа логов не должна давать доступ к фотографиям, и наоборот. Приложение пишет NDJSON-батчи
в gzip; каждое событие — отдельная JSON-строка компактного формата Serilog: `@t` (время),
`@l` (уровень; для `Information` не пишется), `@mt` (шаблон сообщения), `@x` (исключение) и
свойства события (например, `StatusCode`, `Elapsed`, `SourceContext`); для токенов с форматом
есть `@r`. Отрендеренного сообщения `@m` в этом формате нет, поэтому диагностика ищет по
шаблону и свойствам. Объект — один батч, его имя содержит
UTC-время и GUID (`{guid:N}`), поэтому два процесса/две попытки не перезапишут друг друга.

**Что подготовить (один раз).**

1. Создайте отдельный бакет у провайдера, например `barbersearch-logs-prod`. Приложение бакет
   не создаёт, поэтому `Logging__S3__Bucket` должен указывать на существующий.
2. Создайте ключ приложения с правом `s3:PutObject` на
   `arn:aws:s3:::barbersearch-logs-prod/logs/backend/*` (или на весь бакет). Этого достаточно:
   `GetObject`, `ListBucket` и `CreateBucket` приложению не нужны. Ключи `Storage__S3__*` не
   переиспользуйте, даже если провайдер, endpoint и регион те же. У некоторых S3-совместимых
   провайдеров синтаксис политики отличается — сверьтесь с их документацией.
3. Для чтения логов оператором создайте отдельный read-only ключ с `s3:GetObject` и
   `s3:ListBucket` на этот бакет/префикс: без них `rclone cat`/`lsf` объекты не увидят.
4. Настройте на бакете lifecycle-правило: например, для префикса `logs/backend/` удалять
   объекты старше 30 дней. 30 дней — пример, а не значение по умолчанию приложения: срок
   выбирает владелец в панели/API провайдера. Приложение объекты не удаляет. Проверьте, что
   фильтр правила совпадает с `Logging__S3__Prefix`.
5. Впишите блок `Logging__S3__*` в `deploy/.env.production` (шаблон со всеми ключами —
   [deploy/.env.production.example](deploy/.env.production.example), описание — §4.10).
   Минимум в production:

   ```
   Logging__S3__Enabled=true
   Logging__S3__ServiceUrl=https://storage.yandexcloud.net
   Logging__S3__Bucket=barbersearch-logs-prod
   Logging__S3__Region=ru-central1
   Logging__S3__AccessKey=<S3_LOGS_ACCESS_KEY>
   Logging__S3__SecretKey=<S3_LOGS_SECRET_KEY>
   ```

   Остальные ключи (`Prefix`, `ForcePathStyle`, параметры батча/ретраев) имеют значения по
   умолчанию; `Enabled=false` в Production роняет старт с понятной ошибкой, потому что при
   driver `none` это была бы потеря журнала. Эта ошибка проверки `Logging:S3` возникает до
   создания S3-sink, поэтому в S3 её нет — смотрите консольный вывод foreground-запуска (§10,
   «Контейнер в crash-loop»). Примените изменения:

   ```bash
   cd /opt/barbersearch/backend
   docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
     up -d --no-deps api
   ```

**Проверка, что логи доходят.** Батч уходит раз в `FlushIntervalSeconds` (300 с по
умолчанию), поэтому объекты появляются не мгновенно; при остановке контейнера остаток очереди
сбрасывается в пределах `ShutdownFlushTimeoutSeconds` (10 с). Для чтения добавьте в `/etc/rclone/rclone.conf`
(§7) отдельный remote с ключом оператора:

```
[s3logs]
type = s3
provider = Other
access_key_id = <S3_LOGS_READ_KEY>
secret_access_key = <S3_LOGS_READ_SECRET>
endpoint = https://storage.yandexcloud.net
region = ru-central1
```

Файл по-прежнему создаётся редактором и имеет права `600`; ключи не передавайте аргументами
команд. Remote `[s3]` из §7 принадлежит бэкапам — не подменяйте его ключом логов. Проверка
списком:

```bash
cd /opt/barbersearch/backend
LOGS_BUCKET="$(grep -E '^Logging__S3__Bucket=' deploy/.env.production | cut -d= -f2-)"
LOGS_PREFIX="$(grep -E '^Logging__S3__Prefix=' deploy/.env.production | cut -d= -f2-)"
LOGS_PREFIX="${LOGS_PREFIX:-logs/backend}"
LOGS_PREFIX="${LOGS_PREFIX#/}"
LOGS_PREFIX="${LOGS_PREFIX%/}"
docker run --rm -v /etc/rclone/rclone.conf:/config/rclone.conf:ro \
  -e RCLONE_CONFIG=/config/rclone.conf rclone/rclone:1.71.2 \
  lsf --max-age 15m "s3logs:$LOGS_BUCKET/$LOGS_PREFIX" | tail -n 10
```

Пустой вывод через `FlushIntervalSeconds` с запасом (по умолчанию 5–6 минут) после старта и
хотя бы одного обычного запроса (health-пробы пишутся на уровне `Verbose` и в журнал не
попадают) означает, что батчи не дошли: проверьте
`Logging__S3__Enabled=true`, ключи/права (нужен `PutObject`), существование бакета, endpoint,
регион и `ForcePathStyle`. Ошибки старта API ищите в §10, «Контейнер в crash-loop».

**Чтение и grep.** Функция ниже для текущего shell разворачивает gzip и отдаёт NDJSON в
stdout; `--max-age` фильтрует объекты по времени загрузки в S3 (батч загружается в пределах
интервала сброса, поэтому «последние 30 минут» — это объекты, загруженные за 30 минут). Если
S3 был недоступен и отправка задержалась, в свежем объекте могут оказаться более старые
строки. В новом окне определите функцию заново (или добавьте её в `~/.bashrc`):

```bash
cd /opt/barbersearch/backend
api_logs() {
  local age="${1:-1h}" bucket prefix
  bucket="$(grep -E '^Logging__S3__Bucket=' deploy/.env.production | cut -d= -f2-)"
  prefix="$(grep -E '^Logging__S3__Prefix=' deploy/.env.production | cut -d= -f2-)"
  bucket="${bucket:?Logging__S3__Bucket is not set in deploy/.env.production}"
  prefix="${prefix:-logs/backend}"
  prefix="${prefix#/}"
  prefix="${prefix%/}"
  docker run --rm -v /etc/rclone/rclone.conf:/config/rclone.conf:ro \
    -e RCLONE_CONFIG=/config/rclone.conf rclone/rclone:1.71.2 \
    cat --max-age "$age" "s3logs:${bucket}/${prefix}" | gzip -dc
}
```

Примеры (подробнее — §9):

```bash
# последние строки журнала за 30 минут
api_logs 30m | tail -n 20
# число ответов 5xx за час: StatusCode — свойство строки журнала запросов
api_logs 1h | grep -c '"StatusCode":5'
# строки с ошибками БД за 15 минут
api_logs 15m | grep -iE 'npgsql|postgres|connection' | tail -n 30
```

Объекты читаются и без `rclone` — через панель провайдера или `aws s3 cp`; важно помнить про
gzip и NDJSON. `docker inspect` для `api` по-прежнему показывает состояние контейнера, но не
журнал: локального файла журнала у него нет. При падении до того, как S3-sink успел
сформировать батч, сообщение остаётся только в stdout; ошибки проверки самой секции
`Logging:S3` (включая `Enabled=false` в Production) возникают до подключения S3-sink и в S3 не
попадают вовсе — их видно только в консоли foreground-запуска (§10, «Контейнер в crash-loop»).

---

## 5. Первый выкат

Порядок шагов важен: каталоги → переменные → образ → база → миграции → API → SPA → Caddy →
админ → справочники → проверки. Ни один шаг не «необязательный».

Все команды — из `/opt/barbersearch/backend` от пользователя `deploy`, если не сказано иное.
Заведите два сокращения на всю сессию:

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"
echo "$DOMAIN"
```

`COMPOSE` используется без кавычек: оболочка разбивает его на слова, и это эквивалентно
полной записи.

### Шаг 1. DNS готов

```bash
dig +short A "$DOMAIN"
```

Адрес должен указывать на этот сервер (§3). Если записи ещё нет — дальше идти незачем:
Caddy не выпустит сертификат.

### Шаг 2. Каталоги

Проверьте, что каталоги из §2.4 на месте и с правильными правами:

```bash
ls -ld /srv/barbersearch /srv/barbersearch/deploy /srv/barbersearch/data-protection \
  /srv/barbersearch/web /srv/barbersearch/frontend /srv/barbersearch/backups \
  /srv/barbersearch/secrets
```

Если `data-protection` создан не 1654:1654/700 — исправьте **до** первого `up`:

```bash
sudo chown 1654:1654 /srv/barbersearch/data-protection
sudo chmod 700 /srv/barbersearch/data-protection
```

### Шаг 3. `.env.production`

```bash
cd /opt/barbersearch/backend
cp -n deploy/.env.production.example deploy/.env.production
chmod 600 deploy/.env.production
```

В CI/CD layout (§6a) каталог запуска другой, но относительный путь тот же:
`/srv/barbersearch/deploy/.env.production`. Копируйте шаблон из синхронизированного
`/srv/barbersearch/deploy/.env.production.example`; rsync этот файл не перезаписывает и не
удаляет (исключение `.env.production*`).

Заполните (подробности и примеры — §4):

1. `API_IMAGE` и `MIGRATIONS_IMAGE` — immutable `sha`-теги образов из GHCR (§6a.3); для
   ручной сборки — тег, который соберёте на шаге 4. Обе переменные обязательны: compose
   интерполирует весь файл, даже сервисы выключенного профиля `tools` (§6a.6);
2. `DOMAIN` и `ACME_EMAIL`;
3. `POSTGRES_PASSWORD` **и** тот же пароль внутри `ConnectionStrings__Postgres`;
4. `Auth__SigningKey` (`openssl rand -base64 48`) и `App__PinPepper` (`openssl rand -base64 48`,
   отдельное значение: перец не связан с ключом подписи);
5. `AllowedHosts` = `DOMAIN`, `App__PublicUrl=https://<DOMAIN>`;
6. блок `Email__*` и `EmailOutbox__Enabled=true`;
7. блок `Storage__S3__*` с реальными ключами и именем бакета;
8. при необходимости — `Push__*`, `Reminders__Enabled`, `AddressSuggestions__*`.

Проверка:

```bash
cd /opt/barbersearch/backend
grep -nE '^[A-Za-z0-9_]+=$|^[A-Za-z0-9_]+=CHANGE' deploy/.env.production \
  && echo 'FAIL: empty values or template placeholders left' || echo 'no placeholders'
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production config >/dev/null && echo 'compose config OK'
```

### Шаг 4. Образ API

Образ многостадийный: SDK нужен только на сборке, в рантайм попадает `aspnet:10.0` без
компилятора и NuGet-кэша. Процесс работает от непривилегированного `$APP_UID` (1654) и
слушает 8080.

**Контекст сборки — `backend/`, а не корень репозитория.** `Dockerfile` копирует
`global.json`, `Directory.Build.props`, `.editorconfig` и `BarberSearch/src`: без них
restore/publish не соберётся (в `.editorconfig` лежат severity анализаторов, а сборка идёт с
`TreatWarningsAsErrors`). Корень репозитория как контекст тоже сработал бы, но отправил бы
в демон ещё и `frontend/`, `mobile/`, `load/`.

**Основной путь — готовый образ из GHCR.** На main workflow `backend-ci` собирает
`ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>` (§6a.3), и тот же тег приезжает на
сервер в составе релиза: его тянет `deploy/release.sh` (§6a.5, §6a.6). Собирать образ на VPS
не нужно — достаточно один раз войти в GHCR (§6a.4):

```bash
docker pull ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>
docker images | grep barbersearch-api
```

`API_IMAGE=ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>` и такой же `MIGRATIONS_IMAGE`
вписываются в `deploy/.env.production` (шаг 3). CI/CD-путь управляет `api`, миграциями и
SPA: `db` и `caddy` поднимаются вручную (шаги 5 и 8), SPA выкатывается автоматически
(§6a.10), а ручной `rsync` — запасной путь (шаг 7).

Ниже — два ручных варианта на случай, когда registry недоступен или pipeline ещё не настроен.
Оба дают локальный тег, который тоже можно прописать в `API_IMAGE`.

Вариант A — собрать на VPS. Работает только в ручном layout: в CI/CD layout в
`/srv/barbersearch` нет исходников, и контекст `..` у compose указывает в пустой каталог.

```bash
cd /opt/barbersearch/backend
export API_IMAGE="barbersearch-api:$(date -u +%Y-%m-%d)"
docker build -t "$API_IMAGE" -f Dockerfile .
```

Впишите этот тег в `deploy/.env.production` (`API_IMAGE=...`). Эквивалентная запись — сразу
через compose: он соберёт тот же образ и проставит тег из `.env.production`, так что
рассинхронизации между собранным образом и ожиданиями compose не будет:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production build api
docker images | grep barbersearch-api
```

Вариант B — собрать на сборочной машине и привезти образ (если registry недоступен). На
сборочной машине (из `backend/`):

```bash
docker build -t barbersearch-api:2026-11-29 -f Dockerfile .
docker save barbersearch-api:2026-11-29 | gzip > barbersearch-api-2026-11-29.tar.gz
scp barbersearch-api-2026-11-29.tar.gz deploy@barbersearch.example:/tmp/
```

На VPS:

```bash
gunzip -c /tmp/barbersearch-api-2026-11-29.tar.gz | docker load
docker images | grep barbersearch-api
```

и `API_IMAGE=barbersearch-api:2026-11-29` в `deploy/.env.production`. Вариант B не требует на
VPS ни SDK, ни NuGet, но тег не immutable: один и тот же `2026-11-29` можно перезаписать.
Поэтому для регулярных выкатов основной путь — образ из GHCR с `sha`-тегом, а A/B — запасной.

### Шаг 5. База и миграции

База поднимается вручную и всегда **до** первого релиза: ни CI, ни `release.sh` не создают
`db` — они лишь дожидаются её healthy. Это один из двух шагов bootstrap, которые остаются за
оператором (второй — Caddy, шаг 8).

Поднимите только базу:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d db
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 50 db
```

Первый старт выполняет initdb (`--encoding=UTF8 --locale=en_US.utf8`) — это единственный
момент, когда применяются `POSTGRES_USER/PASSWORD/DB`. Если контейнер не поднялся, журнал
называет причину: ошибка в [deploy/postgresql.conf](deploy/postgresql.conf) (сервер не
прочитал `shared_preload_libraries`), недоступный locale при initdb, нехватка прав на
`pgdata`.

Расширение для статистики создаётся отдельно (библиотека уже в `shared_preload_libraries`):

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 -U barbersearch -d barbersearch \
  -c 'CREATE EXTENSION IF NOT EXISTS pg_stat_statements;'
```

**Миграции приложение на старте не применяет.** В автоматизированном пути их применяет
отдельный one-shot образ `migrate` (self-contained `efbundle`, §6a.3), и запускает его
`deploy/release.sh` после обязательного бэкапа и до пересоздания API (§6a.6).

Основной путь — образ из GHCR. Если первый выкат идёт через CI/CD (§6a.5), к этому моменту
база уже поднята (команды выше), а Caddy уже даёт TLS (шаг 8, поднятый с `--no-deps`) — иначе
`verify.sh` в релизе не пройдёт. Руками (ручной layout, без `release.sh`) тот же шаг
выглядит так:

```bash
cd /opt/barbersearch/backend        # CI/CD layout: cd /srv/barbersearch
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  --profile tools pull migrate
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  --profile tools run --rm migrate
```

`MIGRATIONS_IMAGE` должен указывать на нужный `sha`-тег. Он нужен даже api-only командам:
compose интерполирует весь файл, включая сервисы выключенного профиля (проверено на v2.40.3) —
это поведение interpolation, а не ошибка. Повторный запуск bundle — no-op: применённые
миграции записаны в `__EFMigrationsHistory`, поэтому прерванный релиз можно просто повторить.

**Запасной путь — идемпотентный SQL-скрипт** (если образ миграций недоступен; например,
когда используют артефакт `migrations-bundle` из CI, §6a.3). Скрипт генерируют на машине с
.NET SDK 10, везут на сервер и применяют вручную. Design-time host выполняет стартовую
валидацию конфигурации, поэтому переменные ниже обязательны даже для генерации.

На сборочной машине (Windows PowerShell):

```powershell
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=barbersearch;Username=postgres;Password=unused-here'
$env:Auth__SigningKey=('x'*48)
$env:App__PinPepper=('y'*48)
$env:DataProtection__KeysPath="$env:TEMP\bs-dp-keys"
$env:Storage__RootPath="$env:TEMP\bs-photos"
dotnet ef migrations script --idempotent --project BarberSearch/src/BarberSearch.Infrastructure.Postgresql --startup-project BarberSearch/src/BarberSearch.Web --output deploy/generated/migrations.sql
```

На Linux/macOS — то же через `export VAR=value`:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=barbersearch;Username=postgres;Password=unused-here'
export Auth__SigningKey="$(printf 'x%.0s' {1..48})"
export App__PinPepper="$(printf 'y%.0s' {1..48})"
export DataProtection__KeysPath="$HOME/.cache/bs-dp-keys"
export Storage__RootPath="$HOME/.cache/bs-photos"
dotnet ef migrations script --idempotent \
  --project BarberSearch/src/BarberSearch.Infrastructure.Postgresql \
  --startup-project BarberSearch/src/BarberSearch.Web \
  --output deploy/generated/migrations.sql
```

`ConnectionStrings__Postgres` здесь фиктивная: скрипт генерируется без подключения к базе.
`deploy/generated/` в git-ignore — скрипт не коммитится.

Доставка и применение:

```bash
scp deploy/generated/migrations.sql deploy@barbersearch.example:/opt/barbersearch/backend/deploy/generated/migrations.sql
```

В CI/CD layout каталог назначения — `/srv/barbersearch/deploy/generated/migrations.sql`
(`generated/` исключён из rsync, поэтому файл там переживает синхронизацию).

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 -U barbersearch -d barbersearch -f - < deploy/generated/migrations.sql
```

Скрипт идемпотентен: повторный запуск не добавляет записей в `__EFMigrationsHistory` и не
меняет схему. `ON_ERROR_STOP=1` обязателен — иначе psql продолжит после первой ошибки.

Проверка:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -U barbersearch -d barbersearch -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3;'
```

Последний `MigrationId` должен совпадать с самой новой миграцией в репозитории (на момент
написания — `20261128214954_AddBarberProfileBuffer`).

Если ни образ `migrate`, ни скрипт недоступны, остаётся `dotnet ef database update` из
контейнера `mcr.microsoft.com/dotnet/sdk:10.0`, подключённого к сети `barbersearch-prod`: ему
нужны те же переменные, и он применяет миграции без артефакта, который можно посмотреть
глазами. Поэтому основной путь — образ (или скрипт), а `database update` — аварийный.

### Шаг 6. API и readiness

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d api
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
# журнал API — в S3 (§4.11): docker logs barbersearch-api не работает, у api driver none
```

API стартует после `db: service_healthy`. Публичного порта у него нет, поэтому до запуска
Caddy готовность проверяется изнутри сети — одноразовым контейнером с curl:

```bash
cd /opt/barbersearch/backend
docker run --rm --network barbersearch-prod curlimages/curl -fsS http://api:8080/health/ready
```

Альтернатива — дождаться шага 8 и запросить `https://$DOMAIN/health/ready` снаружи.

Если процесс падает и контейнер в restart loop, запустите его в foreground, чтобы увидеть
консольный вывод:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  run --rm --no-deps api
```

Сообщение называет переменную или путь (см. §10, «контейнер в crash-loop»). Типичные
причины первого выката: пустой `AllowedHosts`, короткий `Auth__SigningKey`, недоступный
`data-protection`, неверный `Storage__S3__*` или `Logging__S3__*`.

### Шаг 7. SPA

**Основной путь — автоматический выкат.** На main `frontend-ci` собирает `frontend/dist` и
загружает артефакт `frontend-dist` (retention 90 дней); `frontend-deploy` после успешного
`frontend-ci` (или по `workflow_dispatch`, §6a.10) скачивает этот артефакт и запускает на VPS
`frontend/deploy/release.sh`. Релиз раскладывается в `/srv/barbersearch/frontend`, публикует
файлы в `/srv/barbersearch/web`, проверяет их через HTTPS (`frontend/deploy/verify.sh`) и ведёт
`.release.current`/`.release.previous`. Для SPA-части нужны только Environment, его секреты
`VPS_*` и переменная `DOMAIN`, уже заведённые для backend-релиза; новых секретов
`frontend-deploy` не требует. Подробности — §6a.10.

**Ручной выкат — запасной путь** (если pipeline недоступен или нужен нестандартный шаг).
Сборка — на сборочной машине, из каталога `frontend/`:

```bash
cd frontend
npm ci
npm run build
```

Результат — `frontend/dist` (`index.html` + `assets/`). SPA ходит в API по относительному
префиксу `/api`, поэтому никаких переменных на сборке задавать не нужно: origin тот же.

Выгрузка на сервер:

```bash
rsync -az --delete frontend/dist/ deploy@barbersearch.example:/srv/barbersearch/web/
```

На Windows rsync нет — используйте WSL/Git Bash или `scp -r frontend/dist/* deploy@...:/srv/barbersearch/web/`.
`--delete` убирает старые хэшированные бандлы; без него каталог растёт от выката к выкату.
Ручной путь **не** обновляет `.release.*` и не выполняет `verify.sh`: автоматический релиз не
знает о ручной выкладке и при следующем запуске считает живым тот релиз, который записан в
`.release.current`.

**Первый автоматический выкат.** Если SPA уже лежит в `/srv/barbersearch/web` (ручной
`rsync`), `release.sh` перезапишет живой корень: заменит `index.html` и после успешной
проверки оставит файлы только нового релиза (и `.well-known/`). Записанного предыдущего
релиза ещё нет, поэтому при провале `verify.sh` автоматический откат невозможен:
`.release.previous` не записан, `release.sh` сообщит об этом и выйдет с кодом 1, а неудачный
релиз останется живым. Поэтому перед первым автоматическим выкатом убедитесь, что сборка проходит
проверку вручную, либо держите под рукой известный рабочий `dist` для возврата ручным
`rsync`.

Права: каталоги `755`, файлы `644`, владелец `deploy` (Caddy в контейнере читает их как
root, но именно `644/755` — то, что нужно статике; `700` сломает отдачу файлов):

```bash
sudo find /srv/barbersearch/web -type d -exec chmod 755 {} +
sudo find /srv/barbersearch/web -type f -exec chmod 644 {} +
ls -la /srv/barbersearch/web | head
```

### Шаг 8. Caddy и TLS

Caddy — тоже bootstrap-шаг оператора: pipeline его не пересоздаёт (`up -d --no-deps api`), а
без него `verify.sh` не пройдёт (TLS, заголовки, redirect). Поэтому первый выкат через CI/CD
делают после того, как Caddy уже получил сертификат; чтобы при этом не поднять API из
`API_IMAGE`, прописанного в `.env.production`, до релиза, Caddy стартуют с `--no-deps`
(§6a.5).

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d caddy
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs -f caddy
```

Дождитесь `certificate obtained successfully` (§3) и проверьте сайт:

```bash
curl -fsS -o /dev/null -w '%{http_code}\n' "https://$DOMAIN/"
curl -fsS -o /dev/null -w '%{http_code}\n' "https://$DOMAIN/health/live"
curl -fsS -o /dev/null -w '%{http_code}\n' "https://$DOMAIN/health/ready"
```

Откройте `https://$DOMAIN/` в браузере: должна загрузиться SPA, а прямой заход на
клиентский маршрут (например `/admin`) после F5 — не 404 (Caddy отдаёт `index.html` через
`try_files`).

### Шаг 9. Первый администратор

Публичного «сделай меня админом» эндпоинта нет — это осознанный ручной шаг владельца.
Порядок фиксирован:

1. API поднят, readiness 200;
2. будущий админ **регистрируется через обычный API** (публичная регистрация всегда даёт
   роль `Customer` = 1);
3. [deploy/bootstrap-admin.sql](deploy/bootstrap-admin.sql) повышает ровно этот аккаунт до
   `Admin` (роль 3);
4. пользователь входит заново — `security_stamp` ротирован, старые сессии мертвы.

Регистрация (можно и через SPA; `consentVersion` — действующая редакция Политики):

```bash
curl -fsS -X POST "https://$DOMAIN/api/auth/register" \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@barbersearch.example","password":"<пароль не короче 12 символов>","firstName":"Admin","lastName":"Owner","consentVersion":"2026-12-14"}'
```

Повышение:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 \
       -v admin_email='admin@barbersearch.example' \
       -U barbersearch -d barbersearch \
  < deploy/bootstrap-admin.sql
```

Скрипт идемпотентен: если пользователя нет — печатает `NOTICE` и ничего не делает; если он
уже админ — тоже `NOTICE`; при неоднозначном email (больше одной строки) — падает; при
успехе пишет строку в `audit_log` с `source = 'bootstrap-admin.sql'`. Пользователя он **не
создаёт** — только повышает.

После этого — вход заново (`POST /api/auth/login/cookie` из SPA), потому что
`security_stamp` изменился.

### Шаг 10. Справочники

Без справочников витрина пустая: поиск и каталог не отдают ничего, записаться некуда.
Сидов в репозитории нет — данные создаются через админский UI/API после bootstrap. Порядок:

1. специализации (с категориями);
2. услуги (`hair_service`) с привязкой к специализациям, длительностью и ценой;
3. города и салоны (город и адрес салона — то, по чему ищет витрина);
4. профили барберов, привязка к салонам, расписания;
5. прайс барбера (какие услуги он делает и по какой цене).

Проверка, что витрина ожила:

```bash
curl -fsS "https://$DOMAIN/api/specializations" | head -c 300; echo
curl -fsS "https://$DOMAIN/api/barbers?pageSize=1" | head -c 300; echo
```

### Шаг 11. Финальные проверки

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"

# 1. здоровье
curl -fsS "https://$DOMAIN/health/live"; echo
curl -fsS "https://$DOMAIN/health/ready"; echo

# 2. cookie сессии: __Host-, Secure, HttpOnly, SameSite=Lax
curl -sS -i -X POST "https://$DOMAIN/api/auth/login/cookie" \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@barbersearch.example","password":"<пароль>"}' \
  | grep -i '^set-cookie'

# 3. состояние стека
$COMPOSE ps
# журнал API — в S3 (§4.11): helper api_logs 15m | tail -n 20
```

Что ещё проверить руками:

- **фото в S3**: войдите барбером (или админом с профилем), загрузите фото портфолио через
  UI; в ответе должен быть URL объекта, а сам объект — появиться в бакете. Проверка бакета
  тем же rclone-конфигом, что и бэкапы (§7):

  ```bash
  docker run --rm -v /etc/rclone/rclone.conf:/config/rclone.conf:ro \
    -e RCLONE_CONFIG=/config/rclone.conf rclone/rclone:1.71.2 \
    lsf "s3:$(grep -E '^Storage__S3__Bucket=' deploy/.env.production | cut -d= -f2-)"
  ```

  Если фото «загрузилось», но объекта нет — смотрите журнал API: скорее всего, ключи S3
  указывают на другой бакет;
- **почта**: запросите сброс пароля на реальный ящик и убедитесь, что письмо пришло, а в
  outbox строка получила `sent_at`:

  ```bash
  $COMPOSE exec -T db psql -U barbersearch -d barbersearch -c \
    "SELECT count(*) FILTER (WHERE sent_at IS NOT NULL) AS sent, count(*) FILTER (WHERE failed_at IS NOT NULL) AS failed FROM email_outbox;"
  ```

  `failed > 0` — смотрите `last_error` и журнал воркера (§10);
- **регистрация клиента** через SPA и вход — 201/200 без 5xx;
- **запись на визит** на тестовом барбере — 201, слот занят, письмо/уведомление ушло.

---

## 6. Обновление

Один экземпляр API: обновление — это остановка старого контейнера, запуск нового и короткий
(несколько секунд) разрыв, в который Caddy отвечает 502. In-flight запросы дописываются:
`stop_grace_period: 45s` больше `Deployment__ShutdownTimeoutSeconds=30`.

**Нормальный путь — merge в main и подтверждённый deploy workflow (§6a.6):** он сам делает
backup → migrate → pull api → `up -d --no-deps api` → шаг Telegram (setWebhook/deleteWebhook,
если настроен) → `verify.sh` и записывает `.release.current`. Шаги ниже — тот же порядок руками,
если pipeline недоступен, нужен нестандартный шаг или отлаживается сам релиз. Порядок:
**бэкап → release notes и миграции → миграции → новый образ → `up -d` → шаг Telegram
(setWebhook/deleteWebhook, если настроен) → smoke**.

### Шаг 1. Бэкап

```bash
sudo /usr/local/bin/barbersearch-backup
sudo tail -n 5 /var/log/barbersearch-backup.log
```

Последняя строка должна содержать `backup: done:`. Без свежего дампа обновление не начинают.

### Шаг 2. Что в релизе

- прочитайте описание релиза и список миграций (`BarberSearch/src/BarberSearch.Infrastructure.Postgresql/Migrations/`);
- определите, аддитивная миграция или ломающая: новые nullable-колонки и индексы обычно
  совместимы со старым образом, а переименования/`NOT NULL` без default — нет;
- если миграция добавляет данные или меняет тип — заранее решите, что делать при откате
  (раздел «Несовместимая миграция» ниже).

### Шаг 3. Миграции

В pipeline миграции накатывает образ `migrate` (§6a.6). Руками — тем же образом:

```bash
cd /opt/barbersearch/backend        # CI/CD layout: cd /srv/barbersearch
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  --profile tools pull migrate
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  --profile tools run --rm migrate
```

`MIGRATIONS_IMAGE` должен указывать на `sha`-тег нужного коммита. Запасной путь — идемпотентный
`migrations.sql` (§5, шаг 5): он применит только недостающие миграции:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 -U barbersearch -d barbersearch -f - < deploy/generated/migrations.sql
```

Порядок «сначала миграции, потом новый образ» выбран потому, что аддитивные миграции
старый API не ломают, а новый API на старой схеме — ломается.

### Шаг 4. Новый образ

**Основной путь — образ из GHCR.** Возьмите `sha`-тег коммита, который прошёл CI:

```
API_IMAGE=ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>
```

и впишите его в `deploy/.env.production` (в CI/CD layout это
`/srv/barbersearch/deploy/.env.production`). `release.sh` сам этот файл не переписывает —
актуальный тег после релиза лежит в `/srv/barbersearch/.release.current`. Держите `API_IMAGE`
в env-файле в ногу с `.release.current`: иначе обычный `up -d api` вернёт старый образ, хотя
релиз уже уехал.

Собрать (или привезти) образ вручную — запасной путь:

```bash
cd /opt/barbersearch/backend
# вариант A: сборка на VPS (только ручной layout)
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production build api
# вариант B: привезённый образ
gunzip -c /tmp/barbersearch-api-2026-12-05.tar.gz | docker load
```

и пересоздайте только API:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --no-deps api
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
# журнал API — в S3 (§4.11): api_logs 15m | tail -n 50
```

`--no-deps` не даёт задеть `db` и `caddy` — именно так поднимает API `release.sh`. Если
запустить `up -d api` без него, остановленные зависимости поднимутся, но существующие
контейнеры пересозданы не будут. `up -d` пересоздаёт контейнер, если изменился тег образа
или конфигурация. `docker compose restart api` **не** перечитывает `env_file` — для
изменённых переменных используйте `up -d --force-recreate api`.

При ручном `up -d` без `release.sh` выполните шаг Telegram сами (идемпотентно, если канал
настроен; webhook mode — `setWebhook`, polling mode — `deleteWebhook`):
`bash deploy/telegram-webhook.sh register` (§4.8).

### Шаг 5. Smoke

```bash
cd /opt/barbersearch/backend
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"
curl -fsS "https://$DOMAIN/health/live"; echo
curl -fsS "https://$DOMAIN/health/ready"; echo
curl -fsS -o /dev/null -w 'index %{http_code}\n' "https://$DOMAIN/"
curl -fsS -o /dev/null -w 'api %{http_code}\n' "https://$DOMAIN/api/specializations"
```

Плюс вход в SPA и один сценарий записи. Полный `deploy/smoke.ps1` (105 проверок) гоняется
на dev/CI-хосте, на VPS его нет — здесь его заменяют эти четыре запроса и журнал API.

### Откат образа

Нормальный откат — это `.release.current`/`.release.previous`, а не ручная правка env-файла:

1. из Actions: `deploy` → Run workflow, `image_tag` = прежний `sha`-тег, `skip_migrations` =
   `true` (§6a.7);
2. на VPS: `bash /srv/barbersearch/deploy/release.sh --rollback` — берёт `.release.previous`,
   поднимает API без миграций и без бэкапа, проверяет его `verify.sh` и меняет файлы местами.

Посмотреть записи:

```bash
cat /srv/barbersearch/.release.current /srv/barbersearch/.release.previous
```

Ручной откат (если недоступны оба пути) требует обновить и env-файл, и `.release.*`, иначе
следующий `up -d` или `--rollback` возьмёт не тот тег:

```bash
cd /opt/barbersearch/backend
docker images | grep barbersearch-api
# 1. API_IMAGE в deploy/.env.production = прежний тег
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --no-deps api
# 2. поменять местами .release.current/.release.previous (CI/CD layout)
cd /srv/barbersearch
test -s .release.previous || { echo '.release.previous is empty: rollback impossible'; exit 1; }
current="$(cat .release.current)"; previous="$(cat .release.previous)"
printf '%s\n' "$previous" > .release.current && printf '%s\n' "$current" > .release.previous
```

Откат образа **не** откатывает схему. Если миграция была аддитивной, старый образ работает
с новой схемой. Если нет — откат образа бесполезен, см. ниже. Не делайте
`docker image prune -a` на сервере, где предыдущий тег — ваш единственный план отката.

### Несовместимая миграция

Правило одно: **отправленную миграцию не редактируют**. Её `MigrationId` уже записан в
`__EFMigrationsHistory`, изменённый файл база не переприменит, а следующий `script
--idempotent` будет врать о состоянии схемы.

Два допустимых пути:

1. **Forward-fix** — написать новую миграцию, которая исправляет схему или данные, и
   выкатить её обычным порядком (§6a.6). Это путь по умолчанию: он сохраняет данные,
   появившиеся после обновления.
2. **Восстановление из бэкапа в новую базу** — если данные испорчены и forward-fix не
   спасает. Процедура в §7 (restore в `barbersearch_restore` + переключение), после этого
   выкатывается предыдущий тег образа, соответствующий восстановленной схеме.

Удалять и пересоздавать `pgdata` «чтобы накатить заново» нельзя: это потеря всех данных.

---

## 6a. CI/CD и релизы

CI/CD автоматизирует выкат API, миграций и SPA. `backend-ci` собирает образы `api` и
one-shot `migrations`, `deploy` выкатывает их; `frontend-ci` собирает `frontend/dist`,
`frontend-deploy` публикует SPA. Всё остальное — сервер (§2), TLS (§3), секреты (§4),
bootstrap базы (§5, шаг 5), Caddy (§5, шаг 8), администратор (§5, шаг 9) и справочники
(§5, шаг 10) — по-прежнему делает оператор. Pipeline не заменяет runbook, а сокращает его до
«подтвердить и проверить».

Backend-релиз в CI/CD использует тот же корень, что и ручной checkout, —
`/opt/barbersearch/backend`:

| Layout | `deploy/` | Команды compose | Для чего |
|---|---|---|---|
| Ручной (срез 1) | `/opt/barbersearch/backend/deploy` | из `/opt/barbersearch/backend` | §5–§6: полный runbook, сборка образа на месте |
| CI/CD | `/opt/barbersearch/backend/deploy` (rsync из workflow) | из `/opt/barbersearch/backend` | эта секция: `release.sh` и `verify.sh`; исходников на VPS нет |

SPA-релиз имеет отдельный корень: скрипты и состояние — в `/srv/barbersearch/frontend`,
живой SPA — `/srv/barbersearch/web`; backend-корень он не использует (§6a.10).

Пути внутри `deploy/compose.prod.yml` относительны (`./Caddyfile`, `./postgresql.conf`), а
bind mount'ы абсолютны (`/srv/barbersearch/...`), поэтому оба layout'а смотрят на одни и те
же данные, секреты и тома. Env-файл в обоих случаях — `deploy/.env.production`: в CI/CD-пути
это `/opt/barbersearch/backend/deploy/.env.production`, git-ignored, и rsync его не удаляет и
не перезаписывает (`--exclude '.env.production*'`).

В CI/CD-пути без ручного checkout репозитория на VPS нет: там лежит только `deploy/`. Поэтому
`docker compose build api` в `/opt/barbersearch/backend` работать не будет — контекст `..`
указывает в каталог без исходников. Сборка — только в CI (GHCR) или вручную по §5, шаг 4,
вариант B.

### 6a.1 Схема пайплайна: PR и main

```
PR (paths: backend/**)
   └─▶ backend-ci: restore → tool restore → build → migrations model check
                   → unit ×3 → integration (Testcontainers)
       образы не собираются, в GHCR ничего не пишется

push в main (paths: backend/**)
   └─▶ backend-ci (те же шаги)
         ├─▶ images (matrix api/migrations): linux/amd64
         │     ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>       (+ :latest)
         │     ghcr.io/sharipovdotnet/barbersearch-migrations:sha-<full sha> (+ :latest)
         └─▶ migrations-bundle: artifacts/efbundle (retention 14 дней)

backend-ci completed (success, main, не PR)
   └─▶ deploy.yml (workflow_run)
         environment: production (required reviewers) ── approval
         concurrency: deploy-production, cancel-in-progress: false
         ssh: StrictHostKeyChecking=yes, pinned known_hosts, BatchMode
         rsync -az --delete deploy/ ──▶ /opt/barbersearch/backend/deploy/
         API_IMAGE=... MIGRATIONS_IMAGE=... SKIP_MIGRATIONS=... \
           bash /opt/barbersearch/backend/deploy/release.sh
             1. deploy/backup.sh        (обязателен; ошибка — релиз не начался)
             2. pull + run migrate      (если SKIP_MIGRATIONS=0)
             3. pull api
             4. up -d --no-deps api     (db и caddy не трогаются)
             5. deploy/verify.sh https://$DOMAIN
             6. .release.current/.release.previous
                 └─ verify упал → rollback api на .release.previous → verify → exit 1
                    (миграции не откатываются)
```

Frontend-схема зеркальна backend-ной, но без GHCR, миграций и бэкапа: `frontend-deploy` не
пересобирает SPA, а берёт `frontend-dist` из конкретного успешного запуска `frontend-ci`.
Подробности — §6a.10.

```
PR (paths: frontend/**)
   └─▶ frontend-ci: npm ci → lint → test → build
       артефакт не загружается

push в main (paths: frontend/**)
   └─▶ frontend-ci (те же шаги)
         └─▶ артефакт frontend-dist (frontend/dist, retention 90 дней)

frontend-ci completed (success, main, не PR)
   └─▶ frontend-deploy.yml (workflow_run)
         environment: production (required reviewers) ── approval
         concurrency: frontend-deploy-production, cancel-in-progress: false
         checkout коммита frontend-ci
         скачать артефакт frontend-dist из запуска frontend-ci
         rsync frontend/deploy/ ──▶ /srv/barbersearch/frontend/deploy/
         tar dist ──▶ incoming/frontend-dist-<sha>.tgz (+ .sha256)
         bash /srv/barbersearch/frontend/deploy/release.sh
             1. flock, проверка sha/архива, распаковка в releases/<sha>
             2. публикация ассетов, затем атомарная замена index.html
             3. verify.sh: index, deep route, ассеты
             4. .release.current/.release.previous, retention, удаление архива
                 └─ verify упал → вернуть прежний живой релиз → verify → exit 1
```

Что на PR: сборка, три unit-проекта, integration на Testcontainers и `migrations model
check`. Последний блокирующий: `dotnet ef migrations has-pending-model-changes` сравнивает
модель EF Core со снапшотом последней миграции и не ходит в БД; расхождение — красный PR,
merge запрещён, выкатывать нечего. Образы на PR не собираются и в GHCR не пишутся.

Что на main: те же проверки плюс `images` (два образа) и `migrations-bundle` (efbundle).
`images` и `migrations-bundle` запускаются только для `push`/`workflow_dispatch` на
`refs/heads/main` — не для PR. Deploy запускается по `workflow_run` **после успешного**
backend-ci; если CI упал, deploy не стартует вообще, чинится перезапуском CI (§6a.9).

Для frontend: `frontend-ci` на main загружает артефакт `frontend-dist`, PR-прогон его не
загружает. `frontend-deploy` запускается по `workflow_run` после успешного `frontend-ci` на
main; если CI упал или прогон был по PR, деплой не стартует. Ручной `workflow_dispatch`
принимает `environment` и `run_id`; пустой `run_id` — последний успешный `frontend-ci` на main.

`migrations-bundle` — запасной путь: готовый self-contained `efbundle` для linux-x64 на
случай, когда образ `migrations` из GHCR недоступен. Применяется он так же — с реальной
строкой подключения в `ConnectionStrings__Postgres` (образ делает то же самое).

`deploy.yml` и `frontend-deploy.yml` должны существовать в ветке по умолчанию: `workflow_run`
срабатывает только для workflow, зарегистрированного в default branch. Пока файла нет в main,
автодеплой не запустится, хотя соответствующий CI зелёный.

### 6a.2 GitHub Environment, секреты и переменные

Выкат идёт через Environment (по умолчанию `production`) с required reviewers: job
останавливается в состоянии «Waiting for approval» и не трогает VPS до подтверждения.
Оба релизных workflow — `deploy.yml` (API/миграции) и `frontend-deploy.yml` (SPA) —
используют один и тот же Environment и одни и те же секреты/переменные; `frontend-deploy`
новых секретов не заводит. Секреты живут на уровне Environment, не репозитория — так их
видит только job с этим environment.

| Имя | Вид | Где | Назначение | Обязательно |
|---|---|---|---|---|
| `production` | Environment | Settings → Environments | ручное подтверждение; имя подставляется в job обоих релизных workflow | да |
| `VPS_HOST` | secret | Environment | адрес VPS для `ssh`/`rsync` (backend и SPA) | да |
| `VPS_PORT` | secret | Environment | SSH-порт; пусто — 22 | нет |
| `VPS_USER` | secret | Environment | пользователь, от которого идут `ssh`, `rsync` и оба `release.sh` | да |
| `VPS_SSH_KEY` | secret | Environment | приватный OpenSSH-ключ **без пароля** | да |
| `VPS_KNOWN_HOSTS` | secret | Environment | pinning host key: вывод `ssh-keyscan` для этого хоста (все алгоритмы) | да |
| `DOMAIN` | variable (`vars`) | Environment | хост для `environment.url` (`https://$DOMAIN`), проверок SPA и SSH-вызова `frontend/deploy/release.sh`; должен совпадать с `AllowedHosts` | да |
| `GHCR_READ_TOKEN` | secret | Environment | не используется backend-релизом (pull идёт под one-time login, §6a.4) и не нужен SPA-релизу | нет |
| `SMOKE_EMAIL`, `SMOKE_PASSWORD` | secret | Environment | не используются: `verify.sh` не логинится | нет |

`frontend-deploy.yml` дополнительно запрашивает `permissions: actions: read`, чтобы разрешить
`run_id` через `gh` и скачать артефакт `frontend-dist` из запуска `frontend-ci`; этот же
`GITHUB_TOKEN` передаётся в `actions/download-artifact`. GHCR-логин и `.env.production` на VPS
SPA-релизу не нужны.

Правила, которые workflow соблюдает сам:

- job выполняется только для `github.repository == 'sharipovdotnet/barbersearch'`; для
  `workflow_run` — только `conclusion == success`, ветка `main` и не прогон по PR. Ручной
  `frontend-deploy` дополнительно проверяет, что выбранный `run_id` — это `frontend-ci` на
  main, успешный и не `pull_request`;
- `permissions: contents: read`; `frontend-deploy.yml` дополнительно — `actions: read`;
  `packages: write` есть только у job `images`, и только через `GITHUB_TOKEN` — долгоживущий
  PAT в CI не нужен;
- приватный ключ пишется в `~/.ssh/id_ed25519` с `umask 077` и `chmod 600`, проверяется
  `ssh-keygen -y -P ''` (зашифрованный ключ уронил бы job вместо зависания на пароле);
- `StrictHostKeyChecking=yes`, `IdentitiesOnly=yes`, `BatchMode=yes`, `ConnectTimeout=15` и
  `UserKnownHostsFile` — сторонних SSH-экшенов нет, только `ssh`/`rsync` из `run:`;
- `VPS_KNOWN_HOSTS` должен соответствовать `VPS_PORT`: при нестандартном порте запись имеет
  вид `[host]:port`;
- у каждого workflow своя concurrency-группа (`deploy-<env>` и `frontend-deploy-<env>`) с
  `cancel-in-progress: false`: начатый выкат не обрывается, а backend- и SPA-релизы не
  блокируют друг друга;
- `frontend-deploy.yml` проверяет `DOMAIN` как голое имя хоста (допустим порт) до подстановки
  в URL проверки и SSH-команду.

`VPS_KNOWN_HOSTS` снимается на доверенной машине и сверяется с отпечатком, который показывает
сервер:

```bash
ssh-keyscan -p 22 <vps-host> 2>/dev/null         # вывод целиком — в секрет VPS_KNOWN_HOSTS
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub  # на VPS: отпечаток для сверки
```

Environment создаётся в Settings → Environments → New environment; там же включаются Required
reviewers. Секреты и переменные удобно заводить через `gh` (выполняется на машине
оператора, не на VPS):

```bash
gh secret set VPS_HOST --env production
gh secret set VPS_USER --env production
gh secret set VPS_SSH_KEY --env production < ~/.ssh/barbersearch_deploy
gh secret set VPS_KNOWN_HOSTS --env production < known_hosts
gh variable set DOMAIN --env production --body barbersearch.example
```

`gh secret set` читает значение из stdin или запрашивает его — в историю шелла секрет не
попадает.

### 6a.3 Образы и правило immutable-тегов

| Образ | Dockerfile | Содержимое | Теги |
|---|---|---|---|
| `ghcr.io/sharipovdotnet/barbersearch-api` | `Dockerfile` | ASP.NET Core 10 runtime + published app, UID 1654, порт 8080 | `sha-<full sha>`, `latest` |
| `ghcr.io/sharipovdotnet/barbersearch-migrations` | `Dockerfile.migrations` | self-contained `efbundle` на `runtime-deps:10.0`, `USER 1654:1654`, `ENTRYPOINT ["./efbundle"]` | `sha-<full sha>`, `latest` |

Правила:

- **деплой — только по `sha`-тегу**, полный 40-символьный `github.sha`. `latest` существует
  для удобного ручного `docker pull` и никогда не подставляется в `release.sh`;
- `sha`-тег однозначно указывает на коммит: пересборка того же коммита перезаписывает тот же
  тег тем же содержимым (при неизменных входах), а не создаёт новый. Поэтому «какой образ
  сейчас на проде» читается из `.release.current`, а не из `latest`;
- образы собираются только на main: PR-прогон не публикует ничего, и «образ из PR» не может
  попасть на прод;
- платформа — `linux/amd64` (архитектура VPS); multi-arch нет;
- образы собираются в CI с кэшем GHA; локальная сборка на VPS — запасной путь (§5, шаг 4);
- `migrations-bundle` (артефакт Actions, retention 14 дней) — запасной путь миграций, не
  замена образу: у него нет тега и он живёт только 14 дней.

Тег образа выбирается в `deploy.yml` из `image_tag` (ручной запуск), иначе
`sha-<head_sha>` для `workflow_run`, иначе `sha-<github.sha>`; перед подстановкой в
SSH-команду он проверяется regex `^[a-z0-9][a-z0-9._-]{0,127}$` — защита от инъекции.

### 6a.4 One-time GHCR login на VPS

VPS тянет образы из GHCR сам, поэтому **один раз** на нём нужен `docker login` пользователем,
который запускает compose (тот же, что в `VPS_USER`). Workflow PAT на VPS не передаёт:

```bash
ssh deploy@<vps-host>
read -rs GHCR_PAT && printf '%s' "$GHCR_PAT" | docker login ghcr.io -u <github-user> --password-stdin
```

`read -rs` не печатает ввод и не оставляет PAT в истории шелла. PAT — classic с единственным
scope `read:packages` (fine-grained — read на пакеты), срок задаётся при выпуске; заведите
напоминание на ротацию до истечения. PAT не хранится в репозитории, `.env.production` или
`deploy.log`.

Логин сохраняется в `~/.docker/config.json` пользователя:

```bash
stat -c '%a %U %n' ~/.docker/config.json    # 600 deploy
docker pull ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha>
```

Файл содержит base64 от `user:PAT` — это секрет; не копируйте его в репозиторий и не
бэкапьте в общий бакет. При ротации: выпустить новый PAT, повторить `docker login` (он
перезапишет запись), старый PAT отозвать. Если pull отвечает `401 Unauthorized`, логин
отсутствует или PAT истёк — `release.sh` пишет это в `deploy.log` подсказкой; лечится
повторным `docker login`, а не перевыпуском образов.

### 6a.5 Первый выкат через workflow

Порядок важен: CI/CD выкатывает `api`/`migrate`, но не создаёт базу и не настраивает Caddy.

Backend-релиз использует `/opt/barbersearch/backend`: workflow синхронизирует туда `deploy/`
и запускает `deploy/release.sh` (как и в ручном checkout). Каталог
`/opt/barbersearch/backend` должен существовать и быть writable для `deploy`; это даёт
checkout из §2.3 либо `sudo install -d -o deploy -g deploy -m 755 /opt/barbersearch/backend`.
Для bootstrap'а `db`/Caddy до первого релиза можно поднять стек из ручного checkout'а (§2.3)
или сначала выполнить rsync вручную (команда в конце подраздела): у обоих layout'ов один
project name (`barbersearch`) и явные имена контейнеров/томов, поэтому это один и тот же
стек, а не два. SPA-релиз имеет отдельный корень и свой первый выкат (§6a.10).

К моменту первого релиза должно быть готово:

1. сервер, пользователь, каталоги и права — §2.1–§2.5, включая `/opt/barbersearch/backend`
   (writable для `deploy`: туда workflow кладёт `deploy/`, а `release.sh` пишет рядом
   `deploy.log`, `.deploy.lock`, `.release.current`/`.release.previous`);
2. DNS и TLS — §3.1–§3.3: без сертификата `verify.sh` завалит HSTS и redirect;
3. `deploy/.env.production` — §5, шаг 3, в `/opt/barbersearch/backend/deploy/.env.production`;
4. GHCR login на VPS — §6a.4;
5. Environment `production`, секреты и `DOMAIN` — §6a.2;
6. база поднята — §5, шаг 5 (`up -d db`, расширение, проверка);
7. Caddy поднят — §5, шаг 8, но с `--no-deps`, чтобы не стартовать API из `API_IMAGE`
   раньше миграций:

   ```bash
   cd /opt/barbersearch/backend
   docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
     up -d --no-deps caddy
   docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs -f caddy
   ```

   Дождитесь `certificate obtained successfully`. Сайт до релиза отвечает 502 — это
   ожидаемо: API ещё не поднят.

Дальше — релиз. После merge в main `backend-ci` собирает образы, а deploy по `workflow_run`
встаёт в «Waiting for approval»: Approve запускает rsync и `release.sh`. Ручной запуск
(`workflow_dispatch`) нужен для повтора, конкретного `image_tag` или staging: Actions →
deploy → Run workflow → environment `production`, `image_tag` = `sha`-тег уже собранного
коммита (`git rev-parse HEAD`), `skip_migrations` = `false`, Approve.

Что произойдёт на VPS: rsync `deploy/` в `/opt/barbersearch/backend/deploy/`, затем
`release.sh` — бэкап (пустая база тоже
дампом), `migrate` (все миграции с нуля), `pull api`, `up -d --no-deps api`,
`verify.sh` (health, TLS, HSTS, redirect, 401, заголовки; SPA-проверки — предупреждением,
если `/srv/barbersearch/web/index.html` ещё нет) и запись `.release.current`.

Важная оговорка первого выката: `.release.previous` ещё не существует, поэтому при провале
`verify.sh` автоматический откат невозможен — `release.sh` честно скажет об этом и выйдет с
кодом 1. Именно поэтому Caddy и TLS должны быть готовы заранее; если проверка упала,
смотрите `deploy.log` и строки `verify`, чините и запускайте релиз снова (миграции
идемпотентны).

Если GitHub Environment/секреты ещё не настроены, тот же релиз выполняется руками — это
штатный fallback, а не «костыль» (команды — на сборочной машине, из корня репозитория):

```bash
cd <repo-root>
rsync -az --delete --exclude 'generated' --exclude '.env.production*' \
  --exclude 'backups' --exclude '*.local' \
  -e 'ssh -o StrictHostKeyChecking=yes' \
  backend/deploy/ deploy@<vps-host>:/opt/barbersearch/backend/deploy/
ssh deploy@<vps-host> \
  "API_IMAGE=ghcr.io/sharipovdotnet/barbersearch-api:sha-<full sha> \
   MIGRATIONS_IMAGE=ghcr.io/sharipovdotnet/barbersearch-migrations:sha-<full sha> \
   SKIP_MIGRATIONS=0 bash /opt/barbersearch/backend/deploy/release.sh"
```

`bash <file>` — намеренно: executable bit не гарантирован в каждом checkout'е, а скрипт
работает и без него. После успешного релиза — §5, шаги 9, 10, 11 (администратор, справочники,
финальные проверки). SPA выкатывается отдельным `frontend-deploy` (§6a.10) или вручную по §5,
шаг 7.

### 6a.6 Обновление

Обычный релиз — это merge в main, дождаться зелёного backend-ci и подтвердить Environment:

1. PR проходит проверки (§6a.1), merge в main;
2. backend-ci собирает `images` и `migrations-bundle`;
3. deploy стартует по `workflow_run` и ждёт approval;
4. Approve → rsync `deploy/` → `release.sh`:

   ```
   1/7 backup        deploy/backup.sh; ошибка — релиз не начался
   2/7 migrate       pull + run --rm migrate (если SKIP_MIGRATIONS=0)
   3/7 pull api      образ по sha-тегу
   4/7 up -d --no-deps api
   5/7 telegram      deploy/telegram-webhook.sh register (webhook: setWebhook; polling: deleteWebhook; иначе skip)
   6/7 verify        deploy/verify.sh https://$DOMAIN
   7/7 release       .release.current, предыдущий — .release.previous
   ```

`release.sh` пишет всё в `/opt/barbersearch/backend/deploy.log` и в stdout workflow. Секретов
в логе нет: печатаются шаги, образы и теги.

SPA обновляется независимо: merge изменений `frontend/**` в main → `frontend-ci` →
подтверждение `frontend-deploy` → `release.sh` SPA. Бэкап, миграции и контейнеры API в этом
пути не участвуют; подробности — §6a.10.

Ошибка шага 5/7 (неполная конфигурация для выбранного `Telegram__UpdateMode`, неверный
токен, Bot API недоступен) останавливает релиз до `verify.sh`: API не откатывается
автоматически, `.release.current` не меняется. Без настроенного Telegram шаг пишет
`skipped/disabled` и не влияет на релиз.

`deploy/verify.sh` — read-only проверки от лица анонимного посетителя (GET, без кредов и
cookie): `/health/live` и `/health/ready` → 200 с ретраями до 60 с, `Strict-Transport-Security`
с `max-age`, `http://$DOMAIN/` → 308 на HTTPS, `/openapi/v1.json` → не 200, `/api/users/me`
без токена → 401, `X-Frame-Options: DENY`, `Referrer-Policy`, отсутствие `Server`. Отдельно
`/swagger`: Caddy не проксирует его в API, и при выложенной SPA history-фолбэк отдаёт
`index.html` с кодом 200 — это не Swagger UI, поэтому скрипт смотрит тело ответа и явно
пишет, что 200 — SPA-фолбэк, а не утечка документации. Если
`/srv/barbersearch/web/index.html` ещё нет, SPA-проверки пропускаются с предупреждением, а не
падают: отсутствие SPA не блокирует API-релиз, SPA выкатывается отдельным pipeline
(§6a.10). При любой ошибке код возврата ≠ 0, а последняя строка перечисляет упавшие проверки.
При настроенном Telegram скрипт дополнительно вызывает `telegram-webhook.sh check` и
выводит его проблемы как предупреждения: они не меняют код возврата, счётчик упавших
проверок и не запускают откат API. В webhook mode проверяются URL и очередь, в polling
mode — отсутствие вебхука. Строгая проверка — `bash deploy/telegram-webhook.sh check`
(в webhook mode и `--endpoint`); см. §4.8.
Логин, cookie и сценарии записи не проверяются — для них нужны креды; это покрывает
`deploy/smoke.ps1` в dev/CI.

Простой и деградация: `api` пересоздаётся (`up -d --no-deps api`) — это несколько секунд 502
от Caddy; in-flight запросы дописываются (`stop_grace_period: 45s` > drain 30 s). `db` и
`caddy` не пересоздаются: релиз не включает их в `up`. Миграции идут, пока старый API ещё
обслуживает трафик, поэтому держите их аддитивными (expand/contract): новая колонка nullable
и индекс совместимы со старым образом, переименование/`NOT NULL` без default — нет. Долгая
миграция с блокировкой таблицы — единственный случай, когда нужно окно: предупредите
пользователей и выкатывайте в тихое время, деплой сам окно не создаёт.

Операционные заметки:

- compose интерполирует **весь** файл, даже сервисы выключенного профиля `tools` (проверено
  на v2.40.3). Поэтому `MIGRATIONS_IMAGE` должен быть определён в `deploy/.env.production` и
  для api-only команд; забытая переменная — не баг compose, а его поведение. `release.sh`
  передаёт `API_IMAGE`/`MIGRATIONS_IMAGE` через окружение (оно приоритетнее `--env-file`), а
  при `SKIP_MIGRATIONS=1` подставляет placeholder, чтобы интерполяция не падала;
- `deploy/.env.production` релиз не меняет (это операторский файл секретов). Актуальный
  образ — в `.release.current`; если держите `API_IMAGE` в env-файле, обновляйте его сами,
  иначе ручной `up -d` вернёт предыдущий образ (§6, «Откат образа»);
- `SKIP_MIGRATIONS=1` — только для отката или когда схема уже накатана вручную; в обычном
  релизе он означает «не применять миграции», а не «применить позже».

### 6a.7 Откат

Два пути, оба проверяют результат тем же `verify.sh`:

1. **Workflow** — Actions → deploy → Run workflow: environment `production`, `image_tag` =
   `sha`-тег прежнего коммита, `skip_migrations` = `true`. Это обычный релиз без шага
   `migrate`; бэкап всё равно делается, `.release.current`/`.release.previous`
   перезаписываются.
2. **На VPS** — `bash /opt/barbersearch/backend/deploy/release.sh --rollback`: берёт
   `.release.previous`, поднимает API с `SKIP_MIGRATIONS=1`, **без** бэкапа, проверяет и
   меняет `.release.current`/`.release.previous` местами. Если `.release.previous` нет
   (первый выкат) — exit 1 и подсказка.

Почему не «просто вернуть тег в env-файле»: `verify.sh` не будет выполнен, а `.release.*`
разъедется с реальностью — следующий откат возьмёт не тот образ.

Автоматический откат при провале verify: backend-`release.sh` поднимает `.release.previous`
(тот образ, что работал до этой попытки), снова гоняет `verify.sh` и выходит с кодом 1.
`.release.previous` записывается после бэкапа и до изменения стека — поэтому «откатить»
означает «образ, который был на проде перед этой попыткой».
Предупреждения Telegram в `verify.sh` не считаются провалом verify и откат не запускают.

**Миграции автоматически не откатываются.** Они forward-only: база остаётся на схеме
неудавшегося релиза. Если предыдущий образ с ней совместим (аддитивная миграция) — откат
API достаточен. Если нет — единственный путь назад — restore из бэкапа, снятого в шаге 1
этого же запуска (§7), и выкат тега, соответствующего восстановленной схеме. `release.sh`
печатает это предупреждение в лог.

Коды возврата backend-`release.sh`: `0` — успех; `1` — ошибка
(backup/миграция/Telegram-регистрация/verify/откат); `75` — уже идёт другой релиз (`flock`);
`2` — ошибка аргументов. Lock-файл
`/opt/barbersearch/backend/.deploy.lock` снимает ядро при выходе процесса — удалять его
руками не нужно и не безопасно.

SPA откатывается отдельным контуром: `frontend-deploy` с прежним успешным `run_id` или
`DOMAIN=<host> bash /srv/barbersearch/frontend/deploy/release.sh --rollback`. Его состояние —
в `/srv/barbersearch/frontend/.release.*`; ручной `--rollback` возвращает `.release.previous`
и не требует архива или GitHub (§6a.10).

### 6a.8 Staging

`workflow_dispatch` принимает `environment: production|staging`; job берёт имя environment
из input, поэтому `staging` — это отдельный Environment с **теми же именами** секретов и
переменных (`VPS_HOST`, `VPS_PORT`, `VPS_USER`, `VPS_SSH_KEY`, `VPS_KNOWN_HOSTS`, `DOMAIN`).
Оба релизных workflow — `deploy.yml` и `frontend-deploy.yml` — используют этот Environment;
у каждого своя concurrency-группа (`deploy-staging` и `frontend-deploy-staging`),
production-релизы они не блокируют.

Как добавить:

1. Settings → Environments → New environment → `staging`;
2. завести те же секреты/переменные, но указывающие на stage-хост и его домен;
3. при необходимости — свои required reviewers (для stage их можно не включать);
4. запускать: Actions → deploy → Run workflow (или frontend-deploy → Run workflow) →
   environment `staging`.

Ограничение честное: workflow жёстко использует пути `/opt/barbersearch/backend` (backend) и
`/srv/barbersearch/frontend` + `/srv/barbersearch/web` (SPA), поэтому stage-хост должен быть
**отдельной машиной** с той же раскладкой §2, §5 и §6a.10. Направить `staging` на тот же VPS
нельзя: те же имена контейнеров, тома, `.env.production` и живой корень SPA — это не второй
стенд, а гонка двух релизов за один стек.

Если отдельного stage-хоста нет (типичный случай на этом этапе), **проверка идёт только на
production после выката**: approval → релиз → `verify.sh` и `deploy.log` (для SPA —
`frontend/deploy/verify.sh` и `/srv/barbersearch/frontend/deploy.log`). Предварительной среды,
где можно «посмотреть до прода», в контуре нет; это ограничение, а не настройка.

### 6a.9 Сбои: что делать

| Симптом | Что произошло | Действие |
|---|---|---|
| `images` job упал (или backend-ci красный на main) | deploy не запускался: `workflow_run` ждёт `conclusion == success` | починить причину, re-run failed jobs в backend-ci; после успеха deploy запустится сам. Пока образа нет, ручной `image_tag` даст ошибку pull |
| `docker compose pull` → `401 Unauthorized` | на VPS нет логина GHCR или PAT истёк | `docker login` заново (§6a.4). Если упал pull `migrate` — ничего не применено; если pull `api` — миграции могли уже накатиться, предыдущий контейнер жив |
| `verify.sh` упал | API не отвечает, заголовки/TLS/401 не сошлись | автоматический откат API на `.release.previous`, повторный verify, exit 1; смотреть `tail -n 100 /opt/barbersearch/backend/deploy.log` (workflow печатает его сам). Если откат тоже не удался — ручной `--rollback` или dispatch со старым тегом |
| шаг Telegram (setWebhook/deleteWebhook) упал | неполная конфигурация для выбранного `Telegram__UpdateMode`, неверный токен или Bot API недоступен | релиз остановлен до verify, API не откатывался, `.release.current` не двигался; исправить env/сеть и повторить релиз; вручную — `bash deploy/telegram-webhook.sh register` / `check` (§4.8) |
| миграция упала | `run --rm migrate` вернул ненулевой код; API не трогали | схема в состоянии «часть применена»; чинить forward-fix (новая миграция) или restore из бэкапа (§7). Не редактировать применённую миграцию |
| backend `release.sh` → exit 75 | другой backend-релиз держит `flock` | подождать: следующий запуск после завершения; lock снимается сам |
| deploy не стартовал после зелёного CI | `deploy.yml` или `frontend-deploy.yml` нет в default branch, или CI-прогон был по PR | merge нужный workflow в main; PR-прогоны деплой не запускают, а ручной `frontend-deploy` дополнительно проверяет `run_id` |
| ssh: `Host key verification failed` | `VPS_KNOWN_HOSTS` устарел (переустановка/смена ключа хоста) | снять `ssh-keyscan` заново, сверить отпечаток, обновить секрет |
| verify (backend): «SPA checks skipped» | нет `/srv/barbersearch/web/index.html` | не ошибка для API-релиза: SPA выкатывается отдельно (`frontend-deploy`, §6a.10) или вручную по §5, шаг 7 |
| `frontend-ci` красный или не загрузил `frontend-dist` | `frontend-deploy` не запускается по `workflow_run`; ручной запуск упадёт на скачивании артефакта | починить `frontend-ci` (lint/тесты/сборка); после успеха deploy запустится сам. PR-прогон артефакт не загружает и не деплоится |
| `frontend-deploy`: артефакт не скачивается | выбранный `frontend-ci` старше 90 дней (retention `frontend-dist`) или артефакт отсутствует | взять более свежий успешный `frontend-ci` на main или перезапустить `frontend-ci` на main — новый прогон загрузит артефакт заново |
| frontend `release.sh`: verify упал | SPA отдаёт не тот `index.html` или ассеты не совпадают | если до попытки был живой релиз с другим sha, — автоматический возврат к нему, повторный verify, exit 1 (`.release.current` не двигается); на первом выкате откатываться некуда — смотреть `/srv/barbersearch/frontend/deploy.log`, затем выкатить известный релиз через `frontend-deploy` с `run_id` или ручной `rsync` (§6a.10) |
| frontend `release.sh` → exit 75 | другой SPA-релиз держит `flock` в `/srv/barbersearch/frontend/.deploy.lock` | подождать: следующий запуск после завершения; lock снимается сам |

Порядок разбора любого неудачного релиза: `deploy.log` нужного контура (backend —
`/opt/barbersearch/backend/deploy.log`, SPA — `/srv/barbersearch/frontend/deploy.log`;
workflow печатает хвост при `failure()`), `.release.current`/`.release.previous`,
`docker compose ps` (для API) и `curl` к живому сайту, затем §10 по симптому.

### 6a.10 Frontend: выкат SPA

SPA выкатывается отдельным pipeline: `frontend-ci` собирает, `frontend-deploy` публикует.
GHCR, миграции, бэкап и `.env.production` в нём не участвуют; Caddyfile и
`deploy/compose.prod.yml` не меняются — Caddy по-прежнему отдаёт `/srv/barbersearch/web` и
проксирует `/api`, `/health`, `/openapi`.

**Триггер и артефакт.** `frontend-ci` запускается на PR и на push в main, когда меняются
`frontend/**` или `.github/workflows/frontend-ci.yml` (а также по `workflow_dispatch`). После
`npm ci`, lint, тестов и сборки на main он загружает артефакт `frontend-dist` из `frontend/dist`
с retention 90 дней; PR-прогон артефакт не загружает. `frontend-deploy.yml` срабатывает по
`workflow_run` после `completed` `frontend-ci` на main (job выполняется только при
`conclusion == success`, `head_branch == main` и `event != pull_request`) или вручную через
`workflow_dispatch` с inputs `environment` (`production`|`staging`) и `run_id` (пусто —
последний успешный `frontend-ci` на main). Ручной запуск валидирует выбранный run: workflow —
`frontend-ci`, ветка — `main`, `conclusion == success`, событие — не `pull_request`.

**Что делает workflow.**

1. Разрешает run и коммит `sha`; checkout этого коммита — скрипты `frontend/deploy/` берутся
   из него.
2. Скачивает `frontend-dist` из запуска `frontend-ci` (артефакт, а не пересборка), проверяет
   наличие `index.html` и ссылок на `/assets/`.
3. Настраивает SSH так же, как `deploy.yml`, и создаёт
   `/srv/barbersearch/frontend/{deploy,incoming,releases}`.
4. Синхронизирует `frontend/deploy/` в `/srv/barbersearch/frontend/deploy/` (`rsync --delete`).
5. Пакует dist в `frontend-dist-<sha>.tgz`, считает `.sha256` и кладёт оба файла в `incoming/`.
6. Запускает `release.sh` с `RELEASE_SHA`, `ARCHIVE`, `ARCHIVE_SHA256_FILE`, `DOMAIN` и
   `KEEP_RELEASES=5`.

Workflow использует тот же Environment (`production`/`staging`) и те же `VPS_HOST`, `VPS_PORT`,
`VPS_USER`, `VPS_SSH_KEY`, `VPS_KNOWN_HOSTS` и `DOMAIN`; новых секретов нет. Permissions:
`contents: read`, `actions: read` (скачивание артефакта). Concurrency —
`frontend-deploy-<env>`, `cancel-in-progress: false`.

**Раскладка на VPS.**

```
/srv/barbersearch/frontend/        DEPLOY_ROOT, deploy:deploy, 755
  deploy/                          release.sh, verify.sh (rsync из workflow)
  incoming/                        архивы frontend-dist-<sha>.tgz и .sha256
  releases/<sha>/                  распакованный dist; текущий, предыдущий и до KEEP_RELEASES
  deploy.log                       лог release.sh (секретов не содержит)
  .deploy.lock                     flock; exit 75, если релиз уже идёт
  .release.current                 sha проверенного живого релиза
  .release.previous                sha релиза, жившего до последнего успешного выката
/srv/barbersearch/web/             живой корень SPA, который читает Caddy; файлы 644/755
```

Backend-корень `/opt/barbersearch/backend` SPA-релиз не использует.

**Публикация.** `release.sh`:

1. берёт `flock` на `/srv/barbersearch/frontend/.deploy.lock` (занят — exit 75);
2. проверяет `RELEASE_SHA` (40 hex), `DOMAIN`, `KEEP_RELEASES`, наличие архива и его sha256 по
   `ARCHIVE_SHA256_FILE`;
3. отклоняет архив с абсолютными путями или `..`, распаковывает во временный каталог, требует
   `index.html` в корне, выставляет каталогам 755 и файлам 644, переносит в `releases/<sha>`;
4. публикует в `/srv/barbersearch/web`: сначала `rsync -a --exclude='/index.html'` (без
   `--delete`), затем копирует `index.html` во временное имя в том же каталоге и заменяет его
   атомарным `mv` (rename);
5. проверяет результат `verify.sh`;
6. на успехе обновляет `.release.current` (и `.release.previous`, если живой релиз сменился),
   чистит живой корень и старые релизы, удаляет архив и `.sha256`; на ошибке `verify`
   возвращает релиз, живой до попытки, проверяет его снова и выходит с кодом 1, не меняя
   `.release.*`.

Почему не `rsync --delete` в живой корень: пока идёт выкат, уже открытые вкладки ещё запрашивают
ассеты старого `index.html`, а новый `index.html` не должен ссылаться на отсутствующие файлы.
`--delete` удалил бы старые ассеты до замены `index.html` или оставил новый `index.html` без
ассетов. Двухфазная публикация разделяет эти шаги: сначала копируются новые ассеты, затем
атомарно заменяется `index.html`; старые файлы не удаляются до успешной проверки.

**Проверка `verify.sh`.** Анонимные HTTPS-запросы без кредов и cookie:

- `/` → 200 `text/html`, тело байт-в-байт равно выпущенному `index.html` (sha256); запрос
  ретраится до 30 с (`VERIFY_RETRY_SECONDS`), чтобы медленный край успел обновиться;
- deep route `/some/deep/route` → 200 `text/html` и тот же `index.html` (history fallback);
- каждый `src`/`href` с абсолютным путём от корня (`/...`), указывающий на существующий файл
  релиза, → 200 и совпадающий sha256; ссылка на отсутствующий файл (путь в `/assets/` или
  с расширением) — ошибка (сломанная сборка), а ссылки на клиентские маршруты (файлов релиза
  нет) пропускаются. Ошибки накапливаются; код 0 — только если прошли все проверки.

**Состояние и retention.** `.release.current` — проверенный живой релиз, `.release.previous` —
релиз, живой до последнего успешного выката. На успехе из живого корня удаляются файлы, которых
нет в текущем и предыдущем релизах; `index.html` и `.well-known/` не трогаются. В `releases/`
остаются текущий, предыдущий и самые новые `KEEP_RELEASES` (workflow передаёт 5); текущий и
предыдущий не удаляются. Повторный выкат того же sha не перезаписывает `.release.previous`.
Архив и `.sha256` после успеха удаляются; при ошибке остаются для разбора.

**Первый автоматический выкат.** `.release.*` ещё нет. `release.sh` публикует релиз и проверяет
его, но при провале `verify.sh` откатываться не на что: `.release.previous` не записан, скрипт
сообщает об этом и выходит с кодом 1, оставляя неудачный релиз в живом корне. Существующее
содержимое `/srv/barbersearch/web` (например, от ручного `rsync`) успешный первый выкат
заменяет файлами нового релиза и сохраняет `.well-known/`.

**Ручной откат.** `DOMAIN=<host> bash /srv/barbersearch/frontend/deploy/release.sh --rollback`
(на VPS от `deploy`): берёт `.release.previous`, публикует его теми же двумя фазами, проверяет
через `verify.sh` и меняет `.release.current`/`.release.previous` местами. Архив и GitHub не
нужны, но HTTPS-проверка выполняется. Если `.release.previous` отсутствует (первый выкат) —
exit 1 с подсказкой; если проверка отката не прошла, скрипт возвращает текущий релиз, не меняя
state. Откат на произвольный старый успешный коммит — через `workflow_dispatch` с его `run_id`,
пока жив артефакт `frontend-dist` (90 дней).

**Что не меняется.** Caddyfile и compose не меняются: Caddy смотрит в тот же
`/srv/barbersearch/web`. Новых портов, сервисов, секретов и переменных окружения нет.
Backend-релиз и SPA-релиз независимы: у них разные concurrency-группы и разные корни
(`/opt/barbersearch/backend` и `/srv/barbersearch/frontend`); общие — Environment/секреты и
хост.

### 6a.11 Ограничения

- **Один VPS, без blue-green.** Откат — пересоздание API на прежнем теге; канареечного
  выката, второй среды и переключения трафика нет.
- **Короткий простой** на `up -d --no-deps api`: несколько секунд 502, пока Caddy не увидит
  новый контейнер. Для пользователя это refresh.
- **Миграции forward-only.** Автоматического отката схемы нет; ломающая миграция = restore
  из бэкапа (§6a.7, §7).
- **`verify.sh` — анонимные HTTP-проверки.** Логин, cookie и сценарии записи им не покрыты
  (они в `deploy/smoke.ps1` для dev/CI); после релиза полезно пройти §5, шаг 11 руками.
- **GHCR login ручной.** Истёкший PAT останавливает релизы до повторного `docker login`;
  workflow токен на VPS не передаёт — это осознанно.
- **Только `linux/amd64`, только main.** PR не собирает образы; multi-arch и релизных
  semver-тегов нет.
- **Staging-хоста нет** по умолчанию — проверка идёт на production после выката (§6a.8).
- **Frontend-релиз отдельный и с ограниченным откатом.** SPA выкатывается `frontend-deploy`
  (§6a.10), ручной `rsync` — только запасной путь (§5, шаг 7). Автоматически доступен лишь
  `.release.previous`; старый артефакт — пока жив `frontend-dist` (90 дней). OTel, Sentry и
  k8s — следующие срезы; наблюдаемость — `deploy.log`, `verify.sh`, логи API в S3 (§4.11)
  и `docker logs` для `db`/`caddy`.
- **Rate limiter в памяти** привязан к одному процессу — соответствует одному экземпляру
  API; при масштабировании потребуется общий store.
- **Секреты и `.env.production` вне pipeline**: workflow их не читает и не пишет; ротация —
  §8, хранение — §7.

---

## 7. Бэкапы и восстановление

Команды раздела приведены для ручного layout (`/opt/barbersearch/backend`). В CI/CD layout те
же compose и `.env.production` лежат в `/srv/barbersearch/deploy`, поэтому вместо
`cd /opt/barbersearch/backend` выполняется `cd /srv/barbersearch` — относительные пути
`deploy/...` не меняются. Путь к `deploy/` в `/etc/barbersearch/backup.env` должен указывать на
реальный каталог: `release.sh` (§6a.6) вызывает этот же `backup.sh`, а значения из
`backup.env` перекрывают автоопределение.

### Цели

| Параметр | Цель | Как достигается |
|---|---|---|
| RPO | 24 часа | ежедневный `pg_dump` в 02:17 UTC |
| RTO | около 1 часа | restore в новую базу + переключение; на 160 GB и дампе в единицы GB это реально |

Это **цели**, а не гарантии: RPO определяется расписанием cron, RTO — вашими руками и
скоростью S3. Бэкап, который никогда не восстанавливали, — гипотеза, поэтому раз в месяц
обязателен restore drill.

### Что бэкапится и что нет

Бэкапится только PostgreSQL: `deploy/backup.sh` делает `pg_dump -Fc` внутри контейнера
`barbersearch-db`, проверяет архив `pg_restore --list` и выгружает в S3 через `rclone`
(контейнер `rclone/rclone`).

Не бэкапится и требует отдельного хранения владельцем:

- **фото** — они в S3; их сохранность обеспечивает провайдер (включите versioning/жизненный
  цикл в бакете и не удаляйте ключи доступа, пока живы ссылки);
- **логи API** — они лежат в отдельном S3-бакете (§4.11) и в дамп БД не входят. Срок
  хранения задаёт lifecycle-правило бакета (пример — 30 дней), а не `backup.sh`;
  отдельный бэкап журнала не делается;
- **`deploy/.env.production`** — единственная копия секретов; храните её в менеджере
  секретов/офлайн-хранилище;
- **key ring Data Protection** (`/srv/barbersearch/data-protection`) — без него после
  переезда все сессии и antiforgery-токены недействительны; копируйте каталог вместе с
  `.pfx`, если он используется;
- **`caddy_data`** — потеря означает перевыпуск сертификатов (лимиты Let's Encrypt), не
  катастрофа, но неприятно.

### Установка

```bash
# свой layout: /opt/barbersearch/backend или /srv/barbersearch
DEPLOY_SRC=/srv/barbersearch/deploy
sudo install -m 0755 "$DEPLOY_SRC/backup.sh" /usr/local/bin/barbersearch-backup
sudo install -d -m 0755 /etc/barbersearch
sudo install -m 0600 /dev/null /etc/barbersearch/backup.env
```

`/etc/barbersearch/backup.env` (root:root, `0600`) — простые `KEY=value`:

```
BACKUP_REMOTE=s3:barbersearch-backups/postgres
RCLONE_CONFIG=/etc/rclone/rclone.conf
BACKUP_DIR=/srv/barbersearch/backups
COMPOSE_FILE=/srv/barbersearch/deploy/compose.prod.yml
ENV_FILE=/srv/barbersearch/deploy/.env.production
```

`COMPOSE_FILE` и `ENV_FILE` в примере заданы явно, но обязательны не всегда: установленный
скрипт ищет compose-файл сначала рядом с собой, затем в `/opt/barbersearch/backend/deploy`.
Если каталог репозитория другой (или бэкап-скрипт лежит вне `deploy/`), задайте оба пути —
иначе cron упадёт с `compose file not readable`.

Для ручного layout те же две строки указывают на `/opt/barbersearch/backend/deploy/...`.
Ошибка здесь ломает не только cron: `release.sh` вызывает этот же `backup.sh` и делает бэкап
**до** любого изменения стека, поэтому неверный `COMPOSE_FILE` остановит каждый релиз с
`compose file not readable`.

Каталог `/srv/barbersearch/backups` принадлежит `deploy` (§2.4): обязательный бэкап перед
релизом идёт от `deploy`, а не от root. Cron при этом может запускаться от root — тогда дампы
создаются root-owned, и прочитать их при restore можно только под `sudo` (дампы, созданные
релизом, принадлежат `deploy`). `chmod 600` на дампы ставит сам `backup.sh`.

Конфигурация rclone — `/etc/rclone/rclone.conf` (root, `0600`), remote `[s3]`:

```bash
sudo install -d -m 0700 /etc/rclone
```

```
[s3]
type = s3
provider = Other
access_key_id = <S3_ACCESS_KEY>
secret_access_key = <S3_SECRET_KEY>
endpoint = https://storage.yandexcloud.net
region = ru-central1
```

Создавайте файл редактором, а не командой с ключами в аргументах: аргументы остаются в
истории и в `ps`. Ключи можно те же, что у приложения, но лучше отдельные, с правом записи
только в бакет бэкапов. После создания:

```bash
sudo chmod 600 /etc/rclone/rclone.conf
sudo ls -l /etc/rclone/rclone.conf
```

Для чтения логов API в тот же файл добавляется отдельный remote `[s3logs]` с read-only
ключом оператора (§4.11); он не участвует в бэкапах и не заменяет remote `[s3]`.

Cron:

```bash
echo '17 2 * * * root /usr/local/bin/barbersearch-backup >> /var/log/barbersearch-backup.log 2>&1' \
  | sudo tee /etc/cron.d/barbersearch-backup
sudo chmod 644 /etc/cron.d/barbersearch-backup
```

### Расписание, retention, проверка

- запуск: ежедневно в **02:17 UTC** (TZ сервера — UTC, поэтому cron и метки дампов совпадают);
- локально: максимум 2 дня (`LOCAL_RETENTION_DAYS=2`) — только чтобы быстро восстановиться,
  не дожидаясь S3;
- в S3: 14 дней (`REMOTE_RETENTION_DAYS=14`), удаление по возрасту делает `rclone delete
  --min-age 14d`;
- блокировка: `.backup.lock` не даёт двум прогонам пересечься;
- ошибка на любом шаге (пустой дамп, нечитаемый архив, неудачная выгрузка, невидимый объект
  в S3) — ненулевой код возврата; секретов в логе нет, только имена файлов и размеры.

Ручной прогон и проверка:

```bash
sudo /usr/local/bin/barbersearch-backup; echo "exit=$?"
sudo tail -n 20 /var/log/barbersearch-backup.log
sudo ls -lh /srv/barbersearch/backups
```

Успешный прогон заканчивается строкой `backup: done: barbersearch-<UTC>.dump lives 2 day(s)
locally and 14 day(s) in s3:...`.

### Восстановление

Сценарий: дамп лежит в `/srv/barbersearch/backups` (или скачан из S3 тем же rclone-контейнером).
Восстанавливаем **в новую базу**, проверяем, только потом переключаем.

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DUMP=/srv/barbersearch/backups/barbersearch-20261205T021700Z.dump
ls -lh "$DUMP"
```

1. Новая база и restore:

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DUMP=/srv/barbersearch/backups/barbersearch-20261205T021700Z.dump
ls -lh "$DUMP"
$COMPOSE exec -T db createdb -U barbersearch barbersearch_restore
$COMPOSE exec -T db pg_restore -U barbersearch -d barbersearch_restore --no-owner --no-privileges < "$DUMP"
```

2. Проверки на восстановленной базе:

```bash
cd /opt/barbersearch/backend
$COMPOSE exec -T db psql -U barbersearch -d barbersearch_restore -c \
  "SELECT (SELECT count(*) FROM users) AS users, (SELECT count(*) FROM bookings) AS bookings, (SELECT count(*) FROM audit_log) AS audit_log;"
$COMPOSE exec -T db psql -U barbersearch -d barbersearch_restore -c \
  'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1;'
```

Числа сравните с production (`barbersearch`) на момент дампа: `users`/`bookings`/`audit_log`
не должны быть нулевыми или меньше ожидаемых. Последняя миграция совпадает с версией,
которая работала на момент бэкапа.

3. Переключение (это уже простой, а не drill):

```bash
cd /opt/barbersearch/backend
$COMPOSE stop api

$COMPOSE exec -T db psql -U barbersearch -d postgres -c \
  "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN ('barbersearch','barbersearch_restore') AND pid <> pg_backend_pid();"
$COMPOSE exec -T db psql -U barbersearch -d postgres -c \
  "ALTER DATABASE barbersearch RENAME TO barbersearch_old_20261205;"
$COMPOSE exec -T db psql -U barbersearch -d postgres -c \
  "ALTER DATABASE barbersearch_restore RENAME TO barbersearch;"

$COMPOSE up -d api
```

База `barbersearch` в connection string не меняется — переименование прозрачно для
приложения. Старую базу не удаляйте, пока не убедились, что всё работает: это единственная
копия данных на диске.

4. После переключения:

```bash
cd /opt/barbersearch/backend
$COMPOSE ps
curl -fsS "https://$DOMAIN/health/ready"; echo
curl -fsS "https://$DOMAIN/api/specializations" | head -c 200; echo
```

Плюс вход в SPA и один сценарий записи. Если база восстановлена на старую версию схемы —
выкатите соответствующий тег образа (§6a.7).

5. Уборка: `DROP DATABASE barbersearch_old_...` — только после успешной проверки и только
вручную.

### Drill раз в месяц

Обязательный минимум: раз в месяц (например, первое воскресенье) повторить шаги 1–2 на
свежем дампе, записать результат (дата, файл, числа строк) и удалить
`barbersearch_restore`. Переключение трафика при drill не выполняется. Если restore не
прошёл — бэкап считается отсутствующим, и это инцидент, а не «неудобство».

---

## 8. Ротация

Все четыре ротации идут через `deploy/.env.production` + пересоздание API. Помните:
`restart` не перечитывает `env_file`, нужен `up -d --force-recreate api`.

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"
```

### 8.1 JWT signing key (`Auth__SigningKey`)

Новый ключ подписывает, старые — только проверяют. Порядок:

```bash
cd /opt/barbersearch/backend
cp deploy/.env.production "deploy/.env.production.bak.$(date -u +%Y%m%dT%H%M%SZ)"
openssl rand -base64 48
```

1. впишите новый ключ в `Auth__SigningKey`;
2. добавьте старый ключ строкой `Auth__PreviousSigningKeys__0=<старый ключ>` (строка должна
   появиться ровно на время ротации);
3. пересоздайте API:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
# журнал API — в S3 (§4.11): api_logs 5m | tail -n 20
```

4. подождите не меньше `AccessTokenMinutes + ClockSkewSeconds` (15 мин + 30 с), чтобы все
   выданные до ротации access-токены истекли;
5. удалите строку `Auth__PreviousSigningKeys__0` **целиком** (не оставляйте пустой) и снова
   пересоздайте API.

Что происходит с сессиями: браузерные cookie защищены ключами Data Protection, а не signing
key, поэтому вход в браузере переживает ротацию. Bearer-токены старых выпусков перестают
проверяться сразу после удаления предыдущего ключа — именно поэтому шаг 4 обязателен, если
у вас есть мобильные клиенты.

Файл `deploy/.env.production.bak.*` — это копия всех секретов; удалите её после успешной
ротации, а не храните рядом с конфигом.

### 8.2 Пароль БД

`POSTGRES_PASSWORD` применяется только при initdb. После первого запуска контейнер его не
перечитывает, поэтому пароль меняется в самой базе:

```bash
cd /opt/barbersearch/backend
NEW_PASSWORD="$(openssl rand -hex 24)"
echo "$NEW_PASSWORD"
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 -U barbersearch -d postgres \
  -c "ALTER USER barbersearch WITH PASSWORD '$NEW_PASSWORD';"
```

Дальше, немедленно:

1. в `deploy/.env.production` замените `POSTGRES_PASSWORD` **и** `Password=` внутри
   `ConnectionStrings__Postgres` (значения должны совпадать);
2. `chmod 600 deploy/.env.production` (не менялся, но проверьте);
3. пересоздайте API:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
curl -fsS "https://$DOMAIN/health/ready"; echo
```

Старые соединения из пула живут до пересоздания контейнера, новые — уже с новым паролем.
Между `ALTER USER` и `--force-recreate` есть окно в секунды, когда новые подключения API
падают: делайте шаги подряд, не оставляя на «потом».

Бэкапам смена пароля не мешает: `backup.sh` читает только `POSTGRES_USER`/`POSTGRES_DB`,
а `pg_dump` ходит по локальному сокету внутри контейнера.

`POSTGRES_PASSWORD` в `.env.production` после этого — историческая запись для compose; она
не должна расходиться с реальным паролем, иначе следующее пересоздание `db` (а не `api`)
сломает API. `db` пересоздавать с новым `POSTGRES_PASSWORD` безопасно: initdb не
выполняется, пароль в базе остаётся тем, что задан `ALTER USER`.

### 8.3 Сертификат Data Protection

Сертификат шифрует ключи key ring на диске. Приложение подключает его через
`ProtectKeysWithCertificate`; `UnprotectKeysWithAnyCertificate` не настроен, поэтому
дешифровать ключи умеет **только текущий** сертификат.

Следствие, которое надо принять заранее: ключи в каталоге **не перешифровываются**. Они
остаются зашифрованными старым сертификатом, и новый `.pfx` их не откроет — приложение
прочитает только те ключи, которые сможет расшифровать, и сгенерирует новые. Практически:

- cookie сессии (тикет cookie-аутентификации) и antiforgery-токены, выпущенные до замены,
  перестают проверяться;
- SPA с живым refresh-cookie (`__Host-barbersearch-refresh`) молча получит новую сессию
  через `POST /api/auth/refresh`: refresh-cookie хранит непрозрачный токен из БД и от Data
  Protection не зависит;
- у кого refresh-cookie нет или он истёк (до 14 дней), тот входит заново.

Иными словами, сессия переживает замену только если key ring и его шифратор читаемы, то есть
если сертификат не менялся. Поэтому старый `.pfx` **не удаляйте**, пока в каталоге остаются
ключи, им зашифрованные; удаление старых `key-*.xml` — ручная операция, и делать её можно
только после того, как все пользователи перезашли. Оба сертификата храните в
офлайн-хранилище, а саму замену проводите в окно низкого трафика.

Подготовка нового сертификата (на любой машине с openssl):

```bash
openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
  -keyout dp-key.pem -out dp-cert.pem -subj '/CN=barbersearch-data-protection'
openssl pkcs12 -export -out data-protection.pfx -inkey dp-key.pem -in dp-cert.pem
```

Установка:

```bash
sudo install -o root -g root -m 0644 data-protection.pfx /srv/barbersearch/secrets/data-protection.pfx
```

Режим `0644` обязателен: файл читает API от UID 1654, каталог смонтирован read-only.

В `.env.production`:

```
DataProtection__CertificatePath=/run/secrets/data-protection.pfx
DataProtection__CertificatePassword=<пароль pfx>
```

Затем:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
curl -fsS "https://$DOMAIN/health/ready"; echo
```

Правила:

- **старый сертификат не удаляйте**, пока в key ring есть ключи, им зашифрованные: без него
  они нечитаемы. Держите старый `.pfx` в офлайн-хранилище до тех пор, пока не удалите
  старые ключи из каталога (это делается вручную и только после того, как все пользователи
  перезашли);
- замена сертификата — плановая операция в окно низкого трафика, а не «между делом»;
- каталог key ring в бэкап БД не входит: копию `/srv/barbersearch/data-protection` и оба
  `.pfx` (старый и новый) храните отдельно (§7);
- сессии выживают только если key ring и его шифратор читаемы. Ошибка `The key {...} was not
  found in the key ring` или сообщения о невозможности расшифровать ключ в журнале — признак
  того, что сертификат не тот.

### 8.4 Ключи S3 (фото и логи)

1. создайте новую пару ключей у провайдера с теми же правами на бакет;
2. впишите её в `Storage__S3__AccessKey` / `Storage__S3__SecretKey`;
3. пересоздайте API:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
```

4. проверьте загрузку и отдачу фото (§5, шаг 11);
5. только после этого отзовите старый ключ у провайдера.

`Storage__S3__EnsureBucket=false` означает, что API не пытается создать бакет: права новому
ключу нужны на существующий бакет, иначе старт упадёт на проверке
(`... the configured bucket does not exist`).

Ключи журнала (`Logging__S3__AccessKey` / `Logging__S3__SecretKey`) — отдельная пара с правом
`PutObject` на лог-бакет; ротируется так же и независимо от ключей фото: новая пара → `up -d
--force-recreate api` → убедиться, что новые объекты появились в лог-бакете (§4.11) → отозвать
старую пару. Read-only ключ оператора для `rclone` (`[s3logs]`) ротируйте отдельно: его смена
не требует перезапуска API.

---

## 9. Мониторинг и алерты

Полноценного мониторинга в этом контуре нет: OpenTelemetry не подключён, метрик и трейсов
приложение не отдаёт. Всё, что ниже, — либо внешняя проверка, либо журнал API в S3 (§4.11),
`docker logs` (для `db`/`caddy`) и SQL. Это ограничение, а не «временная настройка» (§11).

Релизы сюда не относятся: образы, подтверждение выката и вход в GHCR — §6a. Если `release.sh`
в подсказке про `401` ссылается на `DEPLOY.md §9`, имеется в виду именно вход в GHCR (§6a.4).

### Что проверять

| Сигнал | Откуда | Реакция |
|---|---|---|
| доступность | внешний uptime-checker на `https://<домен>/health/ready` | 503 → §10 «БД недоступна» |
| процесс жив | тот же checker на `/health/live` | down → §10 «502/504» |
| 5xx | журнал API в S3 (`api_logs`), строки `StatusCode` 5xx | рост → §10 |
| p95 | журнал API в S3 (поле `Elapsed`) или access-логи Caddy | рост без 5xx → медленная БД или внешний сервис |
| 429 | журнал API в S3 (`api_logs`) | всплеск → либо атака, либо клиент долбит; лимиты в памяти, edge-лимитов нет |
| диск | `df -h`, `docker system df` | > 80% → §10 «диск заполнен» |
| сертификат | `openssl s_client` / журнал Caddy | истекает → Caddy обновит сам, проверить за 14 дней |
| бэкап | `/var/log/barbersearch-backup.log` | нет `done:` за сутки → инцидент |
| outbox | SQL по `email_outbox` | `oldest_waiting` растёт → SMTP |
| push | SQL по `push_notifications` | `pending` растёт → FCM |
| напоминания | строка `Reminder tick finished` в `api_logs` | нет строк > 5 мин → воркер встал |

### Health

`/health/live` отвечает 200, пока жив процесс; `/health/ready` — 200 только при доступной
базе и 503 иначе. Внешний checker должен смотреть на **ready**: смысл проверки в том, что
сайт не может работать без БД. Интервал — 1 минута, два подряд неуспеха — алерт.

### Логи API из S3

`docker logs barbersearch-api` и `$COMPOSE logs api` больше не работают: у `api` driver
`none`, журнал пишет сам Serilog в S3 (§4.11). Функция `api_logs`, определённая в §4.11,
отдаёт NDJSON за указанный интервал (в новом shell её нужно определить заново):

```bash
api_logs 15m | tail -n 50
```

`docker logs` по-прежнему работает для `barbersearch-caddy` и `barbersearch-db`.

### 5xx и p95 без OTel

```bash
cd /opt/barbersearch/backend
# число ответов 5xx за час (StatusCode — свойство журнала запросов)
api_logs 1h | grep -c '"StatusCode":5'
# последние такие строки — с путями и кодами
api_logs 1h | grep '"StatusCode":5' | tail -n 20
```

В NDJSON событие журнала запроса хранит в `@mt` шаблон
`HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms`; отрендеренного
сообщения `@m` в `CompactJsonFormatter` нет, а метод, путь, статус и длительность лежат в
свойствах `RequestMethod`, `RequestPath`, `StatusCode` и `Elapsed`. Грубая оценка p95 по
журналу за последний час:

```bash
api_logs 1h | grep -o '"Elapsed":[0-9.]*' | cut -d: -f2 \
  | sort -n | awk '{a[NR]=$1} END {if (NR) print "p95 =", a[int(NR*0.95)], "ms of", NR, "requests"}'
```

Формат журнала — часть диагностики, а не контракт: при смене форматера Serilog или имён
свойств парсер сломается. Access-логи Caddy (`docker logs barbersearch-caddy`, JSON с
`"logger":"http.log.access"`) дают то же поле `duration`, но включают и статику.

Ориентиры для алертов: любой устойчивый 5xx — уже повод смотреть; p95 выше 500 мс на
публичном чтении — деградация (таймаут запроса в приложении — 30 с, Caddy ждёт 35 с, так
что «медленно» у клиента выглядит как 502/504, а не как медленный ответ). Порог 429 —
всплеск выше обычного фона; сами лимиты описаны в §1.

Быстрая проверка, кто тормозит (в БД включён `log_min_duration_statement = 500ms`):

```bash
docker logs --since 30m barbersearch-db 2>&1 | grep 'duration:' | tail -n 20
```

### Диск

```bash
df -h / /var/lib/docker
docker system df
docker images --format '{{.Repository}}:{{.Tag}} {{.Size}}' | head -n 20
```

Ротация журналов `db`/`caddy` уже ограничена (`50m × 5`); у `api` локального журнала нет —
он в S3 (§4.11). Растёт обычно `pgdata`/WAL и старые образы; чистка — в §10.

### Сертификат

```bash
DOMAIN="$(grep -E '^DOMAIN=' /opt/barbersearch/backend/deploy/.env.production | cut -d= -f2-)"
openssl s_client -connect "$DOMAIN:443" -servername "$DOMAIN" </dev/null 2>/dev/null \
  | openssl x509 -noout -enddate
docker logs --since 24h barbersearch-caddy 2>&1 | grep -iE 'certificate obtained|renew' | tail -n 5
```

Caddy обновляет сертификат автоматически примерно за 30 дней до истечения; отдельного cron
для этого не нужно. Если срок меньше 14 дней — смотрите журнал Caddy: вероятно, кончились
лимиты Let's Encrypt или сломался DNS.

### Бэкап

```bash
sudo tail -n 50 /var/log/barbersearch-backup.log | grep 'backup: done:'
sudo ls -lh /srv/barbersearch/backups | tail -n 5
```

Строка `done:` содержит UTC-метку. Алерт простой: если последняя `done:` старше 26 часов —
бэкап не прошёл. Дополнительно раз в неделю проверяйте, что объект виден в S3:

```bash
docker run --rm -v /etc/rclone/rclone.conf:/config/rclone.conf:ro \
  -e RCLONE_CONFIG=/config/rclone.conf rclone/rclone:1.71.2 \
  lsl s3:barbersearch-backups/postgres | tail -n 5
```

### Outbox писем

Схема — `email_outbox` (`sent_at`, `failed_at`, `attempts`, `next_attempt_at`, `last_error`,
`created_at`). Письмо считается ожидающим, пока `sent_at IS NULL AND failed_at IS NULL`.

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -U barbersearch -d barbersearch -c \
"SELECT
   count(*) FILTER (WHERE sent_at IS NULL AND failed_at IS NULL) AS waiting,
   count(*) FILTER (WHERE sent_at IS NULL AND failed_at IS NULL AND next_attempt_at <= now()) AS due_now,
   count(*) FILTER (WHERE failed_at IS NOT NULL) AS failed,
   min(next_attempt_at) FILTER (WHERE sent_at IS NULL AND failed_at IS NULL) AS next_attempt
 FROM email_outbox;"
```

Возраст самой старой ожидающей строки:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -U barbersearch -d barbersearch -c \
"SELECT now() - min(created_at) AS oldest_waiting FROM email_outbox WHERE sent_at IS NULL AND failed_at IS NULL;"
```

Порог: `oldest_waiting` больше 30 минут при работающем SMTP — ненормально. Обработанные
строки живут 7 дней (`EmailOutbox__RetentionDays`) и удаляются уборкой, поэтому `failed`
показывает только свежие отказы. `last_error` — код транспорта, не текст исключения.

### Push

Схема — `push_notifications` (`delivery`: 0 = Pending, 1 = Sent, 2 = Skipped, 3 = Failed;
`delivery_attempts`, `next_attempt_at`, `created_at`).

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -U barbersearch -d barbersearch -c \
"SELECT
   count(*) FILTER (WHERE delivery = 0) AS pending,
   count(*) FILTER (WHERE delivery = 0 AND delivery_attempts >= 5) AS exhausted_but_pending,
   count(*) FILTER (WHERE delivery = 3) AS failed,
   max(now() - created_at) FILTER (WHERE delivery = 0) AS oldest_pending
 FROM push_notifications;"
```

Порог: `pending` не должен расти сутками; `oldest_pending` больше часа при `Push__Enabled=true`
означает, что воркер не доставляет (нет устройств — это `Skipped`, а не `pending`).
`exhausted_but_pending > 0` — строки с исчерпанным бюджетом попыток, которые никто не
пометил терминально: смотрите `last_error` и журнал воркера. Уборка удаляет строки старше
`Push__RetentionDays` (30 дней).

### Напоминания и Telegram-инбокс барбера

Отдельной таблицы напоминаний нет: воркер создаёт строки в `push_notifications` (клиенту) и
в `barber_notifications` (барберу, доставка в Telegram-инбокс).

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -U barbersearch -d barbersearch -c \
"SELECT count(*) FILTER (WHERE delivery = 0) AS pending,
        count(*) FILTER (WHERE delivery = 3) AS failed
   FROM barber_notifications;"
```

Воркеры пишут по строке на тик (у напоминаний — раз в минуту):

```bash
api_logs 15m | grep -c 'Reminder tick finished'
api_logs 15m | grep -E 'Reminder tick finished|Push tick finished|Email outbox tick finished' | tail -n 5
```

Если за 15 минут нет ни одной строки `Reminder tick finished` при `Reminders__Enabled=true` —
воркер не тикает (смотрите журнал на исключения). `Push__Enabled=false` означает, что строк
`Push tick finished` не будет вовсе: выключенный воркер только ждёт тики.

### Что ещё стоит увидеть глазами

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
docker stats --no-stream
```

`docker stats` покажет, не упёрся ли API в `mem_limit` 2 GB, а база — в 3.5 GB.

---

## 10. Инциденты

Общий первый шаг для любого инцидента:

```bash
cd /opt/barbersearch/backend
COMPOSE='docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production'
DOMAIN="$(grep -E '^DOMAIN=' deploy/.env.production | cut -d= -f2-)"
$COMPOSE ps
curl -sS -o /dev/null -w 'live=%{http_code}\n' "https://$DOMAIN/health/live"
curl -sS -o /dev/null -w 'ready=%{http_code}\n' "https://$DOMAIN/health/ready"
```

Дальше — по симптомам. Сбои самого выката (упавший `images`, GHCR `401`, провал `verify`,
упавшая миграция, занятый `flock`) разобраны в §6a.9; здесь — состояние стека после них.

Журнал API в примерах ниже берётся из S3: `api_logs` — helper из §4.11 (в новом shell
определите его заново). `docker logs` в командах ниже относится к `db`/`caddy`, не к `api`.

### БД недоступна (readiness 503)

Симптом: `/health/ready` отдаёт 503, `/health/live` — 200; API отвечает 5xx на всё, что
ходит в базу; в журнале API — ошибки подключения Npgsql.

```bash
cd /opt/barbersearch/backend
$COMPOSE ps
$COMPOSE logs --since 15m db | tail -n 100
$COMPOSE exec -T db pg_isready -U barbersearch -d barbersearch
api_logs 15m | grep -iE 'npgsql|postgres|connection' | tail -n 30
df -h /
```

Решения по признакам:

- контейнер `db` не запущен (`Exited`) → `$COMPOSE up -d db`, затем проверьте журнал;
- контейнер в restart loop → почти всегда конфигурация: сломанный
  [deploy/postgresql.conf](deploy/postgresql.conf), недоступная библиотека
  `pg_stat_statements`. В журнале будет `FATAL`/`could not access file`. Верните предыдущую
  версию файла или закомментируйте строку и поднимите снова;
- `pg_isready` отвечает, но API не подключается → пароль/хост в `ConnectionStrings__Postgres`
  (см. §4.3), либо исчерпан `max_connections` (100 при пуле 50 и ночном `pg_dump`: запас
  небольшой, но аварийный `psql`-шторм его съедает);
- диск заполнен → раздел «Диск заполнен» ниже;
- база повреждена и не стартует → restore из бэкапа в новую базу (§7), не «почините pgdata
  на месте».

Замороженные сессии и блокировки:

```bash
cd /opt/barbersearch/backend
$COMPOSE exec -T db psql -U barbersearch -d barbersearch -c \
"SELECT pid, now()-query_start AS age, state, wait_event_type, wait_event, left(query,100) AS query
   FROM pg_stat_activity WHERE datname='barbersearch' ORDER BY age DESC LIMIT 15;"
$COMPOSE exec -T db psql -U barbersearch -d barbersearch -c \
"SELECT pid, pg_blocking_pids(pid) AS blockers, left(query,100) AS query
   FROM pg_stat_activity WHERE datname='barbersearch' AND wait_event_type='Lock';"
```

Долгая транзакция, держащая блокировку, — кандидат на `pg_terminate_backend(pid)`; сначала
поймите, чья она (миграция? ручной `psql`?).

Эскалация: если база не поднимается за 30 минут — restore в новую базу (§7) и выкат
подходящего тега образа.

### 502/504 от Caddy

502 — Caddy не смог подключиться к `api:8080` (dial timeout 5 с): контейнер не работает или
в crash loop. 504 — Caddy не дождался ответа за `response_header_timeout 35s`, то есть
приложение думает дольше 35 с (его собственный таймаут — 30 с, значит, запрос «залип» до
таймаута или в пуле).

```bash
cd /opt/barbersearch/backend
$COMPOSE ps api
docker inspect -f 'status={{.State.Status}} exit={{.State.ExitCode}} restarts={{.RestartCount}}' barbersearch-api
# журнал API — в S3 (§4.11); если падение было до сброса батча, смотрите foreground-запуск
api_logs 30m | tail -n 200
docker logs --since 15m barbersearch-caddy 2>&1 | grep -E 'dial|timeout|error' | tail -n 20
```

Решения:

- `exit=1` и в журнале сообщение валидации (`AllowedHosts`, `Auth:SigningKey`,
  `DataProtection:KeysPath`, `Storage:Provider=S3 ...`) — исправьте `.env.production` или
  каталог и пересоздайте API;
- `exit=137`/`143` — процесс убит (OOM или штатная остановка); проверьте
  `docker inspect -f '{{.State.OOMKilled}}' barbersearch-api` и `docker stats`;
- контейнер жив, но 502 — проверьте, что он слушает 8080:
  `docker run --rm --network barbersearch-prod curlimages/curl -fsS http://api:8080/health/live`;
- 504 — смотрите медленные запросы в БД (`docker logs barbersearch-db | grep duration:`) и
  внешние вызовы (SMTP 5 с, S3, FCM). Один залипший запрос не требует рестарта; серия —
  требует разбора причины, а не перезапуска «на всякий случай».

Для интерактивной отладки можно поднять второй экземпляр на loopback (§1), но помните: это
второй процесс с теми же воркерами (outbox/push защищены блокировками в БД, дублей не
будет, но лишняя нагрузка на базу). После отладки контейнер удаляется сам (`--rm`).

### Диск заполнен

```bash
df -h /
docker system df
docker system df -v | head -n 30
sudo du -sh /var/lib/docker/volumes/* 2>/dev/null | sort -h | tail
```

Что делать по порядку:

1. старые образы: `docker image prune` (без `-a`, чтобы не потерять тег для отката!);
2. строительный кэш: `docker builder prune`;
3. журналы `db`/`caddy`/`migrate`: они уже ограничены 250 MB на контейнер; если места нет
   совсем — `sudo truncate -s 0 $(docker inspect --format='{{.LogPath}}' barbersearch-db)`
   (у `api` локального журнала нет — `LogPath` пуст, журнал в S3, §4.11);
4. `pg_wal`: `$COMPOSE exec -T db sh -c 'du -sh "$PGDATA/pg_wal"'`. Ориентир —
   `max_wal_size = 4GB`; кратковременно WAL может его превышать, но устойчивый рост означает
   долгую транзакцию, мешающую checkpoint'у, или сбой архивации (архивации здесь нет).
   **Никогда не удаляйте файлы из `pg_wal` руками** — это потеря базы. Найдите долгую
   транзакцию (SQL выше) и завершите её;
5. после освобождения места проверьте `$COMPOSE ps` и readiness: PostgreSQL мог перейти в
   read-only (`PANIC: could not write to file`), тогда нужен рестарт `db`.

Профилактика: фото, бэкапы и логи API не на диске VPS (S3), json-логи `db`/`caddy`
ротируются, образы — по тегам, а не «все версии за год».

### S3 недоступен

Симптомы:

- загрузка/удаление фото отвечает 5xx (в журнале API — ошибка объектного хранилища),
  остальной API работает;
- API **не стартует** после рестарта: на старте выполняется проверка бакета, и недоступный
  S3 = падение с сообщением
  `Storage:Provider=S3 is selected, but the object storage is unavailable...`;
- если бакет удалён, сообщение другое: `... the configured bucket does not exist`;
- журнал API может не пополняться: батчи в лог-бакет ретраятся с backoff и после
  `Logging__S3__MaxAttempts` отбрасываются, поэтому во время недоступности S3 часть
  журнала теряется (локальной копии нет).

```bash
cd /opt/barbersearch/backend
api_logs 30m | grep -iE 's3|storage|bucket' | tail -n 30
docker run --rm -v /etc/rclone/rclone.conf:/config/rclone.conf:ro \
  -e RCLONE_CONFIG=/config/rclone.conf rclone/rclone:1.71.2 \
  lsd s3: | head -n 10
```

Решения:

- провайдер недоступен → ждите; API продолжит работать, если уже запущен, но **не**
  перезапускайте его до восстановления S3, иначе получите restart loop;
- ключи отозваны/истекли → новая пара ключей, §8.4;
- бакет удалён по ошибке → восстановите его у провайдера (versioning спасает объекты;
  без него фото потеряны), затем перезапустите API;
- ошибки только на части запросов — проверьте регион и `ForcePathStyle` (§4.7).

Если лог-бакет отдельный, проверьте его доступность списком, как в §4.11 (remote `s3logs` с
ключом оператора). Недоступность лог-бакета не ломает загрузку фото, но журнал API в это
время не пополняется; после восстановления S3 новые батчи пойдут снова.

### Почта не уходит

Симптомы: регистрация и вход работают, но подтверждение email и сброс пароля отвечают 409
(`auth.emailVerification.unavailable`, `auth.passwordReset.unavailable`); письма не приходят;
в `email_outbox` копятся строки, в `last_error` — коды вида
`auth.emailVerification.sendFailed`.

```bash
cd /opt/barbersearch/backend
# 409 — это Email не сконфигурирован; 204 — письмо поставлено в очередь
curl -sS -o /dev/null -w '%{http_code}\n' -X POST "https://$DOMAIN/api/auth/password-reset" \
  -H 'Content-Type: application/json' -d '{"email":"test@barbersearch.example"}'

$COMPOSE exec -T db psql -U barbersearch -d barbersearch -c \
"SELECT attempts, last_error, next_attempt_at, created_at
   FROM email_outbox WHERE sent_at IS NULL ORDER BY created_at DESC LIMIT 10;"
api_logs 30m | grep -iE 'outbox|smtp|mail' | tail -n 30
```

Диагностика:

- 409 на запрос — секция `Email` не сконфигурирована (`Email__Enabled`, `Host`,
  `FromAddress`); проверьте `.env.production` и пересоздайте API;
- строки с `attempts > 0` и `last_error` — SMTP не принимает: неверные логин/пароль,
  закрытый 587, блокировка провайдером исходящих, требование 465 (не поддерживается, §4.6);
- `last_error` — код, не текст исключения; текст смотрите в журнале API (там тоже нет
  адреса получателя и тела письма — это осознанно);
- после `MaxAttempts` (5) строка получает `failed_at` и больше не отправляется: письмо
  нужно запросить заново после починки SMTP.

Эскалация: если провайдер блокирует исходящие — заявка в поддержку провайдера; смена
провайдера — только через STARTTLS/587.

### Контейнер в crash-loop

Симптом: `restart: unless-stopped` перезапускает контейнер, `docker compose ps` показывает
`Restarting`, сайт отвечает 502.

```bash
cd /opt/barbersearch/backend
$COMPOSE ps
docker inspect -f 'status={{.State.Status}} exit={{.State.ExitCode}} restarts={{.RestartCount}} oom={{.State.OOMKilled}}' barbersearch-api
# журнал API — в S3 (§4.11); ошибки валидации на старте могут не успеть в батч:
api_logs 15m | tail -n 100
# консольный вывод (включая ошибки до сброса батча): foreground-запуск, Ctrl+C для выхода
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production \
  run --rm --no-deps api
```

Приложение валидирует конфигурацию на старте и падает **до** открытия порта, поэтому текст
исключения почти всегда называет виновника. Ошибки проверки самой секции `Logging:S3`
(включая `Enabled=false` в Production, отсутствующие ключи, неверный URL или диапазон)
возникают до создания S3-sink и видны **только** в консоли foreground-запуска — в S3 их нет.
Остальные ошибки старта пишутся уже через bootstrap-логгер с S3-sink и сбрасываются в S3 при
выходе (не дольше `ShutdownFlushTimeoutSeconds`); если S3 в этот момент недоступен, их тоже
не будет — поэтому при пустом выводе `api_logs` используйте foreground-запуск выше. Типичные
сообщения:

| Сообщение (фрагмент) | Что чинить |
|---|---|
| `Auth:SigningKey is not configured` / `must be at least 32 characters long` | `Auth__SigningKey` |
| `App:PinPepper is required and must be at least 32 characters long` | `App__PinPepper` (значение в сообщение не печатается) |
| `Auth:PreviousSigningKeys contains an empty key` | удалить пустую строку `Auth__PreviousSigningKeys__0` |
| `AllowedHosts is not configured for Production` / `AllowedHosts='*' is not allowed` | `AllowedHosts` = `DOMAIN` |
| `DataProtection:KeysPath ... is not writable` | владелец/права `/srv/barbersearch/data-protection` (1654:1654, 700) |
| `ConnectionStrings:Postgres` / connection string | `ConnectionStrings__Postgres` |
| `ForwardedHeaders is enabled, but no trusted proxy is configured` | не удаляйте `KnownNetworks` из compose |
| `Storage:Provider=S3 requires ...` | блок `Storage__S3__*` |
| `... the object storage is unavailable` / `bucket does not exist` | S3, §10 |
| `Logging:S3 ...` / `Logging__S3__Enabled` | блок `Logging__S3__*` (§4.10–4.11); в Production `Enabled=false` недопустим |
| `must be an integer between ...` | числовой диапазон (§4.10) |

После исправления:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
# журнал API — в S3 (§4.11); при ошибке старта — foreground-запуск выше
api_logs 5m | tail -n 50
curl -fsS "https://$DOMAIN/health/ready"; echo
```

Если контейнер падает **после** успешного старта (в foreground-выводе или журнале S3 видно
`Now listening on: http://[::]:8080`), причина другая: OOM (`oom=true` → смотреть `docker
stats`, снизить нагрузку/поднять `mem_limit`), паника в воркере или отзыв прав на
смонтированный каталог.

---

## 11. Ограничения текущего этапа

Ниже — честный список того, чего в контуре нет. Каждый пункт — отдельный срез, а не
«забыли настроить».

1. **Один экземпляр API.** Нет горизонтального масштабирования и нет failover: падение
   контейнера — недоступность до перезапуска (`restart: unless-stopped` обычно справляется
   за секунды, но при crash-loop сайт лежит).
2. **Состояние в памяти.** Лимиты запросов, идемпотентность и часть кэшей живут в процессе.
   При нескольких экземплярах они перестанут быть общими; сейчас это корректно только
   потому, что API один. Счётчики лимитов обнуляются при рестарте.
3. **Нет edge rate limiting.** Caddy не ограничивает ни частоту, ни размер тела сверх
   `max_size 8MB`; всё держится на лимитах приложения. L7-DDoS и «умный» бот-трафик этим не
   отбиваются.
4. **`audit_log` без ретенции и партиционирования.** Таблица растёт монотонно; чистка и
   архивирование — отдельная задача. Пока объём небольшой, читается по индексам, но
   «удалить старьё по расписанию» не настроено.
5. **OpenTelemetry не подключён.** Нет трейсов, метрик, p95 по срезам и алертов по
   задержкам; мониторинг — внешняя проверка health, журнал API в S3, `docker logs` для
   `db`/`caddy` и SQL (§9). Пороги в §9 — отправная точка, а не настроенный алертинг.
6. **CI/CD покрывает не всё.** Pipeline (§6a) собирает и публикует образы `api` и
   `migrations`, накатывает миграции и выкатывает API после подтверждения; SPA собирает
   `frontend-ci` и выкатывает `frontend-deploy` (§6a.10). Вне pipeline остаются `db`, Caddy,
   расписание бэкапов, секреты, bootstrap сервера, администратор и справочники. Миграции
   forward-only и автоматически не откатываются; blue-green и канареечного выката нет —
   короткий простой на пересоздании API остаётся; SPA-откат ограничен `.release.previous` или
   повторным выкатом артефакта `frontend-dist` (90 дней); staging-хоста по умолчанию нет,
   поэтому проверка идёт на production после выката.
7. **SMTP только STARTTLS.** Порт 465 (implicit TLS) не поддерживается `System.Net.Mail`;
   провайдер, требующий 465, потребует MailKit — отдельный срез. Без настроенной почты
   подтверждение email и сброс пароля отвечают 409.
8. **Нет провижининга S3-бакета в коде.** Бакет создаётся владельцем один раз вручную;
   `EnsureBucket=false` в production. Нет и управления жизненным циклом объектов (versioning,
   TTL) — это на стороне провайдера. То же для лог-бакета: отдельный бакет и lifecycle-правило
   (пример — 30 дней) настраиваются владельцем вне приложения (§4.11).
9. **Нет эндпоинта создания администратора.** Первый админ — ручной SQL-bootstrap
   ([deploy/bootstrap-admin.sql](deploy/bootstrap-admin.sql)) после обычной регистрации.
   Это осознанный шаг: «сделай меня админом» из интернета невозможно.
10. **Нет скрипта первичных данных.** Специализации, услуги, города, салоны и прайсы
    создаются через админский UI/API после bootstrap. Без них витрина пустая — это шаг
    выката, а не автоматика.
11. **Секреты и Data Protection не в бэкапе БД.** `.env.production`, key ring и `.pfx`
    хранятся отдельно; их потеря — это не «восстановим из дампа», а перевыпуск ключей и
    сброс всех сессий.
12. **`POSTGRES_USER` — суперпользователь кластера.** Официальный образ создаёт его таким
    при initdb; отдельная least-privilege роль для приложения — отдельный срез. Пока API и
    бэкап ходят одной ролью, компрометация API означает полный доступ к базе.
13. **Журнал API в S3 — best-effort.** Батчи буферизуются в памяти; при недоступности S3,
    переполнении очереди или исчерпании попыток часть строк теряется, локальной копии нет.
    «Exactly once» доставки журнала нет; для аудита бизнес-событий есть `audit_log` (§15.8
    AGENT.md), а не журнал.

---

## Соответствие ссылкам из AGENT.md

`AGENT.md` писался до этого документа и ссылается на старую нумерацию разделов. Таблица
переводит эти ссылки в актуальные разделы.

| Ссылка в AGENT.md | Тема | Где в этом документе |
|---|---|---|
| `DEPLOY.md` §2 (Data Protection) | key ring на постоянном каталоге, права 1654:1654/700, fail-fast на недоступном пути | §2.4 (каталоги), §4.5 (переменные), §10 (crash-loop) |
| `DEPLOY.md` §3 (прокси и forwarded headers) | доверие только сети `172.28.0.0/16`, сохранение исходного `Host`, лимиты по реальному IP | §1 (сеть и топология), §4.2–4.4 (переменные, `AllowedHosts`), §9 (429 и p95) |
| `DEPLOY.md` §4 (CORS) | same-origin по умолчанию, cross-origin как необязательный вариант | §4.4 (CORS и cookie), §3 (TLS и один origin) |
| `DEPLOY.md` §6 (ротация) | `PreviousSigningKeys`, окно ожидания, удаление старого ключа | §8.1 (JWT), §8.2–8.4 (БД, сертификат, S3) |
| `DEPLOY.md` §9 (образ) | контекст сборки `backend/`, UID 1654, переменные окружения образа | §5 (шаг 4), §6 (обновление и откат), §6a.3–6a.5 (образы из GHCR, login, первый выкат) |
