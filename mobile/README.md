# Klipp mobile

.NET MAUI client for iOS and Android (`.NET 10`, `net10.0-android` / `net10.0-ios`).

The app is the **client** half of the product: search for a barber, the public card, the slot
grid, booking, the customer's bookings, favourites, the «Сообщения» hub with its «Поддержка»
chat and an unread badge on the Messages tab, and — on Android — push reminders about a
confirmed visit. An administrator also gets the moderation queues
on the phone (see «Admin queues» below), and a barber gets the cabinet — six sections starting
with «Главная» (the date, the current or next visit, today's donut summary of «Сделано»,
«Осталось» and «Отмена» and the «Требуют внимания» block), then bookings, statistics, schedule,
salons and the public card, with
the bottom bar's «Ещё» menu reaching the last two and «Мой кабинет» (see «Кабинет мастера» below).
The web keeps the professional surface that is
not a phone job: importing old bookings, managing its barbers, and the notification settings; the
rest of the admin section stays there too.

## Layout

```
mobile/
├─ BarberSearch.Mobile.sln          solution (app, core, tests)
├─ Directory.Build.props            nullable/analyzers/warnings-as-errors, same rules as backend
├─ .editorconfig                    formatting and analyzer exceptions, same rules as backend
├─ global.json                      SDK 10.0.303
├─ NuGet.config                     nuget.org for everything under mobile/
├─ src/
│  ├─ BarberSearch.Mobile/          MAUI app
│  │  ├─ Pages/                     Shell tabs: Поиск · Сообщения · Записи · Профиль
│  │  ├─ AppShell.xaml              tab bar; tab content is assigned from DI
│  │  ├─ MauiProgram.cs             composition root: API address, HttpClient, ViewModels, pages
│  │  └─ Platforms/                 Android and iOS only
│  └─ BarberSearch.Mobile.Core/     net10.0: HTTP client and ViewModels, no MAUI references
└─ tests/
   └─ BarberSearch.Mobile.Core.Tests/
```

`BarberSearch.Mobile.Core` exists so that ViewModels are testable with plain xunit — no emulator,
no MAUI dispatcher. Pages and platform code stay in the app project.

## Contracts

DTOs are **not duplicated**: `BarberSearch.Mobile.Core` references
`backend/BarberSearch/src/BarberSearch.Contracts/BarberSearch.Contracts.csproj` directly. The
backend changes a contract once, and the mobile build fails immediately instead of at runtime.
`Contracts` references the domain for its enums (`Grade`, `Language`, `PlaceKind`), so the domain
assembly comes along transitively — it is types only, no EF Core and no database.

## API

Out of the box the app talks to the production stand, `https://klipp.pro/` (`ProductionEndpoints` in
Core). It is a single origin: Caddy serves the SPA at `/` and proxies `/api` to the backend, so the
API and the site share one base address and every request stays relative (`api/v1/…` for the client,
`privacy` for the Policy link). The address is HTTPS with the default port: an iOS build has no ATS
exceptions and Play flags apps with cleartext traffic.

For local development build with `-p:LocalBackend=true`. Then the address comes from
`DevelopmentEndpoints` (Core) and depends on one host: the Android emulator reaches the machine as
`10.0.2.2:5243`, the iOS simulator and a physical phone as `localhost:5243`. A phone has no way to
see the developer machine's own address, so the port travels over the cable (or Wi-Fi debugging)
through `adb reverse` — the app itself stays on `localhost`:

```powershell
adb reverse tcp:5243 tcp:5243    # API
adb reverse tcp:5173 tcp:5173    # the site behind the Policy link
```

The forward lives as long as the connection: run it again after the cable, the phone or the adb
server restarts. The Android manifest allows cleartext HTTP for that local build only — the production
stand is HTTPS and needs none.

Authentication runs on the token branch of the auth controller: `POST /api/auth/login` returns the
access token and the refresh token **in the body** (`TokenResponse`), `POST /api/auth/refresh`
rotates the pair, `POST /api/auth/logout` revokes the refresh token. The cookie branch of the same
controller serves the browser web app.

The pair is stored by `ITokenStore` (Core) as one JSON value; the app implements it with
`SecureStorage` (`SecureStorageTokenStore`), and the Android backup rules exclude the encrypted
preferences file so a restored install cannot resurrect an undecryptable pair. `TokenSession` keeps
the pair in memory, and `AuthenticatedHttpHandler` adds `Authorization: Bearer`, refreshes on a
single `401` and repeats the request once. The refresh runs through the DI singleton
`TokenRefreshCoordinator`, so at most one `/auth/refresh` is in flight across all typed clients,
handler instances and onboarding; a request whose pair was already rotated retries with the newer
pair instead of exchanging again. A refused refresh ends the session. The Profile tab holds the
sign-in form while there is no session, and email with “Выйти” after it.

## Search

The «Поиск» tab carries the web's six filters: city, date, language, specialization, hair service
and an additional-service substring (`GET api/barbers?city=&date=&language=&specializationId=&
hairServiceId=&additionalService=&pageSize=`). The form submits only on «Найти», and empty values
are omitted from the query, exactly as in `frontend/src/lib/barber-search.ts`. The server compares
the city exactly, the language is one enum name (`Ru`, `En`, …), and the additional service is a
case-insensitive substring of the barber's own list.

The «Услуга» filter is not a native `Picker`: MAUI's select cannot draw groups, so the field opens
the `hair-service-select` Shell page, where the catalogue is listed under specialization headings —
alphabetical in the Russian collation, API order inside a group, and a trailing «Прочие услуги» for
services whose specialization is not in the public list. «Любая услуга» stays above the groups, the
chosen specialization narrows the list to its own services, and an incompatible service resets to
«Любая услуга» while clearing the specialization keeps it. The page reuses the `SearchViewModel`
through the route, so a tap applies the filter and pops.

The «Специализация» filter follows the same pattern: the field shows `SpecializationFieldText` and
opens the `specialization-select` Shell page, where «Любая специализация» sits above the groups and
the catalogue is listed under category headings. The groups follow the web's
`SERVICE_CATEGORY_ORDER` — Haircut, Beard, Coloring, Styling, HairTreatment, Other — keep the API
order inside a category and omit empty ones; the headings reuse the cabinet's category labels
(«Стрижка», «Борода», …), so they follow the interface language. The page reuses the
`SearchViewModel` through the route as well, and a tap applies the filter and pops.

The city field suggests cities while typing: `GET api/addresses/cities` (the backend's DaData
proxy) is asked after a 250 ms pause once two characters are typed, and up to eight rows appear
under the field. A tap fills the bare city name — the server compares city strings exactly, so
«г. Москва» from the list would never match — and the list closes. Only this request leaves the
screen before «Найти»; a failed suggestion call (feature off, rate limit, no network) is silent and
leaves the field a plain input, and an empty answer shows «Ничего не найдено.».

The field also fills itself from the device position. On the tab's first appearance the screen
reverse-geocodes the position (`Geocoding.Default`, a five-second cap) and puts the placemark's
locality into the field, normalizing «г. Москва» to «Москва» for the exact-match filter. A denied
permission, a missing fix, no placemark or a geocoder error all write «Москва», the product's
default city; a city typed by hand or picked from the suggestions is never overwritten, and
«Повторить» on the location hint re-geocodes and replaces the default once access is granted.

The same request carries an optional `latitude`/`longitude` pair. When the tab first appears the
screen asks for the location permission and reads the device position (medium accuracy, 10-second
timeout, a fresh last-known fix is reused for five minutes); «Найти» reuses that read. A refusal or
a missing fix does not block the search — the request just goes without coordinates and the screen
says why, with «Повторить». With
the pair the server orders the page by the distance to the barber's nearest active salon, sets the
`distanceKm` of every row and the card shows «850 м» / «1,2 км». Without it the order stays the
web's rating one. The position is read once per screen and is never stored or sent anywhere except
that search request. The backend side is recorded in `../backend/AGENT.md`.

The two catalog selects are filled from the public reads `GET api/specializations` and
`GET api/hair-services` (bare arrays, no paging), requested in parallel once per screen. Their
failure does not block city, date or language: the form shows «Не удалось загрузить фильтры.» with
«Повторить», the selects stay disabled, and the search button keeps working. A catalog that loaded
empty hides its own select, as on the web.

The empty state keeps the web's wording and priority: a city is more specific than a date, a date
more specific than the other filters, and without filters «Мастеров пока нет». The counter above
the results repeats the web's plural (`Показан 1 мастер`, `Показаны 2 мастера`,
`Показаны 5 мастеров`). A finished search scrolls the page to the results, the way the web scrolls
to `#barbers` after submit.

The screen opens with the product's mark: the web header's scissors (`site-header.tsx`, lucide
`scissors`) in a `Primary` tile beside «Klipp», with the landing headline
(`home-hero.tsx`) as the tagline. The mark is the lucide path itself — the two circles as arcs, the
three cuts as segments — declared once in `Controls/ScissorsMark.xaml` (a `ContentView` around a
single `Path`, because `Path` is sealed); `StrokeColor` repaints it through `AppThemeBinding` like
the tab icons, where an SVG in `Resources/Images` would stay one colour. A `GeometryGroup` of
`EllipseGeometry`/`LineGeometry` reads better in XAML but draws a stray line and ring on Android
(MAUI 10.0.110, API 36), so the single path string is deliberate. The mark repeats where the web
header would be: `BrandTitleView` in `Shell.TitleView` puts it before the section name on each of
the four root tabs, and the signed-out «Профиль» opens its sign-in block with the same tile and
«Вход в Klipp». The empty results block copies the web's empty-state card
(`barber-results.tsx`): a dashed `Border`, a `Muted` circle with the mark and centred text. The web
puts its `Search` icon in that circle; the phone keeps the scissors on purpose, so the empty screen
carries the product's face instead of repeating the «Найти» button above it.

The date filter is a native `DatePicker`: a tap on the field opens the platform calendar, as the
web's `<input type="date">` opens the browser one. `Date = null` is «Любая дата», so the optional
filter stays empty; the calendar is bounded by today and the next 30 days, and a «×» button in the
field clears it. The bound and the dropped `<datalist>` hints of the additional-service field are
recorded in `AGENT.md` §5.

## Booking

The barber card (`GET api/barbers/{id}`) and the slot grid
(`GET api/barbers/{id}/slots?date=&hairServiceId=&salonId=`) are public reads and go through
`IBarberSearchApi` on a client without the auth handler. `POST api/bookings` goes through
`IBookingsApi` on a client with `AuthenticatedHttpHandler`, so the customer comes from the token.

A tap on a search row opens the `barber?id={id}&prefill={day}~{time}~{serviceId}` route;
`PageRouteFactory` resolves the page from DI. The card starts with the primary salon, “Любая
услуга” and today in the salon's zone. The optional `prefill` parameter carries only the day, the
time and the hair service of the executed search, URL-escaped as one compact value: when it is
present the card shows that day (or the salon's today if it is past or outside the 30-day
horizon), selects the service if the master still offers it, and after the grid loads selects the
exact slot, else the first free slot later, else the first slot of the day — the same state as a
manual slot tap, so «Записаться» is one tap away. The prefill is applied once: a changed date,
service or salon, another slot, a retry and a return to the page keep the client's choice, and a
card opened without the parameter behaves as before. Slot times are UTC and are shown in the
salon's IANA `timeZoneId` from the slot response — the device zone takes no part. An unknown zone
falls back to UTC instead of the device zone: the web uses the browser zone, and a phone has no
salon zone of its own.

The booking panel keeps an immutable snapshot of the chosen slot (date, salon, barber service,
UTC start/end, price) and an idempotency key created once per attempt. Every retry (network, `429`,
`5xx`, `lockTimeout`, expired session) reuses the key, so a broken connection cannot create a
second booking; a new key is generated only for `booking.create.idempotencyKeyConflict`. The
comment is trimmed, sent as `null` when empty and limited to 500 characters.

## Bookings (the «Записи» tab)

The tab reads two independent lists from `GET api/bookings?scope=upcoming|past&pageSize=20&userId=`,
where `userId` is always the signed-in customer: without it an administrator would receive every
booking in the system. The cursor is opaque — it is sent back exactly as the server returned it, and
`nextCursor = null` means the last page. The history list is fetched on its first open, re-read
after a cancel, a reschedule or a review, and refreshed by the auto-refresh while it is the visible
tab; switching tabs inside the screen otherwise requests nothing.

`BookingResponse` carries only the booking and the ids of the related aggregates — no barber,
service, salon or time zone names — so each row is completed from the public barber card
(`GET api/barbers/{id}`): the barber and salon names, the service by `barberServiceId`, the address,
and the IANA zone used to show the time. Cards are cached per profile for the lifetime of the screen,
at most four are requested at once, and a failed profile leaves the neutral labels («Мастер»,
«Услуга», «Салон») with the time in UTC plus a footnote under the list.

`POST api/bookings/{id}/cancellation` (no body — the customer never writes a reason),
`GET api/bookings/{id}/reschedule-slots?date=` (a salon calendar date; the grid uses the booking's
own duration) and `POST api/bookings/{id}/reschedule` (only `startAt`, exactly the instant the slot
response returned) go through `IBookingsApi`; `POST api/reviews` goes through `IReviewsApi`. A review
is created hidden and waits for moderation, so a booking with `hasReview` shows «Отзыв отправлен»
instead of the button.

There is a 30-second auto-refresh, not a button: while the tab is on screen and the app is in the
foreground, a page timer calls `BookingsViewModel.AutoRefreshAsync`, which re-reads the first page
of the active list silently — the rows stay until the answer and a failed refresh keeps them. The
timer pauses with `OnDisappearing`, on `Window.Stopped` and resumes on `Window.Resumed`, and it
yields while a cancel, a pull-to-refresh, the first load or a page append is running; a list where
a second page was loaded is left alone, because the replace would drop those rows. On top of it the
lists refresh when the tab appears, on pull-to-refresh and after an action. The «через 2 часа»
countdown is recomputed by a separate one-minute timer in the page and touches no network. That
deviation from the web, which polls «Предстоящие» once a minute, is recorded in `AGENT.md` §5.

## Account (the «Профиль» tab)

The tab is the hub and the only sign-in screen: without a session it shows the sign-in form, with
a session it shows initials instead of an avatar, the name, the email, its verification state, the
role and the entry points to «Личные данные», «Мои отзывы», «Безопасность» and «Выйти», plus —
for a barber — the «Кабинет мастера» row (see below) and — for a customer — the «Стать мастером»
row, whose title follows the state of the request (see below). Those sections are ordinary Shell
pages pushed over the profile stack (`account-profile`, `security`, `my-reviews`, `review-edit`,
`barber-request`, `barber-cabinet`), so the tab bar stays hidden there and the back gesture returns
to the hub. The web has no hub — every account route is wrapped in its own access gate — and that
adaptation is recorded in `AGENT.md` §5.

The hub and the account pages read `GET api/users/me`, not `GET api/auth/me`: the latter returns a
projection of the token claims and stays the session check and the `userId` source for «Записи»,
while the former comes from the database and shows the current name, phone and verifications. The
profile is read on every appearance: the first time with a spinner, afterwards silently, without
erasing what is already on screen. Without a session no request is made at all. A `401` clears the
session and returns to the sign-in form; a network failure, `429` or `5xx` shows the error with
«Повторить» and keeps the session — a connection problem does not sign anyone out.

The hub itself has no avatar management: nothing is uploaded, deleted or rendered here, and the
person card keeps initials. The barber cabinet's «Профиль» section owns that flow. `avatarUrl` is
still sent back unchanged on every profile save, `null` included: `PUT api/users/{id}/profile`
replaces the whole field set, so dropping the field would erase a photo uploaded on the web. An empty phone is sent as `null`, and the form's save button stays disabled
until the fields differ from the last saved values.

Changing the email is a request, not a rename. `POST api/auth/email-change` with the new address
and the current password only puts two messages in the outbox — a confirmation link to the new
address and a notice to the old one — and `204` therefore means «letters queued», not «address
changed». The address changes when the link is opened in a browser
(`{App:PublicUrl}/confirm-email-change?token=…`); the app neither opens nor parses it, and the
displayed email stays the old one until the next profile read. A local 60-second cooldown follows
success and `409 auth.emailChange.cooldown`, and the button counts down.

Changing the password is the one action that needs an immediate second sign-in. `POST
api/auth/change-password` revokes every refresh token and rotates `SecurityStamp`, so the old access
token stops passing validation right away and the old pair is dead. After `204` the app signs in
again with the profile email and the new password and replaces the pair through
`TokenSession.ApplyAsync`; if that second sign-in fails, it says «Пароль изменён» / «Войдите снова
с новым паролем.» and ends the session, because half a pair is worse than a clean sign-out. The web
does not need this: its cookie session is not the revoked refresh token.

«Забыли пароль?» under the sign-in form opens `forgot-password` over the profile stack. It sends
one anonymous `POST api/auth/password-reset` with the address and shows the generic «Проверьте
почту» card for every address — the server answers `204` even for an unknown, inactive or malformed
one, so the screen never distinguishes them — with a local 60-second resend cooldown, because the
server's own cooldown is silent as well. The letter's `/reset-password?token=…` link opens the web
page: the app neither opens nor parses it and has no new-password form, exactly like email
verification and the address change. The card drops the web's «На главную» (the back gesture returns
to the sign-in form), and «Безопасность» has no second entry point; both deviations are recorded in
`AGENT.md` §5.

Email verification is the same browser story: `POST api/auth/email-verification` asks for a letter
to the current address and the button exists only while the address is unconfirmed (for a verified
address the server answers `204` and sends nothing). Its cooldown also covers `429` and `409
auth.emailVerification.cooldown`.

«Мои отзывы» reads `GET api/reviews/mine?pageSize=10` with the opaque cursor sent back verbatim;
`nextCursor = null` is the last page. There is no polling: the page loads once per visit,
`RefreshView` re-reads the first page and replaces the list, and scrolling appends the next page.
Edits and deletions change only their own row — a full `GET` would shift the pages — and a stale
answer, arriving after a refresh or a sign-out, is dropped by a generation counter. Deleting the
last row while a cursor exists loads the next page instead of showing the empty state; `404` on
delete means the review is already gone and removes the row with «Этот отзыв уже удалён.». Editing
applies `rating`, `text`, `isPublished` and `updatedAt` from the `PUT` response and never derives
the new status locally: a rating-only change keeps a published review published, a text change
returns it to moderation, and only the server decides.

## «Стать мастером» (the barber request)

A customer applies for the master role from the «Профиль» hub: the row under the person card, before
the silent-refresh error, opens the `barber-request` page over the profile stack with the tab bar
hidden. Only a customer sees it (`Role == UserRole.Customer`): a barber and an administrator are not
offered an action the server would answer `403` to. The row's title is the application's state —
«Стать мастером», «Заявка на рассмотрении», «Заявка отклонена», «Заявка одобрена» — so the hub says
whether an application already exists; the details are on the page, which is the source of truth, and
`AGENT.md` §5 records why the row is a `Border` card-row instead of a `Primary` button.

The page has five states: loading while `GET api/barber-requests/mine` is in flight, the form when
there is no request, the status when there is one, a read error with «Не удалось проверить заявку»,
the reason and «Повторить», and an expired session — «Сессия истекла — войдите снова.» with
«К входу», shown when the read answers `401` after `TokenSession` has already been cleared.
`request: null` is the normal “no request yet”, not a `404`: the endpoint answers
`200 MyBarberRequestResponse` to any role and `401` to an anonymous call. The write is
`POST api/barber-requests` and answers `201` with the created request in `Pending`; `400` carries the
field codes (`barberProfile.displayName`, `barberProfile.yearsOfExperience`, `barberRequest.city`,
`barberRequest.about`) and each is shown under its field, while an unknown `400` stays a generic
line; `403 barberRequest.create.forbidden` means the account is no longer a customer;
`409 barberRequest.create.alreadyPending` means an active request already exists, and the page then
re-reads `mine` and shows the actual status instead of an error; `429` asks to wait a minute. The
`detail` of `ProblemDetails` is never rendered: it is English and diagnostic.

Reads repeat themselves, the write does not. The page arms the same `AutoRetryLoop` +
`PageVisibility` pair as every other read, so a failed `mine` retries while the screen is visible
with «Пробуем снова…» under the reason; the `POST` is never repeated silently, because after a
failure its outcome is unknown and a second application would only meet `409`. It keeps a
«Повторить» button, the second tap is blocked while the request is in flight («Отправляем…»), and
the fields are checked on the client before sending — the same limits and texts as
`frontend/src/lib/barber-request-form.ts` — with an empty «О себе» sent as `null` rather than `""`.
`201` shows the status at once with the heading «Заявка отправлена», without a second read.

The status card repeats `frontend/src/components/barber/barber-request-status.tsx`: a heading and a
chip («На рассмотрении», «Одобрена», «Отклонена»), then «Имя», «Стаж», «Город», «Работает в
салоне», «Подана», «Рассмотрена» and «О себе». A rejected request adds «Причина отказа» and
«Подать заявку снова», which opens the same form without pre-filling, as on the web. An approved
one adds the text about the role and «Выйти и войти снова»: the button clears the session
(`TokenSession.ClearAsync`) and returns to the hub, because approval changes the role, the server
rotates `SecurityStamp` and revokes every refresh token, so the pair the app holds is already
invalid and only a new sign-in shows the new role.

The texts come from the web (`become-a-barber-page.tsx`, `barber-request-form.tsx`,
`barber-request-status.tsx`, `lib/barber-request-form.ts`) with «барбер» → «мастер»; the English
values follow the same rule — “professional”, never “barber” or “master” — and live in
`src/BarberSearch.Mobile.Core/Localization/messages/en.json`, like every other string.

## «Кабинет мастера» (the barber cabinet)

The barber's working screen: «Главная» first — the date, the current or next visit, today's
donut summary of «Сделано», «Осталось» and «Отмена» and the «Требуют внимания» block — then the
selected day's bookings, statistics, the weekly schedule, the salons where the person works and
the public card. It is one
screen with six sections switched by its own fixed
bottom bar of five primary tabs — «Главная», «Записи», «Статистика», «Расписание» and «Ещё» —
where the «Ещё» menu reaches «Салоны», «Профиль» and the exit to «Мой кабинет». The cabinet is
opened from «Профиль» and pushed over its stack with the Shell tab and navigation bars hidden (the
role is rare, so it is not a fifth tab); «Салоны» and «Профиль» remain sections, and the «Ещё» tab
stays selected while either is active. A barber landing in the cabinet opens «Главная», the first
section. Statistics is an inline section; the thin `barber-statistics` route page remains for
direct opening and hosts the same view. The admin statistics section stays on the web. The web
cabinet is the reference for structure, states and wording; the mobile adaptations are recorded in
`AGENT.md` §5.

### Getting there

- A barber lands in the cabinet on launch: a cold start with a restored session reads the local
  profile cache (instant, works offline) and a `role: "Barber"` opens `//profile/barber-cabinet`
  instead of «Поиск»; a customer, an unknown role or a missing cached profile stays on «Поиск».
  A fresh sign-in or a quick-sign-in unlock reads the role from `GET api/users/me` and lands the
  same way, but only while the app is still on the «Профиль» tab root — someone who has already
  navigated elsewhere is not pulled away. Without a usable cached profile (offline after a
  quick-sign-in unlock, for example) it stays on the current screen — «Профиль» at sign-in —
  instead of landing. A push-notification tap keeps its own target, and a background resume or
  the Shell rebuild after a language change does not run the landing again. The cabinet itself
  always opens on its first section, «Главная».
- `GET api/users/me` answers `role: "Barber"` → a «Кабинет мастера» card-row in «Профиль», under
  the person card, with «Записи клиентов, расписание и прайс».
- The row is drawn for a barber without a profile too: the cabinet explains that the profile is
  missing and offers «Создать профиль мастера» (onboarding).
- The cabinet hides the Shell navigation bar, so there is no back arrow or duplicate «Кабинет
  мастера» title, and the visible title and subtitle are gone (the page title remains as metadata
  only). Its header is the master's identity block on the left — a round 44×44 avatar (photo or
  initials), the display name and a 12×12 status dot at the avatar's bottom-right, green when
  today is a working day for at least one salon and gray otherwise — and the bell with the unread
  badge on the right; the block is hidden until the gate is ready, and tapping it switches to the
  existing «Профиль» section. The header's profile and schedule reads run after `/me` and are
  best-effort: a failure never fails the gate or shows an error. «Мой кабинет» is a row in the
  «Ещё» menu and returns to «Профиль»/«Мой кабинет» with a Shell pop, the system back still
  returns there, and the row keeps its place.
- The cabinet gates on `GET api/auth/me`: a customer sees «Это кабинет мастера», a barber without
  a profile sees the onboarding card, an anonymous or expired session sees the sign-in card with
  «Войти» (which goes to the «Профиль» tab, not automatically).

### Sections

The bottom bar shows «Главная», «Записи», «Статистика», «Расписание» and «Ещё»; the «Ещё» tab
opens an in-page scrim and a transparent panel right-aligned above the bar, without a separator
line, listing only the sections the bar does not carry — «Салоны» and «Профиль» — plus «Мой
кабинет», and stays selected while the menu is open or «Салоны» or «Профиль» is the active
section. The bar remains
visible while the menu is open; tapping the scrim or «Ещё» again, the system back, choosing a row,
or the page being suspended closes the menu. While the menu is open, the dimmed header and content
are excluded from the accessibility tree, and the bottom bar and menu rows stay reachable; closing
the menu restores them.

| Section | What it does |
|---|---|
| «Главная» | The first and default section, the cabinet's landing screen: the pending-review notice (when the profile is not verified) is the only block above a hero card titled with the full device-local date from `TodayDateText` («Воскресенье, 27 декабря»); the greeting is gone (the master's identity lives in the cabinet header), and there is no short date or «Сейчас» label. The hero card holds mutually exclusive loading, error (with «Повторить» and auto-retry) and content states; the content shows the in-progress visit or the next one (status, remaining or countdown timing, time range, client, «service · salon»), otherwise «На сегодня всё» / «Следующих визитов нет», otherwise the full empty-day template: «Свободный день» and «0 визитов», a decorative «—:—» time, «Здесь появится ближайший клиент» and the «Запишите клиента, если он придёт без записи.» hint. When the hero shows an in-progress visit with another visit still ahead today, a compact nested panel below it presents the next visit (the «Следующий визит» label, countdown, time range, client, «service · salon»). The card is not tappable and has no navigation action. After loading, the section always shows the whole template: the «Сегодня» card and the «Требуют внимания» block are not hidden, missing numbers show as zeros and empty positions as friendly placeholders. The «Сегодня» card shows today's monetary donut: a ring with the total inside, split by the monetary shares of «Сделано» (Completed today, sum of prices), «Осталось» (Pending/Confirmed today with `EndAt` after now, sum of prices) and «Отмена» (Cancelled today, sum of prices; NoShow is not counted), and a three-row legend with a coloured dot, the metric label, its money and its count (visits for Done/Remaining, cancellations for Cancelled). There are no separate tiles and no button in «Сегодня»; «Записи» is reached from the «Требуют внимания» rows when present or the cabinet tab bar. «Требуют внимания» lists today's Pending bookings awaiting confirmation and today's Confirmed visits whose time has passed but are not closed; the two rows, when present, open «Записи», while with nothing to do the block shows a calm placeholder row («Всё под контролем», «Сейчас нет записей, требующих внимания.») with a green dot and no chevron, button, gesture or navigation; past Pending counts as pending, not as unclosed, and Cancelled/NoShow never appear there. Home reads both `upcoming` and `past` scopes (50 per page, up to 20 pages per scope, deduplicated by id, concurrently); a failure of either scope fails the whole load with the same error and auto-retry, while the profile read stays concurrent and non-fatal. An empty day has no Completed, Pending, Confirmed or Cancelled booking (a day with only NoShow stays empty). «Записать клиента» stays at the bottom and opens the create-booking page with the bookings section as its owner; no offline cache, and the 30-second cabinet timer refreshes the day silently. |
| «Записи» | Two segments, «Записи» and «История». «Записи» is a date-driven schedule: the selected device day's bookings, built from the loaded upcoming pages (and, for today, the past first page), with the day header, summary, free windows, next client and actions. A horizontal strip of up to 14 date cards (capped at today+90, so it is shorter near the horizon; 58 pt wide, at least 84 pt tall, an uppercase month label, the day, the weekday and a dot for days with loaded bookings) scrolls the selected card into view. A native «Календарь» picker in the segment row accepts today through today+90 inclusive, and a calendar date outside the strip shifts the window so it is roughly the third card (never before today). The selected date survives a switch to «История» and back; past dates live only in «История», and a day rollover clamps the selection to the new today. Confirm, complete, no-show, cancel with a reason, reschedule, note and price; «Записать клиента» is offered by the schedule but not by «История»; a client's phone is a `tel:` link. The date strip, day header and «Записать клиента» stay fixed above the scrolled list. The schedule re-reads itself every 30 seconds and re-covers the strip, while «История» keeps its pager and re-reads its first page when opened. Its reads (activation, auto-refresh, pull-to-refresh, retry, date selection and History paging) are serialized, and a silent refresh keeps the loaded tail pages while the cursor chain is unchanged. Upcoming bookings are loaded in ascending `startAt` pages until they cover the strip and the selected day (at most 20 pages), with no server API change. When coverage is incomplete (the 20-page cap, a repeated cursor, a failed page or offline cache holding only the first page), the day shows «Не удалось загрузить ещё записи.» instead of «Ближайших записей нет.». In «История» a failed next page keeps the rows and shows the reason; «Дальше» retries it. |
| «Статистика» | Read-only statistics for a period: overview tiles, clients, top services, the weekday rhythm and the best day, salons, reviews and «Требуют внимания»; 7/30/90/365-day presets and custom dates up to 366 days, comparison with the previous period, and the «Как считаем» panel. The read retries while the section is active; «Открыть записи» switches to «Записи». The same view is hosted by the retained `barber-statistics` route page. |
| «Расписание» | The weekly template per salon, Monday to Sunday (working day or day off, hours), «Заполнить будни», one `PUT` for the whole week, the `409` conflict panel with the affected visits and «Всё равно сохранить», date exceptions and time offs. |
| «Салоны» | The profile's attachments with their moderation status, the primary salon («Сделать основным»), a public-catalog search for a new place, «Создать салон» for the barber's own place (the web's five place-kind radio cards with their hints, catalogue flag, name, city/address with suggestions, country, time zone, coordinates, phone, website), and, for the owner, «Изменить данные» (address, time zone and contacts in one form, with the same city/address suggestions as «Создать салон», sent as the web's two `PUT`s), «Часы работы» (a separate page with the seven-day week — day off and start/end times per day, a weekday 10:00–20:00 template when the hours are not set, one `PUT` for the whole week behind a «Сохранить» pinned to the bottom, the web's message naming the barbers whose schedules fall outside the new frame, and «Сбросить часы» behind a native confirmation) and «Мастера салона» (a name-or-email search from three characters — 100 maximum, 300 ms debounce — with «Добавить» on each candidate above the roster, then the attached barbers under «Работают в салоне», the owner badge and «Открепить» for everyone but the owner, after a native confirmation). The hours button is shown only when the server sends `workingHours` at all, like the web card (an explicit `null` still counts as sent — it means "not set"; only a missing field is an old server). Cards also keep call and map. «Создать салон» and «Добавить салон» stay fixed above the list while it scrolls. |
| «Профиль» | The card (avatar, name, grade, rating, experience, languages, payment, bio, late policy), the photo grid — tap a frame to upload, caption, reorder, hide, restore or delete it — services and prices (add, edit, hide, restore), «Редактировать профиль», «Поделиться профилем» and «Открыть, как видят клиенты» — the last two only for a verified and active profile. The avatar has «Загрузить фото» / «Изменить фото» / «Удалить» (with a native confirmation) and shows «На проверке» or «Отклонено» with the rejection reason until moderation decides; the file is the account photo, not a portfolio frame. Specializations have no block of their own: they follow the price list (see below). |

In «Профиль» → «Услуги» the own price list groups the rows by specialization, with the
specialization as a heading and each service name prefixed with «• », active and hidden alike — a
hidden row keeps its «Скрыта» badge and the category badge and duration stay where they were. It
stays in the API order: the cabinet never re-sorts its rows, and services with an empty
specialization go to a trailing «Прочие услуги» group.

Reads retry themselves while the screen or section is visible; writes show their reason and are
never repeated silently (`AGENT.md` §5 lists both sides and the one picker catalog that keeps only
the button). A cabinet card has no «Повторить», and in «История» a failed next page keeps its reason
and is retried by «Дальше».

### Screens over the cabinet

| Route | Screen | Route parameters |
|---|---|---|
| `barber-booking-create` | Creates a booking for a registered client or a guest — service, salon, date within 30 days, a free slot, a comment up to 500 characters, an idempotency key per attempt | `owner` (the bookings section ViewModel), optional `preferredStartAt` |
| `barber-booking-reschedule` | Moves a visit to a free slot of the same duration | `item`, `owner` |
| `barber-booking-note` | The barber's note for a visit, 0 / 1000 characters | `item`, `owner` |
| `barber-onboarding` | Creates the profile, rotates the token pair and attaches the first salon (skippable) | — |
| `barber-notifications` | The notification inbox, keyset pages, «Прочитать все» | `owner` (the cabinet page), `barberProfileId` |
| `barber-statistics` | The thin route page around the Statistics section's view, kept for direct opening (the normal entry is the «Статистика» tab). Read-only statistics for a period: overview tiles, clients, top services, the weekday rhythm and the best day, salons, reviews and «Требуют внимания»; 7/30/90/365-day presets and custom dates up to 366 days, comparison with the previous period, and the «Как считаем» panel | `owner` (the cabinet page), `barberProfileId` |
| `barber-profile-edit` | Edits the public card; grade stays read-only | `owner`, `profile` |
| `barber-service-editor` | Adds a service from the directory or edits its price and duration; hide and restore stay in the section | `owner`, `barberProfileId`, optional `item` |
| `barber-salon-create` | Creates an owned place (kind, catalogue flag, name, city/address with suggestions, country, time zone, coordinates, phone, website; listed → review, hidden → active at once) | `owner` (the salons section ViewModel) |
| `barber-salon-hours` | The salon's weekly working hours — seven days with a day-off switch and start/end times, the weekday 10:00–20:00 template when the hours are not set, one `PUT` for the whole week behind a «Сохранить» pinned to the bottom, the message naming the barbers whose schedules fall outside the new frame, and «Сбросить часы» behind a native confirmation | `owner` (the salons section ViewModel), `salon` |
| `barber-photo` | One portfolio frame: upload (file picker, JPEG ≤ 1600 px and ≤ 5 MB prepared on the phone, caption up to 2000 characters) or edit (caption, «Выше»/«Ниже», «Скрыть»/«Вернуть», «Удалить» behind a confirmation); the 10-photo limit disables adding | `profileId`, `photos` (snapshot), optional `photoId` |

### API

Reads:

- `GET api/auth/me` — the gate; `GET api/users/me` — the hub role that draws the row and the
  avatar's moderation state (`avatarUrl`, `isAvatarBlocked`, `avatarModerationStatus`, reason),
  which the barber card masks to `null` for anything but an approved frame.
- `GET api/barber/bookings?scope=upcoming|past&cursor=&pageSize=`;
  `GET api/bookings/{id}/reschedule-slots?date=`.
- `GET api/barber/booking-options`, `GET api/barber/slots?date=&hairServiceId=&salonId=`,
  `GET api/barber/clients?search=`.
- `GET api/barber-profiles/{id}` (the own card, hidden services included),
  `GET api/barber-profiles/{id}/salons`, `GET api/barber-profiles/{id}/schedule?from=&to=`.
- `GET api/salons?city=&search=`, `GET api/specializations`, `GET api/hair-services`.
- `GET api/barber-requests/mine` — the onboarding prefill.
- `GET api/barber/notifications?cursor=&pageSize=`, `GET api/barber/notifications/unread-count`.
- `GET api/barber/statistics?from=yyyy-MM-dd&to=yyyy-MM-dd&compare=` — the statistics section (and its retained route page);
  read-only and `BarberOnly`, with no `salonId` in v1.

Writes:

- `POST api/barber/bookings`; `POST api/bookings/{id}/confirmation`, `/completion`,
  `/cancellation`, `/no-show`, `/barber-note`, `/price`, `/reschedule`.
- `PUT api/barber-profiles/{id}/salons/{salonId}/working-schedules?force=true`;
  `PUT api/barber-profiles/{id}/salons/{salonId}/schedule-exceptions/{yyyy-MM-dd}?force=true`,
  `DELETE` on the same exception path;
  `POST api/barber-profiles/{id}/time-offs?force=true`,
  `DELETE api/barber-profiles/{id}/time-offs/{timeOffId}`.
- `POST api/barber-profiles`, `PUT api/barber-profiles/{id}`, `POST api/barber-profiles/{id}/salons`,
  `PUT api/barber-profiles/{id}/salons/{salonId}/primary`.
- `POST api/barber-profiles/{id}/services`, `PUT|DELETE api/barber-profiles/{id}/services/{hairServiceId}`;
  `POST|DELETE api/barber-profiles/{id}/specializations/{specializationId}`.
- `POST api/barber-profiles/{id}/photos/upload` (multipart `file` + `description`),
  `DELETE api/barber-profiles/{id}/photos/{photoId}`,
  `PUT api/barber-profiles/{id}/photos/{photoId}/description`,
  `PUT api/barber-profiles/{id}/photos/order` (the full id list),
  `POST|DELETE api/barber-profiles/{id}/photos/{photoId}/publication`.
- `POST api/users/me/avatar` (multipart `file`, the prepared JPEG) and `DELETE api/users/me/avatar`
  — the account avatar behind the profile section's preview and delete confirmation.
- `POST api/barber/notifications/{id}/read`, `POST api/barber/notifications/read-all`.
- `POST api/salons/own` — the barber's own place from «Салоны»; `201` returns its id and a
  listed place starts in review.
- `PUT api/salons/{id}/location` and `PUT api/salons/{id}/contact-info` — «Изменить данные»;
  the owner form sends both, address first, and the coordinates it never edits go back unchanged.
- `PUT|DELETE api/salons/{id}/working-hours` — «Часы работы»; the whole week is replaced in one
  `PUT`, and `DELETE` removes the frame without touching the barbers' own schedules.
- `GET api/salons/{id}/barbers`, `GET api/salons/{id}/barber-candidates?search=` (3–100
  characters), `POST api/salons/{id}/barbers` and `DELETE api/salons/{id}/barbers/{barberProfileId}`
  — «Мастера салона»; the owner cannot be detached (`409 salon.barbers.owner`).
- `POST api/auth/refresh` — the pair is rotated right after the profile is created, because the
  access token has no `barber_profile_id` claim yet; onboarding goes through the shared
  `TokenRefreshCoordinator` and forces its own exchange after any exchange already in flight.

### The bell and its badge

- The 44 pt bell in the cabinet header opens `barber-notifications`; the badge caps at «99+».
- The unread count is read after the gate succeeds, every 60 seconds while the cabinet is
  visible and ready, when the app returns to the foreground, and when a child screen pops back.
- A failed count is silent: the previous number stays, and the badge never becomes an error.
- A row in the inbox is marked read on tap and opens «Записи», not a single visit —
  `GET api/bookings/{id}` does not exist and the list already shows the visit.

### States

- **Loading** — the first frame is a skeleton of the cabinet (the bottom tab bar and three section
  rows) with «Загружаем кабинет…», shown until the gate answers. Sections are inflated on first
  open, so only the active one is laid out; each keeps its own indicator on the first read, and
  the first open of another section paints a section-level «Загружаем раздел…» placeholder before
  the synchronous build, so the tap is acknowledged and never looks dead.
- **Error and auto-retry** — the reason and «Пробуем снова…» while the loop runs; a cabinet card
  has no «Повторить», because the loop is the retry, and a failed attempt keeps the rows and the
  reason until the answer. A failed row action leaves only the reason in the row (a `409` says
  «Запись уже изменилась — обновите список.»); the list is reread by pull-to-refresh or the
  30-second refresh. In «История» a failed next page keeps the rows and the reason, and «Дальше»
  retries it — there is no second button. The specialization picker's catalogue arms its own loop
  while the picker is open, so its card shows the reason and «Пробуем снова…»; the service editor's
  hair-service catalogue keeps its own «Повторить», because it arms no loop.
- **Empty** — no bookings in the day or the scope, no attached salon, no exceptions, no time off,
  no notifications, no photos; each keeps the web's wording.
- **Statistics** — «Загружаем статистику…» while the period loads; an empty period shows «За этот
  период данных нет. Попробуйте расширить период.» with a «30 дней» shortcut, and a period with
  bookings but no completed visits shows «Завершённых визитов пока нет. Статистика появится после
  первого визита.»; a failed first read shows its reason, «Пробуем снова…» while the loop runs and
  «Повторить» for the immediate retry, while a failed refresh keeps the numbers and shows its
  reason under them; `401` swaps the screen for «Сеанс истёк. Войдите заново.» with «Войти», `403`
  for «Раздел доступен только мастеру.», and an invalid custom period for «Проверьте период:
  максимум — 366 дней.» without a request.
- **Session expired** — the sign-in card with «Войти»; the cabinet stays on the stack, only the
  tap navigates to «Профиль».
- **Not a barber** — «Это кабинет мастера» for a customer or an administrator.
- **Pending profile** — a barber without a profile gets «Профиль ещё не создан» and the
  onboarding button; a created but unverified card carries «Профиль на проверке…» and hides
  preview and share.
- **Onboarding session states** — «Профиль создан. Обновляем сессию…», «Профиль создан, но сессия
  не обновилась» (retry or sign in), «Профиль создан, войдите снова».

### What the cabinet cannot do

- Import old bookings (`/barber/import`) — a text/ICS parser and a bulk load stay on the web.
- Create a salon or manage its barbers.
- Change notification or Telegram settings — the «Профиль» tab carries the global «Присылать
  напоминания» switch.
- Open one booking from a notification — the row lands on «Записи».
- Appear for anyone but a barber: there is no fifth tab and no cabinet for a customer or an
  administrator.

## Admin queues

The phone carries the four admin queues where the job is a **decision on a record**, and nothing
else of `/admin`: reviews awaiting publication, photo pre-moderation (avatars and portfolio),
profiles awaiting verification, and requests to become a professional. The admin statistics
section, the catalogue, salons, users, bookings and the audit log stay on the web (`AGENT.md` §5
records why).

The entry is a row in the «Профиль» hub, visible only when `GET api/users/me` answers
`role: "Admin"`, with a red badge that sums the pending queues of `GET api/admin/summary`. An
administrator lands on this hub on launch by the same rule: a cold start with a restored session
and a cached `role: "Admin"` profile opens `//profile/admin`, and after sign-in the role from
`GET api/users/me` does the same, only while the app is still on the «Профиль» tab root; if that
profile cannot be read (offline after a quick-sign-in unlock, for example), the app stays on the
current screen instead of landing. A push tap, a background resume and a language rebuild are
left alone, and a customer keeps landing on «Поиск». The hub behind it is one list of four
sections — the web's rail and its «Сводка» screen merged, because a phone shows the numbers once,
not twice — and every row states its queue in words as well as in the badge. The hub re-reads the
snapshot on every appearance and on pull-to-refresh; there is no timer, because a queue only changes
when somebody decides, and coming back from a section is that moment.

| Screen | Route | Reads | Decisions |
|---|---|---|---|
| Hub | `admin` | `GET api/admin/summary` | — |
| Reviews | `admin-reviews` → `admin-review` | `GET api/admin/reviews?status=…`, `GET api/admin/reviews/{id}` | `POST` / `DELETE api/reviews/{id}/publication` |
| Photos | `admin-photos` | `GET api/admin/photos/avatars`, `GET api/admin/photos/portfolio` | `POST api/admin/users/{id}/avatar/approval`, `…/rejection`; `POST api/barber-profiles/{id}/photos/{photoId}/approval`, `…/rejection` |
| Professionals | `admin-masters` → `admin-master` | `GET api/admin/barbers?status=…`, `GET api/admin/barbers/{id}` | `POST` / `DELETE api/barber-profiles/{id}/verification` |
| Requests | `admin-requests` → `admin-request` | `GET api/admin/barber-requests?status=…`, `GET api/admin/barber-requests/{id}` | `POST api/admin/barber-requests/{id}/approval`, `…/rejection` |

The photo queues are read with the same opaque cursor as every other paged read of the app
(`RemainingItemsThreshold`), and media URLs become absolute through `Core/Media/MediaUrl` — the
media routes are anonymous, so `Image` can load them directly.

A decision never sits on the row that needs a reason: opening «Отклонить» / «Скрыть» / «Снять
подтверждение» expands a panel above the fixed bottom bar with the reason field, and the confirm
stays disabled until the reason satisfies the server's own rule (500 characters for photo and
request rejections; a hide and an unverify carry no reason at all, so their panels confirm
immediately). After a successful decision the page returns to the queue, whose `OnAppearing`
refresh drops the resolved row; the hub then refreshes in turn. The wording is the web's, with
«барбер» → «мастер» and “professional” in English, as in the rest of the app.

## Push notifications

The channel carries nine kinds of Android notification: seven for the customer and two for the
master. The hour-before reminder
(`booking.reminder`) announces a **confirmed** booking; the booking-creation event
(`booking.created`) covers both "you booked" and "the barber booked you"; and five booking-change
events announce a confirmation (`booking.confirmed`), a cancellation (`booking.cancelled`), a
reschedule (`booking.rescheduled`), and a customer's own cancellation or reschedule made outside
the app (`booking.cancelledByCustomer`, `booking.rescheduledByCustomer`). The two master events go
to the profile owner: `barber.booking.created` when a customer books on their own, and
`barber.booking.cancelled` when a customer or an administrator cancels; a barber's own create or
cancel sends none. The split is by event family, not by account role: the app is shared by
clients, masters and administrators, and the server never filters a recipient by `UserRole`. A
master or an administrator who books another master is that master's customer and receives all
seven customer events on the same device, while the profile they own keeps receiving the two
master events. The customer's own
action produces a push only when it happened outside the app: a booking, cancel or reschedule from
the app shows its result on the screen (a cancel or reschedule also queues an email), while the
same action from the web pushes. All texts are composed
by the server (`backend/AGENT.md` §20) and arrive ready — the app never formats push text, because
FCM shows a `notification` payload even when the process is dead, and the server owns the salon's
zone and the «сегодня»/«завтра» word. A typical reminder:

```text
Через час: салон «Барбершоп»
Мастер Иван · Стрижка · сегодня в 14:30
```

Stage 4 adds no push, system notification or local notification for a booking confirmed by the
offline outbox: the background worker writes a local receipt, and «Записи» show it the next time
the person opens the app. The nine events, the channel and the toggle above are unchanged; the
outbox's create, cancel and reschedule requests still reach the server through the same
`IBookingsApi` client and carry `X-Client-Surface: app` (see below).

The body says `завтра` when the visit is on the salon's next local date; an unknown IANA zone falls
back to UTC, and missing snapshots simply drop out of the body (an empty salon gives the fallback
title «Через час — визит к мастеру»). A customer message carries no customer name, phone or note —
only the salon, master, service and time; the two master messages put the customer's name in the
title (`Новая запись: Анна Петрова` / `Запись отменена: Анна Петрова`) and keep the salon in
the body, and never a phone or a note. The data payload carries the event `type`
and, when the server has it, the `bookingId`: the reminder sends
`{"type":"booking.reminder","bookingId":"<guid>"}`, the creation event
`{"type":"booking.created","bookingId":"<guid>"}`, and the status events use
`booking.confirmed`, `booking.cancelled`, `booking.rescheduled`, `booking.cancelledByCustomer`
and `booking.rescheduledByCustomer` with the same shape; the master events use
`barber.booking.created` and `barber.booking.cancelled`, also with only `type` and `bookingId`, and
the client never requires the id. All nine arrive on the Android channel `reminders` /
«Напоминания», all reuse the «Присылать напоминания» toggle (switching it off unregisters the
device, so none of them can be delivered); the seven customer events open the «Записи» tab on a
tap, while either master event opens `barber-cabinet` — its default section, «Главная», not the
«Записи» tab. The creation and status events are
composed on the worker's next tick, so an event can trail the action by up to one tick, and a guest
booking (no account) gets no customer push — though an administrator's cancellation of one still
notifies the master. The cancellation text deliberately carries no reason: the customer message
stays free of customer data, and the reason would need a new snapshot and its own privacy
review.

On the three write requests it makes for a booking — create (`POST api/bookings`), cancel
(`POST api/bookings/{id}/cancellation`) and reschedule (`POST api/bookings/{id}/reschedule`) — the
app sends `X-Client-Surface: app`. The header tells the backend which surface is acting, so the
app's own action does not come back as a push; a cancel or reschedule also queues an email to the
verified address. A missing or unknown header means "another surface" and the backend pushes: the
header is diagnostic, never validated, and an older client without it keeps receiving
notifications.

### `push.json`

Firebase is configured by a local file, not by `google-services.json`; the real
`Resources/Raw/push.json` is ignored by `mobile/.gitignore`, and without it the app builds and
behaves exactly as before. The format:

```json
{
  "enabled": true,
  "projectId": "barbersearch-example",
  "applicationId": "1:000000000000:android:0000000000000000000000",
  "apiKey": "REPLACE_WITH_FIREBASE_WEB_API_KEY",
  "senderId": "000000000000"
}
```

The four values come from the Firebase console and the project's Android app settings:

- `projectId` — **Project settings → General → Project ID**;
- `applicationId` — the Firebase Android app id (`client[].client_info.mobilesdk_app_id` in
  `google-services.json`; **not** the `ru.klipp.mobile` package name — register the app in
  the project first);
- `apiKey` — **Project settings → General → Web API key** (`client[].api_key[0].current_key` in
  `google-services.json`);
- `senderId` — **Project settings → Cloud Messaging → Sender ID** (the project number).

The file is ignored because the key and ids are per stand. `Resources/Raw/push.example.json` shows
the shape, is excluded from the APK and is not read by the app. On startup `PushBootstrap` reads
`push.json` synchronously and builds `FirebaseOptions` programmatically; the notification channel is
created later by `App`, after localization, because its name and description are visible in the
phone settings. A missing file, broken JSON, `enabled: false` or a blank required field means
`PushOptions.Disabled`: no Firebase init, no permission prompt, no channel and no «Присылать
напоминания» row — the app is unchanged.

`Xamarin.Firebase.Messaging` is pinned to **125.0.0.1** in the Android-only `ItemGroup`. Do not
bump it casually: 125.0.1+ lifts AndroidX and restore fails with NU1608 (an error here, because
warnings are errors), and 125.1+ marks the token APIs obsolete.

### Device registration

The app registers the FCM token for the signed-in customer; the server takes the owner from the
Bearer token and never from the request body. Registration runs on sign-in
(`TokenSession.SessionStarted`), on `Window.Resumed` (a session restored from storage, or a return
to the foreground) and on FCM `OnNewToken` after a reinstall or token rotation. An explicit
«Выйти» first calls `POST api/push/devices/unregister` (with a 5-second cap) and only then sends
the logout request, because the unregister call needs the Bearer token and logout revokes it.
A failed unregister keeps the persisted marker and is retried by the next ensure while the toggle
is off; the next sign-in always re-POSTs the token, so it moves to the new account. An **expired**
session cannot call unregister at all, so its marker stays until retention or the next sign-in.
Every call is swallowed and never blocks a screen: after login the registration is fire-and-forget,
so the permission dialog and FCM round-trip cannot hold the profile spinner or the «Входим…» button.
A failed registration clears the marker so the next launch retries; a transient network/HTTP
failure is a separate `TransientFailure` state and shows no device hint. Re-registering the same
token on another account transfers it server-side.

### Toggle, channel and tap

«Профиль» shows a global «Присылать напоминания» switch (44 pt row, on by default) only when push
is configured; without `push.json` the whole row is hidden. The switch is shared by both events —
there is no separate booking-created toggle. If the permission is denied, the switch
stays where the person put it and the hint «Уведомления выключены в настройках телефона. Разрешите
их, чтобы получать напоминания.» appears with «Открыть настройки»; a device without Google Play
services says «Уведомления недоступны на этом устройстве». A transient network failure shows no
hint — the next ensure retries. Switching off attempts to unregister the device; if that request
fails, the marker stays and the next ensure retries while the toggle is off. `POST_NOTIFICATIONS`
is requested only after push is configured.

The channel id is `reminders`; its visible name and description are localized keys
(«Напоминания» / «Напоминания о записях») and are created/updated by `App` after the language is
initialized, not at `MauiProgram` time. Notifications use a monochrome lucide bell
(`Platforms/Android/Resources/drawable/notification_bell.xml`) as the small icon; the manifest also
sets `com.google.firebase.messaging.default_notification_icon` and
`...default_notification_channel_id=reminders`, so a background notification drawn by the system
gets the same icon and channel. A foreground message is posted locally, a background one is shown
by the system; a tap on either event opens the «Записи» tab, not a single booking — there is no
`GET api/bookings/{id}`, and the list already shows the visit. Cold-start extras are handled in
`MainActivity.OnCreate` only when `savedInstanceState is null` (a restored process must not jump
tabs), warm start in `OnNewIntent` (`LaunchMode.SingleTop`).

### Development and iOS

The backend in Development runs `Push:Enabled=true` **without** credentials: it composes the text,
writes it to the log (without the token) and marks the row `Skipped` with `push is not configured`,
so nothing is sent to Google. This dev mode is derived from the host environment
(`IHostEnvironment.IsDevelopment()`), not from a config key. In any other environment an enabled
but unconfigured worker leaves rows `Pending` (they go out after the credentials are fixed) and
writes one warning instead of silently consuming reminders. Production keeps `Push:Enabled=false`
until `/privacy` is amended
(device token, purpose, Google as a processor, cross-border transfer) and `PrivacyPolicy.Version`
is bumped in the backend, the web frontend and `Core/Legal/PrivacyPolicy.cs` — see
`backend/AGENT.md` §20.9.

iOS has no push in this slice: `IosPushPermission`/`IosPushTokenProvider` are stubs that answer
«disabled», no Firebase package is referenced by the iOS target, and the reminder row never
appears. APNs is a later slice; the shared token table already reserves `PushPlatform.Ios`.

## Barber card (the public profile)

The card is one scroll: hero → «Работы» → «Услуги» → «Свободное время» → «О мастере» → «Отзывы» →
«Специализации» → «Оплата» → «Правила визита». Services stay above the slot grid, where the mobile
card already had them; every other section follows the web order, and an empty section is not drawn
at all — the web's rule that a heading without data is noise. «Отзывы» is the only section with an
empty state.

The «Услуги» block groups the rows by specialization: the specialization is a group heading and
each service name under it starts with a «• » marker, the same shape as the «Услуга» filter on
«Поиск». The per-row outline pill it replaces repeated the same specialization on every row and was
clipped on a phone («Окрашивани», «Блонд-масте»), while a heading reads once and is never clipped.
Each row keeps the catalogue category badge («Стрижка», «Борода», …; `Haircut` in the English
interface) and the duration, with the price on the right; services with an empty specialization
form a trailing «Прочие услуги» group. Groups and rows are ordered by catalogue category →
specialization → name in the Russian collation, the port of the web's `sortBarberServices`, because
the catalogue order is the showcase's own and an alphabetical list would scatter one direction
across the section.

All of it comes from the same public `GET api/barbers/{id}` the card already reads: `avatarUrl`,
`isVerified`, `yearsOfExperience`, `bio`, `languages`, `certificatesAndTraining`, `achievements`,
`goodies`, `communicationFormat`, `additionalServices`, `paymentMethods`, `latePolicy`, `photos`
and `specializations`. The public response contains only approved, published and unblocked photos,
already ordered by `sortOrder` then `createdAt`, so the client never sorts or filters them.

Media URLs are relative (`/api/media/portfolio/...`, `/api/media/avatars/...`) or absolute legacy
links, and `Image.Source` needs an absolute URI: `MediaUrl.Resolve` joins the relative form with the
API base address from `BarberSearchApiOptions` (the port survives because the base ends with a
slash), and returns absolute links untouched — a legacy photo stays on its own host. `MediaUrl.Resize`
adds `?size=sm|md|lg` **only** to those two own prefixes and only when the URL has no query or
fragment yet: it mirrors `frontend/src/lib/media.ts`, because the server serves variants for its own
files and nothing else. Tiles use `thumbnailUrl` when the server sent one and `?size=md` otherwise;
the viewer uses the raw source. Caching is whatever `UriImageSource` does by default — no second
image cache, no extra package.

Reviews are paged from `GET api/reviews?barberProfileId=&pageSize=10&cursor=`. The size is 10, as on
the web; the cursor is opaque, sent back exactly as received, and `nextCursor = null` means the last
page. Pages are cached in memory by number, so «Назад» never touches the network, and «Дальше» only
follows the cursor from the response — the client invents no offsets. The summary (`4,5 · 12
отзывов`) and the page range (`1–10 из 12`) take the total from the profile, not from the loaded
page: the last page is shorter, and a mean over one page would be wrong. With `reviewsCount = 0` no
request is made at all. A failure on the first page replaces the list with an error and «Повторить»;
a failure on a later page keeps the rows already shown and turns «Дальше» into «Повторить» with the
same cursor, so a flaky connection cannot lose the reader's place.

Review dates are shown in the **primary salon's** zone, not in the zone of the salon selected in
«Свободное время»: a review belongs to the barber, and the current slot choice has nothing to do
with when the visit happened. An unknown zone falls back to UTC, as everywhere else.

The photo viewer is a separate route (`portfolio-photo`) over the search stack with the tab bar
hidden, not a dialog: frames are passed as route objects (there is no "photo by id" endpoint, and
the card already loaded the gallery), swiping pages them, the caption and the «N из M» counter
follow the current frame, and the system back button returns to the card. The web's arrow buttons
and keyboard shortcuts are deliberately dropped — on a phone the gesture is the control.

## Localization

The interface is Russian and English, like the web. The approach is gettext: the key is the Russian
source string, and `src/BarberSearch.Mobile.Core/Localization/messages/en.json` holds the English
translation. Code calls `Loc.T("…")`; XAML uses `{loc:Translate Key='…'}`. A missing translation
falls back to the Russian source instead of a key. The catalog holds **1431 keys**, the cabinet
and offline strings included.

The language is chosen by the compact RU/EN pair at the top of the «Профиль» tab (the web's header
switcher has no direct phone equivalent), defaults to Russian and is stored in `Preferences` under
`barbersearch.locale`. Changing it rebuilds Shell from DI, so pages and ViewModels are created with
the new language; the app returns to «Профиль», and in-tab state starts over as after a page reload.
Formatting follows the language: `ru-RU` / `en-GB`, 24-hour time, day-month dates and
«2 400 ₽» / «RUB 2,400». `tests/BarberSearch.Mobile.Core.Tests/LocalizationTests.cs` covers the
catalog, the Russian three-form and English two-form plurals, and the English date, price and
counter conventions.

## Theme

The app ships the web's two palettes: `Colors.xaml` holds every token twice (light value and a
`…Dark` twin), and each use site picks a side with `AppThemeBinding`. No third palette is introduced
on the phone.

`AppThemeBinding` follows the device theme until the person chooses otherwise. The three-segment
switcher at the top of «Профиль», next to RU/EN, offers «Системная» (the default), «Светлая» and
«Тёмная». The choice is stored in `Preferences` under `barbersearch.theme` and applied through
`Application.UserAppTheme`. Switching does not rebuild Shell — the open pages repaint in place, so
the tab and its state survive, unlike a language change. The selected segment is styled through
`SegmentButton` / `SegmentButtonSelected` in `Styles.xaml`, so it follows the palette instead of
remembering the colours of the click.

The web design system has the same `.dark` tokens but no toggle yet (frontend/AGENT.md §7.4), so the
mobile switch is the first place the dark palette is reachable. The status and navigation bars are
coloured from the same theme (`Theming/PlatformTheme` with the `Platforms/Android` implementation,
including the icon colour): on Android 24–34 through
`SetStatusBarColor`/`SetNavigationBarColor`, and from Android 15, where the system draws the bars
edge-to-edge and ignores those calls, through the window background behind the transparent bars.
Shell pages draw an `AppBarLayout` over the status bar, and MAUI's stock `MauiAppBarLayout` style
would paint an opaque `colorPrimary` there, hiding that background and leaving the clock and icons
unreadable; the app overrides the style in `Platforms/Android/Resources/values/styles.xml` with a
transparent background so the theme colour shows through. The master cabinet hides the Shell nav bar
and paints its own page background under the transparent status bar, which is why the icons had to
follow the theme on that page too. iOS takes the window's appearance from the same theme.
`tests/BarberSearch.Mobile.Core.Tests/ThemingTests.cs` covers the stored codes, the System default
and the write/read round-trip.

## Offline cache (stage 1)

Stage 1 makes reading screens show the last successful response when the device is offline or the
server is unreachable. Online behavior is unchanged.

- **Storage.** At stage 1 the only new package was `Microsoft.Data.Sqlite`, in
  `BarberSearch.Mobile.Core`; the database is `offline-cache.db` in the app's private data
  directory (`FileSystem.AppDataDirectory`). One table
  `cache_entry(key, payload, saved_at)` stores JSON (`ApiJson.Options`) and UTC timestamps.
  `InMemoryLocalCache` is the test double. Stage 4 replaces that package with
  `Microsoft.Data.Sqlite.Core` plus SQLCipher and encrypts the file — see below.
- **Read policy.** `IOfflineReader.ReadAsync(key, fetch, maxAge)` is network-first: online it calls
  the API, writes a successful response and returns fresh data; when the request fails retryably
  (transport, 5xx, 408/429, timeout with a live caller token) or `IConnectivity.IsOnline` is
  false it returns a valid cached entry with its `SavedAt`. `400`/`401`/`403`/`404` and caller
  cancellation pass through untouched. No cache, or an entry older than its TTL, keeps the old
  error and retry loop.
- **Keys and TTL.** Public data is under `public:` (`CacheKeys.Public(...)`), the current user's
  data under `user:` (`CacheKeys.User(...)`). Shared keys include
  `public:catalog:specializations`, `public:catalog:hair-services`, `public:barber:{id}`,
  `public:barber:{id}:reviews`, `public:search:...`, `user:auth-me`, `user:me`,
  `user:favorites`, `user:admin-summary`, `user:barber-request`, `user:support-unread` and
  `user:barber-notifications-unread`. Screen keys are `user:bookings:upcoming|past`,
  `user:reviews:mine`, `user:support:active|history|request:{id}`,
  `user:barber-bookings:upcoming|past`, `user:barber-schedule:{yyyy-MM-dd}`,
  `user:barber-salons`, `user:barber-own-profile`, `user:barber-notifications`,
  `user:barber-statistics:{from}:{to}:{compare}`, `user:admin:reviews:{status}`,
  `user:admin:review:{id}`, `user:admin:photos:avatars|portfolio`,
  `user:admin:masters:{status}`, `user:admin:master:{id}`, `user:admin:requests:{status}`,
  `user:admin:request:{id}`, `user:admin:support:{filter}` and
  `user:admin:support-request:{id}`. TTLs: search results 24 h; catalogs and public barber cards
  7 days; all user data 30 days. Paginated screens store `{ items, nextCursor }` in one snapshot,
  so the loaded pages come back offline and loading more resumes online.
- **Notice.** Screens bind `Controls/OfflineNoticeView` to `OfflineNotice`/`HasOfflineNotice`;
  the text comes from `OfflineText.Notice(savedAt)`: «Нет доступа к серверу. Показаны сохранённые
  данные на ДД.ММ.ГГГГ ЧЧ:ММ.» / "Server unavailable. Showing saved data from {0}.". The
  earliest `SavedAt` among visible cached data wins and a fresh read removes the notice.
- **Session cleanup.** `TokenSession.ClearAsync` calls `ISessionDataCleaner`
  (`SessionCacheCleaner`) after clearing the token pair: every `user:` key is deleted, `public:`
  keys stay, and a cleanup failure never prevents `SessionEnded`. A session-less cold start runs
  the same cleanup in the background. The user cache survives process restarts and token rotation.
- **Not in stage 1.** At this stage writes (POST/PUT/DELETE/PATCH) stay online-only and are not
  queued or applied optimistically. At that stage slots, city suggestions, images/media, tokens,
  the push token, PIN/biometrics and theme/language were not cached. There is no background sync,
  outbox, database encryption, image cache or realtime; cached screens refresh through their
  existing triggers (screen appearance, pull-to-refresh, the 30 s bookings/cabinet timers, the 7 s
  support timer, search and retry). Stage 2 later added the outbox, stage 3 the OS background
  sync, delta and conflict handling, and stage 4 the slot cache, the public image cache, offline
  booking creation/rescheduling and database encryption; realtime, silent push and local-first
  screen reads remain out.
- **How to verify.** `dotnet test tests/BarberSearch.Mobile.Core.Tests` covers the foundation
  (`OfflineReaderTests`, `SqliteLocalCacheTests`, `SessionCacheCleanerTests`,
  `TokenSessionCacheCleanupTests`, `OfflineTextTests`, `CacheKeysTests`) and the per-screen
  `*OfflineTests`. On a device: load the screens online, enable airplane mode, restart the app
  and check that saved data appears under the notice; at this stage writes must still fail with
  the usual network error (stage 2 later queued the writes listed below), and signing out must
  clear `user:` data.

## Offline writes (stage 2)

Stage 2 adds an outbox: the safe user writes are first stored locally and then sent to the server
idempotently, so an action taken offline is not lost. Stage 1 reading is unchanged; the outbox
never writes optimistic data into `ILocalCache` and the cache keeps only confirmed server responses.

- **Storage.** A separate `offline-outbox.db` in the app's private data directory (not the cache
  database): `outbox_operation` with `seq` AUTOINCREMENT, owner, kind, entity key, JSON payload
  (`ApiJson.Options`), `payload_version`, idempotency key, status (`Pending`/`InFlight`/`Failed`),
  attempts, timestamps and last error; `outbox_meta` with `schema_version` and the last resolved
  `owner_id`. Indexes: unique `(owner_id, idempotency_key)`, `(owner_id, entity_key, seq)` and
  `(owner_id, status, seq)`. Same `Microsoft.Data.Sqlite` package, no ORM and no encryption at
  stage 2; stage 4 migrates this database to SQLCipher and adds the receipt table (schema 3) —
  see below. An unknown schema version fails closed (no sends, no automatic deletion).
- **Operations.** `FavoriteSet`, `BookingCancel`, `ReviewCreate`, `ReviewUpdate`, `ReviewDelete`,
  `SupportMessageSend`, `SupportRequestCreate` and `ProfileUpdate`. Every one of them goes
  through `IOutbox.EnqueueAsync` in production even when the network is available; a sync run is
  requested immediately. `IOutbox` is optional in ViewModel constructors so the old direct-API
  path remains for tests and screens without DI. At stage 2 booking creation/rescheduling, barber
  cabinet, admin, avatar/media, auth, push registration and support `MarkReadAsync` stayed
  online-only; stage 4 adds booking creation and reschedule as outbox kinds, while the rest of
  that list stays online.
- **Idempotency keys.** One key per row, `Guid.NewGuid().ToString("N")`, created at enqueue and
  never changed by retries, recovery or manual retry. Server-checked keys are request fields:
  `POST reviews` and `POST support/requests` carry `idempotencyKey` (a replay with the same body
  returns `200` with the same entity, a different body returns `409 ...idempotencyConflict`);
  `POST bookings/{id}/cancellation` carries `idempotencyKey` (a replay returns `204` without new
  notifications). Support messages use the existing `clientMessageId`; creating a support request
  uses the same value for `idempotencyKey` and the first `clientMessageId`. Favorites use
  `409 user.addFavorite.duplicate` / `404 user.removeFavorite.notFound` as success; review
  update/delete and profile update are naturally idempotent and keep local-only keys.
- **Ordering, retries, triggers.** One single-flight worker: operations of one entity
  (`owner_id + entity_key`) are sent strictly FIFO, different entities do not block each other, and
  only one HTTP request runs at a time. Retryable failures (transport, timeout, 408, 429, 5xx)
  stay `Pending` with a growing delay (5 s, 15 s, 60 s, 5 min, 15 min, 1 h, then 1 h); terminal
  failures become `Failed` with a public code and are never retried automatically. `InFlight`
  rows return to `Pending` on the next start with the same key. Triggers: app start, app resume,
  connectivity change, enqueue, manual retry, pull-to-refresh, the existing screen timers and a
  15 s foreground-only app timer. Stage 2 itself has no OS background sync and no delta sync;
  stage 3 adds both (see «Offline sync (stage 3)» below).
- **Session and logout.** Owner comes from the JWT `sub`, then cached `auth/me` or `me`, then an
  online `GET users/me`. Rows are owner-scoped: another account cannot see or send them. A `401`
  with an ended session pauses the queue and keeps it (`auth.401`, no `Failed`); after signing in
  again as the same user the same keys resume. Explicit logout on the Profile screen warns when
  the current owner's queue is not empty and, after confirmation, clears that owner's rows before
  the session is cleared; cancel keeps everything. A session-less start does not clear the outbox.
- **Profile.** Only name, last name and phone are queued; before `PUT users/me/profile` the engine
  does `GET users/me` and keeps the current `avatarUrl`, so a delayed save does not erase an
  avatar uploaded elsewhere. Stage 2 sends no server version, so name fields are last-write-wins
  and a concurrent edit from another device can be overwritten; stage 3 adds
  `expectedUpdatedAt` and turns a differing edit into a conflict (see below).
- **UI.** Each screen overlays its own pending operations from the outbox in memory (no cache
  writes): `Controls/OutboxStatusView` with «Ожидает отправки» / «Отправляется…» /
  «Не отправлено», a human-readable reason and «Повторить» / «Удалить». Text-bearing operations
  (message, review, profile) ask before deleting an unsent change. Success banners and removals
  happen only after the server confirms, and the screen then does its normal silent re-read.
  `FavoritesPage` keeps a row until the removal is confirmed; bookings, reviews and the support
  feed keep pending rows/items until then. New strings are the twelve pairs added to `en.json`
  for stage 2.
- **Not in stage 2.** OS background sync (WorkManager/BGTaskScheduler), delta/`updatedAt`/
  tombstones, realtime, database or payload encryption, media in the outbox, booking creation or
  rescheduling, barber/admin operations, and the write operations listed as online-only above.
  Stage 3 adds the OS background sync, delta, tombstones and conflict handling; stage 4 adds
  booking creation/rescheduling and encrypts the databases. Realtime, a separate
  payload-encryption layer, media in the outbox and silent push remain out.
- **How to verify.** `dotnet test tests/BarberSearch.Mobile.Core.Tests` covers the outbox store,
  service, sync engine, owner/session and text (`SqliteOutboxStoreTests`, `OutboxServiceTests`,
  `OutboxSyncServiceTests`, `OutboxOwnerProviderTests`, `OutboxSessionTests`, `OutboxTextTests`)
  plus the per-screen `*OutboxTests`. On a device: load the screens online, enable airplane mode,
  favorite a barber, cancel a booking, send/create a support request, write/edit/delete a review
  and save profile fields; check the pending statuses, kill the app offline and reopen it, then
  enable the network and check that the queue drains once without duplicates, that terminal errors
  offer Retry/Delete, that a `401` keeps the queue and that logout warns and clears only the
  current owner.

## Offline sync (stage 3)

Stage 3 adds a delta channel for the user's own data, background sync by the OS and server-side
conditional writes with a conflict resolver. It does not rework stages 1 and 2: the outbox still
sends first and delta second, and the delta engine never writes the stage 1 snapshots.

- **Resources.** Five delta resources — `bookings`, `favorites`, `reviews`, `profile` and
  `support` — served by `GET api/v1/sync/{resource}?cursor=&limit=`. The API stays v1 and
  additive. The owner comes from the token (no `userId` parameter) and only the current user's
  rows travel. Public catalogues, search, barber cards, the barber cabinet, admin queues and
  counters stay on the stage 1 TTL cache or online reads.
- **Version and cursors.** The version of a row is its `updatedAt`; no version column and no
  `If-Match` are introduced. `updatedAt` is at once the delta cursor boundary, the expected
  version of a conditional write (`expectedUpdatedAt`) and the version in a conflict snapshot.
  A request without a cursor is a full sync. The cursor is opaque and bound to the user, the
  resource and the server epoch; the client stores and returns it verbatim and never parses or
  builds it. `SyncPageResponse<T>` carries `items`, `nextCursor` and `hasMore`. A page and its
  cursor are written in one transaction, so `429`, `5xx`, transport or a killed process repeat
  the page and do not move the cursor. `400 sync.cursor.invalid` (broken cursor format) and
  `409 sync.cursor.reset` (another user, resource or epoch) both start a full sync and return no
  data; a second reset in one run stops that resource. `404` on the sync route means an older
  server without delta: delta pauses, keeps its data, and the outbox keeps working.
- **Tombstones.** Review and favourite deletion stays a hard delete in the domain; the server
  records `sync_tombstones(user_id, resource, entity_id, deleted_at)` in the same transaction and
  delta returns a tombstone. The client keeps it in `sync_entity` as `is_deleted = 1` with
  `deleted_at` and no payload. A full response contains live rows only; an incremental one
  merges live rows and tombstones after the cursor. Bookings, profile and support requests are
  not deleted by the user and have no tombstones.
- **Full sync and generations.** A full sync opens a new generation and writes its pages there
  while older rows stay readable; completion deletes the rows of other generations and promotes
  the new one in a single transaction. An interrupted full sync resumes from its own cursor, and
  a cursor reset or a killed process never wipes the old data. An empty last page means “no
  data”. The stage 1 snapshots are not part of this: they stay in `offline-cache.db` and are not
  deleted by delta.
- **Storage.** A new `offline-sync.db` in the private app data directory contains `sync_state`
  (cursor, generation, full-sync cursor), `sync_entity` (owner, resource, entity, `updated_at`,
  `deleted_at`, `is_deleted`, JSON payload in `ApiJson.Options`, generation) and `sync_meta`
  (`schema_version = 1`); an unknown schema fails closed. The owner is in every row and cursor,
  one owner's data is invisible to another, and a page and its cursor are one transaction. The
  `offline-outbox.db` moves to schema version 2 at stage 3: `outbox_operation` gains
  `conflict_json` and the status `Conflict`, the v1 → v2 migration copies every row and `seq` in
  one transaction, and an unknown version still fails closed. The v2 database is unreadable by a
  stage 2 build, so rolling the app back requires clearing it or reinstalling. At stage 3 neither
  database was encrypted; stage 4 moves the outbox to schema 3 (receipts) and encrypts all three
  with SQLCipher — see below.
- **Delta and the cache.** Delta does not write `ILocalCache`, the outbox or the screens.
  An `ISyncEvents.Changed` event is a logical invalidation: an active screen re-reads the first
  page or the current state through its normal path, and its own network response refreshes the
  snapshot; an inactive screen keeps its snapshot, and offline still shows the saved data with
  the stage 1 notice. Pending outbox rows are overlaid again after the re-read and are never
  confirmed or turned into conflicts by delta; a conflict is decided by the server's answer to
  the operation itself. Triggers are app start, resume, a connectivity change, after outbox
  `Completed`, the 5-minute foreground timer and a resolved conflict. One resource is
  synchronized by one run at a time; the order is `profile`, `bookings`, `favorites`, `reviews`,
  `support`. A failed resource does not block the others, except `401`/`403` or an ended session.
- **Background sync is best-effort.** The foreground remains the main path. Android uses
  WorkManager: unique periodic work with a 15-minute minimum and a network constraint, plus
  unique one-time work; expedited on API 31+ and plain one-time work on 24–30 so no foreground
  service is raised. WorkManager restores the periodic work after boot without a custom
  `BOOT_COMPLETED` receiver. iOS uses `BGTaskScheduler` with `BGAppRefreshTask`
  (`ru.klipp.mobile.sync.refresh`) and `BGProcessingTask` (`ru.klipp.mobile.sync.processing`,
  network required), registered before launch returns, with an expiration handler and
  `EarliestBeginDate`. Neither system guarantees a run, its time or its order; a force-stop on
  Android or a force-quit on iOS suspends background work until the app is opened again. The
  person is not promised a night-time or instant background sync — opening the app catches up.
  Periodic work is ensured at sign-in and cancelled on sign-out. The worker never opens Shell,
  pages or dialogs, never asks for permissions and shows no UI; it calls outbox and then delta
  with the same single-flight Core services as the foreground and logs only event, resource,
  kind, outcome, HTTP and error codes and counts — never payloads, texts, names, phones, emails,
  tokens, idempotency keys, URLs or operation ids.
- **No foreground service, sync notification or push wake-up.** A conflict found in the background is
  stored silently and appears the next time the person opens the app. There is no foreground
  service, no persistent notification, no local notification for conflicts and no FCM/APNs
  silent push as a sync trigger: push delivery is not a guaranteed wake-up, iOS silent push is
  not connected, and a new channel would need server sending, permissions and its own security
  contour. Conflict is visible on the source screen and in the «Профиль» hub instead.
- **Quick sign-in limit.** With biometric/PIN sign-in enabled the token pair may be sealed or
  not on disk; a background start after process death cannot obtain the session without the
  person. The worker finishes with `NoSession`, makes no request and shows no biometric/PIN
  dialog; sync happens after the app is unlocked. The worker checks the owner and the session
  generation before and after each stage and pauses if they change.
- **Conditional writes.** `ReviewUpdate`, `ReviewDelete` and `ProfileUpdate` carry
  `expectedUpdatedAt` in the outbox payload (the delete sends it as a query parameter); a new
  mobile operation always sends the version it read. The server compares it and answers `409`
  with the `current` extension (`SyncSnapshotResponse<T>`: `resource`, `id`, `updatedAt`, `data`
  — a `MyReviewResponse`, `MyProfileResponse` or `BookingResponse`) instead of silently
  overwriting. `BookingCancel` sends no version: its idempotency key covers the repeat and its
  current status decides the outcome. Payloads from stage 2 without the field stay
  unconditional, and the web and older builds keep answering as before.
- **Automatic and manual conflicts.** Success without a question: a repeated favourite
  (`409 duplicate`, `404 notFound`), a cancel with the same key, cancelling an already cancelled
  booking, deleting an already deleted review (`404`), a review or profile update whose server
  state already equals the request, and any idempotent no-op. Manual: a review edit with other
  content, deleting a review that changed, a profile edit with other content, cancelling a
  completed or no-show booking. `review.add.uniqueViolation`, a closed support request and
  `support.request.alreadyActive` stay `Failed`, not conflicts.
- **Outbox `Conflict`.** The new status is not retried automatically, blocks later operations
  of the same entity and stores the server snapshot; a `409` with a readable `current` becomes
  `Conflict`, while a `409` without it keeps the stage 2 outcome. A conflict is not removed by
  Retry, is not expired by the Failed cleanup and counts in the logout warning. «Оставить
  серверное» deletes the operation; «Повторить моё» takes the server version from the conflict
  and returns the row to `Pending`; «Изменить» replaces the payload and does the same. The
  idempotency key, kind, entity key and attempt count do not change.
- **UI.** The source screen shows «Нужно решить» and «Решить» on `OutboxStatusView`
  (Retry/Delete stay for `Failed`); the «Профиль» hub shows a
  «Есть изменения, которые требуют решения (N)» row when N > 0 and updates it from
  `IOutboxEvents`; the list screen `sync-conflicts` and the comparison screen
  `sync-conflict?id=<operationId>` show the server and the person's version with «Оставить
  серверное», «Повторить моё» and «Изменить», plus «Удалить всё равно» for a review deletion.
  Cancelling a completed booking offers only «Оставить серверное». The screens use existing
  borders, labels, fonts and button styles; no new design token, icon, animation or local
  notification is introduced.
- **Not in stage 3.** Offline booking creation/rescheduling (the slot cache and “slot is taken”
  choice), database encryption and the image cache were still out; stage 4 adds all three (see
  below). Realtime/WebSocket/SSE, silent push/APNs and push as a sync trigger, delta for the
  cabinet/admin/notifications/counters/public catalogues, and a local-first read from the
  canonical layer (screens still re-read the network) remain out. Stage 3 left the eight outbox
  operation kinds unchanged; stage 4 appends `CreateBooking` and `RescheduleBooking`.
- **How to verify.** `dotnet test tests/BarberSearch.Mobile.Core.Tests` covers the store, delta
  engine and API, triggers, background runner, outbox schema 2/conflict/resolver and the
  screens' sync events (`SqliteSyncStoreTests`, `DeltaSyncServiceTests`, `SyncApiTests`,
  `DeltaSyncCoordinatorTests`, `BackgroundSyncRunnerTests`, `OutboxConflictTests`,
  `OutboxConflictResolverTests`, `SyncSessionCleanerTests`, `SyncDiagnosticsTests`, plus new
  cases in `SqliteOutboxStoreTests`, `OutboxSyncServiceTests` and the screen `*OutboxTests`).
  Build the Android target. On a device/emulator find and run the job:

  ```powershell
  adb shell dumpsys jobscheduler | Select-String -Pattern "ru.klipp.mobile"
  adb shell cmd jobscheduler run -f ru.klipp.mobile <jobId>
  adb shell am broadcast -a androidx.work.diagnostics.REQUEST_DIAGNOSTICS -p ru.klipp.mobile
  ```

  On macOS, Xcode's debugger simulates the iOS tasks with
  `e -l objc -- (void)[[BGTaskScheduler sharedScheduler] _simulateLaunchForTaskWithIdentifier:@"ru.klipp.mobile.sync.refresh"]`
  and the same for `…processing`; this cannot be checked on Windows. Manual scenario: load the
  five screens online, change data from another device or the web, return to the app and check
  that the active screen updates without pull-to-refresh and that pending/`Conflict` rows and
  stage 1 snapshots survive; edit a review or the profile offline while changing it on the web,
  then check `409 current`, «Нужно решить», the three choices and the hub counter; with quick
  sign-in enabled, kill the process and let the background job run — it must finish `NoSession`
  without a dialog.

## Offline booking, media and encryption (stage 4)

Stage 4 closes the offline user scenario: a booking can be created and rescheduled without a
connection, public avatars and portfolio images stay viewable offline, and the three local
databases are encrypted. It also adds local-only diagnostics, retention cleanup and a local-data
reset path. Stages 1–3 keep their behaviour; the outbox gains two booking kinds and a receipt
table, while the delta layer gains no new resources.

### Booking and reschedule

- **Outbox-first, even online.** `CreateBooking` and `RescheduleBooking` are outbox kinds 9 and 10.
  Every production call goes through `IOutbox.EnqueueAsync` and requests a run immediately; the
  direct API call remains only where `IOutbox` is not supplied (compatibility tests and DI-less
  screens), never as a second production path. The row's key is sent as `idempotencyKey` and does
  not change across retries.
- **Nothing is confirmed before the server answers.** A new booking shows «Ожидает подтверждения»
  and a reschedule shows «Перенос ожидает подтверждения». A pending creation is a synthetic row
  in «Предстоящие» with the cached price marked as preliminary, and it stays out of history and
  confirmed counters; after `Completed` the server booking replaces it. A reschedule keeps the old
  confirmed time on the existing card until `Completed`, when «Записи» apply the new time after
  their normal re-read.
- **The server is the final authority for price and version.** Creation sends the `expectedPrice`
  the customer saw (when the service price was known); the server compares it with the current
  service price at send time, and a difference is `409 booking.create.priceChanged` instead of a
  silent price change. Reschedule sends the row's key and, when the snapshot carries it,
  `expectedUpdatedAt` from the new `BookingResponse.UpdatedAt` field; an old snapshot sends
  `null`. A repeat of the same reschedule key and time is a success (even after the booking became
  terminal), the same key with a different time is `409 booking.reschedule.idempotencyConflict`,
  and a different expected version is `409 booking.update.concurrencyConflict` (the server side is
  in `../backend/AGENT.md` §23.8).
- **Conflicts are decided by the person.** Slot, price, time and terminal-status conflicts move the
  operation to `Conflict`, which is not retried automatically and blocks later operations of the
  same entity in FIFO order. `booking-conflict?id=<operationId>` shows the customer's variant, the
  server snapshot when the server sent `current`, and — online only — a fresh slot grid or the new
  public price. Choosing another slot or price resolves the same row through
  `IOutboxConflictResolver` and keeps its idempotency key; «Оставить серверное» deletes the
  operation. A reschedule `409` without `current` stays `Failed` (old server); creation never has
  `current`. Terminal idempotency-key conflicts, `404` and other non-retryable `4xx` stay
  `Failed`; `429`, `5xx`, transport and lock timeouts stay retryable `Pending`.
- **Slot cache.** Creation slots live in the public cache namespace (they survive sign-out);
  reschedule slots live in the user namespace (cleared with the user cache on sign-out and
  `401`). A cached day is fresh for 10 minutes and usable stale for up to 24 hours with a visible
  warning; older entries are deleted. The cache reports `Fresh` (online), `CachedFresh` (up to
  10 minutes), `CachedStale` (up to 24 hours) or `Unavailable` (nothing usable or a storage
  failure). Past dates and slots starting within the next five minutes or earlier are filtered out
  before display. The server checks slot, price and version again at send time. A singleton
  invalidator subscribed to `IOutboxEvents` deletes the exact day key on enqueue and on each
  terminal outcome (`Completed`, `Conflict`, `Failed`, `Deleted`), but not on `Retrying`; screens
  do not duplicate this. An unresolved creation hides its slot from the grid, and any unresolved
  reschedule blocks another reschedule of the same booking.
- **Receipts, no system notification.** Completing a booking removes the outbox row and writes
  `outbox_receipt` in one transaction. «Записи» show «Запись подтверждена.» / «Время записи
  перенесено.» from the first unseen receipt and mark it seen after showing it. Receipts are
  owner-scoped, survive `401` and are removed on explicit logout. There is no system notification,
  local notification or new push event/channel for the mobile booking result; the existing push
  events are unchanged. The background worker never opens UI; a booking it confirms leaves a
  receipt for the next opening of «Записи».
- **Background worker.** Android WorkManager and iOS `BGTaskScheduler` keep driving the same
  single-flight outbox and delta services. A missing or unusable local key yields
  `StorageUnavailable`, which the platform workers treat as success without a tight retry: no
  request, no UI, no reset and no biometric/PIN prompt. The quick-sign-in limit still stands:
  after process death the worker cannot read a sealed pair, returns `NoSession` and makes no
  request. No background credential exists.

### Public image cache

- **What is cached.** Only public images the client screens already show: the barber's avatar and
  portfolio tiles/viewer, through the existing `sm/md/lg` URLs. Admin/cabinet images stay
  authorized byte reads through the media API and are not cached; user-picked files before upload,
  push icons, email/external images and interface icons are out of scope.
- **Limits and layout.** 64 MB total, at most 500 entries, at most 8 MB per file, 30-day TTL from
  the stored time, and LRU eviction by last use when either bound is exceeded. Files live in
  `FileSystem.CacheDirectory/media-cache`, named `sha256(url).{ext}`; `index.json` stores only the
  URL hash, file name, size and two timestamps, never the URL. A missing or corrupt index discards
  orphaned files and starts clean.
- **Fetch and privacy.** A separate `HttpClient` has no auth handler, no Authorization header, no
  cookies, no `X-Client-Surface` and no retry. It sends only `GET`, accepts `200` with
  `Content-Type: image/*`, checks the JPEG/PNG/WebP/GIF signature and an 8 MB stream cap, and does
  not cache `no-store`, `401`/`403`/`404`/`429`/`5xx` or non-image responses. Offline it does not
  touch the network; concurrent requests for one URL share one fetch. The files are **not
  encrypted** — these are public images in the app's private cache directory, excluded from
  backups and cleared on explicit logout and local-data reset (not on `401`). There is no
  root/jailbreak protection. Diagnostics carry only the outcome, size and duration, never URL,
  file name or content.
- **Prefetch and controls.** After a card loads, `BarberCardViewModel` prefetches only the avatar
  and at most four portfolio thumbnails (no full-size originals, no admin images, no
  background/offline prefetch, at most two at a time). `CachedImage` renders the card hero,
  portfolio tiles and full-screen viewer (the thumbnail is `FallbackSourceUrl`); it shows cache
  files through `ImageSource.FromFile`, never `UriImageSource` on the cached path, cancels a
  previous load when a recycled template changes its URL, and falls back to the secondary address
  and then the text placeholder. On MAUI 10.0.110 `Image` has no public `IsLoadingFailed`, so the
  control's reflective failure hook is inert there: a file that passes the cache's
  type/signature/size checks but fails to decode has no platform failure callback and can leave
  an empty frame instead of the fallback. The cache's validation and the address/text fallbacks
  are the real protection; the platform failure event should not be described as working.

### SQLCipher and local data

- **Packages and provider.** `BarberSearch.Mobile.Core` uses `Microsoft.Data.Sqlite.Core` 10.0.16
  and `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (pinned exactly). `SQLitePCL.Batteries_V2.Init()`
  runs once before the first connection, and the connection factory requires a non-empty
  `PRAGMA cipher_version` before opening any database. The key is applied with `PRAGMA key` before
  any other SQL. The three files (`offline-cache.db`, `offline-outbox.db`, `offline-sync.db`) are
  opened only through the factory and encrypted whole.
- **The key.** 32 random bytes from `RandomNumberGenerator`, stored base64 in `SecureStorage` under
  `offline.dataKey.v1` and passed to SQLCipher as a raw hex key. It is not a password, not derived
  from a device id, and has no KDF per connection; one key serves the installation, there is no
  rotation, and it is not part of `ISessionDataCleaner`: sign-out and `401` keep it.
  `SecureStorageTokenStore` now removes only its own token key and no longer calls `RemoveAll`;
  the local-data reset is the only path that removes this key.
- **Migration.** Before any store opens, each file is classified by its first bytes. An
  unencrypted database is checkpointed, exported through `sqlcipher_export` to `*.migrating`,
  verified with `integrity_check`, its old sidecars removed, and atomically renamed over the
  original; the original remains until the export is verified. The key is created before that
  migration and only when no encrypted database already exists; if an encrypted database exists
  without a key, no new key is generated (`KeyMissing`). WAL/SHM are handled; a failed migration
  leaves the original and retries later. Unknown or corrupt encrypted files are not silently
  recreated.
- **Fail-closed and reset.** The factory exposes `Migrating`, `Ready`, `KeyMissing`, `KeyInvalid`,
  `StorageUnavailable` and `ResetPending`; only `Ready` opens stores. In any other state the app
  stays online, no plaintext fallback is created, and no key is regenerated over existing data.
  The `offline-status` screen shows the state, queue counters, media-cache size, process counters
  and the last safe public error code. It has no user-facing entry: the «Офлайн-режим» row was
  removed from «Профиль» so the diagnostics do not confuse regular users. When the state is
  `KeyMissing`, `KeyInvalid` or `StorageUnavailable`, the screen offers a
  reset: it only sets a flag and clears the media cache immediately; at the next start, before
  stores open, the three databases, their sidecars and temporary files and the key are deleted and
  the flag is cleared. The account stays signed in; if any file cannot be deleted, the flag stays
  for the next start.
- **Outbox schema and session boundary.** The outbox moves to schema version 3 with
  `outbox_receipt` (owner, kind, entity key, optional server booking id, completed/seen times);
  migration from v2 is transactional and keeps rows and `seq`, and an unknown version still fails
  closed. `401`/session end keeps the outbox, conflicts, receipts, sync data and media cache, and
  pauses sending; the existing `ISessionDataCleaner` still clears the `user:` cache (including
  reschedule slots) when the session ends. Explicit logout clears the current owner's outbox
  (with receipts), sync data, `user:` cache (including reschedule slots) and the media cache, and
  cancels scheduled background work; it does not delete the encryption key, so the same user can
  read the encrypted data again. The public slot cache survives. Another account cannot see or
  send the previous owner's operations. A pre-stage-4 build cannot open the encrypted files;
  rolling back requires clearing local data or reinstalling.

### Local diagnostics and retention

- **Diagnostics are local only.** `IOfflineDiagnostics` and the existing `ISyncDiagnostics` share
  one adapter over `ILoggerFactory`, and `OfflineMetrics` holds in-memory process counters (outbox
  enqueues/success/errors/conflicts, booking queued/sent/conflicts/confirmed, delta runs/errors,
  media hits/misses/evictions, slot freshness, migration/reset/maintenance/background counts and
  last durations). The allowed fields are area/event, operation kind, outcome, count, duration,
  size, HTTP status and a public error code. Payloads, names, phones, emails, texts, tokens,
  idempotency keys, URLs, owner, and user/entity/operation ids are never logged; the optional
  operation id on a sync event is not written out. Nothing is sent to the server, written to disk,
  or turned into analytics, remote config, A/B tests or crash reports.
- **Retention.** Client: `Failed` outbox rows 30 days, `Conflict` never, seen receipts 7 days and
  any receipt 30 days, cache entries 30 days, slot entries 24 hours. The coordinator runs this
  cleanup at start. Client `sync_entity` tombstones are not purged by age, because the canonical
  layer keeps them for future local-first reads. Server-side tombstones live 90 days and a cursor
  older than that gets `409 sync.cursor.reset` so the client does a full sync and cannot miss a
  deletion (`../backend/AGENT.md` §23.8); the client already resets on that code.

### Platforms, backup and background

- **Android.** `allowBackup` stays `true`, but `backup_rules.xml` (Android 11 and below) and
  `data_extraction_rules.xml` (Android 12+, cloud backup and device transfer) exclude the three
  database files with their sidecars and the temporary `.migrating` files, the encrypted
  `SecureStorage` preferences file, and `cache/media-cache`. The SQLCipher key is in Android
  Keystore and is not backed up. A copy restored without that key cannot be opened; the app fails
  closed and offers the reset path rather than opening an empty store.
- **iOS.** Each database and its sidecars get
  `NSFileProtection.CompleteUntilFirstUserAuthentication` (available to the background worker
  after the first unlock, not before), and the database files plus the private `media-cache`
  directory are excluded from iCloud backup. The `SecureStorage` Keychain entry uses the MAUI
  after-first-unlock accessibility. The iOS target needs macOS with Xcode; it cannot be built on
  Windows, and no macOS or device verification was run for this stage in this workspace.
- **Background differences.** Android uses WorkManager (periodic minimum 15 minutes, network
  constraint, one-time work; expedited only on API 31+ so no foreground service is raised). iOS
  uses `BGTaskScheduler` refresh and processing tasks; Apple controls whether and when they run,
  and the idle refresh is not scheduled closer than 15 minutes. Both workers show no UI, ask for no
  permission and use no biometric/PIN; both treat `StorageUnavailable` as success without a tight
  retry. Background frequency is not made more aggressive, and no new alarm, foreground service,
  polling loop or push wake-up is added.

### Build, test and verification

The build and test commands are unchanged: `dotnet test tests/BarberSearch.Mobile.Core.Tests` and
`dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android`. The iOS
target still requires macOS. Automated on Windows are the Core xunit tests and the Android build;
Android runtime database opening with the native SQLCipher library, Android backup/transfer, iOS
file protection, iCloud exclusion and iOS `BGTaskScheduler` behavior are platform checks, not
covered by this workspace.

The SQLCipher coverage is real in the test runtime: `SqlCipherAvailabilityTests` requires a
non-empty `PRAGMA cipher_version`, and `EncryptedStoreTests` opens, writes and reads encrypted
databases. `LocalDataMigrationTests`, `LocalDataKeyProviderTests`, `LocalDatabaseResetTests`,
`LocalDataInitializerTests` and `LocalDataProtectionTests` cover migration, key resolution,
deferred reset and the platform hook. The stage-4 surface also includes `SlotCacheTests`,
`SlotCacheInvalidatorTests`, `BookingSlotOverlayTests`, `MediaCacheTests`,
`OfflineDiagnosticsTests`, `OfflineMetricsTests`, `BookingConflictResolverTests`,
`BookingConflictViewModelTests`, `BookingOutboxTextTests`, `OutboxSyncBookingTests`,
`SqliteOutboxStoreV3Tests`, `BookingsStage4OfflineTests`, `RescheduleStage4OutboxTests` and
`BarberStage4BookingTests`, plus the per-screen stage-4 outbox tests. No fixed test total is
quoted here: the counts in earlier revisions were slice snapshots and are not maintained.

**Android rebuild caveat.** The package set changed from `Microsoft.Data.Sqlite` to
`Microsoft.Data.Sqlite.Core` plus the SQLCipher bundle. As with any Android package change, an
old `obj`/`bin` can keep stale resource ids: if the app starts and dies with
`This component requires that you specify a valid TextAppearance attribute`, delete
`src/BarberSearch.Mobile/obj` and `bin` and rebuild (see «Build and run»).

How to verify on a device/emulator:

1. **Encrypted databases.** Sign in, browse, queue an operation offline and let delta run, then
   inspect the app's `files/` directory from a debuggable build. `offline-cache.db`,
   `offline-outbox.db` and `offline-sync.db` (and their sidecars) must not start with the 16-byte
   SQLite header `SQLite format 3\0`; they should open only with SQLCipher and the key in
   `SecureStorage`. This runtime check is needed because the xunit tests use the Windows SQLCipher
   runtime.
2. **Backup and restore.** Check the compiled manifest and both rule files, then on an Android 11-
   or 12+ test device run a backup/restore or device transfer; the three databases with sidecars,
   the `SecureStorage` preferences file and `cache/media-cache` must be absent. A restore without
   the Keystore key must fail closed (`KeyMissing`/`KeyInvalid`) and show the reset path, not open
   a plaintext or empty store.
3. **Session and `401`.** Queue an operation offline, force a `401` (for example change the
   password from another device), and check that the queue, conflicts, sync data, receipts and
   media remain while sending is paused; sign in as the same user and let it drain. Explicit
   logout must remove that owner's outbox, receipts, sync, `user:` cache and media while leaving
   the encryption key, and another account must see none of it. A reset requested on
   `offline-status` must remove databases and key at the next start while keeping the sign-in and
   clearing the media cache immediately.
4. **Background.** With quick sign-in enabled, kill the process and let the scheduled job run; it
   must finish `NoSession` with no UI. With a missing/unusable local key it must finish
   `StorageUnavailable` without retry, UI or reset. The runner outcomes are unit-tested; the OS
   scheduling itself is platform-specific.

### What remains after stage 4

- Background credential and synchronization after process death when quick sign-in is enabled.
- Realtime/WebSocket/SSE, silent push/APNs and push-triggered wake-up.
- Delta for the cabinet/admin/public data/counters and local-first screen reads.
- Server analytics/telemetry, remote config, A/B testing and crash reporting.
- Root/jailbreak attestation, key rotation and encryption of media on disk.
- Further background-frequency and iOS-scheduling tuning based on real metrics.

The app does not promise realtime, silent push, a background credential, key rotation or media
encryption; those remain out of stage 4.

## Build and run

The app builds against the production stand by default, so no local backend is needed. On Windows
build the Android target explicitly — the iOS target needs macOS:

```powershell
cd mobile
dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android
dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android -t:Run   # device/emulator
```

The APK lands in `src/BarberSearch.Mobile/bin/Debug/net10.0-android/` (`ru.klipp.mobile-Signed.apk`).

To run against a local backend instead (see `../backend/AGENT.md` §5), start it and add
`-p:LocalBackend=true` to the build or run command:

```powershell
cd backend
docker compose up -d
dotnet run --project BarberSearch/src/BarberSearch.Web    # http://localhost:5243
```

A physical phone in that local build needs the two dev ports forwarded once per connection before
`-t:Run` (the app is built against `localhost`, see API):

```powershell
adb reverse tcp:5243 tcp:5243
adb reverse tcp:5173 tcp:5173
```

A green build followed by `ADB1000: … Попытка чтения после конца потока` is not a compile or backend
failure: the adb link to the phone died while Fast Deployment was still pushing assemblies to it.
Over Wi-Fi the deploy moves tens of megabytes onto the phone, so a weak 2.4 GHz link (`adb shell cmd
wifi status` shows the RSSI and link speed) drops the transfer halfway and the device turns `offline`.
The cable is the fix; on Wi-Fi, get the phone onto 5 GHz or near the access point, restart the server
(`adb kill-server`, `adb start-server`), make `adb devices -l` list the phone as `device`, re-select
the device in Visual Studio, re-apply the two forwards, and launch again — `AGENT.md` §4 has the
details, including why rebuilding neither the app nor the backend helps.

A phone on the same Wi-Fi can skip the forward and be built against the machine's own address
instead — the backend then has to listen on the LAN interface, and the firewall has to allow both
ports:

```powershell
dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android -p:LocalBackend=true -p:DevApiHost=192.168.1.10
```

If the app starts and immediately closes right after a package was added or removed, the cause is a
stale build cache rather than the code: the resource ids managed code uses and the ones in the APK
disagree, and the bottom tab bar throws `This component requires that you specify a valid
TextAppearance attribute`. Delete `src/BarberSearch.Mobile/obj` and `bin` (or Rebuild in the IDE),
then install again.

## Tests

```powershell
dotnet test tests/BarberSearch.Mobile.Core.Tests
```

Covers the HTTP clients (real `HttpClient` with a stub handler: JSON parsing of search, card and
slots, catalog arrays, booking body and `201 { id }`, `ProblemDetails` →
`BarberSearchApiException`, empty filters omitted), the search and profile ViewModels, the barber
card ViewModel (slot defaults in the salon's zone, service/salon/date changes, stale slot
responses, the booking state machine and its retries), the search ViewModel (every filter in one
request, the catalogs' loading/error/retry states and the empty-state wording) and the salon
clock/text helpers. The bookings slice adds the list, cancellation, reschedule and
review clients (query string, opaque cursor, `204` without a body, error codes), `BookingText`, and
the three ViewModels: two independent lists with cursor loading and month groups, profile
resolution with a per-profile cache, cancel/reschedule/review state machines and their error texts,
all with fixed time and fake APIs — no emulator. The barber-card slice adds `MediaUrl` (join with
the API base, variants only for own media), the new `BarberText` formatting, the review page cache,
cursor handling, both kinds of review errors and the «Дальше» → «Повторить» retry, the portfolio
viewer's counter and caption, and the card's new sections with their hide rules. The password-reset
slice adds the anonymous request client (body, `204`, `ProblemDetails`) and its screen ViewModel:
the client-side email checks, the exact «Проверьте почту» wording, the server's failures, the local
cooldown and its 60-second tick. The geo-search slice adds the invariant formatting of the
coordinate pair, the search ViewModel's location states (position sent, refusal and unavailable
with their hints, a single read per screen, the retry) and `BarberText.Distance` in both languages.
The push slice adds `PushOptions` parsing (missing, broken, `enabled: false` and blank fields all
give `Disabled`), the registrar lifecycle (session started/ended and generations, FCM token refresh,
sign-out-before-logout ordering, failed-unregister retry, transient failure, one `POST` per token,
marker clearing), the push API client (both calls are `204` without a body, `ProblemDetails` on
errors), payload parsing and the «Записи» route, and the «Профиль» switch with its
denied/unavailable texts and the no-hint rule for a transient failure — 47 new cases. The
booking-creation event adds two payload-routing cases (a `booking.created` tap opens «Записи»,
with or without `bookingId`), and the barber confirmation, cancellation and reschedule events add
three more. The cabinet slice adds the gate and the six section ViewModels, the seven child
screens' ViewModels and the five cabinet API clients. The
specialization-grouping slice adds the catalogue order over the API one, the preserved API order
inside a category, omitted empty categories, the six Russian and English category titles, and the
specialization field's text and `null` reset (9 cases). The
price-list slice adds the catalogue category order over the API one, the unknown category last, the
specialization grouping and the Russian collation, the name and `barberServiceId` tie-breakers, the
non-mutating sort, the card's sorted price list with the slot picker kept in API order, and the
category badge on the card and in the cabinet (10 cases). The
specialization-grouping slice moves the specialization from a per-row pill to a group heading on
both screens and marks each service name with «• »: it adds the two pure builders' cases — headings
in first-appearance order, rows kept in source order, interleaved services collected under one
heading, the blank-specialization tail, the cabinet's hidden services in API order — and the two
ViewModels' rebuilt groups (12 cases). The page layer, the two
page timers and the platform intents are not covered —
`AGENT.md` §5 says where the risk sits. The Android build
stays at 0 warnings; the iOS C# compile is clean after an iOS
`PlatformTheme` no-op partial and the CA1711 suppressions: one explicit line in the existing
`Platforms/**/*.cs` section (the `AppDelegate`/`AndroidPushPermission` names) plus the pointwise
`IPushPermission.cs` entry. No real FCM delivery was exercised: there is no Firebase project, so the
transport is covered by stubs and the backend integration tests use a capturing sender. The
barber-statistics slice adds the client, the formatters, the ViewModel and the route (69 cases),
and its recorded Android build
(`dotnet build src/BarberSearch.Mobile/BarberSearch.Mobile.csproj -f net10.0-android`) is green
with 0 warnings. The cabinet's More-menu slice adds the statistics section's profile id and
auto-retry start/stop and the «Ещё» English wording (4 cases), with a green Android build (0
warnings / 0 errors). The endpoint slice adds five invariants of the production address (`https`,
trailing slash, default port, route join, the Policy link on the same host); both Android builds —
the default one and `-p:LocalBackend=true` — are green with 0 warnings. The offline slices,
including stage 4, add the tests listed in the stage sections above (store, sync, conflicts,
SQLCipher, media cache, diagnostics and the per-screen booking/slot tests). No fixed test total is
quoted here: the totals in earlier revisions were slice snapshots and are not maintained.

## iOS

Building and running iOS needs macOS with Xcode 26 and the `ios` workload. There is no Mac in the
project yet, so iOS is built in CI only until a machine appears (see the plan in the project
notes).
