import { randomUUID } from 'node:crypto'

import { expect, type APIRequestContext } from '@playwright/test'

import { baseURL, fixtures, storageStatePath, type Role } from './accounts'

/**
 * Подготовка состояния через API для мутирующих сцен.
 *
 * Удаление отзыва необратимо, поэтому тест запоминает, какие отзывы были, и после
 * удаления создаёт отзыв заново на освободившейся записи — счётчики страниц
 * остаются теми же для следующего прогона (§5: мутации не ломают соседние спеки).
 */
export type MyReviewDto = {
  id: string
  visit: { bookingId: string }
}

type Page = {
  items: MyReviewDto[]
  nextCursor: string | null
}

/**
 * Мутация админского каталога через API — восстановление фикстур в `finally`.
 *
 * Каталог правится теми же эндпоинтами, что и публичный: активация, правка строки,
 * контакты салона. Нас интересует только результат (`2xx`), потому что тест уже проверил
 * ветку интерфейса; повторная активация идемпотентна, поэтому вызов безопасен, даже если
 * строка уже в нужном состоянии.
 */
export async function adminCatalogueMutation(
  playwright: PlaywrightApi,
  method: 'POST' | 'PUT' | 'DELETE',
  path: string,
  data?: unknown
): Promise<void> {
  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath('admin'),
  })

  try {
    const token = await csrfToken(context)

    const response = await context.fetch(path, {
      method,
      headers: { 'X-CSRF-TOKEN': token },
      ...(data === undefined ? {} : { data }),
    })

    expect(
      [200, 201, 204],
      `${method} ${path}: ${response.status()}`
    ).toContain(response.status())
  } finally {
    await context.dispose()
  }
}

/** Все свои отзывы, сшивая страницы курсором. */
export async function fetchAllMyReviews(request: APIRequestContext): Promise<MyReviewDto[]> {
  const items: MyReviewDto[] = []
  let cursor: string | null = null

  do {
    const query = new URLSearchParams({ pageSize: '10' })
    if (cursor !== null) {
      query.set('cursor', cursor)
    }

    const response = await request.get(`/api/v1/reviews/mine?${query.toString()}`)
    expect(response.status(), 'GET /api/v1/reviews/mine').toBe(200)

    const body = (await response.json()) as Page
    items.push(...body.items)
    cursor = body.nextCursor
  } while (cursor !== null)

  return items
}

/** CSRF-токен cookie-сессии: нужен для `POST` поддержки в сценариях. */
export async function csrfToken(request: APIRequestContext): Promise<string> {
  const response = await request.get('/api/v1/auth/csrf')
  expect(response.status(), 'GET /api/v1/auth/csrf').toBe(200)

  const body = (await response.json()) as { token: string }

  return body.token
}

/**
 * Создаёт обращение в поддержку через API от имени роли, чей `storageState`
 * лежит в `request`. Возвращает id обращения.
 *
 * Нужен сценам изоляции: чужое обращение должно существовать, чтобы проверить
 * `404` другого клиента. `clientMessageId` новый на каждый вызов.
 */
export async function createSupportRequestViaApi(
  request: APIRequestContext,
  input: {
    topic: 'Booking' | 'Payment' | 'Account' | 'Other'
    message: string
  }
): Promise<string> {
  const token = await csrfToken(request)

  const response = await request.post('/api/v1/support/requests', {
    headers: { 'X-CSRF-TOKEN': token },
    data: { ...input, clientMessageId: randomUUID() },
  })

  expect(response.status(), 'POST /api/v1/support/requests').toBe(201)

  const body = (await response.json()) as { id: string }

  return body.id
}

/**
 * Закрывает активное обращение роли через админский API — уборка мутирующей
 * сцены поддержки.
 *
 * `200` — закрыли, `404`/`409` — обращения уже нет или оно уже закрыто
 * (например, сценарий упал после закрытия в интерфейсе). Вызывающий кладёт
 * уборку в `finally`; ошибка уборки означает, что фикстуры не восстановлены.
 */
export async function closeActiveSupportRequest(
  playwright: PlaywrightApi,
  role: Role = 'mutations'
): Promise<void> {
  const client = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath(role),
  })
  let activeId: string | null = null

  try {
    const response = await client.get('/api/v1/support/active')

    expect(response.status(), 'GET /api/v1/support/active').toBe(200)

    const body = (await response.json()) as {
      request: { id: string } | null
    }

    activeId = body.request?.id ?? null
  } finally {
    await client.dispose()
  }

  if (activeId === null) {
    return
  }

  const admin = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath('admin'),
  })

  try {
    const token = await csrfToken(admin)
    const response = await admin.post(
      `/api/v1/admin/support/requests/${activeId}/close`,
      { headers: { 'X-CSRF-TOKEN': token } }
    )

    expect(
      [200, 404, 409],
      `POST /api/v1/admin/support/requests/${activeId}/close: ${response.status()}`
    ).toContain(response.status())
  } finally {
    await admin.dispose()
  }
}

/** Изменение одного поля в строке журнала: JSON-скаляр или `null`. */
export type AdminAuditChange = {
  field: string
  from: string | number | boolean | null
  to: string | number | boolean | null
}

/** Строка журнала, которую проверяют media-спеки: действие, сущность и diff. */
export type AdminAuditRow = {
  action: string
  entityType: string
  entityId: string
  changes: AdminAuditChange[]
}

/** Изменение поля в строке журнала; `undefined` — поля не было в payload. */
export function auditChange(
  row: AdminAuditRow,
  field: string
): AdminAuditChange | undefined {
  return row.changes.find((change) => change.field === field)
}

/** Изменение поля в найденной строке; `undefined`, если строки нет. */
export function auditChangeOf(
  row: AdminAuditRow | undefined,
  field: string
): AdminAuditChange | undefined {
  return row === undefined ? undefined : auditChange(row, field)
}

/** Поле не должно попадать в журнал: причина отказа живёт на кадре, а не в payload. */
export function expectNoAuditField(
  rows: readonly AdminAuditRow[],
  field: string
): void {
  const leaked = rows
    .flatMap((row) => row.changes)
    .filter((change) => change.field === field)

  expect(leaked, `«${field}» не должен попадать в журнал`).toHaveLength(0)
}

/**
 * Строки журнала за сегодняшние UTC-сутки по точному `entityId`.
 *
 * `entityType` фильтрует сервер, `entityId` — клиент: такого параметра у API нет.
 * `pageSize=100` — максимум контракта, а строка только что выполненного действия
 * лежит в начале ленты, поэтому одной страницы достаточно.
 * Журнал закрыт `AdminOnly`: `request` должен быть админским контекстом.
 */
export async function fetchAdminAuditRows(
  request: APIRequestContext,
  entityType: 'portfolio_photo' | 'user' | 'booking',
  entityId: string
): Promise<AdminAuditRow[]> {
  const query = new URLSearchParams({
    entityType,
    from: utcToday(),
    to: utcToday(),
    pageSize: '100',
  })

  const response = await request.get(`/api/v1/admin/audit?${query.toString()}`)

  expect(
    response.status(),
    `GET /api/v1/admin/audit?entityType=${entityType}`
  ).toBe(200)

  const body = (await response.json()) as { items: AdminAuditRow[] }

  return body.items.filter((row) => row.entityId === entityId)
}

/** Сегодняшние UTC-сутки в формате API (`yyyy-MM-dd`). */
function utcToday(): string {
  return new Date().toISOString().slice(0, 10)
}

/**
 * Уборка аватара после упавшей сцены: `DELETE` идемпотентен и отвечает `204`,
 * даже когда файла уже нет. `request` приходит из теста, поэтому удаляется аватар
 * того аккаунта, чей `storageState` у сценария.
 */
export async function deleteMyAvatar(
  request: APIRequestContext
): Promise<void> {
  const csrf = await request.get('/api/v1/auth/csrf')

  if (csrf.status() !== 200) {
    return
  }

  const { token } = (await csrf.json()) as { token: string }

  const response = await request.delete('/api/v1/users/me/avatar', {
    headers: { 'X-CSRF-TOKEN': token },
  })

  expect(
    [204, 401],
    `DELETE /api/v1/users/me/avatar: ${response.status()}`
  ).toContain(response.status())
}

/** Возвращает id созданного отзыва. */
export async function createReview(
  request: APIRequestContext,
  bookingId: string,
  rating: number,
  text: string
): Promise<string> {
  const token = await csrfToken(request)

  const response = await request.post('/api/v1/reviews', {
    headers: { 'X-CSRF-TOKEN': token },
    data: { bookingId, rating, text },
  })

  expect(response.status(), 'POST /api/v1/reviews').toBe(201)

  const body = (await response.json()) as { id: string }

  return body.id
}

/** Вернуть число своих отзывов к исходному: по одному за каждый удалённый. */
export async function restoreDeletedReviews(
  request: APIRequestContext,
  before: MyReviewDto[]
): Promise<void> {
  const after = await fetchAllMyReviews(request)
  const keptBookings = new Set(after.map((review) => review.visit.bookingId))
  const freedBookings = before
    .map((review) => review.visit.bookingId)
    .filter((bookingId) => !keptBookings.has(bookingId))

  for (const bookingId of freedBookings) {
    await createReview(request, bookingId, 4, 'E2E отзыв после удаления')
  }
}

/** Вернуть отзыв в очередь модерации: снять публикацию (восстановление фикстур). */
export async function hidePublishedReview(
  request: APIRequestContext,
  reviewId: string
): Promise<void> {
  const token = await csrfToken(request)

  const response = await request.delete(
    `/api/v1/reviews/${reviewId}/publication`,
    { headers: { 'X-CSRF-TOKEN': token } }
  )

  expect(
    response.status(),
    'DELETE /api/v1/reviews/{id}/publication'
  ).toBe(204)
}

/**
 * Отвязывает салон от профиля барбера — откат мутирующего спека «Мои салоны».
 *
 * UI среза удаление салона не умеет (оно осталось в API), поэтому `finally` зовёт
 * существующий `DELETE /api/v1/barber-profiles/{id}/salons/{salonId}` от имени барбера.
 * `404` допустим: параллельный прогон уже удалил связь.
 */
export async function detachBarberSalon(
  playwright: PlaywrightApi,
  ids: { barberProfileId: string; salonId: string }
): Promise<void> {
  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath('barber'),
  })

  try {
    const token = await csrfToken(context)

    const response = await context.delete(
      `/api/v1/barber-profiles/${ids.barberProfileId}/salons/${ids.salonId}`,
      { headers: { 'X-CSRF-TOKEN': token } }
    )

    expect(
      [204, 404],
      `DELETE barber salon: ${response.status()}`
    ).toContain(response.status())
  } finally {
    await context.dispose()
  }
}

/**
 * Минимальный срез `Playwright`-фикстуры: контекст запросов с чужим storageState.
 */
export type PlaywrightApi = {
  request: {
    newContext(options: {
      baseURL?: string
      storageState?: string
    }): Promise<APIRequestContext>
  }
}

/**
 * Гостевая запись витринного барбера на конкретный момент.
 *
 * Гость не создаёт аккаунт: кабинеты клиентов и поиск админских броней по email
 * такие строки не видят, поэтому чужие счётчики от фикстуры ленты дня не меняются.
 * Удаления брони в API нет — `finally` отменяет созданное, это единственная
 * доступная уборка.
 */
export type GuestBooking = {
  id: string
  /** Фактическое начало: пересечение с прошлым прогоном сдвигает время. */
  startAt: string
  /** Как имя гостя выглядит в строке кабинета. */
  guestName: string
}

export type GuestBookingRequest = {
  startAt: Date
  /** Фамилия гостя: по ней тест находит свою строку в ленте. */
  lastName: string
}

/**
 * Чей кабинет создаёт гостевые записи.
 *
 * По умолчанию — витринный барбер: так сцена ленты дня не меняет поведение.
 * Сцена конфликтов расписания (#94) передаёт своего барбера и его услугу/салон.
 */
export type GuestBookingTarget = {
  role?: Role
  barberServiceId?: string
  salonId?: string
}

/** Полчаса — шаг сдвига при `409`: сдвиг не должен выйти за пределы дня. */
const GUEST_SHIFT_MINUTES = 30
const GUEST_MAX_ATTEMPTS = 4

/**
 * Пояс салонов из `seed.sql` — `Europe/Moscow`. Перехода на летнее время нет
 * с 2014 года, поэтому сдвиг можно считать константой.
 */
const SALON_UTC_OFFSET_MINUTES = 3 * 60

/**
 * Полдень по времени салона через `daysAhead` дней: всегда внутри сетки слотов.
 *
 * `POST /api/v1/barber/bookings` после «pack slots» проверяет расписание и отвечает
 * `409 booking.create.startAt.outsideSchedule` для времени вне 09:00–18:00
 * Europe/Moscow. Поэтому «сейчас + N часов» нельзя брать как есть: вечером
 * такой слот выходит за закрытие, и фикстура падает не из-за проверяемого
 * поведения. Полдень попадает в расписание при любом часе прогона.
 */
export function salonNoon(daysAhead = 1): Date {
  const salonNow = new Date(Date.now() + SALON_UTC_OFFSET_MINUTES * 60_000)
  const midnightUtc = Date.UTC(
    salonNow.getUTCFullYear(),
    salonNow.getUTCMonth(),
    salonNow.getUTCDate()
  )
  // 12:00 по салону = 09:00Z: 12:00 − UTC+3.
  return new Date(midnightUtc + (daysAhead * 24 + 9) * 60 * 60_000)
}

const SALON_OPEN_MINUTES = 9 * 60
const SALON_CLOSE_MINUTES = 18 * 60

/** Минуты от полуночи по времени салона: часы и минуты без даты. */
function salonMinuteOfDay(date: Date): number {
  const salon = new Date(date.getTime() + SALON_UTC_OFFSET_MINUTES * 60_000)
  return salon.getUTCHours() * 60 + salon.getUTCMinutes()
}

/**
 * Помещается ли визит длительностью `durationMinutes` в окно салона 09:00–18:00.
 *
 * Нужен сценам «сегодня»: после вечернего закрытия создать сегодняшнюю запись
 * нельзя ни в прошлом, ни в будущем — тест обязан пропуститься, а не падать на
 * законном `409 outsideSchedule`.
 */
export function fitsSalonSchedule(date: Date, durationMinutes = 30): boolean {
  const start = salonMinuteOfDay(date)

  return (
    start >= SALON_OPEN_MINUTES &&
    start + durationMinutes <= SALON_CLOSE_MINUTES
  )
}

/**
 * Создаёт гостевые записи через кабинет барбера.
 *
 * `POST /api/v1/barber/bookings` проверяет только окно начала (`BOOKING_START_TOLERANCE_MINUTES`),
 * а не расписание, поэтому время можно выбрать свободно. Пересечение отменяет
 * попытку `409`-ом: время сдвигается на полчаса, но не дальше конца суток.
 */
export async function createGuestBookings(
  playwright: PlaywrightApi,
  requests: readonly GuestBookingRequest[],
  target: GuestBookingTarget = {}
): Promise<GuestBooking[]> {
  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath(target.role ?? 'barber'),
  })

  const created: GuestBooking[] = []

  try {
    const token = await csrfToken(context)

    for (const request of requests) {
      const booking = await createGuestBooking(context, token, request, target)

      if (booking === null) {
        throw new Error(
          `не удалось создать запись «${request.lastName}» на ${request.startAt.toISOString()}`
        )
      }

      created.push(booking)
    }
  } finally {
    await context.dispose()
  }

  return created
}

async function createGuestBooking(
  context: APIRequestContext,
  token: string,
  request: GuestBookingRequest,
  target: GuestBookingTarget
): Promise<GuestBooking | null> {
  const endOfDay = new Date(request.startAt)
  endOfDay.setHours(23, 59, 59, 0)

  for (let attempt = 0; attempt < GUEST_MAX_ATTEMPTS; attempt += 1) {
    const start = new Date(
      request.startAt.getTime() + attempt * GUEST_SHIFT_MINUTES * 60_000
    )

    if (start.getTime() >= endOfDay.getTime()) {
      return null
    }

    const end = new Date(start.getTime() + 30 * 60_000)

    const response = await context.post('/api/v1/barber/bookings', {
      headers: { 'X-CSRF-TOKEN': token },
      data: {
        customerId: null,
        guestFirstName: 'E2E',
        guestLastName: request.lastName,
        guestPhone: '+79990000000',
        barberServiceId: target.barberServiceId ?? fixtures.barberServiceId,
        salonId: target.salonId ?? fixtures.salonId,
        startAt: start.toISOString(),
        endAt: end.toISOString(),
        idempotencyKey: `e2e-day-${randomUUID()}`,
        customerNote: null,
      },
    })

    if (response.status() === 201) {
      const body = (await response.json()) as { id: string }

      return {
        id: body.id,
        startAt: start.toISOString(),
        guestName: `E2E ${request.lastName}`,
      }
    }

    expect(
      [400, 409],
      `POST /api/v1/barber/bookings: ${response.status()}`
    ).toContain(response.status())
  }

  return null
}

/**
 * Отмена созданных гостевых записей — уборка фикстур ленты дня.
 *
 * Барбер обязан указать причину, а иначе сервер ответит `400`. `409`/`404` терпим:
 * параллельный прогон мог уже завершить или отменить строку.
 */
export async function cancelGuestBookings(
  playwright: PlaywrightApi,
  ids: readonly string[],
  role: Role = 'barber'
): Promise<void> {
  if (ids.length === 0) {
    return
  }

  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath(role),
  })

  try {
    const token = await csrfToken(context)

    for (const id of ids) {
      const response = await context.post(`/api/v1/bookings/${id}/cancellation`, {
        headers: { 'X-CSRF-TOKEN': token },
        data: { reason: 'E2E: уборка фикстур ленты дня' },
      })

      expect(
        [204, 404, 409],
        `POST /api/v1/bookings/{id}/cancellation: ${response.status()}`
      ).toContain(response.status())
    }
  } finally {
    await context.dispose()
  }
}

/**
 * Отмена записей с меткой прогона в имени гостя — уборка спека переноса.
 *
 * Импорт создаёт записи из интерфейса, поэтому их id тесту неизвестны: после
 * прогона находим их в «Ближайших» барбера по фамилии и отменяем. Контекст
 * запросов идёт из браузерной сессии (`page.request`): отдельный контекст с
 * файлом `storageState` к этому моменту уже протух бы, потому что браузер
 * ротировал refresh-cookie. `404` и `409` терпим — строку могли отменить раньше.
 */
export async function cancelBookingsByGuestName(
  request: APIRequestContext,
  fragment: string
): Promise<void> {
  const token = await csrfToken(request)
  const list = await request.get(
    '/api/v1/barber/bookings?scope=upcoming&pageSize=20'
  )

  expect(list.status(), 'GET /api/v1/barber/bookings').toBe(200)

  const body = (await list.json()) as {
    items: { id: string; customer: { displayName: string } }[]
  }

  for (const booking of body.items) {
    if (!booking.customer.displayName.includes(fragment)) {
      continue
    }

    const response = await request.post(
      `/api/v1/bookings/${booking.id}/cancellation`,
      {
        headers: { 'X-CSRF-TOKEN': token },
        data: { reason: 'E2E: уборка фикстур переноса записей' },
      }
    )

    expect(
      [204, 404, 409],
      `POST /api/v1/bookings/{id}/cancellation: ${response.status()}`
    ).toContain(response.status())
  }
}

/**
 * День недели в теле `PUT .../working-schedules` — как его ждёт API.
 */
export type WorkingDayPayload = {
  dayOfWeek: string
  isDayOff: boolean
  startTime: string
  endTime: string
}

/**
 * Полная замена недели через API — уборка мутирующей сцены расписания (#94).
 *
 * `?force=true`: уборка не должна зависеть от того, успела ли отмениться гостевая
 * запись. Сам сценарий проверяет `409` и `force` через интерфейс; здесь важна
 * только идемпотентность фикстуры.
 */
export async function putWorkingSchedules(
  playwright: PlaywrightApi,
  target: { role: Role; barberProfileId: string; salonId: string },
  days: readonly WorkingDayPayload[]
): Promise<void> {
  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath(target.role),
  })

  try {
    const token = await csrfToken(context)

    const response = await context.put(
      `/api/v1/barber-profiles/${target.barberProfileId}/salons/${target.salonId}/working-schedules?force=true`,
      { headers: { 'X-CSRF-TOKEN': token }, data: { days } }
    )

    expect(
      response.status(),
      'PUT /api/v1/barber-profiles/{id}/salons/{salonId}/working-schedules'
    ).toBe(204)
  } finally {
    await context.dispose()
  }
}

/**
 * Запись на будущее для восстановления «Ближайших» после терминального действия.
 *
 * Слот, который освобождает тест, лежит в будущем относительно seed, поэтому
 * создаём запись на свободные сутки дальше: тот же день мог быть занят прошлым
 * прогоном, отсюда перебор со сдвигом и повтор на `409`.
 *
 * Запись создаёт клиент, а не барбер: роль кабинета бронировать не может,
 * поэтому контекст берётся из storageState клиента.
 */
export async function createUpcomingBooking(
  playwright: PlaywrightApi,
  ids: { barberProfileId: string; barberServiceId: string; salonId: string }
): Promise<void> {
  const context = await playwright.request.newContext({
    baseURL,
    storageState: storageStatePath('customer'),
  })

  try {
    // Контекст уже аутентифицирован storageState клиента, поэтому токен привязан к его
    // личности: анонимный токен получил бы 400 на первой же попытке.
    const token = await csrfToken(context)
    let lastFailure = ''

    for (let dayOffset = 22; dayOffset < 30; dayOffset += 1) {
      const start = new Date()
      start.setUTCDate(start.getUTCDate() + dayOffset)
      start.setUTCHours(9, 0, 0, 0)

      const end = new Date(start.getTime() + 30 * 60_000)

      const response = await context.post('/api/v1/bookings', {
        headers: { 'X-CSRF-TOKEN': token },
        data: {
          barberProfileId: ids.barberProfileId,
          barberServiceId: ids.barberServiceId,
          salonId: ids.salonId,
          startAt: start.toISOString(),
          endAt: end.toISOString(),
          // Ключ уникален для попытки: повтор с тем же ключом вернул бы уже
          // отменённую запись (idempotent replay) и не восстановил бы страницу.
          idempotencyKey: `e2e-restore-${start.toISOString()}-${Date.now()}`,
          customerNote: null,
        },
      })

      if (response.status() === 201) {
        return
      }

      // Тело ответа объясняет отказ (`outsideSchedule`, `notASlot`): без него
      // упавшая фикстура сообщает только «не удалось», и причину ищут по базе.
      lastFailure = `${start.toISOString()}: ${response.status()} ${await response.text()}`

      expect([400, 409], `POST /api/v1/bookings: ${response.status()}`).toContain(
        response.status()
      )
    }

    throw new Error(
      `не удалось восстановить предстоящую запись для кабинета барбера (${lastFailure})`
    )
  } finally {
    await context.dispose()
  }
}
