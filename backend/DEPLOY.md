# DEPLOY.md — выкат BarberSearch на один VPS

Этот документ — эксплуатационный runbook: как поднять production на чистом VPS, как его
обновлять, бэкапить, ротировать секреты и что делать, когда что-то сломалось. Он написан
под **один** сервер: один экземпляр API, одна база, Caddy как единственная точка входа.
Горизонтального масштабирования, оркестратора и CI/CD здесь нет — это отдельные срезы
(§11).

Документ описывает только backend-контур. Код приложения он не меняет: всё, что нужно
приложению, приходит переменными окружения, а всё, что нужно серверу, — файлами из
`deploy/`.

Артефакты, на которые опирается runbook:

| Файл | Роль |
|---|---|
| [deploy/compose.prod.yml](deploy/compose.prod.yml) | production compose: `api`, `db`, `caddy` |
| [deploy/.env.production.example](deploy/.env.production.example) | шаблон всех переменных; копируется в `deploy/.env.production` |
| [deploy/Caddyfile](deploy/Caddyfile) | TLS, SPA, reverse proxy, security-заголовки |
| [deploy/postgresql.conf](deploy/postgresql.conf) | тюнинг PostgreSQL 18 под 8 GB |
| [deploy/backup.sh](deploy/backup.sh) | ежедневный дамп в S3 |
| [deploy/bootstrap-admin.sql](deploy/bootstrap-admin.sql) | повышение первого пользователя до администратора |
| [deploy/smoke.ps1](deploy/smoke.ps1) | 105 проверок живого хоста; Windows, для разработки и CI |
| [Dockerfile](Dockerfile) | образ API, контекст сборки — `backend/` |
| [docker-compose.yml](docker-compose.yml) | dev-стенд (db + mailpit + minio); в production не используется |
| [AGENT.md](AGENT.md) | правила и справочник по коду |
| [appsettings.json](BarberSearch/src/BarberSearch.Web/appsettings.json) | значения по умолчанию, которые переопределяет `.env.production` |

Соглашения документа:

- домен-заглушка — `barbersearch.example`, почта администратора — `admin@barbersearch.example`,
  ACME-аккаунт Let's Encrypt — та же почта. Реальных доменов и секретов в документе нет;
- git-корень на сервере — `/opt/barbersearch`, backend — `/opt/barbersearch/backend`;
  все команды выполняются из `/opt/barbersearch/backend`;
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
| Диск | 160 GB NVMe | образы, `pgdata`, WAL, журналы Docker. Фото и бэкапы на диске **не** лежат — они в S3 |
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

Сеть — `barbersearch-prod`, подсеть `172.28.0.0/16`, зафиксирована намеренно: приложение
доверяет forwarded-заголовкам ровно от этой сети (`ForwardedHeaders__KnownNetworks__0`).
Смена подсети без смены переменной тихо превратит реальный IP клиента в адрес контейнера
Caddy и сломает лимиты по IP.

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
- применения миграций на старте: приложение **не** вызывает `Database.Migrate()`,
  миграции накатываются вручную (§5, §6);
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

Проверка:

```bash
ls -la /opt/barbersearch
ls -la /opt/barbersearch/backend/deploy
```

### 2.4 Каталоги и права

Создаются **до** первого `docker compose up`: если каталога нет, Docker создаст его сам —
от root, — и API (UID 1654) не сможет писать.

```bash
sudo install -d -o 1654 -g 1654 -m 700 /srv/barbersearch/data-protection
sudo install -d -o deploy -g deploy -m 755 /srv/barbersearch/web
sudo install -d -o root  -g root  -m 755 /srv/barbersearch/backups
sudo install -d -o root  -g root  -m 755 /srv/barbersearch/secrets
ls -ld /srv/barbersearch /srv/barbersearch/*
```

| Каталог | Владелец | Права | Почему так |
|---|---|---|---|
| `/srv/barbersearch/data-protection` | `1654:1654` | `700` | API пишет key ring от UID 1654. **Named volume здесь не годится**: Docker создаст его root-owned, write-probe на старте не пройдёт, и контейнер уйдёт в restart loop |
| `/srv/barbersearch/web` | `deploy:deploy` | `755` | SPA читает Caddy (в контейнере — root), пишет `rsync` от `deploy`. Файлы внутри — `644` |
| `/srv/barbersearch/backups` | `root:root` | `755` | пишет `backup.sh` из cron от root; сами дампы — `600` |
| `/srv/barbersearch/secrets` | `root:root` | `755` | монтируется в API как `/run/secrets:ro`. Каталог root-owned — нормально, но **права должны позволять чтение** UID 1654: файл FCM — `644`. При `700` API файл не прочитает и тихо останется без push |

`/srv/barbersearch/secrets` — только для файлов-секретов (FCM service account, при
необходимости `.pfx` для Data Protection). В git они не попадают; в бэкап БД — тоже (§7).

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

Параметры логирования заданы в compose на каждый сервис (`json-file`, 50 MB × 5), поэтому
править `/etc/docker/daemon.json` не нужно. Проверьте, что диск не занят посторонними
образами:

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
| `API_IMAGE` | да | `barbersearch-api:2026-11-29` | без значения `:?`-guard останавливает compose; тег, которого нет локально, даёт `image not found`; повторная сборка под тем же тегом не пересоздаст контейнер — тегируйте датой/коммитом |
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
| `Telegram__WebhookSecret` | нет | `<TELEGRAM_WEBHOOK_SECRET>` | без секрета вебхук не ставится; с секретом — проверяется заголовок Telegram |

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

Файловый sink в production выключен (`Logging__File__Enabled=false` в compose): журнал один
— stdout, Docker ротирует его (50 MB × 5 на контейнер).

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
ls -ld /srv/barbersearch/data-protection /srv/barbersearch/web /srv/barbersearch/backups /srv/barbersearch/secrets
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

Заполните (подробности и примеры — §4):

1. `API_IMAGE` — тег образа, который соберёте на шаге 4;
2. `DOMAIN` и `ACME_EMAIL`;
3. `POSTGRES_PASSWORD` **и** тот же пароль внутри `ConnectionStrings__Postgres`;
4. `Auth__SigningKey` (`openssl rand -base64 48`);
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

Вариант A — собрать на VPS (первый выкат, если на машине есть запас RAM):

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

Вариант B — собрать на сборочной машине и привезти образ. На сборочной машине (из
`backend/`):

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

и `API_IMAGE=barbersearch-api:2026-11-29` в `deploy/.env.production`. Вариант B предпочтителен
для регулярных выкатов: на VPS не нужен ни SDK, ни NuGet, сборка воспроизводима, а сервер не
тратит RAM рядом с базой. Реестр (push/pull) — та же идея, но требует логина на сервере;
пока его нет, `docker save | ssh docker load` достаточно.

### Шаг 5. База и миграции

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

**Миграции приложение на старте не применяет.** Их генерируют на машине с .NET SDK 10 в
идемпотентный скрипт, везут на сервер и применяют вручную. Design-time host выполняет
стартовую валидацию конфигурации, поэтому переменные ниже обязательны даже для генерации.

На сборочной машине (Windows PowerShell):

```powershell
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=barbersearch;Username=postgres;Password=unused-here'
$env:Auth__SigningKey=('x'*48)
$env:DataProtection__KeysPath="$env:TEMP\bs-dp-keys"
$env:Storage__RootPath="$env:TEMP\bs-photos"
dotnet ef migrations script --idempotent --project BarberSearch/src/BarberSearch.Infrastructure.Postgresql --startup-project BarberSearch/src/BarberSearch.Web --output deploy/generated/migrations.sql
```

На Linux/macOS — то же через `export VAR=value`:

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Postgres='Host=localhost;Port=5432;Database=barbersearch;Username=postgres;Password=unused-here'
export Auth__SigningKey="$(printf 'x%.0s' {1..48})"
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

Если скрипт собрать невозможно, остаётся `dotnet ef database update` из контейнера
`mcr.microsoft.com/dotnet/sdk:10.0`, подключённого к сети `barbersearch-prod`: ему нужны те
же переменные, и он применяет миграции без артефакта, который можно посмотреть глазами.
Поэтому основной путь — скрипт, а `database update` — аварийный.

### Шаг 6. API и readiness

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d api
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 100 api
```

API стартует после `db: service_healthy`. Публичного порта у него нет, поэтому до запуска
Caddy готовность проверяется изнутри сети — одноразовым контейнером с curl:

```bash
cd /opt/barbersearch/backend
docker run --rm --network barbersearch-prod curlimages/curl -fsS http://api:8080/health/ready
```

Альтернатива — дождаться шага 8 и запросить `https://$DOMAIN/health/ready` снаружи.

Если процесс падает и контейнер в restart loop — сообщение в журнале называет переменную
или путь (см. §10, «контейнер в crash-loop»). Типичные причины первого выката: пустой
`AllowedHosts`, короткий `Auth__SigningKey`, недоступный `data-protection`, неверный
`Storage__S3__*`.

### Шаг 7. SPA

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

Права: каталоги `755`, файлы `644`, владелец `deploy` (Caddy в контейнере читает их как
root, но именно `644/755` — то, что нужно статике; `700` сломает отдачу файлов):

```bash
sudo find /srv/barbersearch/web -type d -exec chmod 755 {} +
sudo find /srv/barbersearch/web -type f -exec chmod 644 {} +
ls -la /srv/barbersearch/web | head
```

### Шаг 8. Caddy и TLS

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
  -d '{"email":"admin@barbersearch.example","password":"<пароль не короче 12 символов>","firstName":"Admin","lastName":"Owner","consentVersion":"2026-11-18"}'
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
$COMPOSE logs --tail 20 api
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

Порядок: **бэкап → release notes и миграции → миграции → новый образ → `up -d` → smoke**.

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

Сгенерируйте новый `migrations.sql` (§5, шаг 5) — скрипт идемпотентен и применит только
недостающие миграции:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
  psql -v ON_ERROR_STOP=1 -U barbersearch -d barbersearch -f - < deploy/generated/migrations.sql
```

Порядок «сначала миграции, потом новый образ» выбран потому, что аддитивные миграции
старый API не ломают, а новый API на старой схеме — ломается.

### Шаг 4. Новый образ

Соберите (или привезите) образ с новым уникальным тегом:

```bash
cd /opt/barbersearch/backend
# вариант A: сборка на VPS
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production build api
# вариант B: привезённый образ
gunzip -c /tmp/barbersearch-api-2026-12-05.tar.gz | docker load
```

Впишите новый тег в `deploy/.env.production`:

```
API_IMAGE=barbersearch-api:2026-12-05
```

и пересоздайте только API:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d api
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production ps
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 50 api
```

`up -d` пересоздаёт контейнер, если изменился тег образа или конфигурация. `docker compose
restart api` **не** перечитывает `env_file` — для изменённых переменных используйте
`up -d --force-recreate api`.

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

Пока предыдущий тег не удалён с сервера, откат — это вернуть `API_IMAGE` на него:

```bash
cd /opt/barbersearch/backend
docker images | grep barbersearch-api
# правим API_IMAGE в deploy/.env.production на предыдущий тег
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d api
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
   выкатить её обычным порядком (§6). Это путь по умолчанию: он сохраняет данные,
   появившиеся после обновления.
2. **Восстановление из бэкапа в новую базу** — если данные испорчены и forward-fix не
   спасает. Процедура в §7 (restore в `barbersearch_restore` + переключение), после этого
   выкатывается предыдущий тег образа, соответствующий восстановленной схеме.

Удалять и пересоздавать `pgdata` «чтобы накатить заново» нельзя: это потеря всех данных.

---

## 7. Бэкапы и восстановление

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
- **`deploy/.env.production`** — единственная копия секретов; храните её в менеджере
  секретов/офлайн-хранилище;
- **key ring Data Protection** (`/srv/barbersearch/data-protection`) — без него после
  переезда все сессии и antiforgery-токены недействительны; копируйте каталог вместе с
  `.pfx`, если он используется;
- **`caddy_data`** — потеря означает перевыпуск сертификатов (лимиты Let's Encrypt), не
  катастрофа, но неприятно.

### Установка

```bash
sudo install -m 0755 /opt/barbersearch/backend/deploy/backup.sh /usr/local/bin/barbersearch-backup
sudo install -d -m 0755 /etc/barbersearch
sudo install -m 0600 /dev/null /etc/barbersearch/backup.env
```

`/etc/barbersearch/backup.env` (root:root, `0600`) — простые `KEY=value`:

```
BACKUP_REMOTE=s3:barbersearch-backups/postgres
RCLONE_CONFIG=/etc/rclone/rclone.conf
BACKUP_DIR=/srv/barbersearch/backups
COMPOSE_FILE=/opt/barbersearch/backend/deploy/compose.prod.yml
ENV_FILE=/opt/barbersearch/backend/deploy/.env.production
```

`COMPOSE_FILE` и `ENV_FILE` в примере заданы явно, но обязательны не всегда: установленный
скрипт ищет compose-файл сначала рядом с собой, затем в `/opt/barbersearch/backend/deploy`.
Если каталог репозитория другой (или бэкап-скрипт лежит вне `deploy/`), задайте оба пути —
иначе cron упадёт с `compose file not readable`.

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
выкатите соответствующий тег образа (§6).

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
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 20 api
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

### 8.4 Ключи S3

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

---

## 9. Мониторинг и алерты

Полноценного мониторинга в этом контуре нет: OpenTelemetry не подключён, метрик и трейсов
приложение не отдаёт. Всё, что ниже, — либо внешняя проверка, либо `docker logs` и SQL. Это
ограничение, а не «временная настройка» (§11).

### Что проверять

| Сигнал | Откуда | Реакция |
|---|---|---|
| доступность | внешний uptime-checker на `https://<домен>/health/ready` | 503 → §10 «БД недоступна» |
| процесс жив | тот же checker на `/health/live` | down → §10 «502/504» |
| 5xx | журнал API, строки `responded 5xx` | рост → §10 |
| p95 | журнал API (`... in N ms`) или access-логи Caddy | рост без 5xx → медленная БД или внешний сервис |
| 429 | журнал API | всплеск → либо атака, либо клиент долбит; лимиты в памяти, edge-лимитов нет |
| диск | `df -h`, `docker system df` | > 80% → §10 «диск заполнен» |
| сертификат | `openssl s_client` / журнал Caddy | истекает → Caddy обновит сам, проверить за 14 дней |
| бэкап | `/var/log/barbersearch-backup.log` | нет `done:` за сутки → инцидент |
| outbox | SQL по `email_outbox` | `oldest_waiting` растёт → SMTP |
| push | SQL по `push_notifications` | `pending` растёт → FCM |
| напоминания | строка `Reminder tick finished` в журнале | нет строк > 5 мин → воркер встал |

### Health

`/health/live` отвечает 200, пока жив процесс; `/health/ready` — 200 только при доступной
базе и 503 иначе. Внешний checker должен смотреть на **ready**: смысл проверки в том, что
сайт не может работать без БД. Интервал — 1 минута, два подряд неуспеха — алерт.

### 5xx и p95 без OTel

```bash
cd /opt/barbersearch/backend
# число ответов 5xx за час
docker logs --since 1h barbersearch-api 2>&1 | grep -c 'responded 5'
# последние такие строки — с путями и кодами
docker logs --since 1h barbersearch-api 2>&1 | grep 'responded 5' | tail -n 20
```

Строка запроса Serilog имеет вид `HTTP POST /api/... responded 500 in 123.4567 ms`.
Грубая оценка p95 по журналу за последний час:

```bash
docker logs --since 1h barbersearch-api 2>&1 \
  | sed -n 's/.* responded [0-9][0-9][0-9] in \([0-9.]*\) ms.*/\1/p' \
  | sort -n | awk '{a[NR]=$1} END {if (NR) print "p95 =", a[int(NR*0.95)], "ms of", NR, "requests"}'
```

Формат журнала — часть диагностики, а не контракт: при смене шаблона Serilog парсер
сломается. Access-логи Caddy (`docker logs barbersearch-caddy`, JSON с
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

Ротация журналов уже ограничена (`50m × 5` на контейнер). Растёт обычно `pgdata`/WAL и
старые образы; чистка — в §10.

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
docker logs --since 15m barbersearch-api 2>&1 | grep -c 'Reminder tick finished'
docker logs --since 15m barbersearch-api 2>&1 | grep -E 'Reminder tick finished|Push tick finished|Email outbox tick finished' | tail -n 5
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

Дальше — по симптомам.

### БД недоступна (readiness 503)

Симптом: `/health/ready` отдаёт 503, `/health/live` — 200; API отвечает 5xx на всё, что
ходит в базу; в журнале API — ошибки подключения Npgsql.

```bash
cd /opt/barbersearch/backend
$COMPOSE ps
$COMPOSE logs --since 15m db | tail -n 100
$COMPOSE exec -T db pg_isready -U barbersearch -d barbersearch
docker logs --since 15m barbersearch-api 2>&1 | grep -iE 'npgsql|postgres|connection' | tail -n 30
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
docker logs --tail 200 barbersearch-api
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
3. журналы контейнеров: они уже ограничены 250 MB на контейнер; если места нет совсем —
   `sudo truncate -s 0 $(docker inspect --format='{{.LogPath}}' barbersearch-api)`;
4. `pg_wal`: `$COMPOSE exec -T db sh -c 'du -sh "$PGDATA/pg_wal"'`. Ориентир —
   `max_wal_size = 4GB`; кратковременно WAL может его превышать, но устойчивый рост означает
   долгую транзакцию, мешающую checkpoint'у, или сбой архивации (архивации здесь нет).
   **Никогда не удаляйте файлы из `pg_wal` руками** — это потеря базы. Найдите долгую
   транзакцию (SQL выше) и завершите её;
5. после освобождения места проверьте `$COMPOSE ps` и readiness: PostgreSQL мог перейти в
   read-only (`PANIC: could not write to file`), тогда нужен рестарт `db`.

Профилактика: фото и бэкапы не на диске VPS (S3), логи ротируются, образы — по тегам, а не
«все версии за год».

### S3 недоступен

Симптомы:

- загрузка/удаление фото отвечает 5xx (в журнале API — ошибка объектного хранилища),
  остальной API работает;
- API **не стартует** после рестарта: на старте выполняется проверка бакета, и недоступный
  S3 = падение с сообщением
  `Storage:Provider=S3 is selected, but the object storage is unavailable...`;
- если бакет удалён, сообщение другое: `... the configured bucket does not exist`.

```bash
cd /opt/barbersearch/backend
docker logs --since 30m barbersearch-api 2>&1 | grep -iE 's3|storage|bucket' | tail -n 30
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
docker logs --since 30m barbersearch-api 2>&1 | grep -iE 'outbox|smtp|mail' | tail -n 30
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
docker logs --tail 100 barbersearch-api
```

Приложение валидирует конфигурацию на старте и падает **до** открытия порта, поэтому текст
исключения почти всегда называет виновника:

| Сообщение (фрагмент) | Что чинить |
|---|---|
| `Auth:SigningKey is not configured` / `must be at least 32 characters long` | `Auth__SigningKey` |
| `Auth:PreviousSigningKeys contains an empty key` | удалить пустую строку `Auth__PreviousSigningKeys__0` |
| `AllowedHosts is not configured for Production` / `AllowedHosts='*' is not allowed` | `AllowedHosts` = `DOMAIN` |
| `DataProtection:KeysPath ... is not writable` | владелец/права `/srv/barbersearch/data-protection` (1654:1654, 700) |
| `ConnectionStrings:Postgres` / connection string | `ConnectionStrings__Postgres` |
| `ForwardedHeaders is enabled, but no trusted proxy is configured` | не удаляйте `KnownNetworks` из compose |
| `Storage:Provider=S3 requires ...` | блок `Storage__S3__*` |
| `... the object storage is unavailable` / `bucket does not exist` | S3, §10 |
| `must be an integer between ...` | числовой диапазон (§4.10) |

После исправления:

```bash
cd /opt/barbersearch/backend
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production up -d --force-recreate api
docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production logs --tail 50 api
curl -fsS "https://$DOMAIN/health/ready"; echo
```

Если контейнер падает **после** успешного старта (в журнале видно `Now listening on:
http://[::]:8080`), причина другая: OOM (`oom=true` → смотреть `docker stats`, снизить
нагрузку/поднять `mem_limit`), паника в воркере или отзыв прав на смонтированный каталог.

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
   задержкам; мониторинг — внешняя проверка health, `docker logs` и SQL (§9). Пороги в §9 —
   отправная точка, а не настроенный алертинг.
6. **Нет CI/CD.** Образ собирается и мигрируется вручную по этому runbook; CI проверяет
   сборку и тесты, но не публикует образ и не накатывает миграции. Отсюда требования к
   дисциплине: уникальный тег, бэкап до обновления, `ON_ERROR_STOP=1`.
7. **SMTP только STARTTLS.** Порт 465 (implicit TLS) не поддерживается `System.Net.Mail`;
   провайдер, требующий 465, потребует MailKit — отдельный срез. Без настроенной почты
   подтверждение email и сброс пароля отвечают 409.
8. **Нет провижининга S3-бакета в коде.** Бакет создаётся владельцем один раз вручную;
   `EnsureBucket=false` в production. Нет и управления жизненным циклом объектов (versioning,
   TTL) — это на стороне провайдера.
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
| `DEPLOY.md` §9 (образ) | контекст сборки `backend/`, UID 1654, переменные окружения образа | §5 (шаг 4), §6 (обновление и откат) |
