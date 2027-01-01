# AGENT.md — Klipp (mobile)

> Context for agents and developers. Read together with the `README.md` next to it and with
> `backend/AGENT.md` (§7 — domain, §16 — API, §17 — authorization, §20 — push) and
> `frontend/AGENT.md` (§7 — design system, §8 — UI kit): the mobile UI is designed after the web
> app, see §8 below.

---

**Contents:** [§1. What this is](#1-what-this-is) · [§2. Where things live](#2-where-things-live) ·
[§3. Stack](#3-stack) · [§4. Build and verify](#4-build-and-verify) ·
[§5. Decisions made and why](#5-decisions-made-and-why) ·
[§6. What the backend still lacks](#6-what-the-backend-still-lacks) ·
[§7. Working rules](#7-working-rules) ·
[§8. Design source: the web frontend](#8-design-source-the-web-frontend)

---

## 1. What this is

The Klipp client mobile app for iOS and Android on .NET MAUI (.NET 10).
The user searches for a barber, opens the card and the free slots, books an appointment, sees
their bookings, and — on Android — receives a push reminder an hour before a confirmed visit.
The «Сообщения» tab is a hub: its nested «Поддержка» page carries the customer's support chat,
its history and the read-only closed requests. A master reaches the same support chat from the
cabinet's «Ещё» menu.

An administrator opens the moderation queues and the support inbox from the phone (§5): reviews,
photos, profiles awaiting verification and requests to become a professional, and answers, closes
or reopens customer support requests in «Обращения». An administrator lands on the admin hub at
app launch and after sign-in.

The professional cabinet is on the phone for a barber: one screen with six sections — «Главная»
(the date, the current or next visit, today's donut summary of «Сделано», «Осталось» and
«Отмена» and the «Требуют внимания» block), client bookings, statistics, the weekly schedule,
the places of work and the public card. Its own fixed bottom bar has five primary tabs —
«Главная», «Записи», «Статистика», «Расписание» and «Ещё» — where the «Ещё» menu reaches «Салоны»,
«Профиль», «Поддержка» and the «Мой кабинет» exit. The cabinet is opened from «Профиль»; a barber also lands
there at app launch and after sign-in, so the cabinet opens on its landing screen «Главная», while
a customer stays on «Поиск». Statistics is an inline section, and the thin `barber-statistics`
route page remains for direct opening. The admin statistics section stays on the web. The web also
keeps the professional surface that is not a phone job:
importing old bookings and the notification and Telegram settings. The rest of the admin section —
the catalogue, salons, users, bookings and the audit log — also stays on the web; §5 records what
the phone got and why the remainder did not move.

## 2. Where things live

| What | Path |
|---|---|
| Solution | `mobile/BarberSearch.Mobile.sln` |
| App (MAUI) | `mobile/src/BarberSearch.Mobile` |
| Core without MAUI (HTTP client, ViewModels) | `mobile/src/BarberSearch.Mobile.Core` |
| API request paths (the single version constant) | `mobile/src/BarberSearch.Mobile.Core/Api/ApiRoutes.cs` |
| Interface language, English catalog | `mobile/src/BarberSearch.Mobile.Core/Localization` |
| App language switch and XAML `Translate` markup | `mobile/src/BarberSearch.Mobile/Localization` |
| Push contracts, registrar, options, payload (no MAUI) | `mobile/src/BarberSearch.Mobile.Core/Push` |
| Push platform code (Android FCM, notifications, tap router) | `mobile/src/BarberSearch.Mobile/Platforms/Android/Push`, `mobile/src/BarberSearch.Mobile/Push` |
| Firebase config (ignored by `mobile/.gitignore`) | `mobile/src/BarberSearch.Mobile/Resources/Raw/push.json`; template — `push.example.json` beside it |
| Core tests | `mobile/tests/BarberSearch.Mobile.Core.Tests` |
| API contracts (project reference) | `backend/BarberSearch/src/BarberSearch.Contracts` |
| Git root | `D:\Projects\barbersearch` — the mobile app sits inside the repository, not next to it |

## 3. Stack

| Component | Version / value |
|---|---|
| TFM | `net10.0-android`, `net10.0-ios` (core and tests — `net10.0`) |
| SDK | `10.0.303` (`global.json`) |
| MAUI | workload from Visual Studio 18.8 (`Microsoft.Maui.Controls` 10.0.20) |
| Typeface | Geist 1.9.2 — static TTF `Regular`/`Medium`/`SemiBold`, same as the web |
| MVVM | CommunityToolkit.Mvvm 8.4.0, `[ObservableProperty]` on fields |
| Android | `SupportedOSPlatformVersion` 24, `ApplicationId` `ru.klipp.mobile` |
| iOS | `SupportedOSPlatformVersion` 15.0 |
| Android push | `Xamarin.Firebase.Messaging` **125.0.0.1**, pinned exactly in an Android-only `ItemGroup`; no `google-services.json` |
| Firebase config | `Resources/Raw/push.json` (ignored by `mobile/.gitignore`), initialized programmatically; `push.example.json` is a template and is excluded from the APK |

## 4. Build and verify

```powershell
cd mobile
dotnet test tests/BarberSearch.Mobile.Core.Tests                       # core, no emulator
dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android
dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-ios   # macOS only
```

On Windows only Android builds: the iOS target needs macOS with Xcode 26. The whole solution
(`dotnet build BarberSearch.Mobile.sln`) fails on iOS on Windows — that is expected, build the app
project with `-f net10.0-android`.

Adding or removing an Android package changes the resource ids that managed code sees, and an
incremental build can keep an old `_Microsoft.Android.Resource.Designer.dll` next to a freshly
linked APK. The app then starts and dies on the first Shell frame with
`java.lang.IllegalArgumentException: This component requires that you specify a valid TextAppearance
attribute` — `PlatformInterop.CreateNavigationBar` receives a stale `Resource.Attribute` id, which
resolves to an unrelated style, and `BottomNavigationView` refuses it. No code is involved: delete
`src/BarberSearch.Mobile/obj` and `bin` (or Rebuild) and install again. The same mismatch makes any
other `Resource.*` id wrong, so treat the crash as a build-cache symptom, not a theme bug.

A build that succeeds and then fails with `ADB1000: Mono.AndroidTools.AdbException: Попытка чтения
после конца потока` and an inner `System.IO.EndOfStreamException` is a deploy failure, not a compile
or backend one. In Debug `EmbedAssembliesIntoApk` is `false`, so after the APK is signed the deploy
still pushes the assemblies and fast-deploy files over the adb sync channel — tens of megabytes in
hundreds of files — and the exception means that channel closed mid-push. The usual culprit is the
Wi-Fi link to the phone, not the phone being asleep: `adb shell cmd wifi status` on the failing setup
reported `RSSI: -77`, `Link speed: 6Mbps`, `isUsable: false`, ICMP lost 25 % of 1472-byte packets
with RTT spikes to two seconds, and a single `adb push` of the 14 MB APK ran at 0.4 MB/s and ended in
`failed to read copy response: EOF` with the device `offline` after half a minute — the fast-deploy
push never survives that. The handover is messy: VS reports the truncated stream as `ADB1000`, the CLI
as `XA0129` naming the file fast-deploy died on (`Set EmbedAssembliesIntoApk to true to skip`) or
`XA0010: Выбранное устройство не запущено` when the device is not there at all. Nothing in the app or
the backend causes or fixes it, and no rebuild helps. The cable is the real fix; wireless works once
the phone reports a sane link (5 GHz, or an RSSI better than about −65 dBm and a link speed in the
hundreds of Mbps). Note also that every toggle of «Wireless debugging» changes the port adbd listens
on, so the `IP:port` VS still has selected is no longer the phone, and `adb devices -l` has to show it
as `device` before the run; the build caches the last target in `obj/Debug/net10.0-android/adb.props`
and `devices.cache`, which is why the stale serial survives a rebuild of the app. Recovery:
`adb kill-server; adb start-server`, re-select the device in the VS Android target dropdown if the old
`IP:port` entry is gone, re-apply `adb reverse tcp:5243 tcp:5243` and `tcp:5173`, run again. Over a
good link the same project deploys unattended, which is how the emulator and a cabled phone behave.

Push needs no Firebase project at build time. Without `Resources/Raw/push.json` the Android app
compiles and behaves exactly as before: no notification permission, no «Присылать напоминания» row,
no Firebase initialization. A project is needed only to exercise real delivery; see §5 and the
README.

The app talks to the production stand (`https://klipp.pro/`, `ProductionEndpoints` in Core) unless it
is built with `-p:LocalBackend=true`, so an ordinary build needs no local backend. A local backend
(`backend/docker compose up -d` + `dotnet run --project BarberSearch/src/BarberSearch.Web`) is for
working on the API itself: then the Android emulator reaches the host as `10.0.2.2:5243`, the iOS
simulator as `localhost:5243`. A physical phone cannot see the machine's own address, so it reaches
the host as `localhost:5243` too, and the port is forwarded by `adb reverse tcp:5243 tcp:5243`
(`tcp:5173` for the site) once per connection; a phone on the same network may use the machine's
address instead via `-p:DevApiHost=192.168.1.10`. `DevelopmentEndpoints` in Core owns both local
base addresses, `ProductionEndpoints` the production one.

## 5. Decisions made and why

- **MAUI, not Avalonia/Uno/Blazor Hybrid.** iOS and Android only, a native look and the need for
  background features (geofences, push) — native controls and first-party APIs win.
- **The core as a separate project.** ViewModels and the HTTP client are tested with xunit without
  an emulator; MAUI dependencies stay in the app.
- **Contracts by project reference, not a copy.** An API drift breaks the build immediately.
- **Location in the repository.** `mobile/` next to `backend/` and `frontend/`: one git root, one CI,
  the `ProjectReference` to the contracts works both locally and in GitHub Actions.
- **`NuGet.config` inside `mobile/`.** The machine's global config enables `packageSourceMapping`
  without the MAUI packages, which made restore fail with NU1100. The local config is scoped to the
  subdirectory.
- **`ApplicationId` `ru.klipp.mobile`** — set before the first release, because after shipping
  to the stores it cannot be changed; the preferences file in `backup_rules.xml` and
  `data_extraction_rules.xml` is named after it and must be renamed with it.
- **Tokens are copied from the web by hand, not generated.** `Colors.xaml` is a transcription of
  `frontend/src/index.css` (oklch → sRGB hex, alpha kept), and Geist is the official release font.
  A design generator would introduce a third palette to reconcile; the rule in §8.3 is what keeps
  two clients one product.
- **Salon time, not device time.** Slot times are UTC and are shown in the salon's IANA zone from the
  slot response; an unknown zone falls back to UTC (the web uses the browser zone, a phone has no
  equivalent). The card's "today" is the salon's calendar date, and booking times go back as the
  same instants the API returned, together with an idempotency key per attempt.
- **Bookings are a list, not a hero and a timeline.** The «Записи» tab keeps the web's data and
  wording but drops the web's "next booking" hero and the request → confirmation → visit timeline:
  on a phone the first card of «Предстоящие» carries the «Ближайшая запись» badge and the countdown,
  and the status badge carries the state. The lists also refresh themselves every 30 seconds while
  the tab is on screen and the app is in the foreground (the page stops both timers on disappearing
  and on `Window.Stopped`, and restarts them on `Window.Resumed`), and there is no «Обновить»
  button: a second page timer calls `BookingsViewModel.AutoRefreshAsync`, which re-reads the first
  page of the active list silently — the rows stay until the answer, and a failed refresh keeps
  them — on top of the refresh on appearance, on pull-to-refresh and after an action, while the
  countdown still ticks once a minute. The auto-refresh yields to whatever else is running on the
  screen (a cancel, a pull, the first load, a page append) and leaves alone a list where the user
  loaded a second page: a silent replace would throw those rows away. This is a deliberate deviation
  from §8 "the web is the reference" — the web polls «Предстоящие» once a minute — recorded here
  rather than left as an omission.
- **Client-side state belongs to the session identity, not to the page.** `TokenSession.SessionGeneration`
  is a counter that moves only when the token pair appears or disappears — a first `ApplyAsync`, an
  `AdoptAsync` of a quick-sign-in pair, a `ClearAsync` of a live session — and never on rotation of an
  existing pair, because a refresh is the same person. `BookingsViewModel` remembers the generation it
  read `_userId` at and compares it on every appearance of the tab, synchronously and before any
  request: a mismatch means the rows and the identity belong to the previous account, so it forgets
  them — `_userId`, the card cache, both lists through `ResetState`, which moves the list generations
  so an answer already in flight cannot put foreign rows back — and walks the usual path again: `/me`
  under the new account, then its first page. An `/me` answer that arrives after the switch is
  dropped instead of restoring the old id. Correctness therefore does not depend on whether the tab
  was visible, whether the sign-out event reached the page or whether the process survived, and it
  costs no request: `/me` stays one read per identity for the life of the ViewModel, the lists keep
  their existing schedule, and a 403 is never the trigger.
- **One token refresh per app, not per handler.** `TokenRefreshCoordinator` is the only code that
  calls `IAuthApi.RefreshAsync` and applies the result; the app registers it as a DI singleton,
  while each typed `HttpClient` keeps its own `AuthenticatedHttpHandler` (a `DelegatingHandler` has
  one `InnerHandler` and cannot be shared). At most one `/auth/refresh` is in flight for a session
  across all typed clients, all handler instances and the barber onboarding. A handler records the
  pair its request left with and, on `401`, asks the coordinator to refresh only if that pair is
  stale: after waiting it re-checks, uses a pair another operation already rotated without a second
  exchange, and repeats the request exactly once — a second `401` starts no third exchange. A `401`
  from the refresh ends the session exactly once — `TokenSession.TryClearAsync` with
  `CancellationToken.None` clears the pair and raises one `SessionEnded`; `429`, `5xx`, network
  failures and caller cancellation do not. Cancelling one caller stops only its wait, not the
  shared exchange, which still applies its result or clears on `401`. An exchange result is applied
  only if the session still holds the presented pair (`PairVersion` and `SessionGeneration`), so a
  logout or account switch while it is in flight is never resurrected; rotation raises no
  `SessionStarted` and does not move `SessionGeneration`.
  Onboarding after `201` uses the coordinator's forced mode, which waits out an exchange already in
  flight and then performs its own. There is still no proactive refresh or TTL handling: expiry is
  noticed only on `401`.
- **«Позвонить» sits after «Перенести» and shows whenever the master has a phone.** The row takes
  `barberPhoneNumber` from the client's own `GET api/bookings`: it is the master's work phone
  (`barber_profiles.phone_number`), the same number as the public barber card, not the personal
  account phone (`users.phone_number`) and not a snapshot on the booking, so a number changed in
  the profile applies to old rows as well. `BookingListItem` trims it into
  `BarberPhoneNumber`, builds `BarberPhoneUri` as `tel:` plus the digits and `+` only (the
  cabinet's `PhoneUri` rule), and `HasBarberPhone` is true only for a non-empty URI, so a
  malformed «+» leaves no dead button. Visibility is status-independent: a completed or cancelled
  booking with a number still offers the call, next to «Перенести» and «Оставить отзыв»;
  «Отменить» stays the last action, because an irreversible one must not sit first under the
  thumb. A failure to open the dialer is swallowed: the screen stays as it was, because a broken
  system app must not block the list. No new localization key, colour, font or package enters the
  app — «Позвонить» already exists in `en.json`.
- **«На карте» opens 2GIS with a route from the device position to the salon.** The button sits on
  the second action row, in the left cell under «Перенести» and next to «Отменить»: that row is a
  single full-width `Grid` with two equal columns, because wrapping `FlexLayout` cells would have
  pulled the map into the first row whenever the master has no phone. The row is shown together
  with «Отменить», so the map belongs to an active (pending or confirmed) booking only; history
  keeps its «Позвонить»/«Оставить отзыв» pair untouched. «На карте» appears only once the salon
  address is known (`BookingListItem.HasSalonAddress`, raised when the card arrives), because a
  route to an unknown point would open a different city. The public card exposes the salon without
  coordinates — public geo points are still a backend prerequisite for a future map screen, §6 — so
  `IAddressGeocoder`, a Core interface with a `MauiAddressGeocoder` platform implementation,
  translates the row's «Город, адрес» into a point at tap time, capped at five seconds and
  treating `0, 0` as no answer. `TwoGisRoute` builds the links as pure, tested strings: the app
  scheme `dgis://2gis.ru/routeSearch/rsType/car/to/lon,lat`, the same `https://2gis.ru/…` route
  when 2GIS is not installed, and a `search` link by address when geocoding fails. The origin is
  absent from the link: 2GIS takes it from the phone position itself, which is fresher than the
  app's cached fix and raises no location permission dialog on «Записи»; the car route type is the
  one 2GIS opens by default. A failure of every attempt is swallowed, as with the dialer: the map
  is advice, not data, and a broken system app must not block the list. No new localization key,
  colour, font or package enters the app — «На карте» already exists in `en.json`. Tests add 4
  cases (2393 total): both route links, the invariant decimal separator under `ru-RU`, and the
  escaped address search; two existing booking tests also assert the address flag on the
  resolved and the failed card.
- **The «Профиль» tab is a hub, not a copy of the web cabinet.** The web wraps every account route
  in its own access gate and renders the avatar card, the email card, the profile form and the
  account details on one page. Mobile keeps one tab: the sign-in form without a session (with a
  «Нет аккаунта? Зарегистрироваться» link under it), then a
  person card (initials, name, email, role, «Адрес не подтверждён.») with «Личные данные», «Мои
  отзывы», «Безопасность» and «Выйти», and the sections as Shell pages over the profile stack.
  The card carries the hub's only verification line and there is no separate warning link: two texts
  about the same address read as two different facts.
  The hub itself still has no avatar management — nothing is uploaded, deleted or shown there, and
  the person card keeps initials — but `avatarUrl` is still round-tripped on every profile save,
  because `PUT api/users/{id}/profile` replaces the whole file and `null` would erase a photo
  uploaded on the web. The barber cabinet's «Профиль» section owns the avatar slice (see §5). Email verification and the address change
  finish in the browser: the letter's link opens the web page, the app neither opens nor parses it,
  and the session simply ends after the confirmation rotates `SecurityStamp`. Changing the password
  does need an immediate second sign-in in the app, unlike the web: the server revokes every refresh
  token and rotates `SecurityStamp`, so the mobile pair is dead the moment `204` arrives, and the
  app re-authenticates with the new password instead of keeping a dead session.
- **The account's «Личные данные» page carries the Telegram and MAX usernames, exactly one of
  which is required.** They sit after the phone, are prefilled canonically from
  `GET api/users/me`, and reuse
  `Formatting/TelegramUsernameInput` / `Formatting/MaxUsernameInput`: the same 5–32 Latin
  letters/digits/underscore rule, leading `@` allowed, trimmed, lower-cased. Saving sends the
  canonical value only when it differs from the last known server profile, `null` when the field
  was untouched (it must not wipe an existing handle), and `""` when cleared. The offline
  `ProfileUpdate` payload carries the same `telegramUsername`/`maxUsername` fields, the sync
  engine forwards them and its “already applied” check treats `null` as “do not change”, and the
  conflict screen shows the server's handles next to the local change. Local errors reuse the
  existing register texts; `user.updateProfile.telegramUsername` and
  `user.updateProfile.maxUsername` map to the fields. The pair must contain exactly one name: the
  page blocks a save that would leave both names absent or both filled (including clearing the
  only saved name or filling the second one, while `null` stays “do not change”) and maps the
  cross-field `user.updateProfile.usernameRequired` to
  «Укажите ровно одно из полей: Telegram или Max.».
- **The hub's five actions carry the web's own lucide marks.** «Личные данные» takes
  `user-round` (the web calls that section «Профиль»), «Мои отзывы» `message-square`,
  «Избранное» `heart`, «Безопасность» `shield-check` and «Выйти» `log-out` — the same five
  symbols the browser's `AccountShell` and sign-out button use. As with the salon buttons, the
  colour is baked into a pair of files per theme instead of tinting a vector at runtime:
  `user_round_*`, `message_square_*`, `shield_check_*` and `log_out_*` in `Resources/Images`, at
  18 pt and stroke 2, with the first four following `SecondaryForeground` (#171717 / #FAFAFA)
  and the last `Destructive` (#CE0000 / #FF6467), so an icon never contradicts its label. The
  «Избранное» row reuses the existing `heart_light`/`heart_dark` of the barber card, and no new
  colour, package or localization key enters the app. The five are rows, not `Button`s: a native
  button centres image and text as one group, so five labels of different widths put the icons on
  five different horizontal positions. One `Grid` with `ColumnDefinitions="*,Auto,*"` and five rows
  owns the layout instead: its `Auto` middle column is as wide as the widest label, the two stars
  split the rest equally, so the whole icon + label block is centred on the bar, every icon sits on
  one vertical line and every label starts on another. Each row's `Secondary` bar is a `Border`
  spanning the three columns with the tap gesture, and the content grid is input-transparent so the
  whole bar stays tappable; radius 8 and the 44 pt minimum keep the button look.
- **An account moment shows its year only when it is not the current one.** «Аккаунт создан» and
  «Последний вход» are the only dates in the app with neither a horizon nor a month group above
  them, and an account lives for years: «ср, 12 марта в 10:15» read in 2027 would look like this
  year's date. `AccountText.Moment` therefore formats «вс, 15 ноября в 18:30» inside the current
  year and «вс, 15 ноября 2026 в 18:30» outside it, comparing the year in the device zone the
  moment is shown in — east of UTC the first of January has already come while UTC still shows the
  old year. Nothing else changes: a booking row keeps the yearless «сб, 15 нояб.» because its
  month group title carries the year, the slot picker and visit moments live within ±90 days, and
  a review and the policy edition keep an explicit year. The clock is injected as `TimeProvider`,
  as on «Записи», so the rule is tested without waiting for a new year.
- **The date pickers use `ddd, d MMMM yyyy`, not the standard long `D`.** The long form on a
  Russian phone — «суббота, 21 ноября 2026 г.» — is clipped in the narrow two-column schedule
  forms, while the short weekday keeps the year those forms need: «сб, 21 ноября 2026». The
  trailing «г.» is left out because it is part of the ru-RU long pattern, not a
  culture-independent literal, and the same custom pattern must read «Sat, 21 November 2026» on
  an English device.
- **Registration is a page over the profile stack, and it signs in by itself.** Until this slice a
  customer could only be created on the web, which made a phone-only sign-up a dead end. The screen
  repeats `frontend/src/components/register-form.tsx` — the same fields in the same order, the same
  client checks, the same `POST api/auth/register` followed by a `login` with the same password —
  and opens from the «Нет аккаунта? Зарегистрироваться» link under the sign-in form, so the
  «Профиль» tab stays the single entry screen and the return keeps it in place. Three details are
  mobile decisions. The Policy link opens the public site in the system browser
  (`Core/Legal/PrivacyPolicy.cs` mirrors `frontend/src/lib/legal.ts`; the dev base address is the
  web dev server, the counterpart of the backend's `App:PublicUrl`), because the Policy is the
  Operator's document and a copy inside the app would go stale between releases. An outdated
  consent version (`400 auth.register.consentVersion`) asks to update the app instead of reloading
  the page: the revision is a build-time constant and there is nothing to re-read. And when the
  account is created but the automatic sign-in fails, the form is replaced by a «Аккаунт создан»
  card with a plain sign-in, because a second `POST` would answer `409`. Registration no longer
  asks for «Telegram» or «Max»: `RegisterPage` / `RegisterViewModel` collect only the name, email
  and password and send `telegramUsername` and `maxUsername` as `null`, and the form shows the
  note «Для регистрации нужны только имя, email и пароль. Остальные данные профиля, включая
  телефон, Telegram и Max, можно будет заполнить после успешной регистрации.». The handles are
  filled after sign-in — the customer's on `AccountProfilePage` / `AccountProfileViewModel`, the
  barber's on `BarberProfileEditPage` / `BarberProfileEditViewModel` — through
  `Formatting/TelegramUsernameInput` and `Formatting/MaxUsernameInput` (trim, one leading `@`,
  lower-case, 5–32 Latin letters/digits/underscores).
- **A forgotten password is requested from the app and reset in the browser.** The sign-in form
  carries the web `LoginDialog`'s «Забыли пароль?» link, which opens `forgot-password` over the
  profile stack: one email field, `POST api/auth/password-reset`, the generic «Проверьте почту»
  card for every address — the server answers `204` for an unknown, inactive or malformed one, and
  the screen must not hint otherwise — and a local 60-second resend cooldown, because the server's
  own cooldown is silent too. The letter's `/reset-password?token=…` link opens the web page: the
  app neither opens nor parses it and has no new-password form, the same browser story as email
  verification and the address change. Two deviations from the web: the card has no «На главную»,
  because on a phone the back gesture is the return to the sign-in form, and «Безопасность» has no
  second link, because a signed-in person does not need the reset and the sign-in form is the app's
  only «forgot» entry.
- **The portfolio viewer is a page with a swipe, not a dialog with arrows.** The web opens a modal
  lightbox with «Назад»/«Дальше» buttons next to the photo; MAUI has no modal lightbox, and on a
  phone the thumb is on the picture, so the frames are paged by swiping a `CarouselView` and the
  system back button closes the page. The caption and the «N из M» counter stay; the arrow buttons
  and the keyboard shortcuts of the web are deliberately dropped.
- **The «Работы» tiles are a uniform square grid, not the web's CSS grid and not the old
  `FlexLayout`.** `FlexLayout.Basis="48%"` put two 142 pt tiles of a 296 pt row at 300 pt once each
  tile's 8 pt margin was added, so every tile wrapped onto its own row and left the right half
  empty, while the fixed `HeightRequest="160"` gave each width a different aspect.
  `Controls/PhotoGrid` and `PhotoGridMetrics` in Core own the arithmetic instead: the columns come
  from the available width, two on phones and up to four where the width allows, and the web's
  3/4-column breakpoints become that cap rather than CSS media queries. Spacing lives on the grid's
  `ColumnSpacing` and `RowSpacing` at 8 pt both ways — the vertical gap is deliberate and the person
  likes it — instead of on the tile's margin, and every cell is square because the width sets the
  height: the same look as the web's `aspect-square` with `object-cover`, with the
  `RoundRectangle 8` radius kept. Tests add 12 cases (1516 total): the 320, 360 and 411 pt phones,
  the tablet cap, the no-spacing widening, the unusable-width and non-positive-minimum fallbacks,
  and the exact column packing.
- **Reviews live in a nested section, not in the card ViewModel.** Pagination, a per-page cache, an
  error on the *next* page that must keep the rows already shown and a retry with the same cursor is
  a life cycle of its own, and the card file was already over a thousand lines.
  `BarberReviewsSection` is still one ViewModel per screen: the page binds to
  `BarberCardViewModel.Reviews`, and the section owns only the review list and its pager — it is not
  a second `BindingContext`.
- **The tab bar carries the web's own lucide icons.** Four tabs need four marks, and the web has
  no tab bar to copy; so each tab takes the icon of the section it stands for — `search` for
  «Поиск», `message-square` for «Сообщения», `calendar-check` for «Записи» and `user-round` for
  «Профиль» (the last two are the barber cabinet nav's own icons). The files are stroke-only SVGs
  at 24 in `Resources/Images`:
  the colour is written as `#171717` but nothing depends on it, because Shell tints the icons
  through `TabBarForegroundColor` and `TabBarUnselectedColor` — selected and unselected states
  follow `Primary` / `MutedForeground` in both themes, and no new colour, font or package enters
  the app.
- **A long press on a tab names the section in full; the tab label stays short.** Android draws the
  Material tooltip from the menu item's title, so the hint repeated the visible label («Поиск»).
  Four full names do not fit a phone tab bar, so the labels stay «Поиск», «Сообщения», «Записи»,
  «Профиль» while the tooltip says «Поиск мастера», «Сообщения и поддержка», «Мои записи», «Мой
  профиль» (English: «Find a barber», «Messages and support», «My bookings», «My profile»).
  `Navigation/TabHints.cs` owns the route → hint mapping, and
  `Platforms/Android/TabHintShellRenderer.cs` — a `ShellRenderer` that returns its own
  `ShellItemRenderer` — writes the hint to the menu items and item views of the bar. The renderer
  is registered for `AppShell` on Android only; iOS has no long-press tooltip on a tab bar and
  keeps the labels as they are.
- **The card shows the avatar, the cabinet edits it, the account hub still does not.** The public
  card reads the already public `avatarUrl` from `GET api/barbers/{id}` and only renders it, with
  the initials from `BarberText.Initials` as the fallback. The cabinet's «Профиль» section adds the
  missing editing flow: one `multipart/form-data` part `file` to `POST api/users/me/avatar` (the
  phone's picker prepares a JPEG ≤ 5 MiB), `DELETE api/users/me/avatar` behind a native
  confirmation, and a live preview. The barber card masks a pending or rejected avatar to `null` and
  exposes no moderation state, so the section also reads `GET api/users/me`: its raw `avatarUrl`,
  `isAvatarBlocked`, `avatarModerationStatus` and `avatarRejectionReason` drive the «На проверке» /
  «Отклонено» badge, the reason and the «Загрузить другое фото» wording. A failed `/me` never turns
  a successfully read card into an error — the approved card URL stays as the fallback. The account
  hub keeps initials because the account slice still allows no avatar management at all; a read-only
  avatar there would promise an editing flow that does not exist.
- **The price list groups services by specialization, keeps the catalogue badge, and takes the
  catalogue order, not the alphabet.** The public card's «Услуги» block and the cabinet's
  «Профиль» → «Услуги» list put the specialization in a group heading
  (`GeistSemiBold`, 14 pt) and list that specialization's services under it, each service name
  prefixed with a «• » marker so the group reads as a list — the same shape as the «Услуга» filter
  on «Поиск». The per-row outline pill it replaces repeated the same word on every row and was
  clipped on a phone («Окрашивани», «Блонд-масте»); a heading reads once and is never clipped. Each row keeps the catalogue category badge from `BarberProfileText.CategoryText`
  («Стрижка», «Борода», …; `Haircut` in the English interface) and the duration, with the price on
  the right; the cabinet row also keeps «Скрыта» and its actions. Groups are built from the list
  already shown, preserving first appearance and the order inside a group:
  `BarberServiceGroups.Build` for the card and `BarberCabinetServiceGroups.Build` for the cabinet
  collect rows whose `SpecializationName` is blank into one trailing «Прочие услуги» / «Other
  services» group, so no service is lost. Active services are laid out by `BarberServicesOrder`, a
  pure comparison and sort helper in Core:
  category rank from `SearchSpecializationGroups.CategoryOrder` (haircut, beard, coloring,
  styling, treatment, other; an unknown category last), then the specialization name in the
  Russian collation, then the service name, then `BarberServiceId` as the final tie-breaker.
  Catalogue order rather than alphabetical is deliberate: the catalogue is the showcase's own
  order, a client looks for a familiar service in it, services of one direction stand together,
  and the headings read top to bottom as groups; an alphabetical list would scatter one direction
  across the section. The sort copies the input and returns a new list, so the caller's order is
  never mutated, and the full tie-breaking makes the price list independent of the API's row
  order — it cannot jump between two reads of the same profile. The rows of the «Свободное время»
  service filter keep the API order: the filter and the price list share the same
  `BarberServiceOption` instances, so only the card list is re-ordered, exactly as the web keeps the
  options of its slot select in API order while its card sorts. The cabinet's list keeps its API
  order, matching
  `barber-profile-services.tsx`, and keeps hidden services in their groups; hidden services stay
  out of the public price list. The port mirrors
  `frontend/src/lib/barber-services-order.ts` (`sortBarberServices`) and the web's
  `barber-services.tsx`; the grouping takes the shape of `groupHairServices` from
  `frontend/src/lib/service-groups.ts` — a heading per specialization — but keeps the list's own
  order instead of its alphabetical group order. No new API call, package or localization key
  enters the app. Tests add 12 cases (1719 total): the catalogue order over the API one, the
  unknown category last, the specialization grouping and the Russian collation, the name and `BarberServiceId`
  tie-breakers, the non-mutating sort, the card's sorted price list with the slot picker kept in
  API order, the category badge on the card and in the cabinet, and both grouping builders —
  headings in first-appearance order, rows kept in source order, interleaved services collected
  under one heading, the blank-specialization tail, and the cabinet's hidden services in API order.
- **The card's «Услуга» filter is grouped by specialization on its own screen.** MAUI's `Picker` has
  no `<optgroup>`, so «Свободное время» no longer holds a native select: the field is a 44 pt
  `Border` showing `ServiceFieldText` — the selected service's name, or «Любая услуга» before any
  choice, where the old `Picker` looked empty — and a tap opens the `barber-card-service-select`
  Shell page over the card. The page receives the `BarberCardViewModel` as a route object, so a row
  calls `SelectServiceAsync` (the same code the removed `Picker` handler used, so the slots are
  re-requested with the new `hairServiceId`) and pops; the back gesture changes nothing, and the
  card stays on the stack, so its date, salon and selected slot survive the return. «Любая услуга»
  sits above the groups and is `ServiceOptions[0]`, not a fresh instance: `SelectServiceAsync`
  compares by reference and ignores `null`. The groups reproduce `groupBarberServices` from
  `frontend/src/lib/barber-service-groups.ts` (web PR #206): alphabetical by specialization name in
  the Russian collation, specialization id as the tiebreaker, API order inside a group, and a
  trailing «Прочие услуги» group for services without a specialization;
  `BarberServiceFilterGroups.Build` is a pure function that skips the synthetic «Любая услуга» and
  never mutates its input. Inactive services never reach it, because `ApplyProfile` already filters
  `IsActive`. «Услуга», «Любая услуга» and «Прочие услуги» already existed, so no new key, colour,
  font, radius or package enters the app. Tests add 15 cases (1782 total): the pure
  grouping (alphabetical order, a name tie broken by id, same names on different specializations,
  API order inside a group, the «Любая услуга» skip, the blank-specialization tail, an empty input
  and a non-mutating build), the field text before and after a choice, the selection that
  re-requests slots with the new `hairServiceId`, the «Любая услуга» that drops it, the reload that
  rebuilds the groups and resets the choice, and the inactive service kept out of the groups.
- **The card is pre-filled from the executed search — with the day, the time and the service only.**
  A tap on a search result now opens `barber?id={id}&prefill={encoded}`, where the single
  URL-escaped parameter is `yyyy-MM-dd~HH:mm~<guid>` (`Core/Search/BookingPrefill`): the three
  values are taken from `_appliedFilters`, the filters that actually produced the visible page, so
  a form edited after «Найти» is not inherited. The city, the specialization, the additional
  service and the establishment type are deliberately left behind, and the salon is still the
  primary one: the card does not choose a place for the client. The persisted-search JSON
  (`SearchStateCodec`/`SavedSearch`) is unchanged and is not used as the route: it carries all
  seven filters, the coordinates and the moment, which is exactly what must not travel. After the
  profile arrives, `ApplyProfile` seeds the shown day (the carried date only if it is real, not
  before the salon's today and inside the 30-day horizon; otherwise the salon's today), the
  selected service (the carried id only if the master has it active; otherwise «Любая услуга»)
  and remembers the carried time for the first slot response. That response selects a slot exactly
  as a manual tap would: the exact time if free, else the earliest later slot, else the first slot
  of the day; an empty grid selects nothing and keeps the existing empty state, and «Любая услуга»
  selects nothing because the server returns no `barberServiceId`. The prefill is one-shot: it is
  consumed when the first profile is laid out, the time target is cleared before the first slots
  request, and `SetBookingPrefill` refuses a second call once the card has started loading — so a changed
  date, service or salon, a manual slot, a retry after a failed grid, a return from the Shell back
  stack (which may re-apply route parameters) and a later opening from favourites or a deep link
  do not resurrect it; a card with no `prefill` behaves exactly as before. No new API call, backend
  change, package, string or colour enters the app. Tests add 44 cases (2464 total): the route
  encoding and parsing (empty, partial, invalid date and time, unknown and malformed service, URL
  escaping), `FromFilters` carrying only the three values, date resolution (past, beyond horizon,
  missing), the slot rule (exact, later, first, empty, unsorted, salon zone, unknown zone), and the
  card's prefill (exact/later/first selected through the same `ApplySlotSelection` as a tap, the
  ready booking panel, the empty grid, unknown and inactive service fallbacks, past date, partial
  prefill without time, apply-once across a manual choice and re-entry, a failed grid retried
  without re-selecting, and the empty prefill keeping the old defaults).
- **A specialization is derived from the services, not managed on its own.** Neither client has
  a «Специализации» block any more: the web cabinet's card was removed together with its
  add/remove control, and the phone's read-only card is gone too, so the price list is the only
  place where a master sees the directions. When the master adds a catalogue service, the editor
  first attaches the service's
  `SpecializationId` if the profile does not have it (`POST …/specializations`), then adds the
  service; a `duplicate` answer counts as already attached, while any other failure keeps the
  service out of the price list, so a service can never be listed under a missing tag. The
  profile's specialization ids travel into the editor with the route, so an attached tag is not
  posted twice, and the duplicate path also covers a tag added from another device. The profile
  section does not read the specialization catalogue at all: the `Specializations` collection in
  the cabinet ViewModel exists only for those editor ids. Tests cover the attach path (attaching a
  new tag, skipping an attached one, the duplicate answer and a failed attach that leaves the
  price list unchanged).
  The price list also drives the tags back: after «Скрыть»,
  «Вернуть» and the return from «Добавить услугу» the section re-reads the card, compares its tags
  with the active services and removes a tag whose last active service is gone or adds a tag of a
  newly active service (`removeSpecialization.notFound` and `addSpecialization.duplicate` count as
  already done). Hidden rows do not hold a tag — otherwise hiding the last service would never
  remove it — while a tag with no service rows at all is left alone: the API may still return one
  (added before the block was removed or by another client), and neither client can recreate it by
  hand. The comparison is `BarberSpecializationSync`, a pure set difference;
  a sync failure does not undo the service change and shows its own line, and a failed call is
  retried by the next service action. Tests add 19 cases (1761 total): the pure difference
  (active-only, the hidden-row removal, the manual-tag exemption, empty ids, repeated services and
  first-appearance order), the hide/restore/add round trips in the section, and the duplicate and
  failure paths.
- **Search filters are the web's seven, with touch adaptations.** City, date and time,
  specialization, hair service, the additional-service substring and the establishment type travel
  in one request, only on «Найти», and the catalogs for the two selects come from
  `GET api/specializations` and `GET api/hair-services`. The establishment type is a native
  `Picker` with a 12 pt muted caption — one field like «Дата». «Любой тип» comes first, then the
  four formats in the web's `SALON_TYPE_ORDER`; the selected format's hint sits under the field.
  The list is local, so the field stays enabled while the catalogs load or fail. «Любой тип»
  sends no parameter; a format sends `salonType` as the enum name (`Barbershop`), which the server
  accepts for those four values, answers an unknown value with
  `400 barberSearch.salonType.invalid`, and matches a barber when any of his public salons (not
  necessarily the primary one) has that format. The date is a native `DatePicker` whose tap opens the
  platform calendar, like the web's `<input type="date">`; `Date = null` is «Любая дата», because
  MAUI 10's `DatePicker` accepts a nullable date and renders an empty field — so the old 32-item
  `Picker` workaround for the optional filter is gone. The calendar is bounded below by the device's
  today and above by the 30-day booking horizon (today + 30 days): the web does not bound the date
  input, but a farther day has no bookable slots. A «×» button in the field clears the filter back
  to «Любая дата», and the selected date's text is drawn by the native picker, so it follows the
  device language like the calendar itself. The time is a native `TimePicker` whose nullable
  `Time` works the same way as the nullable `DatePicker.Date` in MAUI 10: `null` renders an empty
  field, the muted «Любое время» label sits underneath it, and a «×» clears the filter. Picking a
  time while the date is empty fills in the device's today (visible and editable, so the person can
  move it to tomorrow), and the date's «×» clears the time too — a time never travels without a
  day; the time's «×» leaves the date alone. `date` + `time` go to `GET api/barbers` as
  `yyyy-MM-dd` and invariant `HH:mm`, `time` without a date is never sent, and the server interprets
  the pair in the salon's timezone, keeping only barbers with a free window at that moment
  (schedule, time off, buffer, bookings). The `language` parameter is gone from the search request,
  and the language filter is gone from the form; languages remain on the master card. The
  additional-service field still has no `<datalist>` suggestions, because there is no native
  equivalent and the filter itself is free text; that field is the remaining touch adaptation,
  recorded here instead of being left as a silent omission.
- **The «Услуга» filter is grouped by specialization on its own screen.** The web renders the
  catalogue as `<optgroup>`s; MAUI's `Picker` has no grouping, so the phone leaves the flat native
  select out of the search form: the field is a 44 pt `Border` showing `HairServiceFieldText`, and a
  tap opens the `hair-service-select` Shell page over the «Поиск» stack. The page receives the same
  `SearchViewModel` as a route object, so a row applies the filter immediately and pops, while the
  back gesture changes nothing. «Любая услуга» sits above the groups rather than inside one — it is
  the absence of a filter, like the web's first ungrouped option — and the groups reproduce
  `groupHairServices` from `frontend/src/lib/service-groups.ts`: alphabetical by specialization name
  in the Russian collation (id as the tiebreaker), API order inside a group, no empty groups, and
  services whose specialization is missing from the public list stay selectable in a trailing
  «Прочие услуги» / «Other services» group. The selected specialization narrows the page to its own
  services, and a now-incompatible choice resets to «Любая услуга»; clearing the specialization
  restores every group and keeps the service — the web's `handleSpecializationChange`, so
  `specializationId` and `hairServiceId` can never contradict each other. The field stays visible
  while the whole catalogue has any service, as the web's `showHairServices` does, even when the
  narrowed list is empty. `SearchServiceGroups.Build` is a pure function, so the repeated layout
  needs no request, and the ViewModel keeps both raw catalogues and rebuilds the groups after either
  answer, which makes the parallel load order irrelevant. Tests add 21 cases (1688 total): the pure
  grouping (alphabetical order, a name tie broken by id, the unknown tail, filtered mode, an empty
  catalogue), the narrowing and reset, the field text, the «Прочие услуги» translation, and the
  visible field over an empty narrowed list.
- **The «Специализация» filter is grouped by category on its own screen.** The web renders the
  catalogue as `<optgroup>`s, so the phone leaves the flat native `Picker` out of the search form
  for the same reason as «Услуга»: the field is a 44 pt `Border` showing `SpecializationFieldText`,
  and a tap opens the `specialization-select` Shell page over the «Поиск» stack. The page receives
  the same `SearchViewModel` as a route object, so a row applies the filter immediately and pops,
  while the back gesture changes nothing. «Любая специализация» sits above the groups rather than
  inside one — it is the absence of a filter (`SelectSpecialization(null)`), not a category — and
  the groups reproduce `groupSpecializations` from
  `frontend/src/lib/specialization-groups.ts`: the catalogue order of the web's
  `SERVICE_CATEGORY_ORDER` (Haircut, Beard, Coloring, Styling, HairTreatment, Other), API order
  inside a group, and no empty groups. Group titles reuse `BarberProfileText.CategoryText`, so
  «Стрижка» / «Борода» / «Окрашивание» / «Укладка» / «Уход» / «Другое» are the cabinet's existing
  localization keys and follow the interface language. `SearchSpecializationGroups.Build` is a pure
  function, so re-laying out the same answer needs no request, and the ViewModel keeps the raw
  specialization catalogue for the service groups. Tests add 9 cases (1697 total): the pure
  grouping (catalogue order over API order, API order inside a category, omitted empty categories,
  all six Russian titles, the English title path), the field text, and `SelectSpecialization` both
  for a row (the request carries its `SpecializationId`) and for `null` (no filter is sent).
- **The search reads the device position, and the server puts the nearest first.** When the
  «Поиск» tab first appears, the screen asks for the location permission and reads the position
  with `GeolocationAccuracy.Medium` (a city block is enough for an order, and high accuracy costs
  battery and time), and sends the pair as optional `latitude`/`longitude` query parameters of the
  same `GET api/barbers` request — no second endpoint and no client-side re-sorting: the keyset page
  must stay ordered as it is returned. The server ranks by the distance to the barber's nearest
  active salon and returns `distanceKm`, so each row shows «850 м» / «1,2 км» next to the rating
  and the list says «Сначала ближайшие мастера»; without coordinates the order stays the web's
  rating one. The distance is a local flat approximation on the server, not a geodesic: at city
  distances the order is the same and the cost is one `sqrt` per row, which is recorded in
  `backend/AGENT.md`. The city filter and the distance order share one read (see the next bullet),
  so the permission is requested on the tab's first appearance, not on the first «Найти»: the city
  has to be visible before the person searches. A refusal or a missing GPS fix never blocks the
  search: the request goes out without coordinates, and the results section shows the reason with
  «Повторить», which resets the remembered attempt — a person may have allowed access in the phone
  settings. And the position is read once per screen (a successful fix lives as long as the page,
  a failed one is not retried by every «Найти»), because nobody moves across town between two
  searches and an Android permission dialog must not reappear on each tap. Android asks for
  `ACCESS_COARSE_LOCATION` and `ACCESS_FINE_LOCATION` (from 12 the person chooses the precision);
  iOS carries `NSLocationWhenInUseUsageDescription` with the Russian text, because the system
  dialog follows the device language while the interface defaults to Russian. The web has no
  geolocation at all, so this is a mobile-only feature with its own wording rather than a port.
- **The city filter fills itself from the position, and «Москва» is the fallback.** The same first
  read that orders the results by distance also reverse-geocodes the position
  (`Geocoding.Default.GetPlacemarksAsync`, capped at five seconds) and puts `Placemark.Locality`
  into the city field, normalized by `CityName.Normalize`: «г. Москва» becomes «Москва», because
  the server compares `Salon.City` exactly. Any failure — a denied permission, no GPS fix, a
  missing placemark, a geocoder timeout or error — writes «Москва», the product's default city;
  the causes are deliberately not distinguished here, unlike the sorting hint. The automatic value
  is remembered, so «Повторить» on the location hint replaces «Москва» with the real city once
  access is granted, while a city typed or picked from the suggestions is never overwritten. A
  programmatic fill suppresses the suggestion list, which would otherwise open by itself on
  launch. This is a deliberate deviation from the earlier decision to ask for the permission on
  the first «Найти»: the Search tab is the app's first tab, so the system dialog now appears at
  launch, and the field shows «Определяем геопозицию…» while the city is resolved. The city name
  comes back in the device language: the platform geocoder has no locale of its own while the
  product's salon cities are Russian, so a phone set to English can produce a name the exact-match
  filter does not know — recorded as a known limit rather than hidden. Tests add 26 cases (874
  total): the auto-fill on success and with a prefixed locality, the default city for a denied,
  unavailable, empty or failed geocoder, the user's own city kept, no suggestion request, the
  shared position read, «Повторить» replacing the default, and `CityName.Normalize` itself.
- **The city filter suggests cities while typing, and that suggestion endpoint became public.** The
  field asks `GET api/addresses/cities` after a 250 ms pause (the web's debounce), from two
  characters and for at most eight suggestions, and a chosen row replaces the text with the bare city
  name: the server compares `Salon.City` exactly, so «Екатеринбург» from a suggestion finds salons
  while «г. Екатеринбург» does not. The list is a `BindableLayout` of rows under the field instead of
  a web-style popup — MAUI has no native combobox, and a hand-built overlay over a scrolling form
  would cost more than it adds on a phone. Its state lives in `CitySuggestions`, owned by
  `SearchViewModel` the way «Отзывы» is owned by the card: still one ViewModel per screen, not a
  second `BindingContext`. Everything about it is silent on failure: 409 (suggestions off), 401, 429,
  5xx and a dead network only close the list, the field stays a plain input, and an empty answer shows
  the web's «Ничего не найдено.». Two consequences are mobile-only. The endpoint used to be
  `[Authorize]`d, which would have hidden suggestions on the app's main tab because the search works
  before sign-in; the cities action is now `[AllowAnonymous]` while address suggestions stay
  authenticated, and anonymous calls share the IP partition of the `addresses` limiter (60 a minute,
  after which the list simply does not open). And the app never keeps `providerId`: the search
  filters by the city string, while the provider token belongs to the web salon form's address
  suggestions.
- **The interface speaks Russian and English, and the web is the source of both.** The approach is
  the web's gettext one: the key is the Russian source string, and `Localization/messages/en.json` in
  Core holds the translation. `Loc.T("…")` in code and `{loc:Translate Key='…'}` in XAML cover every
  visible label, placeholder, dialog and error; formatting helpers take the culture from the chosen
  language (`ru-RU` / `en-GB`), so dates stay day-month, time stays 24-hour and the price is
  «2 400 ₽» / «RUB 2,400». The default is Russian, and the choice is stored in `Preferences` under
  `barbersearch.locale` — the web's key, but the phone's own storage. The web puts the switcher in
  the header; mobile has no header, so the compact RU/EN pair lives at the top of «Профиль», the only
  settings screen. Changing the language persists the choice and **rebuilds Shell from DI**: the
  pages and ViewModels are transient, so their strings are created again with the new language, and
  the app returns to «Профиль». This is the phone's equivalent of a page reload — the alternative,
  an event in every ViewModel, would be a second, fragile localization mechanism. Because pages are
  rebuilt, the singleton session subscriptions of `ProfilePage` and `BookingsPage` are attached on
  appearing and detached on disappearing. The English catalog follows the frontend glossary and
  wording, including the browser's `en-GB` conventions; an untranslated string stays Russian rather
  than turning into a key. One surface stays outside the catalog on purpose: the calendar drawn by
  the native date picker keeps the device language, as the browser-drawn calendar does on the web;
  every date the app formats itself is localized.
- **The theme is a device setting with its own switch, and it follows the system by default.** The
  web's `index.css` already carries a `.dark` palette but no toggle — frontend/AGENT.md §7.4 leaves
  the default open — so the phone is where the choice becomes reachable. `Colors.xaml` is unchanged:
  its light/`…Dark` pairs were the port's starting point and every use site already picked a side
  through `AppThemeBinding`. `ThemePreference` in Core (`System`/`Light`/`Dark`, stored as
  `system`/`light`/`dark`) and `PreferencesThemeStore` under `barbersearch.theme` hold the choice;
  `ThemeService` maps it to `Application.UserAppTheme`, so `AppThemeBinding` repaints the open pages
  in place. Unlike the language, changing the theme does **not** rebuild Shell: no string changes,
  only the palette, so the tab and its state stay where they are. The three-segment switcher sits
  next to the RU/EN pair at the top of «Профиль» and shares `SegmentButton`/`SegmentButtonSelected`
  with it; those styles are theme-aware, while the old code-behind painted the selected language
  with `Muted`/`Foreground` directly and would have kept the light shade after switching to dark.
  Android's system bars sit outside `AppThemeBinding`: `PlatformTheme` colours the window
  background and flips the icon appearance at startup (`MainActivity`) and on every
  `RequestedThemeChanged`. On API 24–34 it also sets `SetStatusBarColor`/`SetNavigationBarColor`;
  from Android 15 the bars are drawn edge-to-edge and those calls are ignored, so the window
  background shows through them. Shell pages put an `AppBarLayout` over the status bar, and MAUI's
  stock `MauiAppBarLayout` style paints it with an opaque `colorPrimary`, which hides that
  background and leaves the clock and icons unreadable;
  `Platforms/Android/Resources/values/styles.xml` overrides the style with a transparent background
  so the theme colour shows in both themes and after an in-app switch. The master cabinet hides the
  Shell nav bar and paints its own page background under the transparent status bar, so its clock
  and icons sit directly on the page; that is why the icon appearance had to be fixed, while the
  Shell's app bar is why the transparent override was needed. iOS takes the window's
  user-interface style from the same theme and needs no platform code.
- **The production stand is the default address; a local backend is a build flag.** The app names
  one address, and after the deploy that is `https://klipp.pro/` (`ProductionEndpoints` in Core): one
  origin behind Caddy, SPA at `/`, API at `/api`, TLS on the default port — so iOS needs no ATS
  exception and Play sees no cleartext. A local backend is opt-in via `-p:LocalBackend=true`, which
  defines a `LOCAL_BACKEND` compile constant rather than assembly metadata: metadata is read by
  reflection and can be trimmed away in Release, while both Debug and Release must be able to name
  either address. In that mode a physical phone reaches the dev backend through `adb reverse`, not
  through the machine's LAN address. The app has to name one address, and the machine's address is
  the one thing a phone does not know: `10.0.2.2` is the emulator's alias for the host and on a
  device it means the device itself. So the device build uses `localhost` and the port is forwarded
  over the cable (`adb reverse tcp:5243 tcp:5243`, `tcp:5173` for the site): it works on any network,
  needs no firewall rule and survives the machine changing its address. The LAN story is not dropped
  but moved behind a build parameter — `-p:DevApiHost=192.168.1.10`, written into the assembly as
  metadata and read in debug only — because a phone on the same Wi-Fi is a different topology, not a
  different default. `DevelopmentEndpoints` in Core owns the local rule and both local base
  addresses, so that rule is one tested function rather than two constants; the switch between the
  two worlds is a single `#if` in the composition root.
- **The reminder text is composed by the server, in Russian, and the channel is Android/FCM-first.**
  The channel carries nine events: seven for the customer and two for the master. The seven
  customer ones are the hour-before reminder (`booking.reminder`); the
  booking-creation event (`booking.created`), which the server sends both when the customer books a
  barber outside the app and when a barber books the customer; and five booking-change events —
  confirmation (`booking.confirmed`), cancellation (`booking.cancelled`), reschedule
  (`booking.rescheduled`), and a customer's own cancellation or reschedule made outside the app
  (`booking.cancelledByCustomer`, `booking.rescheduledByCustomer`). Silence follows the request
  surface, not the author: a customer's own create, cancel or reschedule from the app produces no
  push — the screen already confirmed the result, and a cancel or reschedule queues an email to the
  verified address instead — while the same action from the web does. Barber and admin actions
  always push, even
  with the `app` header. The app marks itself with `X-Client-Surface: app` on the create, cancel
  and reschedule requests; the backend treats a missing or unknown header as another surface and
  pushes, and never rejects the request over it. The two master events are
  `barber.booking.created` (a customer booked the barber on their own) and
  `barber.booking.cancelled` (a customer or an administrator cancelled); the barber's own create
  and cancel produce none, and the recipient is the profile owner, so an administrator's
  cancellation of a guest booking notifies the master too. The split is by event family, not by
  account role: the same app serves customers, masters and admins, and the backend never filters
  a recipient by `UserRole`. A master or an admin who books another master is that master's
  customer and receives all seven customer events on the same device, while the profile they own
  keeps receiving the two master events. The two barber-request decisions are a separate pair:
  `barberRequest.approved` reaches the applicant after an administrator approves the request (the
  role change revokes the applicant's sessions, so the text asks them to sign in again) and opens
  the «Профиль» tab, where the master cabinet lives after the next sign-in;
  `barberRequest.rejected` opens the barber-request screen so the reason is visible. Neither carries
  a `bookingId`. All eleven texts are composed by the
  server and all eleven reuse the same `reminders` channel and the same «Присылать напоминания»
  switch; the seven customer booking texts open «Записи», the two master texts open `barber-cabinet`
  (its default section — «Главная»), and the two decision texts open `//profile` and
  `barber-request` respectively. Switching reminders off unregisters the device, so
  while the switch is off the server cannot send any of them — the master events included; a
  separate toggle would need a second registration concept and is out of scope. The creation event
  arrives on the worker's next tick when it pushes, and a guest booking (no account) produces no
  customer creation event — an administrator's cancellation of a guest booking still notifies the
  master. The app never formats push text. FCM delivers a
  `notification` payload that Android shows
  even when the process is dead, so the title and body must exist before any app code runs; a data-only
  message with a background handler would be unreliable on modern Android and would add a second
  localization path. The server also owns the salon's IANA zone and the «сегодня»/«завтра» word, and
  `PushMessages` is covered byte-for-byte by backend tests. Russian is deliberate: the server stores
  no device locale, and customer-facing booking notifications follow the product's Russian wording
  (the app's RU/EN switch does not translate push). Android is the only implemented platform;
  `IosPushPermission`/`IosPushTokenProvider` are stubs that answer «disabled», so an iOS build pulls
  no Firebase, asks for no permission and shows no reminder row. APNs is a later slice — the shared
  token table already reserves `PushPlatform.Ios`.
- **Firebase is a local file, not a build input: no `google-services.json`, and the app builds
  without a Firebase project.** `Resources/Raw/push.json` is camelCase
  `{ enabled, projectId, applicationId, apiKey, senderId }`, where `applicationId` is the Firebase
  Android app id (`mobilesdk_app_id`, not the package name), `apiKey` is the Firebase web API key and
  `senderId` is the GCM/FCM sender id. `PushBootstrap.Initialize` reads the asset synchronously at
  startup and builds `FirebaseOptions` programmatically; the `reminders` channel is created later by
  `App`, after localization (see the next bullet). Absent, invalid, `enabled: false` or a blank field
  all become `PushOptions.Disabled`: no Firebase init, no permission prompt, no channel and no row
  in «Профиль». The file is ignored by `mobile/.gitignore` because the key and ids are per stand;
  the checked-in `push.example.json` documents the shape and is excluded from `MauiAsset`, so it
  never enters the APK. No `GoogleServicesJson` item exists, by design: the configuration must stay
  optional for the repository and CI.
- **`Xamarin.Firebase.Messaging` is pinned to 125.0.0.1 and referenced only by the Android target.**
  Newer 125.0.1+/125.1.x lift AndroidX, and restore fails with NU1608 — an error under
  `TreatWarningsAsErrors`; 125.1+ also marks the token APIs (`GetToken`, `OnNewToken`) obsolete,
  while `FcmPushTokenProvider` is built on them. 125.0.0.1 restores and builds clean, so the exact
  version is intentional, not a leftover. The `ItemGroup` is conditioned on the Android platform, so
  the iOS build references no Firebase package at all.
- **The device token is a lifecycle, not one registration call.** Registration runs on
  `TokenSession.SessionStarted` (only the signed-out → signed-in transition, not on every refresh),
  on `Window.Resumed` (covers a session restored from storage and every return to the foreground) and
  on FCM `OnNewToken` (reinstall, cleared data, token rotation). An explicit sign-out unregisters
  **before** the logout request (with a 5-second cap), not merely before `TokenSession.ClearAsync`:
  `POST unregister` needs the Bearer pair, and logout revokes it. A failed unregister keeps the
  persisted marker and is retried by the next ensure while the toggle is off; a later sign-in always
  re-POSTs the token, so it moves to the new user instead of staying with the old one. An expired
  session cannot send unregister at all, so its marker simply stays. Every call is swallowed and
  never blocks a screen: after login or profile load the registration is fire-and-forget, with
  `IsLoading`/`IsSigningIn` reset first, so the permission dialog and the FCM round-trip cannot hold
  the spinner or the «Входим…» button. A failed registration clears the marker; a transient failure
  (HTTP, timeout, cancellation) is `PushTokenStatus.TransientFailure`, while only the device-level
  `Unavailable` means «this phone cannot receive push». A session generation counter stops a
  late registration from writing the marker after sign-out. `IPushStateStore` keeps the choice and
  the last token under `barbersearch.push.enabled` / `barbersearch.push.token`, and an in-session
  token field prevents a second `POST` for the same token.
- **«Присылать напоминания» exists only when push is configured.** The row sits between the email
  card and «Личные данные» in «Профиль», is a global `Switch` with a 44 pt target, and is hidden
  entirely when `IsPushConfigured` is false. It is on by default (`IPushStateStore.IsEnabled` defaults
  to `true`). A denied permission shows «Уведомления выключены в настройках телефона. Разрешите их,
  чтобы получать напоминания.» with «Открыть настройки» and keeps the person's switch on; no Play
  services / no FCM token shows «Уведомления недоступны на этом устройстве». A transient network
  failure shows no hint at all — the next ensure retries. Switching off calls `SetEnabledAsync(false)`,
  which attempts to unregister the device and keeps the marker if the request fails, so the next
  ensure retries while the toggle is off. The switch and the `reminders` channel are shared with
  every booking event, none of which has a toggle of its own: switching reminders off stops every
  push the channel carries, the reminder, all eight booking events (six customer, two master) and
  the two barber-request decisions.
  The channel is `reminders`, importance `Default`; its
  visible name and description are localized keys «Напоминания» / «Напоминания о записях» and are
  created/updated by `App` **after** localization is initialized (not in `MauiProgram`), only when
  push is configured. Notifications use the monochrome lucide bell vector
  `Platforms/Android/Resources/drawable/notification_bell.xml` as the small icon, and the manifest
  sets `com.google.firebase.messaging.default_notification_icon` /
  `...default_notification_channel_id=reminders`, so a background notification shown by the system
  gets the same icon and channel. `POST_NOTIFICATIONS` is declared in the manifest and requested
  only after push is configured. A foreground message is posted locally (`AndroidNotifications`), a
  background one is shown by the system. A tap on any of the seven customer booking events opens the
  «Записи» tab via `//bookings`, a tap on either master event opens `barber-cabinet` instead
  (its default section — «Главная», not the «Записи» tab), the approval decision opens
  `//profile`, and the rejection decision opens `barber-request`. Cold start reads the extras in
  `MainActivity.OnCreate` **only when
  `savedInstanceState is null`** (a restored process must not jump tabs), warm start in
  `OnNewIntent` (`LaunchMode.SingleTop`), and the router waits for `Shell.Current`. There is no
  per-booking deep link because `GET api/bookings/{id}` does not exist and the list already shows
  the visit. Tests add 47 cases (624 total): options parsing and
  the `Disabled` fallback, the registrar lifecycle (session events and generations, token refresh,
  sign-out-before-logout ordering, failed-unregister retry, transient status, one `POST` per token),
  the API client (`204`, no body), payload parsing/routing and the «Профиль» toggle/status texts
  (including the rule that a transient failure shows no device hint). The booking-creation event
  adds two payload-routing cases, and the barber confirmation, cancellation and reschedule events
  add three more, which brought the suite to 842 tests. The two master events add three
  payload-routing cases (`TryParse_BarberBookingCreatedExtras_OpensCabinet`,
  `TryParse_BarberBookingCancelledExtras_OpensCabinet`, and
  `Route_EveryCustomerType_OpensBookingsTab`, which keeps all seven customer types on
  `//bookings`), and the suite now stands at 1492 tests. iOS compiles after an iOS
  `PlatformTheme` no-op partial and the CA1711 suppressions: one explicit line in the existing
  `[src/BarberSearch.Mobile/Platforms/**/*.cs]` section (the MAUI-mandated `AppDelegate` and
  `AndroidPushPermission` names) plus the pointwise `IPushPermission.cs` entry. No real FCM delivery
  was exercised because there is no Firebase project. The production backend stays `Push:Enabled=false`
  until `/privacy` is amended and `PrivacyPolicy.Version` is bumped (`backend/AGENT.md` §20.9); a
  build without `push.json` sends nothing anywhere.

- **The «Профиль» tab runs one typographic step above the rest of the app.** Screen title 22, card
  title / person name 18, body 16, meta 14 — exactly one step up the same 12/14/16/18/20 scale, no
  new size or font. The smallest text in the product (email verification status, role, reminder
  caption) lives on that tab, and the tab exists to read one's own account data; other pages keep
  the default body of 14. This is a deliberate deviation from the web's text-xs/text-sm pairing on
  that page, recorded here rather than left silent. The load-failure message is the one exception:
  its headline stays 16 and its reason 14, the app-wide pair, so the same «Не удалось загрузить …»
  reads the same size on «Записи» and «Профиль».

- **A rejected field is explained under that field, not by the form's generic failure.** The
  personal-details form already mapped `user.updateProfile.firstName` and `.lastName` to their
  fields, but an invalid phone fell through to «Не удалось сохранить профиль.» — a sentence that
  names neither the field nor the rule. The phone stays optional and the server remains the only
  authority on its format (`PhoneNumber` in the domain owns the Russian-mobile rule and its tests),
  yet `400 user.updateProfile.phoneNumber` now puts «Похоже, в номере опечатка. Нужен российский
  мобильный номер, например +7 900 000-00-00.» under the phone input, with no form-level text;
  editing the field clears it, as it does for the two names. One `400` can carry several field
  codes, so every matching field is filled from the same answer instead of the first one only
  (the form used to return after the first name code). The web counterpart still shows the generic
  line, because its form maps only the two name codes; this is a deliberate deviation from §8,
  recorded here rather than left silent.

- **The guest phone in «Записать клиента» gets the country code while typing, and its rejection
  belongs to the field.** The form used to accept any string in «Новый клиент» and the domain only
  checked that the guest phone was non-empty and ≤32 characters, so a city, foreign or truncated
  number became a booking. `Booking` now validates the same way the profile does — through the
  shared `PhoneNumber` value object — and answers `400 booking.create.guestPhone`; this is the
  backend rule for both clients, while the phone-side UX is the mobile part. `PhoneInput` in Core
  adds the code to a value that arrives without it (`EnsureCountryCode`): `9991234567` becomes
  `+79991234567`, the local `8 (999) 123-45-67` becomes `+7 (999) 123-45-67`, `7 999…` gets the
  missing `+`, and a number that already begins with `+` is not reformatted, so editing digits in
  the middle does not move the cursor. The field itself no longer relies on that rule: it locks the
  `+79` skeleton and drops separators, which is the next bullet. `GuestPhoneInvalid` on `BarberBookingCreateFailure` puts the
  profile's «Похоже, в номере опечатка…» under the field instead of the form-level «Не удалось
  записать клиента.», and the next keystroke clears it. No new catalog key: both texts already
  existed for «Личные данные».

- **The mobile phone field locks the `+79` skeleton; the web field has no mask.** The web's
  «Телефон» is a plain text input validated only on submit, so a half-typed number sits in the
  form until the person presses «Записать». On a phone the entry cannot hold anything but the
  beginning of a valid Russian mobile: `PhoneInput.NormalizeMobile` takes the ASCII digits,
  drops the country `7`/`8` and the mandatory first `9`, keeps the next nine digits and renders
  `+79` plus them. The prefix is therefore not deletable — an empty value normalizes back to
  `+79` — and separators are deliberately dropped, because the field is a plain `Entry` with a
  telephone keyboard and a mask would only fight the caret. `PhonePrefixBehavior` fills `+79`
  when the field receives focus, applies the rule on every `TextChanged` of the focused field,
  recomputes the caret by the digits to its left and restores it through `Dispatcher.Dispatch`
  after each rewrite, and refuses to leave the caret inside `+79`. Blurring a field that holds
  only the prefix clears it, so an untouched «Телефон» looks as before — the grey placeholder
  `+79000000000` — and the skeleton appears only while the cursor is in the field; the value that
  reaches the ViewModel is canonical (`+79991234567`), which is what the backend `PhoneNumber`
  rule accepts.
  «Личные данные» and «Создать салон» use the same field instead of their own copy: the `Entry`
  carries `PhonePrefixBehavior`, the ViewModel adds the code with `PhoneInput.EnsureCountryCode`,
  and the optional number is checked before submitting by the domain `PhoneNumber`. A started but
  incomplete number therefore stays in the form — the same «Похоже, в номере опечатка…» line
  appears under it without a request — while `400 salon.phoneNumber` or
  `400 user.updateProfile.phoneNumber` fills that line from the server answer if a rule the domain
  does not know rejects it. The prefix alone is not a phone in either optional form:
  `OptionalPhone` in the salon and the profile's save ask `PhoneInput.HasNationalDigits` and send
  `null`. The explanation text now lives once in `PhoneInputText` for the profile, the
  guest and the salon instead of three copies.
  A field holding only the prefix is not a filled phone: `HasGuestContacts` asks
  `PhoneInput.HasNationalDigits`, so «Записать» stays disabled. Tests add 41 cases: the
  normalizer table (empty, `+7`, national, local `8`, formatted and pasted numbers, the prefix
  alone, a letter, an over-long paste), its idempotency, the prefix-only detection and the
  ViewModel's disabled/enabled `CanSubmit`; five salon cases (the code added while typing, the
  incomplete number, the valid number, the prefix-only phone and the server code) and six
  profile cases (the code added while typing, the incomplete number rejected before a request,
  the prefix-only phone that still sends `null` and does not make the form dirty) bring the suite
  to 1665, and the old 32-character limit case now uses a genuinely over-long value.

- **A failed read retries itself while the screen is visible, and «Повторить» stays as «retry now».**
  On a phone a manual retry asks the person to notice the failure, guess when the network came back
  and tap again for every attempt — nobody does that. The «Записи» tab had already chosen the
  automatic side (a silent 30-second refresh, no «Обновить» button, see above), and the retry button
  was the last place where the product asked to be poked. The mechanism started as a pilot on three
  screens and is now on every read in the product: the search results and the search catalogs, the
  first page and the next page of «Записи», the first page and the next page of «Мои отзывы», the
  barber card's profile-with-slots and its reviews, the «Профиль» hub, «Личные данные»,
  «Безопасность», and the slots grid of the reschedule screen. Only reads. Writes — booking, cancel,
  reschedule submit, review submit, edit and delete, profile and email save, sign-in and registration,
  password change, the reminder switch — keep their «Повторить» untouched: after a failure their
  outcome is unknown, and a silent repeat could book twice or hide a refusal the person must see. City
  suggestions are the one read outside the rule on purpose: they are a limiter and an input aid, not
  an answer, and they already stay silent on every failure.
  The decision lives in Core. `ApiFailureClassifier` turns an exception into `ApiFailureKind`:
  `Transport` — no answer at all (DNS, TCP, TLS, a dropped connection, and the 30-second
  `HttpClient.Timeout`, which arrives as a `TaskCanceledException` and used to be swallowed by
  `catch (OperationCanceledException)` as a cancellation, so the person saw nothing);
  `RetryableServer` — the server answered 5xx, 408 or 429; `Terminal` — 400/401/403/404/409 and
  anything unknown, where a repeat only repeats the refusal; `None` — a real cancellation, which is
  not an error and shows no message. `AutoRetryLoop` waits 1, 2, 4, 8, 15 and 30 seconds, repeats the
  last interval, and stops on success, on a terminal answer, or when the screen leaves. The loop is
  armed by `StartAutoRetry` and disarmed by `StopAutoRetry` from the page — `PageVisibility` for every
  new page (appearing plus `Window.Stopped`/`Resumed`), the tab's own `_isVisible` plumbing for
  «Записи», which already stopped its timers in the background — so a request is never made from a
  hidden window, and an attempt that was already waiting is cancelled on the way out. The loop
  deliberately keeps the caller's context instead of `ConfigureAwait(false)`: an attempt is
  ViewModel code that updates bindings, and a continuation on a pool thread would repaint from a
  foreign thread.
  A screen with two independent reads arms two loops, one per read: «Записи» (first page and next
  page), the search (results and catalogs) and the barber card (profile-with-slots and reviews). The
  loops never arm each other — a broken catalog list is no reason to re-run the search, and a failed
  review page is no reason to re-read the profile. The reviews loop is owned by the card but lives on
  the section, which has no lifecycle and no binding context of its own: the card arms it, and the
  failure it reports back is the heaviest of the attempt, so a profile that recovered in the same
  attempt cannot stop the retry of reviews that did not.
  The button keeps its wording and its place where it remains: it stops the loop, loads at once and
  restarts the loop only if the new failure is retryable again — it cannot arm a page that has
  already left. While the loop runs, the card keeps its title, its reason and, where it still has
  one, its button, and adds one muted line, «Пробуем снова…» (the only new catalog key), so the
  screen says the app is working instead of looking frozen. The cabinet's read error cards carry no
  such button: every cabinet read that shows an error card also arms the loop while its section is
  visible, so a manual tap would only duplicate a retry already running. A silent attempt also has to
  keep what is already shown: «Записи» gets `FirstPageMode.Retry`, which does not clear the message
  until the answer — the old silent mode blanked the card into an empty screen for the length of
  every request — and neither the rows nor the reason are erased by a failed attempt. This is a
  deliberate deviation from §8, where the web only retries on a click, recorded here rather than
  left as an omission; the remaining «Повторить» buttons keep their behaviour where they are the
  write paths or the reads that arm no loop (the service editor's hair-service catalogue). The
  cabinet rows and the «Записи» footer carry no such button: a failed action leaves only the reason
  in its row, and in «История» a failed next page is retried by «Дальше» (the cabinet section
  spells both out).
  Two more rules keep a silent attempt honest. A retry repeats the request that failed rather than a
  fresh one built from the form or from the screen: the search remembers the filters of the failed
  attempt, coordinates included, because they are attached after the form is read — so a field edited
  while the error card is up still waits for «Найти»; a load-more retry keeps the cursor and the tab
  that failed, and an id already in the list is not appended a second time, so a repeat cannot
  duplicate or reorder rows; the reviews paginator keeps the page number and its cursor, and a
  successful retry stays on that page instead of skipping ahead; the reschedule slots keep the date
  that failed, not the one picked since; the catalogs keep which of the two requests failed, and a
  retry asks only for that one, because a partial success is not thrown away; the profile reads carry
  no parameters at all, so there is nothing to rebuild. And a silent attempt never repaints the
  failure as a loading screen: the reason, the rows and the button stay until the answer. That is why
  the barber card needed a silent mode of its own and «Записи» a `FirstPageMode.Retry`: a load that
  clears its error text and flips its spinner at the start of an attempt makes the whole block with
  «Повторить» vanish between attempts, and a cancelled attempt that never restores the text leaves
  the card blank with nothing to press.
  Two screens needed a rule of their own. The reviews paginator reuses the «Дальше» button and only
  its «Повторить» text on failure: `CanGoNext` is `HasPageError || NextCursor is not null`, so the
  same button means "next", "retry this page" and "next again" without gaining a second control. The
  «Профиль» hub stops its loop before every push into a child screen (`EditProfile`, `Reviews`,
  `Security`, `Register`, `ForgotPassword`), because Shell does not raise `OnDisappearing` for a push:
  without the stop the loop would keep polling the network under the pushed page. Catalog `429` is
  the one place where `RetryableServer` is not retried: the rate-limit text stays and the loop does
  not start, while every other read keeps `429` retryable with its own text.
  «Записи» needed one more rule, found on the phone rather than in a test: its list waits for
  `GET api/auth/me`, and a cold start without a network failed that read before the list was ever
  requested — the loop then had no user id to retry with, so the screen froze on «Повторить» while
  every other screen healed itself. A failed `/me` is therefore a read like any other: it starts the
  loop on its own (the `/me` kind is remembered separately from the list kind, so a stale list
  failure cannot arm it), and a retry asks for `/me` first and only then for the first page of the
  tab that is active when the answer arrives. A `401` from `/me` still ends the session, and a
  terminal one never arms. The lesson worth keeping: an automatic retry must own every read its
  screen needs to show data, not only the read that produces the rows.
  A `401` still ends the session, a terminal answer stops the loop instead of spinning on a refusal,
  and a real cancellation shows nothing. Tests add 126 cases (837 total): the classifier and the loop
  themselves, and per screen the retry-until-success, the terminal refusal that never starts the loop,
  the stop on leaving, the button that loads at once and restarts only on a new retryable failure, the
  failed silent attempt that keeps what is shown, the timeout that finally shows «Нет связи с
  сервером…», the retry that outlives a form edit or a tab switch, the two loops that never arm each
  other, the cold start whose `/me` read fails before the list is ever asked for, and the «Пробуем
  снова…» line that follows the loop state.

- **«Стать мастером» is a quiet row in the account hub, and only a customer sees it.** The row sits
  under the person card, before the block that reports a failed silent profile refresh — and it is a
  `Border` card-row (1 pt `Border`, radius 10, `MinimumHeightRequest` 56, the scissors in a `Muted`
  circle 36, the title and a chevron, the whole row tappable) rather than a filled `Primary` button:
  a filled button in that place would compete with «Выйти» and «Личные данные», which are the hub's
  real actions, while becoming a master is an application that grants nothing yet. The row is drawn
  only when the profile is loaded and the role is `UserRole.Customer` (`CanRequestBarberRole`). A
  barber and an administrator already hold the role, `POST api/barber-requests` would answer them
  `403`, and an interface that offers an action the server forbids teaches the person to expect a
  refusal.
  `BarberRequestTitle` is the request's state rather than a permanent action label: while there is
  no request it says «Стать мастером», then «Заявка на рассмотрении», «Заявка отклонена» or
  «Заявка одобрена». A row that kept saying «Стать мастером» would leave a person who already
  applied with no sign that the application exists, and this row is the only entry into the request
  page — the page carries the details, so the row has to carry the status. A rejected request keeps
  the row as the way back into the form, and an approved one ends in «Выйти и войти снова» instead
  of a silent reload: approval changes the role, the server rotates `SecurityStamp` and revokes every
  refresh token, so the pair the app holds is dead the moment the administrator decides, and only a
  new sign-in shows the new role.
  The state itself comes from `GET api/barber-requests/mine`, read quietly after the profile and only
  for a customer, on a second `AutoRetryLoop` of the hub's own — the same rule as «Записи»: the two
  loops never arm each other, and a failed `mine` is no reason to re-read the profile.
  `request: null` is the ordinary "no request yet", not an error and not a state to hide. A failure
  of this read neither hides the row nor blocks the hub: the title falls back to «Стать мастером»,
  the loop repeats while the tab is visible, and a tap still opens the page. The row is a hint, not
  the record — the page reads the same `mine` with its own loop and shows the actual request — and
  hiding it on a failed read would remove the only way into that page and into an application that
  already exists. Signing out clears the request state together with the profile, so the next
  account never inherits the previous title, and the push into «Стать мастером» stops the hub's
  loops first, like every other push into a child screen.
  The page is native — `BarberRequestPage` on the `barber-request` route, pushed over the «Профиль»
  stack with the tab bar hidden — not the web's `/become-a-barber` opened in a browser. The app
  carries a Bearer pair while the site's page lives on a cookie session: in a browser the person
  would arrive signed out and would apply against an account the app is not showing, whereas the
  native page posts `POST api/barber-requests` with the token `AuthenticatedHttpHandler` has already
  attached, and needs no `X-CSRF-TOKEN`, because the antiforgery filter lets a bearer request
  through. The word on the screen is «мастер», English “professional” (the `GLOSSARY.md` entry
  «Мастер / Professional» at the git root), while the code and the domain keep `Barber`:
  `BarberRequest`, `BarberRequestResponse` and `api/barber-requests` are the role's name, not an
  interface string, while «барбер», «парикмахер» and «колорист» are specialisations: the role covers
  more than one trade, and the screens of this slice say «мастер» and never «барбер». Three
  neighbours are deliberately outside this slice: renaming
  the web page `/become-a-barber`, the barber cabinet, and translating the existing catalog from
  «Мастер» to “professional”. That last one is the recorded deviation rather than an oversight: 33
  lines of `Core/Localization/messages/en.json` still say “barber” (the first is «Мастер» →
  “Barber”), because that wording is spread over search, the card, bookings and reviews, and a
  handful of new strings must not rewrite the product's vocabulary in passing. Every string this
  slice adds is already “professional”.

- **The admin section is a role-gated drill-down, not a fifth tab.** The entry is a row in the
  «Профиль» hub, visible only when the profile's `Role` is `Admin`, with a red badge that is the sum
  of the pending queues from `GET api/admin/summary`. Admin is a rare role, and a fifth tab would
  spend a fifth of every other person's tab bar on it; the account hub is also where the role is
  already named, so it is where the person looks for it. The badge read is a second, silent request:
  its failure is not a profile error and is never retried, because a hint is not data — the row
  simply loses its number. The hub behind it (`Pages/AdminHubPage`, `AdminHubViewModel`) merges the
  web's `admin-rail.tsx` and `summary-screen.tsx` into one list, because on the web those two render
  the same numbers twice and a phone has no room for a rail plus a page about the rail. A row is a
  section: title, the queue stated in words, and the count as a badge. Wording the web puts in a
  hover tooltip (what the number means) is permanent text here — there is no hover, and the count
  alone would say nothing. An empty queue keeps its row: the section is still worth opening to see
  what was already decided. The badge caps at «99+», the web's `formatAdminBadgeCount` threshold.
- **The hub refreshes on appearance and has no timer.** The lists on «Записи» tick every 30 seconds
  because visits change under the person; a moderation queue only changes when somebody decides, and
  the return from a section is exactly that moment. So `OnAppearing` re-reads and the pull-to-refresh
  gesture repeats it, with no poller in between. One snapshot feeds every row, which is also why the
  web's two-pollers-disagree class of bug cannot appear here: the numbers come from one response, not
  from one response per section.
- **A decision is taken at the bottom of the screen, and a refusal costs two taps.** The web settles
  everything in modal dialogs (`*-dialog.tsx`) opened from a toolbar; a phone has no toolbar reach
  and a modal hides the record it is asking about. So the record fills the screen, and the decision
  lives in a fixed bottom bar: the primary action on the right, the destructive one on the left in
  secondary styling — the destructive action is never the easy thumb target. «Отклонить» / «Скрыть» /
  «Снять подтверждение» opens an inline panel above the bar with its own confirm, and that confirm
  stays disabled until a reason satisfies the server's own rule *where the server stores one* (photo
  and request rejections). Hiding a review and removing a verification take no reason at all, so
  their panel shows the consequence in words instead of a field: a field whose text goes nowhere
  promises a reader who will never read it. Two taps for a destructive action is the point, not
  friction to remove. After a successful decision the page pops back to the queue, whose
  `OnAppearing` refresh drops the resolved row — the section never keeps its own "changed" event.
- **The phone ports the moderation queues and the support inbox, not the whole section.** Reviews,
  photo pre-moderation (avatars and portfolio), profiles awaiting verification and requests to become
  a professional are the four moderation queues where an administrator's job is a decision on a
  record, and a decision fits a phone; «Обращения» adds the one queue where the job is a
  conversation — a reply, a close or a reopen. The rest stays web-only and is a recorded omission,
  not an oversight: the admin statistics (the section is charts and periods over history the API
  does not keep, read at a desk), the catalogue (hair services and specializations are data entry),
  salons (a form with address suggestions and working hours), and users, bookings and the audit log
  (reference data an administrator looks up while doing something else, with no decision of its
  own). The hub therefore lists five sections — Reviews, Photos, Masters, Requests, Support — and no
  "coming soon" rows.
- **The admin screens share one set of failure texts.** `Core/Api/Admin/AdminErrorText` holds the
  wording for network, rate limit, `403`, `401` and the per-action fallback, while the client screens
  each keep their own copy: an administrator moves between the five sections in one session, and
  five slightly different sentences for "no connection" would read as five different products.
- **One counter needs a colour of its own.** `Colors.xaml` gains `DestructiveSolidForeground`, white
  in both themes, for the digits on the solid badge. The web paints them with `text-white` on
  `bg-destructive-solid` (`admin-rail.tsx`), which is a utility rather than a token there; on the
  phone `PrimaryForeground` cannot stand in, because in the dark theme it is `#171717` and the badge
  keeps the same `#CE0000` in both themes. No other colour, font or radius enters the app with this
  slice.
- **A moderation preview is a request with credentials, not a URL.** `api/media/avatars` and
  `api/media/portfolio` serve an unapproved photo only to its owner and to an administrator, and
  answer `404` to everyone else; the browser sends cookies, so the web admin sees its queue. The
  platform image loader that `Image.Source="http://…"` uses sends no `Authorization`, so the first
  version of the photo queue rendered every card as a grey rectangle. The bytes are therefore read
  by the app: `Core/Api/Admin/AdminMediaApi` fetches them on the same bearer client as the queues,
  the row carries `ImageBytes`, and `Converters/ImageBytesConverter` builds the picture from memory.
  Three consequences are deliberate. The loader makes one attempt per image and arms no retry loop —
  a preview is decoration, not data. The card asks for `?size=md` instead of the largest variant,
  because the bytes now travel through the app rather than a CDN. And a failed fetch shows «Не удалось
  показать превью» instead of an empty box, since the grey placeholder alone cannot tell "still
  loading" from "the server refused".

- **The admin support inbox is the fifth hub section and a two-screen queue.** «Обращения» sits
  after «Заявки» (the web rail's order) and takes its badge from `summary.Support.AwaitingCount`,
  not from `hasUnread`: an open but unanswered request counts, a read-and-answered one does not.
  The list keeps the web's four filters (awaiting — the default, waiting, closed, all), the
  per-filter empty states and the «Сначала старые» / «Сначала новые» hint, but swaps the web pager
  for cursor infinite scroll; pull-to-refresh and a page-owned 30-second silent refresh re-read the
  first page, and opening a card marks the request read once when the detail reports `hasUnread`.
  The detail keeps the compact customer header above the chronological thread (the operator's
  name; a deleted administrator stays «Оператор») and pins the Close action in that header; once
  the request is closed the composer gives way to the closed notice and Reopen in the bottom area.
  The customer context and recent bookings are a collapsible view toggled from the header and
  collapsed by default, and the reply composer with the web's three templates stays at the bottom
  while the request is open; sending reuses one `clientMessageId` across retryable failures
  (network, `429`, `5xx`) so a retry cannot duplicate the message. A page-owned 12-second timer
  polls the open card. Recent bookings are read-only rows: the phone has no admin booking card,
  so the web's link has no target. The root files are `Core/Api/Admin/IAdminSupportApi.cs`,
  `AdminSupportApi.cs`, `AdminSupportErrors.cs`, `Core/Formatting/AdminSupportText.cs`, the two
  `AdminSupport*ViewModel` classes and the `AdminSupport*` items/helpers in `Core/ViewModels/Admin`,
  plus the hub, `AdminRoutes.Support`/`SupportRequest` and the `SupportRequests` plural key; DI
  registers the API client on the bearer handler and both ViewModels transient. All actions mirror
  the web API semantics: `401` returns to the sign-in gate and clears the pair, `403` is
  administrator-only, `404` is not found and `409` reloads the card. No new colour, font or package
  enters the app.

- **The cabinet is a row in «Профиль», not a fifth tab.** A barber is a rare role, and a fifth
  tab would spend a fifth of every other person's tab bar on it — the same trade the admin
  section makes (see the admin drill-down bullet above). The entry is a `Border` card-row under
  the person card: the scissors in a `Muted` circle 36, «Кабинет мастера», «Записи клиентов,
  расписание и прайс», a chevron, `MinimumHeightRequest` 56, the whole row tappable. It is drawn
  from `ProfileViewModel.IsBarber`, which is `Role == UserRole.Barber` of `GET api/users/me`, and
  it stays for a barber without a profile: the cabinet itself explains that the profile is
  missing and opens onboarding. The route is `barber-cabinet`, pushed over the «Профиль» stack
  with `Shell.TabBarIsVisible="False"`, so the back gesture returns to the hub and the entry
  keeps its place. A barber stays a customer in the other tabs; the cabinet adds a working
  surface, it does not replace «Записи» or «Мои отзывы».

- **Masters and administrators start on their working screen; customers start on «Поиск».** A
  role account more often opens the app for work than as a client, so a cold start with a restored
  session and a cached `Barber` or `Admin` profile opens `//profile/barber-cabinet` or
  `//profile/admin`, and a fresh sign-in or quick-sign-in unlock lands the same way from
  `GET api/users/me`; without a usable cached profile (offline after a quick-sign-in unlock, for
  example) it stays on the current screen instead of landing. `RoleLandingPlanner` and
  `RoleLandingRoutes` in Core own the rule; the cold-start decision reads only the local profile
  cache, so it is instant and works offline, and it runs on `Shell.Loaded`. After a session starts,
  navigation happens only while the current location is exactly the «Профиль» tab root. On a cold
  start a customer, an unknown role or no cached profile stays on «Поиск»; a push-notification tap
  keeps its own target, and resuming from the background or rebuilding Shell on a language change
  does not re-run the landing. The landing is only the initial screen: the account keeps its
  customer tabs, and «Профиль» stays reachable.

- **One screen with six sections, not six pages.** `BarberCabinetPage` owns the header — the
  master's identity block (avatar, name and working-day dot; see the header bullet below) and a
  44×44 bell with the unread badge — a fixed bottom bar of five primary tabs and the section
  area. The sections are `ContentView`s with their own `BindingContext`
  (`BarberHomeView`, `BarberBookingsView`, `BarberStatisticsView`, `BarberScheduleView`,
  `BarberSalonsView`, `BarberProfileView`), listed once in the page with their tab title, lucide
  icon and a DI factory; the first four entries build the bottom tabs, the fifth tab is «Ещё» and
  its menu lists only the sections the tabs do not carry — «Салоны» and «Профиль» — plus «Мой
  кабинет», so a section is one line and the five cells keep equal width.
  They implement one contract,
  `IBarberCabinetSection` — `Initialize(profileId)` once, `ActivateAsync` when shown and after
  every return from a child screen, `Deactivate` when hidden — because a `ContentView` has no
  page lifecycle of its own. `BarberStatisticsViewModel` joined the contract when its view became
  an inline section, so the same view serves both the section and the route page. Instances are
  resolved from DI on the first ready gate, not in the page constructor, and live until the page
  ends: switching is `IsVisible`, so the header, the bell and the scroll position of the other
  sections are not rebuilt. Shell routes remain for the screens that open over the cabinet — the
  create-booking form, reschedule, note, onboarding, notifications, the profile editor and the
  service editor — and for `barber-statistics`, now a thin wrapper around the statistics section's
  view for direct opening; those need their own back-stack entry and route parameters, while six
  section routes would each repeat the header and the tab bar, and would put a "destination" where
  the person sees a tab.
  `Deactivate` is called before every push: Shell does not raise `OnDisappearing` for a push,
  and a retry loop would otherwise keep polling under the child page; a `Pop` re-reads `/me` and
  reactivates the section, because the child screen may have changed what it shows.

- **«Главная» is the first section and the cabinet's landing screen.** The barber's phone is opened
  for work, so the cabinet opens on today rather than on a list: the
  section sits at index 0 of `_sections` and the shared `BarberCabinetSections` constants
  (`Home = 0`, `Bookings = 1`, `Statistics = 2`, `Schedule = 3`, `Salons = 4`, `Profile = 5`,
  `Count = 6`) keep that order in one place, and the notifications page and the
  `barber-statistics` route page use `BarberCabinetSections.Bookings` instead of a literal `0`.
  A barber already lands on
  `barber-cabinet` at launch and after sign-in (`RoleLandingRoutes`), and the page's `_activeIndex`
  starts at 0, so «Главная» is the first thing they see. There is no greeting and no short date:
  the master's identity (avatar, name and working-day dot) lives only in the cabinet header. The
  pending-review notice while `!IsVerified` is the only block above the date hero card, and its
  whole wrapper is hidden when there is no notice, so it leaves no empty gap; the profile read now
  only drives that notice. The top hero card is titled with the full device-local date from
  `TodayDateText` — a capitalised weekday and the date, «Воскресенье, 27 декабря» — and carries no
  «Сейчас» label. The hero card holds mutually exclusive
  loading, error and content states; the content shows the in-progress visit or the next one —
  status, remaining or countdown timing, the time range, the client and «service · salon» —
  otherwise «На сегодня всё» / «Следующих визитов нет», otherwise the compact empty-day template —
  «Свободный день», «0 визитов», the decorative time, the client placeholder and the hint.
  When the hero shows an in-progress visit and another visit remains today, a compact nested Card
  panel below the client and meta presents the next visit: the «Следующий визит» / «Next visit»
  label, the countdown, the time range, the client and «service · salon». It is visible only via
  `ShowNextVisit`, carries no gesture or navigation, and keeps the hero non-tappable.
  There is no «Ещё сегодня» preview and no second navigation action in the hero; the card itself is
  not tappable. The «Сегодня» card shows a donut of today's money: a neutral track and three
  segments for «Сделано» (Completed today, the sum of prices), «Осталось» (Pending/Confirmed
  today whose `EndAt` is still ahead, the sum of prices) and «Отмена» (Cancelled today, the sum
  of prices; NoShow is ignored), split by the three monetary shares, with the total in the
  middle. A legend beside the ring has three rows — a coloured dot, the label with its count
  (`Visits` for Done/Remaining, the `Cancellations` plural key for Cancelled) and the money —
  and wraps on narrow screens instead of truncating. The ring is decorative and excluded from
  the accessibility tree; the legend and centre total stay readable. The card has no tiles and no
  button: the removed «Открыть записи» no longer lives in «Сегодня», so reaching Bookings comes
  only from the «Требуют внимания» rows and the cabinet tab bar. The «Требуют внимания» block
  lists today's Pending bookings needing confirmation and today's Confirmed visits whose time has
  passed but are not closed; both rows lead to «Записи». A past
  Pending visit counts as pending, not as unclosed; Cancelled and NoShow never reach attention.
  Home reads both `upcoming` and `past` scopes with page size 50, follows cursors up to 20 pages per scope,
  deduplicates by id (the `upcoming` row wins) and runs the reads concurrently; a failure of either
  scope fails the whole load, with the same error and auto-retry states. The profile read stays
  concurrent and non-fatal: it now only drives the verification notice, so a failure keeps the
  previous verification state and never becomes an error, while only the bookings reads can fail
  the section because without them there is nothing to show. An empty day
  has no Completed, Pending, Confirmed or Cancelled booking (a day with only NoShow stays empty);
  a retryable failure arms its `AutoRetryLoop`
  (with «Пробуем снова…») only while the section is active; the first load shows a spinner, an
  empty day shows the compact visit template — «Свободный день» and «0 визитов» in its status
  row, a decorative «—:—» time, «Здесь появится ближайший клиент» and the
  «Запишите клиента, если он придёт без записи.» hint — and after a failed first load
  «Повторить» retries immediately. There is no offline cache for Home: the day is read live, and a
  stale day would be worse than none. Home no longer mirrors the «Записи» day feed: it also includes
  Completed visits and attention states the feed does not show.
  The «Записать клиента» button is the primary wide native button at the bottom of the section; it
  opens the existing create-booking page with the bookings section's ViewModel as its `owner` — the
  hidden «Записи» view is created first so the created visit has someone to announce itself to. The
  page's existing 30-second timer now refreshes whichever of Home and Bookings is active silently
  (and still stops for the cancel/no-show prompt), and the first-load skeleton has five cells
  instead of four so the real bar appears in place. The section adds no colour, font or package:
  `BarberHomeView` and `BarberHomeViewModel` (both transient in `MauiProgram`) use the existing
  tokens and helpers; the hero helpers live in `BarberCabinetText`, the date uses
  `SalonClock.FormatDateCapitalized`, and the tab keeps the `Controls/CabinetIcons.House` lucide
  `house` mark. The donut is `Controls/DayDonutView`, a `GraphicsView` with an `IDrawable`; its
  shares come from `DoneShare`/`RemainingShare`/`CancelledShare`, and its `Success`/`Primary`/
  `Destructive`/`Muted` tokens (light and dark pairs) arrive by `AppThemeBinding`, so a theme
  change repaints it without animation. Localization adds the hero labels, the «Следующий визит» →
  «Next visit» key, the `Cancellations` plural key and the `PendingBookings` key beside the
  existing Home keys; the legend reuses the existing «Сделано», «Осталось» and «Отмена» labels,
  and «Отмена» keeps its button translation «Cancel». The `IBarberCabinetSection` contract is
  unchanged. Tests then totalled 4760; the Android
  build with `-f net10.0-android` is 0 warnings / 0 errors.

- **«Главная» is compacted to fit without scrolling.** The whole day — the date, the hero visit
  with the nested next-visit card when `ShowNextVisit`, the «Сегодня» summary, the «Требуют
  внимания» block (its two rows when there are pending or unclosed visits, the placeholder
  otherwise) and the «Записать клиента» button — is compacted into the content viewport at the
  default font scale on the verified 411×914 pt phone; the outer `ScrollView` stays as a fallback
  for small screens and enlarged system fonts. The root stack uses 10 pt spacing and 8 pt bottom
  padding, and the verification notice shrinks to 10×8 padding at 11 pt. The hero card takes 12 pt
  padding with 8 pt inner and 6 pt visit spacing, a 16 pt date, 13 pt status, 26 pt time range,
  15 pt client and 12 pt meta; the nested next-visit card keeps its bindings and Card surface at
  10×8 padding, radius 10 and 4 pt inner spacing, with 11 pt label and timing, 16 pt time, 13 pt
  client and 11 pt meta. The «Сегодня» card takes 12 pt padding and 8 pt spacing, a 15 pt title, an
  84 pt donut and a 12 pt centre total in a 56 pt label; its legend is now one line per indicator
  — an 8 pt dot, the 12 pt label with its count and the right-aligned 14 pt money — with WordWrap
  so a 320 pt phone wraps instead of clipping. The attention block takes 10 pt padding, 6 pt
  spacing and a 15 pt title; its actionable rows keep the transparent overlay Button as the single
  accessible node and stay at least 48 pt without a fixed height, so a large font scale grows them
  instead of clipping. The CTA stays 48 pt at the end of the flow inside the ScrollView. That
  compaction was XAML-only: every binding, event handler, state, accessibility attribute and
  wording was unchanged then, and no colour, font family, asset, package or localization key
  entered the app at that point. The measurements below belong to that layout, on the 411×914 pt
  phone at the default font scale: the content (CTA and 8 pt bottom padding included) measures
  ≈615.6 pt with the next-visit card and ≈537.1 pt without it, inside a 712.8 pt content viewport;
  at 320 pt the labels wrap and the ScrollView reaches the CTA. The zero-state empty-hero template
  and the attention placeholder added later were not remeasured.

- **A loaded «Главная» always shows the full dashboard template, even for a master with no
  history.** A master without history saw an almost empty Home when the «Сегодня» summary and
  the «Требуют внимания» block disappeared on a day with no visits, so the loaded Home now keeps
  the whole template: `ShowDaySummary` and `ShowAttention` equal `ShowContent`, and
  `ShowAttentionPlaceholder` is true after the content loads when there are no pending or
  unclosed visits, while `ShowPendingAttention` and `ShowUnclosedAttention` still gate the two
  actionable rows. Numbers read as zeros — the «Сегодня» donut keeps its ring with a «0 ₽» total
  and zero legend counts — and empty positions become friendly placeholders: the empty-day hero
  (`ShowEmpty`) is a compact copy of the visit layout with `EmptyText` = «Свободный день»,
  `EmptyVisitsText` = «0 визитов», a decorative «—:—» time and
  `EmptyClientText` = «Здесь появится ближайший клиент». The attention placeholder is
  `AttentionPlaceholderTitle` = «Всё под контролем» and
  `AttentionPlaceholderText` = «Сейчас нет записей, требующих внимания.» with a green success
  dot; it is information, not an action, with no chevron, button, gesture or navigation. The
  «—:—» time and the success dot are decorative, excluded from the accessibility tree and
  input-transparent, while the visible labels stay readable. The hero reuses the existing visit
  structure and tokens and the placeholder is a `Card` inside the existing `Muted` block; no new
  colour, font family, asset, package or navigation event enters the app. The four new strings
  above are localization keys; the English catalog adds «Free day», «Your next client will
  appear here», «All clear» and «No bookings need attention right now.». `EmptyVisitsText` reuses
  the existing `Visits` plural and `EmptyHintText` is unchanged. Tests total 4761; the Android
  build with `-f net10.0-android -p:LocalBackend=true` is 0 warnings / 0 errors.

- **The cabinet keeps six sections behind a fixed bottom bar of five primary tabs, not a top
  segment strip or six Shell tabs.** The web cabinet keeps its navigation above the content, but on a phone
  that row sits at the top edge, out of thumb reach, while the cabinet is the barber's working
  screen between clients; the primary targets therefore live where the app's own AppShell tab bar
  is (§8.3). The bar is five equal shares: the first four sections — «Главная», «Записи»,
  «Статистика», «Расписание» — and «Ещё», whose menu holds the remaining two sections and the
  exit. That keeps six sections on a bar that is still readable at 320 pt, where six equal labels
  would cramp every one of them.
  The cabinet also stays one `barber-cabinet` route pushed over «Профиль» with the Shell tab bar
  hidden: six Shell destinations would repeat the header and the 44×44 bell and would turn a
  section into a top-level destination — the same trade as not making the cabinet
  a fifth tab (above). The bar is its own full-width last row on the page background, with a 1 pt
  hairline in the `Border` colour; each cell is 56 pt tall and the whole cell is the target, with
  a 24×24 mark (a lucide outline, or the three dots for «Ещё») in a 48×28 pill and a 12 pt label
  (`Geist`, the selected one `GeistSemiBold`) — the selected icon and label in
  `Primary` on a `PrimarySoft` pill, the unselected ones in `MutedForeground`, through
  `AppThemeBinding` and the `Selected`/`Unselected` visual states of the new
  `Controls/CabinetTab`, so a theme change repaints the bar without rebuilding it. The marks are
  the web nav's own `house` for «Главная», `calendar-check` for «Записи»,
  `CabinetIcons.Chart` (`chart-no-axes-column`) for «Статистика» and `calendar-clock` for
  «Расписание» (`Controls/CabinetIcons`); the More tab has no SVG path, because a path of three
  zero-length subpaths collapsed to one dot under `Aspect="Uniform"`. `Controls/CabinetTab.IsEllipsis`
  draws its three horizontal dots as separate `Ellipse`s on the same 24×24 canvas and gives them
  the same `Selected`/`Unselected` and theme colours as the other marks; the page sets that
  variant only on the More tab. The More menu reuses the section marks for its rows, where
  `map-pin` and `user-round` still stand for «Салоны» and «Профиль». A section is still one
  entry in the page's list — label, icon and DI factory — and both the tabs and the menu are
  built from it. Sections are still resolved from DI on first open and keep the
  `IBarberCabinetSection` lifecycle and their
  timers; the bar is shown only when `IsReady`, and the first-load skeleton occupies the same last
  row (hairline plus five 56 pt cells), so the real bar appears in place.
  `SafeAreaEdges="Container"` on the root grid keeps the bar above the Android navigation bar and
  the iOS home indicator. A transparent native `Button` fills the cell under the painted layer:
  the whole cell stays the target and the button is the one node in the accessible tree, with
  `SemanticProperties.Description` equal to the localized section title or
  `Loc.T("{0}, выбрано", title)` for the selected tab (the admin segment labels' wording); the
  visual layer is `InputTransparent` and `ExcludedWithChildren`, so the label is not read twice.
  The bar itself is XAML and MAUI event wiring only.

- **The cabinet hides the Shell navigation bar; its header is the master's identity and the bell,
  and «Мой кабинет» is now a row in the More menu, not a header pill.**
  `Shell.NavBarIsVisible="False"` removes the arrow and the duplicate «Кабинет мастера» title the
  bar added above the page; the visible title and subtitle are gone, and `ContentPage.Title` keeps
  «Кабинет мастера» as page metadata only. The header is one row: on the left an identity block — a
  round 44×44 avatar (photo, or `BarberHeaderInitials` when there is none), the master's display
  name and a 12×12 status dot at the avatar's bottom-right — and on the right the 44×44 bell with
  its unread badge, unchanged. The dot is green when today is a working day for the master in at
  least one salon and gray otherwise; it means only "today is a working day", not "inside working
  hours now". "Today" is computed in each salon's own timezone: a time off covering now makes every
  salon gray, a date exception overrides the weekly day, a missing weekly day is a day off, and the
  salon's `WorkingHours` (only when it has exactly seven rows) can close the day or leave no
  overlap with the master's window — the backend `SalonHoursFrame` rule; an unknown timezone, no
  schedule or no salons is gray. `BarberCabinetViewModel` reads the master's own profile
  (`IBarberProfileApi.GetOwnAsync`) and schedule (`IBarberScheduleApi.GetAsync`, window UTC today
  −1…+1 day) concurrently and best-effort after `/me` is ready: a failure never fails the gate,
  shows no error and arms no auto-retry, and the previous values are kept. Both `InitializeAsync`
  and `ReloadAsync` refresh them, so returning to the cabinet after the «Профиль» or «Расписание»
  edits updates the header. The block is hidden until `IsReady`. `BarberHeaderName` falls back to
  the `/me` email; `BarberHeaderAvatarUrl` is an absolute `MediaUrl.Resolve` plus
  `MediaUrl.Resize(..., "md")` URL (`HasBarberHeaderAvatar`); `WorkingDayStatusText` carries
  «Сегодня рабочий день» / «Сегодня выходной». Tapping the block switches to the existing
  «Профиль» section (`OnIdentityClicked` → `SelectSectionAsync(ProfileSectionIndex)`), not a pushed
  page. A transparent native `Button` covers the whole block (44 pt minimum); the visual layer is
  `InputTransparent` and `ExcludedWithChildren`, that button is the only accessible node, and its
  `SemanticProperties.Description` is `BarberHeaderAccessibilityText` (name and status). The two
  APIs, `TimeProvider` and `BarberSearchApiOptions`, are optional trailing constructor parameters,
  so existing calls keep working while DI supplies the registered services; the view-model tests
  cover the working-day rule, the email/initial fallback and the refresh on reload. The header adds
  no new colour, font or package; localization adds the two working-day keys and removes the old
  greeting keys («Здравствуйте», «Здравствуйте, {0}») and the old subtitle key («Записи,
  расписание, салоны и профиль — в одном месте.»). The old outlined «Мой кабинет» pill and its
  `house` mark (`Controls/HomeMark`) and the statistics round action and its mark
  (`Controls/ChartMark`) are gone; the exit moved into the More menu and statistics became the
  inline section. Tapping the «Мой кабинет» row stops the cabinet's timers and returns to «Мой
  кабинет» — the «Профиль» root under the cabinet — with a Shell pop (`GoToAsync("..")`); Android's
  system back still lands on the same screen. The source string «Мой кабинет» is translated as «My
  account» in the English catalog (the web wording) and the localization test asserts it. This is a
  recorded mobile-only adaptation of the web header and account menu.

- **«Ещё» opens an in-page menu above the bottom bar; the two remaining sections and the exit are
  reached from it.** The fifth tab toggles a custom scrim and a transparent, right-aligned panel
  above the bar, with no separator line, instead of pushing a page or raising a system action
  sheet: the bar stays visible and tappable, the content under the menu is dimmed, and the rows
  are built from the same section list as the tabs, filtered to the sections the bar does not
  carry. While the menu is open, the dimmed `HeaderHost` and `ContentHost` are excluded from the
  accessibility tree together with their descendants, while the bottom bar and the menu rows stay
  reachable; closing the menu restores both hosts. On Android, where MAUI 10 does not clear
  `NoHideDescendants` when `ExcludedWithChildren` becomes false, the page resets
  `ImportantForAccessibility` to `Auto` itself. The menu lists only the two sections the bar does
  not carry, «Салоны» and «Профиль», plus the «Мой кабинет» exit. The exit row is not a section and
  reuses `CabinetIcons.House`, the lucide `house` mark; every row is the new
  `Controls/CabinetMenuRow`, 48 pt tall with one transparent native button as the only accessible
  node, the icon and label excluded from the accessible tree the way `CabinetTab` does. «Салоны» and
  «Профиль» remain sections, not destinations: they are reached only through this menu, and the
  «Ещё» tab stays selected while either is active. While the menu is open no section tab is
  selected, so exactly one target is highlighted. Tapping the scrim or «Ещё» again closes the menu,
  the system back closes it before the page, choosing any row switches section and closes it, and
  the menu closes when the page is suspended (a Shell push, backgrounding, or a gate that stops
  being ready). The menu is page state, not ViewModel state. Localization adds «Ещё» → «More»
  (`"Ещё": "More"` in `en.json`), which `LocalizationTests.CabinetMoreTabText_English_UsesWebWording`
  asserts; tests add 4 cases (4698 total) — the statistics section's profile id and its auto-retry
  start/stop, plus that wording — and the Android build is 0 warnings / 0 errors.

- **Statistics is an inline section on the bottom bar; the `barber-statistics` route page remains
  as a thin wrapper.** `BarberStatisticsView` is a section view like any other
  (`BarberCabinetSections.Statistics`, index 2): the bottom bar's third tab opens it without a
  push. The same view is hosted by the retained `barber-statistics`
  route (`BarberCabinetRoutes.Statistics`, registered in `AppShell` next to notifications;
  `BarberStatisticsPage`/`BarberStatisticsViewModel` transient, the client on
  `AuthenticatedHttpHandler`) for direct opening; the wrapper takes the cabinet page as `owner` and
  the profile id as `barberProfileId` as before and keeps its old return behavior. A sixth primary
  tab was the obvious alternative and is wrong on a phone: at 320 pt six equal shares cramp the
  labels. The five-primary-tab bar solves that with four sections plus «Ещё» — statistics earns the
  freed primary slot while «Салоны» and «Профиль» move into the menu. The view is shared, so the
  section and the route page never diverge.
  The view is deliberately not the web's: it reads
  `GET api/v1/barber/statistics?from=yyyy-MM-dd&to=yyyy-MM-dd&compare=true|false`, a
  `BarberOnly` read with no profile id in the path, no `salonId`, and no `X-CSRF-TOKEN` or
  `X-Client-Surface` header, and it has no day/week line chart — `series` is not read by the
  mobile UI at all. The rhythm is seven weekday bars (`ProgressBar`) showing the average visits
  per weekday, scaled to the best day, and a «Лучший день — …» line, because a line chart over a
  month is unreadable at phone width while seven bars answer «когда у меня пусто» at a glance.
  The period defaults to the last 30 days with comparison on, offers 7/30/90/365-day presets and
  custom dates checked on the client (`from <= to`, at most 366 days), and is not persisted in
  `Preferences`: the screen opens on its default every time. Comparison is a separate switch and
  survives a preset change. The read joins the existing auto-retry rule (`AutoRetryLoop`,
  «Пробуем снова…») while the screen is visible: on the route page `PageVisibility` starts and
  stops the loop, while as a section `BarberStatisticsViewModel` implements
  `IBarberCabinetSection` — `ActivateAsync` marks the section visible and lets a retryable failure
  arm the loop without a separate `StartAutoRetry` call, and `Deactivate` stops it at once while
  the loaded numbers stay for the next activation. The view's «Открыть записи» action raises
  `OpenBookingsRequested`; the cabinet handles it by switching to the Bookings section, and the
  route wrapper keeps its old return behavior by asking the cabinet to show Bookings through
  `RequestSectionAfterPop` and popping itself. Pull-to-refresh repeats the current period and does
  not arm the loop, and there is no timer; `401` clears the token pair and shows the sign-in card,
  while `403` and `400 barber.statistics.period` are terminal and never retry. The screen has no
  salon filter, card views, favourites, uploads,
  `Booking.Source`, digest/push/export or link from a review to the public card — the web keeps
  all of those in this slice. `Core/Formatting/BarberStatisticsText` owns the period label, money,
  number, percent, delta, no-show, summary, weekday short name, service meta, returning, attention
  and error mapping; `PluralKey.UnclosedVisits` is new, and the English strings live in `en.json`,
  the web's "How we count" paragraphs copied verbatim. Tests add 69 cases (2571 total): the API
  client, the formatters, the ViewModel and the route. The view itself is covered only at the
  ViewModel layer, per the cabinet testing rule; the recorded Android build
  (`dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android`) is green
  with 0 warnings.

- **The gate is `GET api/auth/me`, and three cards answer for it.** No section request is made
  before the gate: a customer would get `403` and an anonymous caller `401` instead of an
  explanation. A role other than `Barber` shows «Это кабинет мастера»; a barber without a profile
  id shows «Профиль ещё не создан» with «Создать профиль мастера»; no session or a `401` shows
  «Войдите, чтобы увидеть записи клиентов» with «Войти», which goes to `//profile`. The cabinet
  never pulls the navigation stack on an expired session: `TokenSession.ClearAsync` ends the
  pair, the content is swapped for the card, and the cabinet stays where it is — a forced
  `//profile` would throw away the screen the person opened and the entry row behind it. Only
  the tap navigates, and a terminal `401` never arms the retry. The `/me` read is a read like any
  other and joins the auto-retry rule below, with «Пробуем снова…» and «Повторить»; a silent
  re-read after a `Pop` keeps the open cabinet on screen when it fails, because a refreshed role
  is not worth blanking the work. The cabinet id is a claim of the access token, not a database
  read: the cabinet learns it from a `/me` answer of a rotated pair, which is why onboarding
  rotates the pair before the gate is asked again.

- **The gate shows one card, and the error card is an explicit `ShowError`.** After an
  administrator approves a request, a fresh sign-in carries the `Barber` role but still no
  `barber_profile_id`, so the gate applies «Профиль ещё не создан». The error card used a
  `DataTrigger` on `ErrorMessage` with `{x:Null}` to hide its default-visible ScrollView; in this
  MAUI build the trigger left the card on screen, so «Не удалось загрузить кабинет» was painted
  over the no-profile card with no reason line. The card now binds to `ShowError`, true only
  when a reason exists and no concrete gate card or first-load skeleton is active. The gate also
  clears the other cards before every failure or terminal transition — a failed reload after
  no-profile, a `401`/`403`, or a missing session — so a stale `IsNoProfile`, `IsForbidden` or
  `IsSignInRequired` never persists under a new state. A successful or terminal read stops a
  running auto-retry immediately, before the badge read, so its next failed tick cannot put an
  error over the profileless card and its cancellation does not abort the already successful load.
  Wording and layout of both cards are unchanged. Tests add 9 cases (4588 total): the profileless
  success hides the error, a failed reload/`401`/`403`/missing session after no-profile leaves only
  the new card,
  `ShowError` raises its notification on an error-to-no-profile transition, and a success or
  terminal failure stops a running auto-retry — including a ready success during the badge read
  and a ready success while the loop is waiting that makes no extra `/me` call.

- **Onboarding creates the profile and immediately rotates the token pair.** `POST
  api/barber-profiles` answers `201` with the new id, but the access token in hand was issued
  before the profile existed and its `barber_profile_id` claim is empty: without a refresh the
  cabinet would keep saying «Профиль ещё не создан» until the next sign-in. The screen therefore
  calls `TokenRefreshCoordinator.RefreshAsync` right after `201` — the forced mode of the shared
  coordinator behind `AuthenticatedHttpHandler` — and only then offers the first salon. It waits
  out any exchange already in flight and then performs its own, so onboarding never races an
  `AuthenticatedHttpHandler` refresh and the final pair was issued after the profile existed. A
  `401` from that exchange ends the session through the coordinator — one clear, one `SessionEnded`
  — instead of only setting the form state; a temporary failure keeps the session.
  `409 barberProfile.create.alreadyExists` counts as success — a second
  device or a retry after a timeout won the race — but the id is unknown, so the salon step is
  skipped and the cabinet is opened directly. A failed refresh is no reason to create the
  profile again: the `POST` already happened, so the screen offers three session states —
  «Профиль создан. Обновляем сессию…», «Профиль создан, но сессия не обновилась» with «Повторить»
  or «Войти», and «Профиль создан, войдите снова» for a `401` — and never a second create. The
  form is prefilled from an approved `GET api/barber-requests/mine` and locks what the request
  already answered; the salon step is optional, and `409 barberProfile.addSalon.duplicate`
  counts as attached. The cabinet is still on the stack under the onboarding, so «Перейти в
  кабинет» is a `Pop`, and the gate's reload opens it with the new profile. Onboarding no longer
  asks for «Telegram» or «Max»: `BarberOnboardingPage` / `BarberOnboardingViewModel` send
  `telegramUsername` and `maxUsername` as `null`, and where the fields used to be the form shows
  «Telegram и Max можно будет заполнить позже в профиле мастера.». The handles are filled later in
  `BarberProfileEditPage` / `BarberProfileEditViewModel`: the saved handle is prefilled and sent
  back canonical (keeping the stored value), while clearing sends `""` and a changed value
  replaces it, with `barberProfile.telegramUsername` mapped to the field. The «Max» field mirrors
  that through `maxUsername`; on the edit the server's
  `barberProfile.updateProfile.maxUsername` code maps to it. Exactly one of the two is required
  on the edit: the form blocks a save that would leave both empty or both filled, including
  clearing the only saved handle or filling the second one, and maps the cross-field
  `barberProfile.updateProfile.usernameRequired` to «Укажите ровно одно из полей: Telegram или Max.».
  Registration and onboarding stay permissive.

- **«Записи» is a working screen, not a copy of the customer tab.** It keeps the web's two
  server scopes (`upcoming`, `past`) and builds the selected day on the client from the loaded
  upcoming pages (plus the first past page for today) — deduplicated by id with the upcoming row
  winning, sorted by `startAt`, with the free windows of at least 20 minutes between visits given
  a «свободно N мин» row and a «Занять» action that opens the create form at that instant. The
  day shows only live requests — `Pending` and `Confirmed` — and only while the server still
  returns them in `upcoming`: once the ten-minute grace after a visit's end expires, an active row
  comes back only in `past`, leaves the day and waits in «История», which re-reads its first page
  silently when opened; completed, cancelled and no-show rows stay in «История» and never clutter
  the working feed, and the day's counters, revenue, windows and «Следующий клиент» are computed
  from the same live rows. The day also
  carries a summary — «2 визита · 4 800 ₽» —
  and a «Следующий клиент» line and badge on the first future visit, because a barber's phone is
  read between clients, not at a desk. The client's phone is a `tel:` link, the only place where a
  client's number becomes a call; the row also carries the customer's comment, the barber's note
  and the cancellation reason. The day's calendar date is the device's — the master looks at their
  own phone — while visit times stay in the salon's zone: the calendar belongs to the person, the
  visit to the salon. A 30-second page timer re-reads both scopes' first pages and re-covers the
  date strip while the section is active, the page is visible and no cancel/no-show prompt is
  open; the ViewModel refuses a refresh during an action, a date selection or another read, and a
  failed refresh keeps the rows. «История» is not timer-refreshed and re-reads its first page when
  the segment is opened. The timer is armed by the page's own appearing and by a return from a
  child screen, and a Shell push suspends it only when the destination is a page *over* the cabinet:
  the push that opens the cabinet is its appearance, not a leave, and treating it as one left the
  page invisible while it was on screen, so the day never re-read itself until a child screen was
  opened and closed once. `BarberCabinetRoutes.IsCabinetLocation` owns that rule. The buttons
  follow the server's rules: confirm a pending row, complete or mark a
  no-show after the start, cancel with a reason, reschedule an active visit that has not started,
  write a note and change the price only on an active visit — a pending or confirmed one; a
  completed visit in «История» has no «Цена» button, because the master does not change the
  price after the visit, and a cancelled or no-show visit is still never priced. «Записать
  клиента» is offered by the schedule but not by «История»: a new visit lands in the upcoming
  scope anyway, and the past list is read, not appended to. The action starts the list above the
  first card of the selected day, so a visit can be added without scrolling; the «Обновлено в …»
  line stays at the bottom, next to the pager and the load-more reason in «История». A failed
  action leaves only its reason in the row: a `409` says «Запись уже изменилась — обновите
  список.», and the list is re-read by pull-to-refresh (`RefreshView`/`RefreshCommand`) or by the
  30-second refresh — there is no separate button. The schedule has no pager; in «История» a
  failed next page keeps the rows and the reason, and the retry is «Дальше» in the pager, not a
  second button.

- **The cabinet's «Записи» is a date strip over one selected day, not the web's three views.**
  The customer-facing web keeps its own bookings screens; this is a mobile-specific structure,
  taken from the user-approved photo-based date strip. The barber's cabinet had three views —
  «Сегодня», «Ближайшие» and «История» — and the first two competed for the same rows: the day was
  assembled on the client from the first pages of both scopes, while «Ближайшие» repeated the same
  visits as a flat list. The redesign merges them into one date-driven «Записи» view (the
  `Schedule` enum) and keeps «История» as the second segment, so a barber picks a day and sees
  that day's work, its header, summary, gaps, next client and actions. Today is selected by
  default; the selected date is the device's calendar date and survives a switch to «История» and
  back, so looking at the past does not lose the working day. The strip shows up to fourteen date
  cards, capped at today+90 so the window is simply shorter near the horizon and no card is
  unselectable (58 pt wide, at least 84 pt tall, month/day/weekday and a dot for days with loaded
  bookings); the month is uppercased by the `UppercaseText` converter (RU «ДЕК», EN «DEC»), the
  selected card is framed in `Primary` and tinted `PrimarySoft`, and the strip scrolls it into
  view. The native «Календарь» `DatePicker` pill sits at the right of the segment row, hidden in
  «История»; its Android underline is removed and it carries no duplicate accessibility
  description. The date strip, the day header and «Записать клиента» stay fixed above the
  scrolling list. The calendar covers today through today+90 inclusive; past dates live only in
  «История». A calendar date outside the current strip shifts the window so the selected day is
  about the third card, never before today, and a day rollover clamps a selection that has become
  past to the new today. `BookingDateStrip` and `BookingDateOption` in Core own the pure window and
  card rules, and the app's `BookingDateAccessibilityConverter` builds the card's accessibility
  label. No server API changes: the `upcoming` scope is already ascending by `StartAt`, so the
  ViewModel loads further upcoming pages through the existing page, retry and offline path until
  they cover the strip and the selected day (at most 20 pages). The schedule has no pager;
  «История» keeps its pager. Activation, auto-refresh, pull-to-refresh, retry, date selection and
  History paging share a `SemaphoreSlim` gate and never overlap; `LoadNextPage` drops a response
  whose generation, profile or cursor no longer matches, and `Initialize` bumps the profile and
  activation epochs so an old activation cannot clear the new profile. A silent first-page
  refresh keeps the loaded tail pages while the cursor chain is unchanged and restores the
  previous page set if coverage then fails; auto-refresh still re-reads coverage when the cursor
  chain changed or the selected day lies beyond the first page, bounded by 20 pages. The
  30-second auto-refresh re-reads both scopes' first pages and re-covers the strip, while
  «История» keeps its own first-page re-read and no timer refresh. When coverage is incomplete —
  the 20-page cap, a repeated cursor, a failed page or offline cached data holding only the first
  page — the day shows the existing `ErrorMessage`/`ShowError` text «Не удалось загрузить ещё
  записи.» and never the empty «Ближайших записей нет.». Known limits: offline cached data may
  cover only the first page (the day then shows the incomplete-coverage error, not an empty day),
  and a selected future day beyond the 20-page cap gets the same error; «Записать клиента» on a
  selected future day opens the existing create form without preselecting that date — only a gap
  card passes its start time. Tests add 29 cases (4579 total): the pure `BookingDateStrip`
  rules (including the capped strip near the horizon), the ViewModel/offline date-selection
  cases, and the follow-up cases: transactional auto-refresh/coverage failure keeps the rows,
  incomplete coverage shows the error rather than an empty day, date selection during in-flight
  coverage, stale-page drop on a profile switch and activation during a profile switch,
  refresh vs auto-refresh overlap, cursor-chain tail preservation, and the repeated cursor as
  incomplete coverage.

- **The salons section adds «Сделать основным» and three platform shortcuts.** The list is the
  profile's working set, not a shop window: every attachment comes back, including a salon
  awaiting moderation or rejected, with its status and rejection reason, and «Не в каталоге» for
  a place that is no longer listed; the server's order and primary flag are shown as returned.
  A new place is found on the separate `barber-salon-add` page (see the «Adding a salon from the
  directory…» bullet below), which keeps the web's 300 ms pause and two-character minimum, and
  the first attachment is made primary. «Сделать основным» (`PUT …/salons/{salonId}/primary`)
  exists only on the phone: the web can choose the primary salon only while attaching it, while
  a barber changing workplaces needs one tap. The row also calls the salon, opens it on a map
  (`geo:`, falling back to a Google Maps link),
  copies the address and jumps to that salon's schedule; the first three are platform intents, and
  a failure there is silent — a shortcut is a hint, not data. Creating a salon has its own page
  (below), while a salon's barbers are managed on `barber-salon-barbers`.

- **The salon card prints the name over its badges, not beside them.** The web wraps the name and
  the pills in one `flex` line, and the phone repeated that until the labels lost their tails:
  «Барбершоп» read «Барбершо», «Отклонён» read «Отклонё», «Мой барбершоп» read «Мой». The symptom is
  the flex row's: `FlexShrink` defaults to 1, so `FlexLayout` is free to squeeze a child below the
  width it was measured at, the `Label` then re-wraps against the narrower arrange width, and the
  flex line keeps the one-line height from the measure pass — so the wrapped tail is never drawn
  (a whole word at a space, a whole glyph when the pill's text is one word). The title now owns a
  row of its own (full width, `WordWrap`, two lines when the name is long) and the badges sit
  under it, the same anatomy as the booking card's status row. Each pill also carries
  `FlexLayout.Shrink="0"` and a `NoWrap` label, so a row that runs out of room moves a whole pill
  to the next line instead of cutting its text; this is the same deliberate deviation from the
  web's content-sized wrap as the slot chips and the photo grid, recorded here rather than left
  silent. Verified on the device in RU and EN on an approved and a rejected salon.

- **The bell and the share sheet are the cabinet's other two mobile additions.** The header bell
  is a 44×44 target with a badge capped at «99+» (`BarberProfileText.BadgeCount`). The count is
  read silently after `/me` succeeds, by a 60-second timer while the cabinet is visible and
  ready, on returning to the foreground and when a child screen pops back; a failure keeps the
  old number and shows nothing, because the badge is decoration, not data. The inbox behind it is
  a keyset page of `GET api/barber/notifications` with «Прочитать все», and a row marks itself
  read and opens «Записи» — a per-booking deep link is impossible without
  `GET api/bookings/{id}`, and the list already shows the visit. «Поделиться профилем» uses the
  system share sheet with the public card URL (`{SiteBaseAddress}barbers/{id}`), and both the
  share and «Открыть, как видят клиенты» are drawn only for a verified and active profile: the
  public route answers `404` for anything else. The photo grid opens the photo screen described
  in the next bullet.

- **The barber card hides the Shell tab bar, like every other pushed page.** It is the only
  pushed page that was missing `Shell.TabBarIsVisible="False"`, so opening «Открыть, как видят
  клиенты» from the cabinet toggled the main Shell tab bar: the push showed it and the pop hid it
  again. On Android, MAUI loses the bottom safe-area inset when the Shell tab bar is hidden at
  runtime on a page that started above the system navigation bar
  ([dotnet/maui#36269](https://github.com/dotnet/maui/issues/36269)), and the shift moved the
  cabinet's five tabs under the system navigation bar, out of reach. The attribute removes the
  transition in both directions, keeps the cabinet bar in place, and covers the card opened from
  «Избранное» and «Мои отзывы» as well. This is a deliberate app-side workaround until MAUI fixes
  the inset handling.

- **The photo grid opens one photo screen, and that screen owns every web action.** The cabinet
  used to show the portfolio read-only and leave upload, captions and order to the web; a
  barber's phone is now enough to add, edit and remove work. Tapping a tile (or «Добавить фото»)
  pushes `BarberPhotoPage` over the cabinet. With a `photoId` it edits — caption, «Выше»/«Ниже»,
  «Скрыть»/«Вернуть» and «Удалить» after a native confirmation; without one it uploads: file
  picker, preview, caption with a 2000-character counter. The page receives a snapshot of the
  photo list, so a reorder sends the full id array in one `PUT …/photos/order` — the web's own
  rule, because two single `PUT`s can leave duplicate sort orders — and every successful
  mutation pops back, where the section re-reads the card like any other cabinet child screen.
  The web's permissions carry over: a blocked photo can only be deleted, its caption and order
  are unavailable, and «Скрыть»/«Вернуть» exists only for an approved frame, since publication of a
  pending one is decided by moderation. The four actions stand in a 2 × 2 grid between the preview
  card and the caption card, each half the card's width and at least 52 pt tall, instead of the web's
  single row: four labels in one wrapped row shrank the buttons until «Скрыть» and «Удалить» were
  clipped on a 360 pt phone, while a pair per row keeps the full label, a comfortable thumb target
  and the destructive action last. A frame that is not approved has no publication toggle, and
  «Удалить» then spans the whole row — an empty half would read as a forgotten control. Both caption
  fields start at two lines (64 pt) rather than three: `AutoSize="TextChanges"` already grows the box
  with the text, so the floor only decides the size of the empty one. Ten is the domain limit: the
  add button goes off and one muted line explains why.
  The file is prepared on the phone, not on the server: `FilePicker` takes JPEG/PNG/WebP,
  `PlatformImage` downsizes the long side to 1600 px, JPEG quality steps down until the bytes
  fit 5 MiB (15 MiB source cap), and the app sends the prepared file as multipart `file` +
  `description`. The picker sits behind `IPortfolioPhotoPicker` in Core, so the ViewModel and
  its tests need no MAUI and no emulator; `PortfolioPhotoErrors` maps the web's domain codes to
  the same Russian field and general lines, and the write rules stay the cabinet's (no silent
  retry). No new package, colour or font enters the app. The avatar reuses the same picker and
  limits, but goes to `POST|DELETE api/users/me/avatar` and belongs to the profile section: it is
  the person card's photo, not a portfolio frame.

- **The cabinet's portfolio is a two-column grid of square frames, and the phone keeps two
  columns at every width.** The web's cards are `grid gap-3 sm:grid-cols-2` — one column at phone
  width, two from 640 px — so a phone showing two columns is the deliberate deviation: ten
  full-width cards turn the section into a long scroll, and the owner judges work by comparing
  frames side by side. The card anatomy stays the web's `PhotoCard`: a border at radius 10 with
  padding 8, a square `AspectFill` frame on `Muted` at radius 8, the caption (the web's `text-sm`,
  14), and the moderation state as a badge. The tile width is computed by the section, not the
  template — `(host width − 12) / 2`, rounded down, the remainder left to `SpaceBetween` — and
  written to every tile, so two frames fill the row on any phone and after a rotation without a
  third narrow column; tiles built before the first measure arrive at zero width and take the real
  one from the host's `SizeChanged`, which is why the tile owns an observable `TileWidth` rather
  than a fixed literal. The badge is a `Muted` pill with the web's meaning in the phone's tokens:
  «На проверке» in `Warning`, «Отклонено» and «Скрыто администратором» in `Destructive`, the
  published and hidden states quiet in `MutedForeground` — the same `StatusKind`-driven switching
  as the booking status badges, because a destructive-filled pill would put white on
  `DestructiveDark` in the dark theme. The caption is always printed (the web's «Без подписи» for
  an empty one) and capped at two lines with a tail ellipsis: the domain allows 2000 characters,
  and the web prints them all, which at a 150 pt frame would give one card per screen.

- **The cabinet photos grid's row gap is the wrapper's 12 pt bottom padding, not the tile's
  margin.** `FlexLayout` counts an item's `Margin` twice — in its `DesiredSize` and again in the flex
  line — so the old bottom `Margin="0,0,0,12"` showed as 24 pt; a `Grid Padding="0,0,0,12"` wrapper
  counts it once and keeps the web's `gap-3` (12 pt) both ways.

- **Five places where the cabinet deliberately does not repeat the web.** Cancel and price are
  native `DisplayPrompt`s instead of the web's dialogs: each asks for one value, the customer tab
  already confirms its cancel with a platform dialog, and a modal of our own would add a second
  keyboard and a second error surface for one field. The `409 barberSchedule.conflict` is an
  overlay inside the schedule section, not a system alert: it must list the affected visits, and
  a prompt cannot; it also belongs to one section of a shared screen, so covering the header and
  the bell would read as a cabinet-level failure while the week behind it stays on screen. The
  client search has no «Найти»: three characters and a 300 ms pause start the request, the
  keyboard's own search key repeats it at once, and a stale answer is cancelled by the next
  query — a button would cost a row and a tap on every lookup. The profile-edit form closes on
  the back gesture with no «unsaved changes» prompt: it writes the whole card in one `PUT`, and a
  half-typed name is easier to retype than to argue with; the schedule keeps its own dirty bar
  and «Отменить изменения», because a lost week is a real loss. The service editor is add/edit
  only: «Скрыть» and «Вернуть» stay on the price row where the state is visible, and a second
  path to the same action would duplicate it.

- **What the cabinet leaves on the web is the admin surface, not the daily work.** Booking
  import (`/barber/import`) is a text/ICS parser and a bulk load; managing a salon's barbers is
  an HR task; notification and Telegram settings are niche, and the
  «Профиль» tab already carries the global «Присылать напоминания» switch, so a second settings
  screen would duplicate one switch and own none of the push. Photo upload, captions and order
  are no longer on this list: the photo screen above gives the barber the web's actions on the
  phone. This is a recorded omission, not an oversight:
  §8's «the web is the reference» still means structure and wording for the screens that exist,
  not that every web action has a phone twin.

- **The cabinet's reads join the auto-retry rule; none of its writes do.** The mechanism —
  `ApiFailureClassifier`, `AutoRetryLoop`, `PageVisibility`, the 1/2/4/8/15/30-second schedule,
  «Пробуем снова…» — is the one recorded above and is not repeated here. The cabinet adds these
  reads to the retrying side: the gate's `/me`, both booking scopes, the schedule, the salon list
  and its directory search, the own card, the first and the next page of the notifications inbox,
  the create form's booking options, slot grid and client search, the reschedule slot grid, and
  the onboarding request plus its salon directory. It adds these writes to the side that is never
  repeated silently: confirm, complete, no-show, cancel, note and price on a booking, the
  reschedule submit, the create-booking submit, the week, the date exceptions and the time offs,
  attaching a salon and making it primary, the profile update, service add/update/hide/restore
  (the add also attaches the service's specialization), mark-read and read-all, and the onboarding's
  `POST`, token refresh
  and salon attach — after any of these a silent repeat could book twice, hide a refusal or write
  a second profile. One read stays outside the loop: the service editor's hair-service catalog is
  an input aid inside an open picker, retried by its own button (the editor's remarks record it;
  the city suggestions are the existing precedent), and the bell's unread count is silent by
  design. Sections stop their loops in `Deactivate` before a push; the child pages use
  `PageVisibility`.

- **The cabinet is tested at the ViewModel layer, and that is where the coverage stops.** Tests
  add 142 cases (1473 total): the gate (no session, `401`, a customer, a barber without a profile,
  a ready barber with the badge, a silent count failure), «Записи» (the two scopes, the day merge
  and its gaps, the action state machines for confirm, cancel, note and reschedule, the `409`
  reason, the silent refresh and its refusals, a retry that keeps the rows), the schedule
  (week load, dirty detection, fill-weekdays, one `PUT`, the `409` prompt and the forced resend of
  the same request, the 20-row cap, exceptions, time offs, salon switch and discard), the salons
  (order, moderation states, primary, the directory and its retry), the card (formatting, hidden
  services and photos, hide/restore, the lazy catalog), create-booking (options, the slot defaults,
  the client debounce, guest and registered bodies, the idempotency key, overlap reload, double
  tap, the horizon), reschedule (the visit date, the failed-date retry, no working day, no slots),
  the note (counter and trim), the profile edit (validation and the field codes), the service
  editor (add/edit, domain codes), the inbox (cursor pages, the «99+» cap, mark one/all, silent
  count) and onboarding (`409` as success, refresh failure, salon step). The photo screen adds
  about sixty more: the six transport calls, every `PortfolioPhotoErrors` code and status, the
  picker's four failure kinds and a cancelled pick, the caption rules, the full-id reorder at the
  edges, the blocked-photo restrictions, the publication toggle, the limit and the `Completed`
  event. They deliberately do not
  cover the page layer: the XAML and the section creation, `OnAppearing`/`OnDisappearing` and the
  `Pop` reload, `Window.Stopped`/`Resumed`, the two `IDispatcherTimer`s, and the platform intents
  (`tel:`, `geo:`/maps, the share sheet, the clipboard, `DisplayPrompt`/`DisplayAlert`). That is
  where the risk sits — a regression in a timer or a prompt will not turn a test red, only a
  phone will. The photo page's file picker and its JPEG preparation are the new members of that
  untested platform set: `MauiPortfolioPhotoPicker` is exercised only by a real phone. The one
  testable piece of the bookings timer is the rule that a push is not a leave:
  `BarberCabinetRoutes.IsCabinetLocation` adds 13 cases (1866 total) — the absolute
  `//profile/barber-cabinet`, the bare route, a trailing slash, three child pages over the
  cabinet, four other locations and a missing address. The timer itself stays in the untested
  page set above, and the bug fixed here lived exactly there: the timer was armed and then
  suspended by the cabinet's own push, so the day loaded once and never re-read itself on the
  first visit — a regression no test could catch.

- **The slot chips are one uniform grid, not the web's content-sized wrap.** The web shows only
  the start of a slot («18:30») and lets `flex-wrap` size each chip by its text, which works because
  five characters are always five characters. The phone keeps the range «18:30–19:15» (the booking
  summary repeats it), and a range that starts at 9 is shorter than one that starts at 18, so the
  free wrap produced chips of different widths and rows that did not line up. `Controls/SlotGrid`
  therefore measures the available width, chooses two, three or up to six columns and gives every
  chip the same width and every row the same height; spacing moves from each chip's margin to the
  grid's `ColumnSpacing`/`RowSpacing`, and the 44 pt tap target still comes from the `Button` style.
  The minimum chip width is 110 pt — the range plus its 12 pt padding — so a 360 pt phone gets two
  columns and a 411 pt phone three, instead of shrinking the text. The same control replaces the
  `FlexLayout` in all four slot pickers: the public card, «Записать клиента», the customer's
  reschedule and the cabinet's. This is a deliberate deviation from §8's content-sized chips,
  recorded here rather than left silent; `SlotGridMetrics` in Core owns the column arithmetic and
  its tests (12 cases, 1504 total) cover both phone widths, the tablet cap, the no-spacing case and
  the unusable-width fallback.

- **Creating a salon is a Shell page over the cabinet, and the phone keeps the web's owner form.**
  The button sits first in «Салоны», full width and 48 pt, and appears only after the first
  successful read: until the list is known, the profile id is not certain. It opens
  `barber-salon-create` over the cabinet stack rather than a web-style modal, so the back
  gesture is the cancel and no «Отмена» row is spent; the creation form reads nothing on open,
  so it arms no retry loop. The write is `POST api/salons/own` with the same body and the same
  validation as the web's owner form; the body names the establishment format explicitly (the
  `Type` argument, the enum name — `"Barbershop"` by default), there is no postal code (the web
  hides it for owner create
  too), the kind is the web's five radio cards — each with its own label and one-line hint, the
  selected card framed and tinted like `has-[:checked]` — and the time zone is the curated
  `SalonTimeZones` list because a native `Picker` has no search. Each card is a `Border` with the
  selected frame and the `bg-primary/5` tint; the radio is a 16 pt circle-only `RadioButton` with
  its own `ControlTemplate`, and the label and hint are its siblings. They are deliberately not
  `RadioButton.Content`: Android's `ContentPresenter` does not pass the option's `BindingContext`
  into that content, so the labels came out with empty text. The whole `Border` carries the tap,
  while the radio keeps the group and the `Checked`/`Unchecked` states. The establishment format
  — «Тип заведения» — comes first, above the place kind: four radio cards on the same pattern
  (`Border`, 16 pt circle-only `RadioButton`, labels as siblings, whole card tappable, own
  `GroupName`), in the web's order `Barbershop`, `HairdressingSalon`, `ColorStudio`,
  `BeautySalon`, with the web's labels and one-line hints, the first selected by default. The
  format is orthogonal to the place kind and to `isListed`, so choosing it changes neither, and
  `CreateSalonRequest.Type` is the only place it travels; it cannot be changed after creation.
  The place-kind legend reads «Как устроен приём?» (was «Что это за место?») and «Салон»/«место
  со штатом мастеров» replace «Барбершоп»/«обычный салон со штатом», because «Барбершоп» now
  names the trade format; the catalog rule reads «Салон и студию нельзя скрыть из каталога.».
  «Мои салоны» keeps showing the place kind and no format: `BarberSalonSummaryResponse` does not
  carry `type`, and the client does not invent one. `salon.type.unknown` gets its own Russian
  message. The section's action
  keeps the web's «Создать салон» wording; submit reads the web's «Отправить на проверку» for a
  listed place and «Создать место» for a hidden one. City and address
  suggestions are inline rows under their fields, with the same debounce and minimum lengths as
  «Поиск»; `providerId` never leaves the form. Coordinates accept a comma decimal separator —
  the decimal key of a Russian phone keyboard. After `201` the page writes «Салон отправлен на
  проверку.» or «Место приёма создано.» into the section's announcement and pops; the section
  re-reads on `Pop`, so the page does not call `ActivateAsync` itself. The write never retries
  itself, and the page closes itself when the route arrives without an owner or a barber profile.

- **Adding a salon from the directory is its own page, and the section keeps only its list.**
  «Добавить салон» is the second button in «Салоны» and opens `barber-salon-add` over the
  cabinet stack; «Создать салон» stays first. Both are full width, 48 pt, visible only after
  the first successful read and stacked at 8 pt in the web's order. The directory form — city,
  search, results, the primary switch and the attach submit — used to be a `Border` inside the
  section. The move is not cosmetic: searching the public directory and picking a place is a
  task with its own beginning and end, while the section's job is the working list and its
  row actions; one `ScrollView` answering both questions carried two jobs and two error
  surfaces. The page follows the web's `SalonPickerDialog`, so the wording, the 300 ms pause,
  the two-character minimum and the primary-switch behaviour are unchanged, and the
  `409`/`404` duplicate/missing mapping moved with the catalog. The web's action row is a
  `flex-wrap` line of two primary buttons with icons; at 320 pt the long Russian labels plus
  the marks do not fit two equal columns, so the phone stacks two full-width buttons instead
  of shrinking the labels. Both buttons carry the web's lucide icon before the label — `Plus`
  for «Создать салон» (`barber-salons-page.tsx`) and `MapPin` for «Добавить салон»
  (`barber-salon-picker-dialog.tsx`) — at about 18 dp via `ContentLayout="Left,8"`. A single
  baked SVG cannot follow the button's `PrimaryForeground` (#FAFAFA in the light theme,
  #171717 in the dark), so each mark ships twice as `plus_light.svg`/`plus_dark.svg` and
  `map_pin_light.svg`/`map_pin_dark.svg` (lucide geometry on a 24 canvas, stroke 2, 18 dp) and
  `AppThemeBinding` on `ImageSource` picks the file for the theme; the XAML names them with
  `.png`, as the tab icons do. `BarberSalonAddViewModel` is a page ViewModel rather than a
  cabinet section: `Initialize` takes the profile id and `HasSalons` from the section,
  `Attached` carries «Салон добавлен.» — the page writes it into the section's announcement
  and pops — and `StartAutoRetry`/`StopAutoRetry` follow `PageVisibility` so the catalog retry
  stops in the background. The ViewModel never reads or reloads the salon list: the section
  re-reads on `Pop`. One deliberate mobile deviation: a stale attach (duplicate or missing)
  shows its reason and keeps the page open without reloading the hidden list, because the page
  covers it and the list heals on `Pop`; the web reloads only because its dialog sits over a
  visible list. The result rows keep the same solution as the create-salon kind cards: Android
  does not pass a row's binding context into `RadioButton.Content`, which rendered the layout
  type name instead of the labels, so the circle is a separate 16 pt `RadioButton` with the
  circle-only template, the name, address, format and kind labels are its siblings, and the row's
  `IsSelected` follows `SelectedCatalogSalon`; the whole row is tappable. The catalogue row also
  shows the establishment format under the address, as the web's salon picker does, from the same
  label dictionary as the create form's cards. The catalog cases move to
  `BarberSalonAddViewModelTests`, together with an empty-section case for
  `FirstSalonBecomesPrimary`/`PrimaryToggleText` and a radio-marker case; the suite goes from
  1665 to 1667 tests.

- **«Добавить услугу» picks from a catalogue grouped by specialization, and the price belongs to
  the choice.** The editor used to list the whole catalogue — 73 services in the dev stand over 16
  specializations — as one flat run of rows with the specialization only implied by a category
  badge, and the two fields it exists for sat below that list: choosing a service scrolled you away
  from the form you were about to fill, and nothing on screen said which row you had just tapped
  besides a «Выбрано:» box further down. The catalogue now comes in groups
  (`BarberServiceCatalogGroups.Build` → `BarberServiceCatalogGroup`, a heading plus its rows, as
  in the cabinet's price list and the «Услуга» filter), and the price/duration card stands above
  the catalogue: it is hidden until a service is chosen, then names the choice («Выбрано:», the
  service, «Стрижка · 45 мин») and carries the two fields and the submit button. The page scrolls
  itself back to that card after a tap, so the fields are where the eyes land, not at the end of a
  long list; the card's button is «Добавить» in add mode and «Сохранить» in edit mode
  (`SaveButtonText`), and edit mode keeps the card open from the start because its service is
  fixed.
  The order of the groups is the one thing that departs from the web on purpose. `groupHairServices`
  sorts specializations alphabetically, which scatters the directions: «Барбер», «Барбер-бородист»,
  «Барбер-колорист», «Барбер-стилист», «Блонд-мастер» … The phone sorts them by the catalogue
  category (`SearchSpecializationGroups.CategoryOrder`: haircut, beard, coloring, styling,
  treatment, other) and only then by name in the Russian collation, with the id as the final
  tie-breaker. A master reads the list top-down the way the catalogue itself is ordered, finds the
  haircuts first, and never sees one direction split across the list; inside a group the API order
  is kept, exactly as in the web's `optgroup` and in the «Услуга» filter. A service whose
  specialization is missing from the public catalogue — deactivated between two reads, or an empty
  id — is not lost: it lands in the trailing «Прочие услуги» / «Other services» group, with its own
  category on the row.
  The two catalogue reads (`GET api/hair-services` and `GET api/specializations`) go out together,
  as in the web's `Promise.all`, because the flat service list carries no specialization name; a
  failed read shows the same reason and the same «Повторить», and the retry asks for both, unlike
  the search filters where each catalogue feeds a filter of its own and a retry re-reads only the
  one that failed.
  Selection is answered three ways instead of one. The row itself carries `IsSelected`
  (`BarberServiceCatalogItem`), which paints a 2 pt `Primary` frame, the `PrimarySoft` tint and a
  lucide «check» in a filled circle — the mark ships as `check_light.svg`/`check_dark.svg` for the
  same reason the salon buttons ship `plus_light`/`plus_dark`, a baked SVG cannot follow
  `PrimaryForeground` across themes. The tapped row also scales to 0.97 and back
  (`ScaleToAsync`, 60 + 120 ms), so the tap answers even when the choice does not change, and the
  card slides in with a 180 ms fade and an 8 pt rise on the first selection. All three live in
  `BarberServiceEditorPage.xaml.cs`; the ViewModel keeps only the state (`IsFormVisible`,
  `SaveButtonText`, the `IsSelected` flags), so the grouping and the form rules stay testable
  without a phone. The error rows of that card are driven by explicit `HasPriceError`,
  `HasDurationError`, `HasFormError` and `HasCatalogError` flags instead of the
  `DataTrigger Value="{x:Null}"` the older forms use: on the phone such a trigger never fired for a
  null value, so the three empty error labels kept their line height and spread the card apart by
  a third of its height, and a catalogue that had loaded fine still showed a stray «Повторить».
  Tests add 11 cases (1726 total): the pure grouping (catalogue order over
  alphabetical, the name order inside a category, the id tie-breaker, the API order inside a group,
  the unknown-specialization tail, an unknown category last, an empty catalogue), and the editor's
  grouped load with both reads, the catalogue order over the API one, the «Прочие услуги» tail, the
  highlight moving with the choice, the revealed card and «Добавить»/«Сохранить» wording, and the
  edit-mode card that opens without a catalogue read.

- **The add-service catalogue is searched by name, and its groups collapse to one open heading.**
  The grouped list still meant reading 16 headings and 1.5–2 screens to find one known service, and
  «Борода» or «Окрашивание» sat below the fold. Two mobile-only additions fix that — a search field
  over the service name and collapsible group headings. Neither has a web counterpart: the web
  dialog is a native `<select>` with `<optgroup>`s
  (`frontend/src/components/barber/barber-profile-services.tsx`), and a browser-scrolled optgroup is
  not a thumb on a 44 pt row. This is a deliberate deviation from §8, recorded here: the phone needs
  to find a row inside a long catalogue, and the web has nothing to copy for it.
  The field is one 44 pt `Border` (radius 10, `Input` stroke) with a borderless 16 pt `Entry`
  (`FontSize="16"`, «Найти услугу») and a 44 pt `×` clear button copied from the date clear of
  «Поиск» (`SearchPage.xaml`); it appears only in add mode once the catalogue has rows
  (`IsServiceSearchVisible`), and the `×` only while the query is non-empty. Filtering is local and
  immediate — no request, no debounce — because the catalogue is already in memory: a row matches
  when the trimmed query is a case-insensitive substring of the name, with «ё» read as «е» on both
  sides (`BarberServiceCatalogFilter`: `Replace('ё', 'е').Replace('Ё', 'Е')` plus an ordinal
  `Contains`; ordinal is right for a substring test, not a sort), so «Окантовка и бритьё шеи»
  answers a master typing «бритье». Every keystroke re-filters the same item instances —
  `IsSelected` and the duration prefill live on the item the price card points at, so the catalogue
  is filtered, never rebuilt, and the query leaves `SelectedCatalogService`, the card and
  `DurationText` untouched.
  A heading is now a 44 pt toggle row: the specialization name (`GeistSemiBold`, 14), a muted pill
  with the number of rows currently under the heading (bare digits — there is no plural key for
  «услуг», and a count is a hint, not a sentence), and a `›` chevron drawn like the hub rows' one
  (`ProfilePage.xaml`), rotated 0 → 90° with `RotateToAsync(90, 160, Easing.CubicOut)` in the
  page's code-behind. The rotation follows `IsExpanded` changes rather than the tap, because the
  query and the selection open groups too and a chevron pointing right over visible rows is a lie;
  rows are shown and hidden with `IsVisible`, since MAUI has no cheap height animation and a
  `HeightRequest` tween fights the layout. After a load only one group is open — the selected one,
  or with nothing selected the first, which with the catalogue order is the first haircut
  specialization, the master's likeliest direction — so all headings fit roughly one screen instead
  of two. A tap toggles one group and leaves the others alone (not an accordion: a master compares
  two directions, and closing what they just opened is no favour); every query change opens every
  matching group, hides groups without matches entirely (no zero-count collapsed headings), and a
  no-match state replaces them with «Ничего не найдено.» and a secondary «Сбросить». The real empty
  catalogue keeps its own «Все услуги справочника уже в прайсе.» line, so `IsCatalogEmpty` and
  `HasNoMatches` stay separate flags. The expansion is snapshotted when the query goes from empty to
  non-empty and restored when it is cleared, so a master who opened «Окрашивание», searched and
  cleared comes back to their view instead of the default one; the `×` and «Сбросить» both call
  `ClearServiceQueryCommand`. New keys: «Найти услугу» → “Find a service”, «Сбросить» → “Reset”,
  «Очистить поиск» → “Clear search”; «Ничего не найдено.» is reused. The rules live in
  `BarberSearch.Mobile.Core` (`ServiceQuery`, `IsServiceSearchVisible`, `HasNoMatches`,
  `ClearServiceQueryCommand`, `ToggleGroupCommand`, and on the group
  `IsExpanded`/`VisibleServices`/`MatchCount`/`ApplyQuery`), so the page keeps only the rotation,
  the field wiring and the existing scroll/pulse animations. Tests add 16 cases (1742 total):
  the filter's substring, case and «ё» rules and its spaces-only query, groups hidden and their
  counts following the query, the no-match flag kept apart from the empty catalogue, the
  first-group-only default, the selection opening its group, a toggle that leaves the neighbours
  alone, the query opening every matching group, the restored expansion after clearing, and the
  query leaving the choice and the duration untouched.

- **A specialization is a badge, and its description opens on a tap.** The card used to print every
  specialization as a name with its catalogue description underneath, always visible, which turned
  the block into a wall of text; the web now renders the names as badges and puts the description in
  a hover tooltip, and the phone follows the web structure with a touch input model instead of the
  hover one. Each name is a chip in a wrapping `FlexLayout` — `Muted`/`MutedDark` background,
  `Padding="8,4"`, `RoundRectangle 6`, 12 pt and `Margin="0,0,8,8"` — literally the payment chip of
  the same card, so the badge height and the vertical distance between two rows are the same in both
  blocks, and the description is no longer visible by itself. A separate wrapper used to give the
  chip a 44×38 pt target with a 4 pt horizontal and no vertical margin, and that extra row height
  alone made the badges stand farther apart than the payment ones: the frame is the target now, the
  8 pt margin is the whole gap, and the row is exactly as tall as the payment chip plus that margin.
  This is a deliberate deviation from the ≥ 44 pt target rule of §7.4, the same trade the web makes
  for its badge-shaped tooltip trigger: the requested equality with «Оплата» is a layout fact, no
  wrapper can be taller than the chip without pushing the rows apart, and the description stays
  reachable as the chip's own tap and as the `Hint`. The chip without a description is still a
  static target, and the margin is the only spacing — nothing sits between the rows.
  Hover does not exist on a phone, so a tap replaces it: the tapped chip opens a `Muted` panel with
  the description directly under the row of chips, a second tap on the same chip closes it, and a tap
  on another chip moves it — at most one description is open. A chip whose catalogue entry has no
  description is static: the tap changes nothing, no empty panel appears, and `HasDescription` still
  decides. The selected chip gets a visible state built only from the existing tokens — a 1 pt
  `Primary`/`PrimaryDark` frame through a `DataTrigger` on `IsSelected` — and the description text
  beside it is the second, non-colour signal. The gesture hangs on the frame itself, which also
  carries the name as `SemanticProperties.Description` and the description as
  `SemanticProperties.Hint`, so TalkBack reads both without a tap (an empty `hint` on a chip without
  a description) while the panel is an ordinary visible `Label` that the reading order reaches. The
  state lives in Core:
  `BarberSpecializationOption` is an `ObservableObject` with `IsSelected` — the slot chip does the
  same — and `ToggleSpecializationCommand` on the card clears the previous chip and updates
  `HasSelectedSpecializationDescription`/`SelectedSpecializationDescription`; a profile reload clears
  the choice, because the new answer brings new chip instances and the old reference would show a
  specialization that is no longer on the screen. The card keeps one specialization list, so the
  panel and the chips cannot disagree, and `BarberPage.xaml.cs` only passes `TappedEventArgs.Parameter`
  to the command, as `OnPhotoTapped` passes the frame. The block sits right under «Работы» and
  immediately before «Услуги», so the directions are read before the price: a deliberate
  mobile-only placement, recorded here rather than left silent — the web keeps «О мастере»
  between «Специализации» and the price list, while the phone has its own card order and this
  slice only moves the badges inside it. No new key, colour, font, radius or icon enters the app.
  Tests add
  6 cases (1767 total): the tap that opens a description (trimmed), the second tap that closes it,
  the switch that leaves only the new chip open, the static chip without a description that changes
  nothing, the reload that resets the choice, and the empty list that still hides the section.

- **Favourites are an account list plus one toggle on the barber card.** The web has no
  favourites surface at all, so this slice is mobile-only by necessity (the §8.3 deviation is
  recorded here): the account hub gains a secondary button «Избранное», which pushes
  `FavoritesPage` over the profile stack exactly like «Мои отзывы», and the barber card's header
  gains a 44 pt heart tile. The list reads `GET api/users/me/favorites` on the first appearance —
  no pagination, the server returns every row newest first — silently re-reads it on the return
  from a card, refreshes on pull, and shows loading, empty, error and signed-out states. A row is
  the account-hub anatomy: initials, name, grade, rating, place, and a muted «Не в каталоге» /
  «На проверке» badge when the public card would answer `404`; the whole row opens the master.
  The heart reads its state from that same list, is hidden on one's own profile and without a
  session, shows an indicator while it reads or writes, and calls
  `POST|DELETE api/users/{userId}/favorites/{barberProfileId}` on the bearer client.
  `409 user.addFavorite.duplicate` and `404 user.removeFavorite.notFound` count as success, so
  the first tap also repairs a state read that failed. The mark is lucide `heart` in the same
  light/dark pair as the other icons; no colour, font or radius enters the app. The list has no
  unfavourite action of its own — removal stays on the card, where the state is visible — and
  the search result rows carry no heart: they bind straight to `BarberSearchItemResponse`, and a
  per-row toggle would restructure that list for one mark.
  Tests add 47 cases (1853 total): the client, the list states and its auto-retry, the toggle's
  add/remove, the idempotent `409`/`404`, the self-profile and signed-out hiding, its busy state,
  and the card wiring.

- **The salon card carries the web's owner actions, and the phone folds the web's two edit buttons
  into one page.** The card used to end with «Скопировать адрес» and «Открыть расписание этого
  салона»; both are gone. The schedule jump was dropped from the web in the same slice
  (`fix/salons-drop-schedule-button`): the «Расписание» section has its own picker, and the section
  carries no second navigation into it — the schedule's deferred `SelectSalon` went with the button,
  so whether a salon is shown is decided by the schedule's own `SelectedSalon` alone. Copying the
  address is a browser convenience — the phone already opens the same string with «На карте», and
  `FullAddress` stays for that. In their place
  the card shows the web `barber-salon-card.tsx` owner actions, as two mobile shapes: «Изменить
  данные» opens `barber-salon-edit` (address, time zone and contacts on one screen, sent as the
  web's two independent `PUT`s, address first) and «Мастера салона» opens `barber-salon-barbers`
  (the name/email search with attach above the roster, then the attached barbers, the owner badge
  and «Открепить»).
  Both are visible only when `salon.OwnerUserId` equals the current account, like the
  web's `canEdit`: the section lists every attachment, including a place another master owns, and
  an admin-created place has no owner at all. The account id costs one `/me` read per visit, cached
  for the section's lifetime; a failed `/me` leaves the list working and simply hides the two
  buttons, and the salons are never failed over it. The edit page keeps the stored latitude and
  longitude — the phone has no map editor, and a hand-typed `0, 0` would erase the salon's point —
  shows the postal code the web shows on edit, and, when the address saves but the contacts fail,
  stays open with the contacts reason and no announcement instead of pretending the whole form was
  lost. The barbers page never detaches the owner (`CanDetach` is false before the request is
  built, and the server also answers `409 salon.barbers.owner`) and re-reads the roster after every
  action, because `204` carries no rows; `409`/`404` mean a race with another device, so the roster
  is re-read and the reason stays. The
  edit page announces in the section and pops; the barbers page keeps its screen open — a roster is
  a sequence of actions, not one save — and only writes the banner the person sees on return. The
  section re-reads on `Pop`, exactly like «Создать салон» and «Добавить салон». No package,
  colour, font or icon enters the app; `POST api/salons/own` keeps its own page.
  Tests add 117 cases (2002 total): the six client methods, the edit form's order and bodies, its
  partial failure, its cancellation and its time-zone insertion, the roster states, the owner rule,
  the debounced candidate search, attach/detach with their codes, and the section's `CanEdit`.

- **The salon barbers page has the web's add block above the roster again.** The candidate half was
  dropped as web work (§1), although the web kept it and PR #229 only moved it; the page now
  repeats both halves in that order: «Добавить мастера» with the hint «Найдите мастера по имени или
  email. Минимум 3 символа.», the `Поиск мастера` entry, the candidate rows with «Добавить» and the
  search's own loading, empty («Ничего не найдено. Уточните имя или email.») and error states; then
  «Работают в салоне» with the roster. That order is the web's after PR #229
  (`salon-barbers-dialog.tsx`): a long roster cannot push the field out of sight. The phone uses
  two cards rather than the web's separator — the rule read as the edge of one form. The search
  keeps the web's bounds and rhythm: 3–100 characters, a 300 ms debounce, the previous request
  cancelled, an auto-retry that repeats exactly the failed query and a «Повторить» once the loop is
  exhausted; a failed search never blanks the roster. Success is the web's sentence, «Мастер
  добавлен: Имя.», written to the «Салоны» section's banner the person sees on return. The page
  keeps its roster workflow open, resets the search and re-reads the roster after every action
  (`204` carries no rows), and `409`/`404` re-read both lists and keep the reason. Rows still
  follow `BarberSummary` in `salon-barbers-dialog.tsx`: the lucide `users` mark in `MutedForeground`
  before the name (`users_light`/`users_dark`, the same 18 pt light/dark pair as the other icons),
  the name in `GeistSemiBold` 16 and the email at 14. That name is a deliberate step past the web's
  `font-medium` and its 14 pt email — the roster is read at arm's length, and the name is the only
  line that tells one barber from another — recorded here as §8.3 requires. «Открепить» still asks
  before it writes: the web's inline «Убрать … из салона?» panel with its warning (the schedule
  stays as history, new bookings become unavailable) becomes the platform `DisplayAlertAsync` that
  already guards review deletion and booking cancellation, so the row's button calls a page handler
  and `DetachCommand` still does the write. Tests restore the 17 cases the removal dropped and add
  the manual retry (2083 total): the search hint, debounce, cancellation and retry, attach with its
  codes, and the candidate list.

- **«Изменить данные» suggests a city and an address like the create form.** The edit page used to
  leave both fields as plain input while «Создать салон» had inline suggestion rows; the owner's
  edit form now runs the same `CitySuggestions`/`AddressSuggestions` classes, with the same 250 ms
  debounce, minimum lengths, quiet failure, «Ничего не найдено.» rows and the «Начните вводить …»
  placeholders. The address field stays editable without a city (the web disables only the
  suggestions) and shows «Сначала выберите город.» under it; address queries carry the city and the
  provider token after a city pick. A picked address fills the postal code the edit page already
  shows and keeps the stored latitude/longitude untouched — the phone has no map editor, so the
  salon's point must survive an address change. `Initialize` closes both lists and resets the
  provider/snapshot, so prefill never queries or opens a list. No new package, colour or key: the
  page reuses the existing localization entries. Tests add 7 cases (2016 total): prefill silence,
  city typing/pick with the provider, address typing/pick with the postal code, a manual address
  edit and a city change clearing the suggested values, the blank-city hint, and the preserved
  coordinates.

- **The salon's working hours arrive with the schedule, and the phone never counts slots.** The
  frame is `BarberScheduleSalonResponse.WorkingHours` plus `Kind`, i.e. the same response the week
  already comes in — no second request, no local arithmetic, and the server still trims the slots
  it sells. The frame is hard only for `PlaceKind.Salon` and `RentalStudio`, the two kinds the
  server answers `409 barberSchedule.outsideSalonHours` for; `SoloStudio`, `Home` and `Mobile` get
  the same warning but keep saving allowed, because the client must not forbid more than the
  server does. An unknown `kind` (an older server) counts as soft for the same reason. Weeks
  without hours behave exactly as before: no frame block, no captions, `CanSave` unchanged. The
  frame line collapses equal consecutive days («Салон: пн–пт 10:00–20:00, сб–вс — закрыт»), an
  offending day is captioned with the boundary it breaks, and both strings carry
  `SemanticProperties.Description` so the frame is not colour alone. Times are printed `HH:mm`
  invariantly: `TimeOnly` in the device culture would read «10:00 AM» on an English phone. The
  `409` is not a conflict with bookings — it goes into the ordinary error block with «Расписание
  выходит за часы работы салона. Поправьте отмеченные дни.» and never opens the `force` dialog,
  because repeating with `force` cannot change the answer.
- **The owner sets the hours on «Изменить данные», and an address edit cannot invent a frame.**
  The web keeps hours in a dialog of its own; the phone has one save button, so the section is
  the third step of the page save (location → contacts → hours) and the `affected` masters are
  announced as persistent text in the «Мои салоны» banner — «Часы сохранены. За новую рамку
  вышли: Иван (вт, пт), Пётр (сб). Попросите их поправить график.» — because a toast would be
  gone before the names are read. The section is visible only to the owner (`CanEdit`) and reads
  its hours with a separate `GET`; empty hours show the web's Mon–Fri 10:00–20:00 template instead
  of hiding the section, but the template is written only after the owner edits a day or when the
  salon already had hours. That is the deliberate deviation from the web dialog: there the hours
  form is opened on purpose, here it shares the save button, and writing the template on a plain
  address change would silently narrow every barber's slots. Clearing is a confirmed `DELETE`
  (the backend has it, the web has no such control) that resets the form and keeps hours
  unwritten until the next day edit, so saving contacts cannot resurrect the removed frame. The
  time zone is named once in the section description, not in each of the seven rows. Tests (2115
  total) cover the frame rendering and both kind strengths, the vanished frame without hours, the
  `outsideSalonHours` error path, the seven-day payload and its validation, the `affected` text,
  `DELETE` and the owner-only visibility.

- **Biometric sign-in is a sealed session, not a dialog over an open account.** While it is on,
  the token pair is not in the ordinary store at all: `SealedTokenStore` keeps a JSON blob
  encrypted with AES-GCM under a 32-byte data key `K`, and `K` exists on disk only wrapped by a
  platform key — an Android Keystore AES-256-GCM key with `setUserAuthenticationRequired(true)`
  and `setInvalidatedByBiometricEnrollment(true)`, or an iOS Keychain item with
  `SecAccessControl.UserPresence` and `WhenPasscodeSetThisDeviceOnly`. Unwrapping or reading `K`
  is itself the biometric confirmation, so `TokenSession` honestly reads `null` while the session
  is sealed, `IsAuthenticated` stays false, the app behaves as signed out, and no background path
  (refresh handler, push, list auto-refresh) ever shows the system dialog — only «включить»,
  «выключить» and «войти» do. The envelope exists because the server rotates the refresh token on
  every exchange: a key that demanded Face ID per use would ask for it every 15 minutes, so the
  confirmation unlocks `K` once per process and later writes with the in-memory copy are silent;
  killing the process means the next launch asks again. `K` is created once at enable time, the
  blob is a versioned `{v, nonce, ciphertext, tag}`, and a corrupted blob, a foreign key or a
  failed tag is `null` plus cleanup, never an exception — the same rule
  `SecureStorageTokenStore` already follows for a lost encryption key.
- **Three failed confirmations, not five.** `QuickSignInPolicy.MaxAttempts = 3` is one constant
  shared with the 4-digit code slice, whose counter lives on the server, while the biometric
  counter lives in `QuickSignInSettings.FailedAttempts` so a restart cannot reset the rule. A
  wrong fingerprint or face and a system biometric lockout spend an attempt; the negative
  button, a system cancel and a dead key do not — `ISessionKeyProvider.LastFailure` carries the
  reason, because a bare `null` cannot express the difference. The third failure deletes the
  blob, turns the flag off and leaves `BlockedNotice` for the sign-in form. The honest price is
  that two wrong touches in a row send a person to the password: that is deliberate in favour
  of a closed session, and the password is always reachable — the card carries «Войти по
  паролю» and the «Профиль» form is unchanged in every state.
- **What biometric sign-in does not protect against.** It protects the session on this phone, not
  the account. A rooted or jailbroken device and USB debugging let whoever executes code as the
  app read the session after one successful confirmation, exactly like the app itself. A person
  who adds their own fingerprint or face to the system invalidates the Keystore/Keychain key; the
  app detects that and demands the password, which is correct, but it is not protection from that
  person. The 4-digit code gives no such protection at all — 10,000 variants — which is why it
  is checked on the server and keeps no pair on the phone; a different trade, not a stronger
  biometric. None of this makes biometrics a substitute for the server's session lifetime or
  for password hygiene.
- **«Профиль» gains a fourth state: the sealed-session card.** `IsLockedVisible` = not signed in,
  not loading and `QuickSignIn.HasSealedSession`, and the three blocks (form, hub, card) are
  mutually exclusive. The card shows the initials and «Вы вошли как …» from the settings captured
  at enable time — there is no network before unlocking — then the unlock button named after the
  phone's own biometry («Войти по отпечатку пальца» / «Войти по Face ID»), a «Проверяем…» state
  while the dialog is open, an error line with the attempts left, and «Войти по паролю», which
  forgets the binding and pre-fills the form with the stored email. `InitializeAsync` keeps its
  order: the session first, the sealed question only when there is no session. Logout keeps its
  sequence (unregister push, `POST logout`, `ClearAsync` in `finally`) and then calls
  `ForgetAsync` explicitly after `ClearAsync`, because the two clean different things and relying
  on the store's double cleanup would leave `Enabled` true without a key. A platform that became
  unavailable (biometry removed, key invalidated) shows the reason on the card and offers the
  password instead of the button; it never crashes the screen.
- **Logout still forgets the binding, but remembers the choice.** «Выйти» keeps its security
  meaning: `_pinSignIn.DisableAsync` revokes the server binding and deletes the device key,
  `_quickSignIn.ForgetAsync` deletes the sealed blob and its settings, and `POST logout` revokes
  the refresh token — so nobody holding the phone can reopen the account with a fingerprint or
  the old code. What survives is a non-secret `QuickSignInIntent` (`mode`, `accountId`, `email`)
  in `Preferences` under `barbersearch.quicksignin.intent`, written by `SecurityViewModel` only
  after a successful enable and cleared on manual disable, «Войти по паролю», a password change,
  a three-attempt block and «Не сейчас». After the next password sign-in to the same account,
  `ProfileViewModel` refreshes both services (which removes torn bindings), checks that no binding
  is already alive, and offers one card: biometrics re-enables with the system dialog, PIN opens
  `pin-setup` because the old code was revoked and cannot be restored. The two buttons are
  «Включить»/«Задать код» and «Не сейчас»; the offer never turns the «Безопасность» switch on by
  itself, and a different account clears the record instead of seeing a stranger's offer. The
  logout row asks for confirmation only while a binding is alive, naming the consequence
  explicitly. `ProfileViewModel` doubles as `IPinSetupOwner` for this one path, so the code page
  updates the same instance and the offer disappears without a reload.
- **«Безопасность» owns the switch, and it reads the binding, not the flag.** The «Быстрый вход
  по биометрии» card sits above «Пароль» with the same border and padding, a `Switch` and a
  status line. `NoHardware` hides the card entirely — a setting that cannot exist is not shown,
  the same rule as the reminders switch without `push.json`; `NothingEnrolled` and
  `NoDeviceCredential` keep the card with a disabled switch and a line that says what to fix in
  the phone settings. Enable uses the profile already loaded for the screen (no second request)
  and the switch returns to its previous position on failure; the position comes from
  `HasSealedSession` (`Enabled && blob`), so a torn binding — enabled flag without a blob — reads
  as off rather than promising a sign-in that cannot happen.
- **The 4-digit code is checked on the server, and the pair never touches the disk.** Ten
  thousand variants make a local check theatre: a PBKDF2 hash of the pair over 10,000 codes
  enumerates offline in minutes on any laptop, so a blob encrypted with the code would only
  stop a person who found the phone unlocked and cannot copy data. Instead the code goes to
  `POST api/auth/quick-sign-in/unlock`, the server answers with the ordinary `TokenResponse`,
  and `TokenSession.AdoptAsync` puts that pair in process memory and nowhere else: in PIN mode
  `SealedTokenStore.SaveAsync` writes nothing (`QuickSignInStoragePolicy` decides that, not the
  screen), `ReadAsync` returns `null`, and the pair dies with the process — the next launch
  asks for the code again. The phone remembers only `deviceId`, which is not a secret, and the
  32-byte `deviceKey`, a secret in `SecureStorage` (`SecureStoragePinDeviceStore`, one JSON
  value under `auth.pin.device`) — never `Preferences`, never a file. The `Preferences` record
  `PinSignInSettings` holds the email and name hints, the mirrored attempt count and
  `BlockedNotice`, and no code, no hash and no salt.
- **The counter is the server's, the local number is a mirror.** `failed_attempts` lives in the
  server row, so it survives app restarts and reinstalls, and `attemptsLeft` from the
  `ProblemDetails` extension is the number the line shows: `BarberSearchApiException` parses it
  so the screen never guesses. `PinSignInService` writes the mirror as
  `QuickSignInPolicy.MaxAttempts - attemptsLeft` rather than adding one to its own number,
  because counting locally would drift from the truth the moment a code is tried elsewhere.
  `PinSignInSettings.FailedAttempts` exists for the instant line and for an offline moment,
  not for the decision. A network error, a timeout, a `5xx` and a `429` spend nothing:
  `Unavailable` and `TooManyRequests` leave the mirror untouched, re-enable the keypad and
  explain the reason, because the server did not count them either. The third wrong code comes
  back as `410 quickSignIn.revoked`: the server revokes the binding, `DropBindingAsync`
  deletes `deviceKey` and the settings locally, `BlockedNotice` keeps the sentence for the
  sign-in form, and the card disappears with the binding it was offering. The password is
  always reachable: the «Профиль» form does not change in any of these states, and «Войти по
  паролю» sits on the card before the first attempt is spent.
- **What the code does not protect against.** All four limits are real and recorded rather
  than softened. Shoulder surfing: four digits are tapped on a screen and whoever stands next
  to the person reads them; blocking a screenshot is not attempted, and that is a known limit
  of this slice. A person who knows the code, or watched it once: for them it is an ordinary
  sign-in with three attempts, which is generous. Root, jailbreak and USB debugging on a live
  process: after one successful unlock, whoever executes code as the app sees the pair in
  memory, exactly as the app does — the same limit the sealed session has. And the server
  itself: the code is checked there, so a stolen table of `pin_hash` values without a
  server-side pepper is 10,000 × PBKDF2 and is enumerated in minutes, which is why the backend
  contract carries a mandatory `PinPepper` (`App:PinPepper`, ≥ 32 characters, never logged)
  and not only a salt. Nothing here is softened by the fact that the phone keeps no code: that
  protects the disk, not the person.
- **Two modes are mutually exclusive, and the storage policy decides, not the screens.**
  `QuickSignInStoragePolicy.Decide(biometricEnabled, pinEnabled)` has four rows: both off reads
  and writes the ordinary store; biometrics alone reads `null` and saves sealed; the code
  alone reads `null` and saves nothing; both on is garbage and resolves to the code's row,
  because a sealed blob in PIN mode would have no key to open it and a pair on disk would
  outlive the code. `SealedTokenStore` only executes that decision, which is why the rule is
  testable without MAUI and cannot drift between the card, the store and the service.
  `ClearAsync` removes the ordinary pair and the blob — `RemovePairAsync`, not `RemoveAll`,
  because the device key shares that `SecureStorage` — but never the PIN binding: a `401` and
  the session-ending `ClearAsync` leave the binding alive, since a binding is a way in, not a
  session, and the next sign-in can use the code again. The binding goes away only on the
  explicit logout button (`DisableAsync`, before `POST logout`), on «Войти по паролю», on the
  switch in «Безопасность» and on a password change. Enabling the code wipes the pair and the
  blob with `ClearStoredAsync` while the in-memory session survives, so the person stays
  signed in but the next launch needs the code. `PinSignInService.RefreshAsync` cleans the
  torn states — enabled without a device, a device without the flag — and resolves "both
  enabled" in favour of the code by deleting the blob and resetting the biometric `Enabled`.
- **The «Профиль» card appears when either binding exists, and the two modes render
  differently.** `IsLockedVisible` = not signed in, not loading and `HasSealedSession ||
  PinSignIn.HasBinding`; `IsPinLockVisible` then wins over `IsBiometricLockVisible`, so one
  card is shown and never both. The code card takes the initials and «Вы вошли как …» from
  the settings written at enable time and makes no request before the code, like the sealed
  card. Its keypad is hand built — `PinKeypad` in Core, `PinKeypadView` in the app — and is
  deliberately not an `Entry`: the system keyboard would bring autofill, suggestions and the
  clipboard to a four-tap secret. The four dots are `BoxView`s, not «●»/«○» glyphs, so a font
  without those characters cannot change their size; the keys are a 3×4 grid 56 pt high with a
  44 pt minimum, and each has a semantic label — «Цифра 1» … «Стереть» — set in code-behind
  through `PinSignInText.Digit`. The delete key is the one key without visible text: it shows
  the backspace icon (`delete_light`/`delete_dark`, a tag outline with an X, 24 pt) and keeps
  «Стереть» only as its screen-reader label, set through `PinSignInText.Delete`. The fourth
  digit submits by itself: `PinKeypad` disables the keys before awaiting the check, the
  owner clears the dots and re-enables them before the next try, and that fourth tap is the
  only action that spends an attempt — collapsing the app before it, a network failure and a
  `429` do not. «Проверяем…» is the line while the request is in flight; the card offers
  «Войти по паролю» in every other state.
- **«Безопасность» gains the «Код-пароль» card, and the setup is a page, not a dialog.** The
  card sits beside «Быстрый вход по биометрии», above «Пароль», with the same border, 16 pt
  padding and `RoundRectangle 10`; its `Switch` reads `PinSignIn.HasBinding`, not `IsEnabled`,
  so a flag that outlived its device reads off, and turning it on opens `PinSetupPage` (route
  `pin-setup`) while the switch stays off until a code is actually saved. It is a Shell page
  over the «Безопасность» stack rather than a dialog because MAUI has no input dialog, an
  `Entry`-based one would bring the system keyboard back, the page survives a folded app, and
  after success it is popped with `..` so «назад» cannot return to a form that could set the
  code twice; «Отмена» and the system back change nothing. `PinSetupViewModel` asks twice —
  choose, then repeat — and a mismatch goes back to step one with cleared dots and no request
  at all; a match calls `SetPinAsync` on the same `SecurityViewModel` instance that opened the
  page, passed as the `owner` route object, so the switch and the status line update in it and
  «Код-пароль изменён.» is not overwritten by a reload. The modes stay exclusive both ways:
  turning the code on first forgets the biometric blob and settings, and cancelling the page
  leaves biometrics off instead of half on; turning biometrics on while the code is bound
  first calls `DisableAsync`. A password change forgets the binding locally with `ForgetAsync`
  — no network, because the server already revoked every binding in the same transaction as
  the refresh tokens — so the card cannot offer a code that opens nothing.
- **The last sent search is saved on the device and restored after a restart.** Android (and, on
  an unlucky day, iOS) may kill a backgrounded process, and the person who went to the maps and
  came back expects their filters and results, not the splash screen and an empty form. Only the
  search that actually went to the network is stored — written in the non-silent `LoadResultsAsync`
  right after geolocation is applied and before the API answer, so a draft that was never
  confirmed by «Найти» is never saved, and a failed request is saved just like a successful one.
  The snapshot is a JSON string of `SavedSearch` (seven filters, latitude/longitude, `SavedAt`)
  produced by `SearchStateCodec` in Core — web-style property names and enum **names**, so a
  reordering of `SalonType` cannot corrupt it, plus the time as invariant `HH:mm` — and kept in
  `Preferences` under `barbersearch.search` by `PreferencesSearchStateStore`, next to
  `barbersearch.theme` and `barbersearch.locale`; on Android that is `SharedPreferences` in the app
  sandbox, on iOS `NSUserDefaults`, which survive process death, force-stop and reboot on any
  vendor ROM, and the same code runs on every device with no `Build.Manufacturer` branches and no
  «disable battery optimisation» prompt. A snapshot written by the previous version may still
  contain `language`: unknown properties are skipped on decode, so the file reads instead of
  crashing, and the removed filter simply does not come back. On the first appearance of the tab
  `InitializeAsync` applies the simple filters, the position and the city at once (the city with
  suggestions suppressed and the geocoder never called), applies the specialization and service ids
  only after both catalogues have answered (an id that vanished is «Любая …», not an error), and
  then runs exactly one search with `withLocation: false`: the coordinates come from the snapshot,
  so no permission dialog is shown, and a snapshot without coordinates sends the request without
  them, exactly as the original one did. A catalogue failure restores the simple filters and
  waits — pressing «Повторить» or the silent catalogue retry finishes the restore with the same
  single search — and a normal return from the background does nothing, because `_isInitialized`
  is already `true`. The snapshot lives 24 hours: an older one is dropped and deleted, because a
  day-old date and results are worse than an empty form. Broken JSON, a missing key, a corrupt
  time and unavailable `Preferences` all read as «no snapshot», so the cold start falls back to
  the old path; nothing about the city, the coordinates or the snapshot is logged, and the slice
  deliberately does not fight the system (no foreground service, no battery-optimisation
  exemption): the right outcome is an unnoticeable restart, not an unkillable process.

- **The salon card gets «Часы работы», and the hours form is one shared section.** The action sits
  where the web card puts it — after «Мастера салона», before «Изменить данные» — and only for the
  owner whose response actually carries `workingHours`: `BarberSalonItem.CanEditHours` is
  `CanEdit && WorkingHours is not null`, so an old backend that does not send the field shows no
  button at all, while `[]` is a legitimate "not set" and does show it. The API client makes that
  distinction before the item exists: the server writes an empty week as an explicit
  `"workingHours": null`, which C# cannot tell from an absent property, so `GetSalonsAsync` checks
  the raw payload for the property and turns an explicit `null` into `[]`; only a missing property
  stays `null`. The button opens
  `barber-salon-hours`, a separate Shell page over the cabinet instead of the web's
  `SalonHoursDialog`: MAUI has no form dialogs, the page keeps the salons section underneath, and
  the back gesture is the cancel. The form itself moved out of `BarberSalonEditPage` into
  `SalonHoursSectionView`, a `ContentView` bound to `SalonHoursViewModel`; both the edit page and
  the new page use it, so the seven day cards, the day-off switch, the two 44 pt time pickers, the
  per-day error, «Сбросить часы» (confirmation now inside the ContentView) and the status and
  error lines are laid out once. The new page differs in two things: the salon description sits in
  its header without a repeated section title, and «Сохранить» is pinned below the scroll in a
  top-bordered bar, always visible while loading or invalid but disabled — seven rows of time
  pickers are longer than a phone screen, so the action must not be buried.
  `SalonHoursViewModel.SaveAsync` gained an optional `force` before the cancellation token: only
  the standalone page passes `force: true` and therefore
  writes the untouched weekday template, as an empty web dialog does, while the edit page keeps
  skipping it and saving an address alone still cannot silently narrow every barber's slots. A
  failed write stays in the section without closing the page, cancellation exits quietly, and the
  «Сбросить часы» confirmation remains a platform dialog. The new page reads the week with its own
  `GET` like the edit page, so a stale list row is never the form; the card field is only the
  availability flag. No new package, colour, font or localization key enters the app. Tests add
  16 cases (2326 total): the card flag (missing field, empty hours as the owner, hours but not the
  owner), the explicit-null and missing-field payloads at the API boundary, page initialization
  with name, zone and description, the prefill after
  `LoadCompletion` and the disabled save after a read failure, the forced save of the untouched
  template, the affected barbers message, an invalid day that sends nothing, a failed write that
  raises no `Saved`, the clear round trip, the busy/button text reaction, and the two `force` cases
  on the section (it writes the template, but never an invalid week).

- **The master cabinet's «Записи» rows give every action a half-row button in its own cell,
  with the spacing on the wrapper.** In the date-driven schedule each action — «Подтвердить»,
  «Завершить», «Неявка», «Перенести», «Заметка», «Цена», «Отменить» — sits in its own `Grid`
  with `FlexLayout.Basis="50%"` and `Padding="4,0,4,8"` inside the existing wrapping `FlexLayout`,
  so the visible ones pack two per row: 8 pt between a pair, 4 pt at the outer edges, 8 pt under
  each cell, every label 16 pt and every button 52 pt tall instead of the style's 14/44 default.
  The padding sits on that wrapper, not in a `Margin` on the `Button`, for the arithmetic the
  «Работы» tiles record at `Basis="48%"`: a margin adds to the flex basis, so two half-width
  buttons would each claim more than half the row and wrap one per line, and the wrapper also
  keeps the padding out of the button's own measure. `IsVisible` moved onto the wrapper too,
  because a hidden `Button` inside a still-visible wrapper would leave its cell in the line:
  hidden actions must leave no holes. «Отменить» is last because it is irreversible; the same
  template serves «История», where a past confirmed row cannot be cancelled and a completed,
  cancelled or no-show row shows at most «Цена», so the order changes nothing there. The spinner
  left the `FlexLayout` for a centred row below it; inside, it would take a 50% cell. The compact
  «Занять» and the pinned «Записать клиента» keep their own sizes: different controls, not part
  of the row's action set. No new colour, font, radius, package or localization key enters the app.

- **The customer «Записи» card reuses the master cabinet's half-row action cells.** In
  «Предстоящие» and «История» each action — «Перенести», «Позвонить», «Оставить отзыв», «Отменить»
  — sits in its own `Grid` with `FlexLayout.Basis="50%"` and `Padding="4,0,4,8"` inside the card's
  wrapping `FlexLayout`, exactly as `BarberBookingsView` does: the visible buttons pack two per
  row, 8 pt between a pair, 4 pt at the outer edges, 8 pt under each cell, every label 16 pt and
  every button 52 pt tall instead of the style's 14/44 default. The padding stays on the wrapper
  and `IsVisible` on the wrapper — never a `Margin` on the button and never a hidden `Button`
  inside a live cell — for the flex-basis and hole reasons the cabinet bullet records. «Отменить»
  remains last. «Оставить отзыв» is the one label the cabinet's 14,10 inset cannot hold at 16 pt —
  about 125 pt of text against 116 pt of a half row on a 360 pt phone and 96 pt on a 320 pt one —
  so that button alone carries `Padding="4,10"` (136 pt of text room at 360, 161 pt at 411) and
  `LineBreakMode="TailTruncation"`, because even zero padding leaves it 1 pt short of a 320 pt
  half-cell and `WordWrap` cannot fit two 16 pt lines into the 52 − 20 pt content box; its outer
  size and font do not change, so the row stays uniform. «Отзыв отправлен» is a status, not an
  action, and moved out of the `FlexLayout` to a full-width 12 pt `MutedForeground` caption under
  the buttons: inside it would take a 50% cell, the argument that moved the cabinet's spinner out.
  Unlike the cabinet there is no `IsBusy` on the customer item, so no wrapper trigger and no
  spinner, and the `IsCancelling` trigger stays on «Отменить»; a lone visible action stays
  half-width, as in the cabinet, because stretching it would make the same button a different size
  per status. No new colour, font, radius, package or localization key enters the app.

- **The «Сообщения» tab is a hub; «Поддержка» is the nested chat and history; the map placeholder
  is gone.** The tab mirrors the web `/account/messages`: without a session `MessagesPage` shows
  the sign-in gate («Войдите, чтобы открыть сообщения»), and with one it explains the section and
  lists a single «Поддержка» card with the lucide `life_buoy` icon. The list is the hub's reason
  to exist and stays extensible for future message sections. The card opens `SupportPage` on
  route `support` — the old chat page renamed, with `MessagesViewModel` unchanged — and the tab
  bar is hidden there (`Shell.TabBarIsVisible="False"`); history and the request detail stay
  nested over the support stack (`SupportHistoryPage`, `SupportRequestPage`), and
  `SupportRequestPage`'s bottom button now returns to the hub and reads «Назад к сообщениям».
  `SupportPage` carries the web `/account/messages/support` slice, adapted to a phone: it shows
  the active request, a just-closed request read-only, or the intro with four topic chips
  (Booking, Payment, Account, Other; default Other) and a pinned composer; «История» opens
  `SupportHistoryPage` (closed requests, opaque cursor, «Показать ещё» with a retry that keeps the
  cursor) and a row opens `SupportRequestPage` read-only with the safety warning and no input. The
  safety warning is always visible, the operator is always «Поддержка», and the app invents no
  greeting, auto-reply, typing indicator or optimistic message: only server messages are shown.
  History is a page instead of the web's inline disclosure because on a phone the chat owns the
  screen and the back stack is the return path. The tab route moved from `map` to `messages`, the
  icon from `tab_map.png` to `tab_messages.png` (the web's `message-square`) and the Android
  long-press hint to «Сообщения и поддержка».
  Polling is a page-owned 7-second timer, active only while the support page is visible and an
  open chat is shown; it stops in the background and on the history/detail pages, and the
  ViewModel also accepts a visibility flag, so a load that finishes after the user leaves never
  marks a reply read. A reply that closes the active request is detected by `/active` returning
  nothing followed by reading the previous request; the closed thread stays on screen read-only
  with «Начать новое обращение». A `hasUnread` detail sends one `POST …/read`, failures are
  silent. A `clientMessageId` is generated per attempt and reused across retry while the target,
  topic and text are unchanged; the draft survives failures, `409` and `404` and clears only
  after server success. `409 alreadyActive` / `closed` / `invalidStatus` / `conflict` show a
  notice and quietly reload the active request; `401` returns the sign-in gate; an account switch
  clears the chat and draft through `SessionGeneration`. A mutation epoch drops a load that
  started after a send began, so a pre-commit snapshot cannot overwrite a just-sent message.
  The unread count is one singleton `ISupportUnreadService`/`SupportUnreadService` in Core: it
  reads `GET support/unread-count`, exposes `Count`/`HasUnread`/`BadgeText` (0 is hidden, numbers
  up to 99 are shown, above that «99+»), raises `Changed` only when the count really changes, and
  keeps no polling timer. The service discards an answer (or failure) from an older
  `TokenSession.SessionGeneration`, coalesces concurrent refreshes into one request plus a single
  follow-up read, clears to zero on `SessionEnded`, refreshes on `SessionStarted`, and hides the
  badge on every error, `401` and an unauthenticated session. The count is refreshed when the app
  window resumes, when the hub appears, when the support page appears and after sign-in; the tab
  bar is hidden on `SupportPage`, so returning to the hub after reading is the moment the badge
  clears.
  The badge is native because MAUI 10.0.20 has no Shell badge API. Android's
  `TabHintShellRenderer` overrides `CreateBottomNavViewAppearanceTracker` and its tracker draws a
  Material `BadgeDrawable` (background #CE0000, white text, two-character cap, `Number` = count,
  `RemoveBadge` at zero) with the content description «Сообщения, непрочитанных: {0}». iOS's
  `SupportBadgeShellRenderer` (registered for `AppShell`) returns a custom
  `ShellTabBarAppearanceTracker` that sets `UITabBarItem.BadgeValue` from `BadgeText` and the
  badge colour #CE0000; VoiceOver reads the native tab badge. Both find the messages tab by the
  `ShellContent` route `messages` through `Navigation/SupportBadge.cs`, take the singleton from
  DI, subscribe once, marshal `Changed` to the main thread, hold the tab bar or controller by
  weak reference and unsubscribe in `Dispose`. The iOS code is compile-checked only
  (`-f net10.0-ios -t:Compile`); a full iOS run needs macOS.
  The support slice's suite adds 126 cases for the API client, errors, text and all three
  ViewModels; the hub slice adds 30 more (2731 total): 24 for the unread service and 6 for
  `SupportText.BadgeCount`. No new package, table, colour or font enters the app; the two
  life-buoy icons are the theme pair `life_buoy_light`/`life_buoy_dark` at 18 pt with stroke 2.

- **The support topic chips pack two per row in equal half-row cells.** On `SupportPage`'s intro
  the four chips under «Тема обращения» — «Запись», «Оплата», «Аккаунт», «Другое» — each sit in
  their own `Grid` with `FlexLayout.Basis="50%"` and `Padding="4,0,4,8"` inside the existing
  wrapping `FlexLayout`, still bound to `TopicOptions` through `BindableLayout`, so the list stays
  data-driven rather than a hardcoded 2×2 grid. The visible chips pack two per row: 8 pt between a
  pair, 4 pt at the outer edges, 8 pt under each row, 44 pt tall targets. The padding sits on the
  wrapper, never a `Margin` on the `Button`, because a margin adds to the flex basis and the chips
  would wrap one per line, exactly as the bookings action-row bullet records; the button fills its
  cell and keeps its 14,0 padding, command and accessible description. Selection is unchanged: the
  same `BackgroundColor`/`TextColor` theme bindings and the `IsSelected` `DataTrigger`. No new
  colour, font, icon, package or localization key enters the app.

- **The master cabinet reaches the same support chat from «Ещё», with the support unread count on
  the «Поддержка» row and on the «Ещё» tab.** «Поддержка» is a menu-row action, not a cabinet
  section: it sits above «Мой кабинет» with the lucide `life_buoy` `CabinetIcons.LifeBuoy` and
  pushes the existing `SupportPage` over the cabinet, so the Shell back stack returns to the
  cabinet. The «Ещё» gate is unchanged: the row appears only where the cabinet itself is ready
  (Barber role with a profile), and the approval state is not part of it. `SupportRoutes` in Core owns
  the three support routes and the `source=cabinet` query that travels from the chat through
  `SupportHistoryPage` to `SupportRequestPage`: there the bottom button reads «Назад к истории»
  and pops to the history instead of the customer `//messages` hub. The customer flow passes no
  source and keeps its wording and destination. The count is the same singleton
  `ISupportUnreadService` the client `Messages` tab uses: `BarberCabinetViewModel` takes it as the
  last optional constructor parameter and exposes `SupportUnreadCount`/`HasSupportUnread`/
  `SupportUnreadBadgeText`; `RefreshUnreadAsync` refreshes it, so the cabinet's appearing,
  resume and 60-second timer refresh it the same way as the bell and failures stay silent.
  `CabinetTab` and `CabinetMenuRow` gained an optional `BadgeText` drawn as the same #CE0000
  `DestructiveSolid` pill with white digits as the client badge, on the More tab and on the
  Support row; the accessible description becomes «…, непрочитанных: N». The client
  `SupportBadgeShellRenderer`/Messages tab badge is untouched. The chat, its offline cache and
  outbox, read mark and poll timer are reused as-is. Localization adds «Назад к истории» and
  the generic unread format key; 28 new tests cover the route/source rules, the cabinet badge
  states and the English wording.

### Offline reading (stage 1)

- Stage 1 is network-first with a cache fallback: `IOfflineReader.ReadAsync` calls the API online
  and writes a successful response to `ILocalCache`; on a retryable failure (transport, 5xx,
  408/429, timeout with a live token) or when `IConnectivity.IsOnline` says offline it serves a
  valid cached entry until its TTL, while `400`/`401`/`403`/`404` and caller cancellation pass
  through untouched. `IConnectivity` is only a hint: a false "online" still falls back after the
  failed request.
- Keys are namespaced `public:` for shared data and `user:` for the current session's data; the
  user id is deliberately absent from keys because `TokenSession.ClearAsync` clears the whole
  `user:` space through `ISessionDataCleaner` (a session-less cold start does the same in the
  background). The public cache survives sign-out and the user cache survives restarts and token
  rotation.
- At stage 1 the only new package was `Microsoft.Data.Sqlite` in `BarberSearch.Mobile.Core`; one
  `cache_entry` table in `offline-cache.db` under the private app data directory, JSON in
  `ApiJson.Options`, no ORM, no encryption at that stage. Stage 4 replaces that package with
  `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlcipher` and encrypts the databases.
  `InMemoryLocalCache` is the test double.
- At stage 1 writes stay online-only and are not queued or applied optimistically. At that stage
  booking slots, city suggestions, images/media, tokens, the push token, PIN/biometrics and
  theme/language were not cached. This stage has no background sync, outbox, delta endpoints or
  realtime; cached screens refresh through their existing triggers (appearance, pull-to-refresh,
  the existing 30 s/7 s/60 s timers, search and retry). Stage 2 added the outbox, stage 3 the OS
  background sync, delta and conflict handling, and stage 4 the slot cache, the public media
  cache, offline booking creation/rescheduling and database encryption (see below); realtime,
  silent push and local-first screen reads remain out.
- Screens opt in with a trailing optional `IOfflineReader? offline = null`; `null` keeps the old
  code path and texts. The only new UI string is `OfflineText.Notice` (one pair in
  `en.json`); `Controls/OfflineNoticeView` is bound to `OfflineNotice`/`HasOfflineNotice`, and a
  cached read never replaces a terminal response.

### Offline writes (stage 2)

- Stage 2 writes are outbox-first for `FavoriteSet`, `BookingCancel`, `ReviewCreate`,
  `ReviewUpdate`, `ReviewDelete`, `SupportMessageSend`, `SupportRequestCreate` and
  `ProfileUpdate`: every production call goes through `IOutbox.EnqueueAsync` even online, and a
  sync run is requested right after. `IOutbox`/`IOutboxSync` are optional trailing ViewModel
  parameters; `null` keeps the old direct-API path for compatibility tests and DI-less screens.
- The outbox is a separate `offline-outbox.db` (its own schema, `seq` ordering and indexes) and
  is not part of `ILocalCache`. The cache stores only confirmed server responses; optimistic
  state is an in-memory overlay in the ViewModel. The outbox is deliberately **not** registered
  with `ISessionDataCleaner` and `TokenSession` is unchanged.
- Idempotency keys are request-body fields, not a global header. A row's key is generated once
  at enqueue and never changes. Reviews, support-request creation and booking cancellation get
  server-side keys on the entity (replay `200`/`204`, different body `409 idempotencyConflict`);
  support messages keep `clientMessageId` and a replay in a closed request now returns the
  existing message; favorites, review update/delete and profile use natural idempotency or a
  local-only key.
- The owner is resolved from the JWT `sub`, then cached `auth/me`/`me`, then an online
  `GET users/me`; rows are filtered by `owner_id`. Explicit logout clears only the current
  owner's rows after the user confirms the warning on the Profile screen; a `401`/session end
  keeps and pauses the queue, and another account cannot see or send those rows.
- Sync is single-flight, FIFO per `owner_id + entity_key`, one HTTP request at a time; retryable
  errors back off (5 s, 15 s, 60 s, 5 min, 15 min, 1 h), terminal errors become `Failed` with
  Retry/Delete, `InFlight` rows are recovered on start with the same key. Triggers are app
  start/resume, connectivity, enqueue, manual retry, pull-to-refresh, existing screen timers and
  a 15 s foreground timer. Stage 3 added background sync and delta (see below); realtime, silent
  push and local-first screen reads remain out.
- `ProfileUpdate` queues name, last name, phone and the Telegram/MAX usernames (exactly one of the
  pair; `null` means “do not change”); before `PUT` the engine reads `GET users/me` to keep the
  current `avatarUrl`. Stage 2 sends no version
  and there is no partial update, so name edits are last-write-wins and a concurrent edit from
  another device may be overwritten; stage 3 adds `expectedUpdatedAt` and returns a conflict for a
  differing edit (see below).
- At stage 2 everything not listed in README "Offline writes (stage 2)" stayed online, including
  booking creation/rescheduling, barber/admin operations, media/auth/push, and `MarkReadAsync`.
  Stage 3 added OS background sync, delta/`updatedAt`/tombstones and conflict resolution; stage 4
  added encryption, the public media cache, offline booking creation/rescheduling and local
  diagnostics. Barber/admin operations, auth, push registration, avatar upload and `MarkReadAsync`
  remain online; realtime and silent push remain out.

### Offline sync (stage 3)

- **Delta covers exactly the five user-owned resources:** `bookings`, `favorites`, `reviews`,
  `profile` and `support`, each an authorized `GET api/v1/sync/{resource}` with the owner taken
  from the token. Only the person's own data has one owner and one cursor; public catalogues,
  search, barber cards, slots, the barber cabinet, admin queues and counters stay on the stage 1
  TTL cache or online reads (unread counters remain separate online reads). That keeps the delta
  stream session-scoped and small instead of inventing change semantics for shared, professional
  and administrative data in this stage.
- **A row's version is its `updatedAt`, not a new column and not `If-Match`.** `updatedAt`
  already moves through the domain methods and exists on all five resources, so it serves as the
  cursor boundary, the expected version (`expectedUpdatedAt`) and the version in a conflict
  snapshot without a schema migration. `expectedUpdatedAt` is an additive optional field of
  `ReviewUpdate`, `ReviewDelete` (as a query parameter) and `ProfileUpdate`; the web and older
  mobile builds send no version and keep last-write-wins, while every new mobile operation sends
  the version it read. `If-Match` and a version column were rejected because the existing
  contracts carry idempotency in the request body, the web must not change, and a second version
  concept would have to be backfilled and kept in sync with `updatedAt`. A request whose data
  already equals the current server state (even with a stale version) counts as an idempotent
  success without moving `updatedAt`, so a retry after a lost response does not create a false
  conflict; the idempotency key and the version are not mixed. `BookingCancel` sends no version —
  its idempotency key covers the repeat and the current status decides the outcome.
- **Deletion is a tombstone, not a soft delete.** The domain keeps its hard delete of a review
  (which frees the unique booking index) and of a favourite; a server-side
  `sync_tombstones(user_id, resource, entity_id, deleted_at)` records the event in the same
  transaction, and delta returns a change with `deletedAt` and no data. For `favorites` the
  entity id is the barber profile id, for `reviews` the review id. Adding a favourite clears its
  tombstone; removing a favourite or deleting a review writes it. A full sync returns live rows
  only; an incremental one merges live rows and tombstones after the cursor. Bookings, profile and
  support requests are never deleted by the user and get no tombstones, and no backfill is done
  for rows deleted before stage 3 — the first contact of an upgraded client is a full sync. The
  client mirrors tombstones in `offline-sync.db` (`is_deleted`, `deleted_at`, no payload).
- **The canonical layer is separate from the stage 1 snapshots.** `offline-sync.db` (owner in
  every row and cursor) holds `sync_state`, `sync_entity` and `sync_meta`; `offline-cache.db`
  stays the read cache, and delta never writes `ILocalCache`, the outbox or a screen and never
  deletes a snapshot. `ISyncEvents.Changed` carries the resource, changed ids, `IsFullSync` and
  `ResetOccurred`, and is a logical invalidation: the active screen performs its ordinary silent
  re-read of the first page or current state and its own network response refreshes the
  snapshot, while an inactive screen keeps its snapshot and an offline one still sees the stage 1
  notice. Pending outbox rows stay overlaid and are re-applied after the re-read; delta neither
  confirms an operation nor turns it into `Conflict` — only the server's answer to the operation
  does. The event is raised after a resource is processed even if a later resource fails, and a
  subscriber failure does not stop the others.
- **Conflicts are a distinct outbox state, not failures.** `OutboxOperationStatus.Conflict`
  (outbox schema 2, with `conflict_json`) is not retried automatically, blocks later operations
  of the same entity and stores the server snapshot; a `409` with a readable `current` extension
  (`SyncSnapshotResponse<T>` with `resource`, `id`, `updatedAt`, `data`) becomes `Conflict`,
  while one without it keeps the stage 2 classification. Automatic successes: a repeated
  favourite (`409 duplicate`, `404 notFound`), a repeated cancel with the same key, cancelling
  an already cancelled booking, deleting an already deleted review (`404`), and a review or
  profile update whose server state already equals the request. Manual decisions: a review edit
  with other content, deleting a review that changed, a profile edit with other content and
  cancelling a completed or no-show booking; `review.add.uniqueViolation`, a closed request and
  `support.request.alreadyActive` stay `Failed` because there is no safe “retry mine” and no new
  state to choose. A conflict is not removed by Retry, is not expired by the Failed cleanup,
  counts in the logout warning and is not merged into by a coalesced enqueue.
  `IOutboxConflictResolver` implements «Повторить моё» (adopt the server version from the
  conflict) and «Изменить» (replace the payload with the form's input); both return the row to
  `Pending` without changing its idempotency key, kind, entity key or attempt count, and «Оставить
  серверное» deletes it. The choice is manual because reconciling two text edits automatically
  would discard one person's words; only the human knows which to keep. Stage 2 payloads without
  a version remain unconditional.
- **Background sync is best-effort and has no UI.** Android uses unique WorkManager work
  (periodic, minimum 15 minutes, network constraint; expedited only on API 31+ so API 24–30 never
  raises a foreground service; no custom boot receiver — WorkManager restores periodic work
  itself). iOS registers `BGAppRefreshTask` (`ru.klipp.mobile.sync.refresh`) and `BGProcessingTask`
  (`ru.klipp.mobile.sync.processing`, network required) before launch returns, with expiration
  handlers and `EarliestBeginDate`; Apple does not guarantee a run, its time or its order, and the
  periodic refresh is re-armed at the end of every run. `BackgroundSyncRunner` loads the session,
  checks connectivity, sends the outbox (`BackgroundTimer`) and then delta (`Background`),
  verifies the owner and session generation before and after each stage, maps remaining
  retryable errors to `Deferred` rather than `Failed` so the OS does not tight-retry, and returns
  `Busy`/`NoSession`/`Offline` without UI. Workers resolve services through
  `IPlatformApplication.Current?.Services`, never create `App`, Shell, pages or ViewModels, never
  request permissions or show dialogs, and log only event, resource, kind, outcome, HTTP and
  error codes and counts — no payloads, texts, names, phones, emails, tokens, idempotency keys,
  URLs or operation ids. The foreground stays the main path; a force-stop/force-quit and the OS's own scheduling
  mean the person should not wait for a background run — opening the app catches up. Periodic
  work is ensured at sign-in and cancelled on sign-out.
- **Quick sign-in is a deliberate limit of the background path.** With biometric/PIN sign-in
  enabled the pair may be sealed or not on disk; after process death `TokenSession` returns no
  session without a prompt, so the runner returns `NoSession`, makes no request and never calls
  the sealed-read/biometric path or shows UI. Synchronization happens after the person unlocks
  the app. Checking the session generation before and after each stage also stops work on a
  sign-in/sign-out race.
- **No push wake-up and no local notification for sync or conflicts.** An FCM notification
  does not guarantee a background handler runs, iOS silent push/APNs is not connected in the
  project, and a new wake-up channel would need server sending, permissions and its own security
  contour; WorkManager, BGTaskScheduler and the foreground cover the need, and silent push/APNs
  was not added in stage 4 either. A conflict is not urgent, so a notification permission and an
  extra channel would cost the person without benefit: it is shown inline on the source screen
  («Нужно решить» → «Решить»), as a «Есть изменения, которые требуют решения (N)» row in the
  «Профиль» hub
  fed by `IOutboxEvents`, and on the `sync-conflicts` and `sync-conflict?id=` screens. A conflict
  found in the background survives until the app is opened. The logout warning counts conflicts;
  `401` keeps them, explicit logout clears the current owner's outbox and sync.
- **Stage 4 (implemented).** Stage 4 added offline booking creation/rescheduling (short slot
  cache, pending confirmation, expected price/version and manual conflict resolution), the local
  receipt table, SQLCipher encryption of `offline-cache.db`/`offline-outbox.db`/`offline-sync.db`
  with a SecureStorage key and fail-closed reset, the public media cache and `CachedImage`, and
  local-only diagnostics and retention. It did not add realtime/WebSocket/SSE, silent push/APNs
  or push-triggered sync, delta for the cabinet/admin/notifications/counters/public catalogues,
  local-first screen reads, server telemetry/metrics, remote config/A-B/crash reporting,
  root/jailbreak attestation, key rotation, media encryption or a background credential.
  Password/email changes, PIN/biometrics, push registration and the cabinet/admin surfaces remain
  online.

### Offline booking, media and encryption (stage 4)

- **Booking and reschedule are outbox kinds 9 and 10, outbox-first even online.** `CreateBooking`
  and `RescheduleBooking` enqueue and request a run; the direct API remains only when `IOutbox`
  is null. Nothing is shown as confirmed before the server answers: creation is «Ожидает
  подтверждения», reschedule «Перенос ожидает подтверждения», the new reschedule time reaches the
  card only after `Completed`, and a cached price is preliminary. Pending creation is a synthetic
  «Предстоящие» row and not history.
- **The server is final for price, version and slot.** Creation carries `expectedPrice`; a changed
  price is `409 booking.create.priceChanged`. Reschedule carries the row key and
  `expectedUpdatedAt` from `BookingResponse.UpdatedAt` (null for old snapshots); the same key with
  another time is `booking.reschedule.idempotencyConflict`, a different version is
  `booking.update.concurrencyConflict`. `409`/time-`400` conflicts are manual on
  `booking-conflict`, preserve the row key through `IOutboxConflictResolver`, stay out of
  automatic retry and block FIFO of the same entity; terminal key conflicts, `404` and
  non-retryable `4xx` are `Failed`, while transport/`429`/`5xx`/lock timeouts stay `Pending`.
- **Slot freshness and invalidation.** Create slots use the public cache namespace and survive
  sign-out; reschedule slots are `user:` and clear with the session. Fresh 10 minutes, stale up to
  24 hours with a warning, older filtered out, or `Unavailable`; past dates and slots within the
  next five minutes are hidden; the server rechecks every send. A singleton
  `BookingSlotCacheInvalidator` deletes the day key on enqueue and on
  `Completed`/`Conflict`/`Failed`/`Deleted` (not `Retrying`). Unresolved creation hides its slot;
  an unresolved reschedule blocks a second one.
- **Bookings produce local receipts only.** `CompleteWithReceiptAsync` deletes the operation and
  writes `outbox_receipt` atomically; «Записи» show the first unseen receipt and mark it seen.
  Receipts are owner-scoped, survive `401`, are cleared by explicit logout, and there is no
  system/local notification or new push. The background worker never opens UI and leaves a
  receipt for the next app open.
- **Media cache is a public-image LRU only.** Avatars and portfolio images from client screens,
  64 MB / 500 entries / 8 MB per file / 30-day TTL, SHA-256 file names and an index without URLs,
  under `CacheDirectory/media-cache`. A separate client without auth, cookies or
  `X-Client-Surface`; content-type + signature validation; prefetch only the avatar and up to four
  thumbnails after the card. `CachedImage` replaces `Image.Source` in the card and viewer. Files
  are deliberately unencrypted, excluded from backup, cleared on explicit logout/reset and not on
  `401`; there is no root/jailbreak protection. MAUI 10.0.110 has no `IsLoadingFailed` on
  `Image`, so the reflective hook is inert; cache validation and the URL/text fallback are what
  actually protect, and a decode failure after validation can show an empty frame.
- **SQLCipher and the key.** `Microsoft.Data.Sqlite.Core` 10.0.16 +
  `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11; `SQLitePCL.Batteries_V2.Init()` and
  `PRAGMA cipher_version` before opening the three SQLCipher databases. One 32-byte random key in
  `SecureStorage` `offline.dataKey.v1`, passed as a raw hex key; no rotation, not a session, not in
  `ISessionDataCleaner`, not deleted on logout/`401`. `SecureStorageTokenStore` no longer calls
  `RemoveAll`. Plaintext files migrate through `sqlcipher_export` into `*.migrating`,
  `integrity_check`, then atomic rename; the original survives until verification and no key is
  generated over existing encrypted data. `Migrating`/`KeyMissing`/`KeyInvalid`/
  `StorageUnavailable`/`ResetPending` are fail-closed: no store opens and the app stays online.
  Reset is a flag applied at the next start before stores open (databases + key), keeps the
  sign-in, and clears the media cache immediately; a failed delete keeps the flag. Android backup
  rules exclude the three databases, the SecureStorage preferences and the media cache; iOS
  applies `CompleteUntilFirstUserAuthentication` and iCloud exclusion to the databases and media
  cache. iOS requires macOS and has no device verification in this workspace.
- **Local diagnostics only.** `IOfflineDiagnostics` and the existing `ISyncDiagnostics` share one
  adapter over `ILoggerFactory`; `OfflineMetrics` holds in-memory process counters. Allowed
  fields: area/event, kind, outcome, count, duration, size, HTTP status and public error code. No
  payloads, names, phones, email, texts, tokens, idempotency keys, URLs, owner or
  operation/user/entity ids. No sent metrics, analytics, remote config, A/B or crash reporting.
  `offline-status` shows state, queue counts, media size, counters, the last safe public code and
  the reset action; it has no user-facing entry (the «Офлайн-режим» row was removed from
  «Профиль»).
- **Retention.** Client: `Failed` outbox 30 days, `Conflict` never, receipts seen 7 days and any
  30 days, cache entries 30 days, slots 24 hours; `sync_entity` tombstones are not purged.
  Server: `sync_tombstones` 90 days and a cursor older than that gets `409 sync.cursor.reset`
  (`backend/AGENT.md` §23.8).
- **Session and background.** Explicit logout clears the current owner's outbox, receipts, sync,
  `user:` cache and media and cancels background; `401`/session end keeps the outbox, receipts,
  sync and media but pauses sending, while the existing `ISessionDataCleaner` still clears the
  `user:` cache; the encryption key always stays. `BackgroundSyncOutcome.StorageUnavailable` is a
  success without tight retry, no UI, no reset and no biometric/PIN; no background credential
  after process death (`NoSession`). Background frequency stays at the OS minimum (Android 15
  minutes; iOS
  `BGTaskScheduler` best-effort, not below 15 minutes). No realtime/WebSocket/SSE, silent
  push/APNs or push wake-up, no new outbox statuses or kinds beyond the two booking kinds, no
  local-first reads, no key rotation and no media encryption.

## 6. What the backend still lacks

The mobile MVP is blocked by one backend change (`backend/`) that does not exist yet (item 2). The
map endpoint is listed for the record: the «Сообщения» tab replaced the map placeholder, so nothing
on the phone needs it today.

1. **Geo points for a future map.** `Salon` has coordinates and the public search now ranks by the
   distance to the nearest one, but there is still no public endpoint of points within a radius or
   bbox for the map screen, and the search response exposes the distance rather than the
   coordinates. Needed: a points endpoint (and coordinates in the public projection) before the
   map screen can return.

2. **The quick-sign-in server slice.** The phone now carries a complete 4-digit sign-in mode
   against a contract that no controller implements yet: table `quick_sign_in_devices` (globally
   unique `device_id`, `device_key_hash`, `pin_hash`, `failed_attempts` `0..3`, `revoked_at`,
   `created_at`/`last_used_at`), the mandatory `PinPepper` configuration secret (`App:PinPepper`,
   ≥ 32 characters, never logged) mixed into the code hash, and three endpoints —
   `POST api/auth/quick-sign-in/devices` under `[Authorize]` for register,
   `POST .../devices/revoke` and `POST .../unlock` anonymous with a rate limit, `unlock`
   returning the ordinary `TokenResponse` and `attemptsLeft` in the `ProblemDetails` extension,
   `410 quickSignIn.revoked` once the binding is gone. A password change must revoke every
   binding in the same transaction as the refresh tokens. The mobile slice ships against this
   contract and cannot be verified on a device until it lands: today «Код-пароль» can only
   answer «Не удалось включить код. Попробуйте ещё раз.».

Push reminders are **no longer** in this list: the backend has device/token tables, the FCM
transport and the worker (`backend/AGENT.md` §20), and the app registers the device, shows the
reminder and the booking events (creation, confirmation, cancellation and reschedule), and routes a
tap on any of them to «Записи». A per-booking deep link is still impossible — there is no
`GET api/bookings/{id}` — but the list already contains the visit, so the slice does not need it.
**Reading favourites is no longer blocked either:** `GET api/users/me/favorites` returns the whole
list (newest first, an empty array when there is none), the phone reads it for the «Избранное»
account screen and for the heart on the barber card, and the writes it already had complete the
slice. The quick-sign-in item is still open; the geo endpoint is open but no longer blocks a
screen.

## 7. Working rules

- **Language.** Markdown files (`AGENT.md`, `README.md`, any docs) are written in **English**.
  Code comments and XML docs are written in **Russian**, as in `backend/`. Public types are
  documented with the why, not a restatement of the name.
- **Design.** UX and UI are not invented here: the web app is the reference, see §8. Colouring,
  typography, radii, states and wording come from `frontend/`.
- Any warning is a build error (`TreatWarningsAsErrors`). Suppressing a rule — only pointwise in
  `.editorconfig` with a justification.
- Test names — `Method_Scenario_Expected`; CA1707 is disabled for them.
- New screens: ViewModel in `BarberSearch.Mobile.Core`, the page in the app, dependencies through
  the constructor, registration in `MauiProgram`.
- **API paths go through one constant.** `ApiRoutes.V1` in `Core/Api/ApiRoutes.cs` is the only
  source of the request prefix in `mobile/src`: it is the one string literal that names the
  version, and every API class builds its request path with `ApiRoutes.Path(...)`, so a method
  names only the suffix (`"bookings"` → `api/v1/bookings`). XML docs may quote the full path;
  code never repeats the version. Request suffixes are unchanged, media URLs (`/api/media/...`)
  stay unversioned, and the version is not configurable per environment. Core tests assert the
  full `/api/v1/...` `AbsolutePath` as a literal expectation.
- `dotnet sln add` in `backend/` is forbidden (backend/AGENT.md §5.1); in `mobile/` the solution is
  maintained with a plain `dotnet sln`.
- **Branch first, then the first edit.** Before a single file in the working tree changes, the work
  must have a branch of its own; if there is none, create one from the **freshly fetched
  `origin/main`** — `git fetch origin && git switch -c docs/… origin/main`, with `docs/…`,
  `features/…` or `fix/…` named after the change. A local `main` that was not fetched first is not a
  base: it can be behind `origin/main`, and the branch would then start from a stale commit. A
  session never edits on `main` and never picks up a branch left over from another task.
- **Session end: commit, push, pull request.** Finished work is never left in the working tree.
  When the slice is done, commit it on that branch, push the branch to `origin` and open a pull
  request against `main` without waiting to be asked. The PR description is one or two sentences in
  English about what this session changed — not a file list and not a retelling of the diff. Stage
  only the work of the session: files that were already modified before it started are not part of
  the commit.
- **PR conflicts are resolved by the agent, automatically.** A pull request that GitHub reports as
  conflicting with `main` is not handed back to anyone: fetch the current `main`, merge it into the
  branch, resolve every conflict by hand — keeping the intent of both sides instead of dropping one
  — re-run the checks in §4, push the resolution and confirm the PR is mergeable again before
  reporting it done. `git push --force` over someone else's commits and "please resolve the
  conflicts" both stay out of the workflow.

## 8. Design source: the web frontend

The web app (`frontend/`) is the single source of truth for UX and visual language. The mobile app
is the same product on a phone, not a second design: before building a screen, open its web
counterpart in a browser, copy the structure, the states and the wording, then adapt the input
model to touch.

### 8.1 Where to look

| What | Where | Details |
|---|---|---|
| Design tokens: colour, radius, type | `frontend/src/index.css` | frontend/AGENT.md §7.1–7.2 |
| Typography, layout, motion | `frontend/src/index.css` | §7.3–7.4 |
| Primitives: button, input, badge, card, field, checkbox, avatar, skeleton | `frontend/src/components/ui` | §8 |
| Screen structure and states | `frontend/src/pages/*.tsx` — `home-page` (search), `barber-page` (barber card), `account-page` (bookings, reviews) | §7.3 |
| Wording and terms | `frontend/src/i18n` — Russian source strings, glossary | i18n/README.md |

### 8.2 What porting means in MAUI

The port is done: this is the state to keep, not a plan.

- **Tokens are resources, not literals.** `Resources/Styles/Colors.xaml` holds the web names as
  semantic keys — `Background`, `Foreground`, `Card`, `Muted`, `MutedForeground`, `Primary`,
  `PrimaryForeground`, `Secondary`, `Accent`, `Border`, `Input`, `Ring`, `Destructive`,
  `DestructiveSolid`, `Success`, `Warning` — each with a light value and a `…Dark` twin, and every
  use site chooses the theme through `AppThemeBinding`. `Styles.xaml` styles controls only through
  those keys.
- **The palette has a switch, not a second set of styles.** `AppThemeBinding` follows the device
  theme; the three-segment control on «Профиль» stores an override in `Preferences`
  (`barbersearch.theme`) and applies it through `Application.UserAppTheme`. Its selected segment is
  the same `Muted`/`Foreground` pair and 44 pt target as the language pair, so the control adds no
  colour, size or state of its own; §5 records why the phone is where the switch exists.
- **The template palette is gone, not extended.** `Primary #512BD4`, `Secondary #DFD8F7`,
  `Tertiary`, `Gray*`, `Magenta`, `MidnightBlue`, `OffBlack`, `Danger #DC2626` and the `*Brush`
  duplicates were deleted. `Platforms/Android/Resources/values/colors.xml` carries the same
  `--primary` / `--background` values for the platform chrome, and the icon and splash colours in
  the `.csproj` use `#171717` for the same reason.
- **The launcher icon and splash are the Klipp wordmark, not the template's `.NET` marks.** The
  purple `#512BD4` square with the `.NET` logotype the MAUI template ships is gone: `appicon.svg`
  is a `#171717` square, and `appiconfg.svg` carries «Klipp» set in Geist SemiBold and converted to
  outlines, so rasterizing needs no font and no machine can shift the letterforms. The wordmark
  spans 54% of the icon's square — inside the 66% circle Android's adaptive masks cannot clip, and
  small enough that the `monochrome` layer the resizetizer derives from the same file still reads.
  The splash repeats the wordmark at 75% of the square with the app's scissors under it: a launch
  screen has no MAUI runtime to host `Controls/ScissorsMark`, so the mark is a static copy of the
  same path scaled from its 24 canvas to 45% of the wordmark's width, and the two share one
  centred lockup with equal margins, because the name alone left the black screen looking like a
  placeholder. On Android 12+ the splash is the same lockup as an `AnimatedVectorDrawable`:
  `Platforms/Android/Resources/drawable/klipp_splash_lockup.xml` repeats both outlines from
  `splash.svg` at two-thirds of its 432 dp canvas, which the system draws at 288 dp, so the mark
  keeps the raster's 192 dp instead of jumping in size, and `klipp_splash_animated.xml` snips: the
  two rigid blades (`blade_upper` / `blade_lower`, split at the crossing) turn in opposite
  directions, opening 14° and closing again in a 700 ms loop for as long as the system splash is
  up, so the launch reads as a haircut rather than a rocking logo. The animated copy closes the
  4-unit lucide gap in the lower blade, because a half with a floating dash cannot be a rigid
  blade; the static splash and the in-app `ScissorsMark` keep the gap. The system splash plays an
  AVD but never a raster. `MainActivity` takes `Theme.Klipp.Splash` over `Maui.SplashTheme`; the
  `values-v31/styles.xml` override points the animated icon at that AVD and gives Android 12 the
  duration, while iOS and older Android keep the static `splash.svg`. The icon keeps the name alone
  — the adaptive mask has no room under the text. The name is the product's mark, not just a
  picture: `ApplicationTitle` and the Shell title are `Klipp`, and the sign-in heading reads
  «Вход в Klipp». Identifiers are not text and keep their names: the namespaces, the project files
  and the URLs still say `BarberSearch`; only the store id is `ru.klipp.mobile`, because it has to be
  settled before the first release.
- **The in-app mark is the web header's scissors, and it is geometry rather than a picture.** The
  app wears the lucide `scissors` of `site-header.tsx` — the same five figures on a 24 canvas with
  stroke 2, the two circles as arcs and the three cuts as segments. The geometry is declared once in
  `Controls/ScissorsMark.xaml`; `Path` is sealed, so the mark is a `ContentView` that wraps it and
  exposes `StrokeColor`, and the inner `Path` repaints through `AppThemeBinding` exactly like the tab
  icons. An SVG in `Resources/Images` would be rasterized with one baked colour. The path is not a
  `GeometryGroup` of `EllipseGeometry`/`LineGeometry`: that reads better but on Android (MAUI
  10.0.110, API 36) renders a stray line and ring instead of the scissors — the string is a fix,
  not a preference. In the app it appears in four places. A masthead above the search form gives
  the app's empty top the web header's lockup at phone scale — a 48 pt `Primary` tile, «Klipp» in
  Geist SemiBold 24 and the landing headline (`home-hero.tsx`) as the tagline, taken from the
  catalog in both languages. The empty-results block ports the web's empty-state card from
  `barber-results.tsx` — dashed `Border`, `Muted` circle, centred title in `GeistMedium` and muted
  description — and keeps the scissors where the web draws its `Search` icon: the empty screen then
  carries the product's face instead of a second magnifier under the «Найти» button. The top bar of
  each of the four root tabs puts the same mark before the section name through
  `Controls/BrandTitleView` in `Shell.TitleView`, so the bar reads like the web header; Shell has
  no shared title view, so every root page sets its own, and the text repeats the catalog key of
  the page's `Title`. On the signed-out «Профиль» the sign-in block opens with a lockup — a 40 pt
  `Primary` tile with the mark and «Вход в Klipp» — so the form does not start on a bare line of
  text. The empty-state icon is the deliberate divergence from the web, recorded here rather than
  left silent.
- **A password field carries its own show/hide eye.** `Controls/PasswordEntry` wraps the global
  `Entry` style (44 pt, transparent background, Geist) and lays two 44 pt `ImageButton`s over its
  right edge in one `Grid`: `eye` while the password is hidden and `eye-off` while it is shown, so
  a tap toggles `IsPassword`, returns focus to the field and keeps the keyboard up. The Entry keeps
  the full width — the text is held off the eye by a 44 dp native right inset (Android
  `EditText.SetPadding`, iOS transparent `UITextField.RightView`), not by a margin, so the
  underline stays as long as the other fields'. The marks are
  baked theme pairs like the hub icons — `eye_light`/`eye_dark` and `eye_off_light`/`eye_off_dark`,
  18 pt with stroke 2 in #171717 / #FAFAFA — and the button's `SemanticProperties.Description`
  switches between «Показать пароль» and «Скрыть пароль» from the English catalog, via
  `Core/Formatting/PasswordVisibilityText`. «Профиль», «Регистрация», «Безопасность» and
  «Личные данные» use the control instead of `Entry IsPassword="True"`.
- **Values are the web's `oklch`, converted to sRGB hex.** MAUI does not parse `oklch()`, so the
  hex is a lossless transcription, checked by contrast rather than by eye: `--destructive` `#CE0000`
  still gives 5.79:1 on white, as `index.css` records for issue #34. Translucent tokens keep their
  alpha as 8-digit ARGB (`--border` 10% → `#1AFFFFFF`). When a token changes in `index.css`, the
  same value changes here — nothing else.
- **Typeface is Geist**, registered in `MauiProgram` as three static faces: `Geist` (body),
  `GeistMedium`, `GeistSemiBold` (headings). The WOFF2 in `frontend/node_modules` is unusable in
  MAUI, so the TTFs come from the official release 1.9.2; Cyrillic and `№` were verified in the
  `cmap` of all three. Bold text uses `FontFamily="GeistSemiBold"`, not `FontAttributes="Bold"`.
  Sizes follow the web scale: screen title 20–24, card title 16, body 14–16, meta 12.
- **Radius from the scale.** Base `--radius: 0.625rem` → 10: sm 6, md 8, lg 10, xl 14. The
  hand-picked `12` in `SearchPage` is now 10.
- **Accessibility carries over.** AA contrast in both themes; the `muted-foreground` on `muted`
  case is a known threshold in the web (frontend §7.2, issues #33/#34) and the same values are
  reused here. The old placeholder colour — `Gray200 #C8C8C8` on white, 1.7:1 — is gone with it.

### 8.3 Rules

1. Nothing visual is invented locally. A colour, font, radius, spacing, icon or state that the web
   does not have is a bug, not a decision. If mobile genuinely needs something new, add it to the
   web design system first (three edits in `frontend/src/index.css`, §7.2) or record the deviation
   in §5.
2. A screen repeats the web structure and its three states — loading, content, error; the empty
   state keeps the web wording instead of a new sentence.
3. Wording is taken from the web, in Russian, and follows the frontend glossary term by term
   (booking, slot, no-show…). One concept — one word in both clients. English is taken from the
   same catalog where the web already has it (`frontend/src/i18n/messages/en`), and new mobile-only
   strings follow the same glossary and tone.
4. Port principles, not markup: no Tailwind classes, no shadcn/Base UI components, no `data-*`
   state attributes, no hover-only affordances. Touch instead: targets ≥ 44 pt, no hover, primary
   actions within thumb reach rather than pinned to the top edge.
