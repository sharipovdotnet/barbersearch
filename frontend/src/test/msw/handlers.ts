import { http, HttpResponse } from 'msw'

import type { BarberProfile } from '@/lib/catalog'
import { STATISTICS_MAX_DAYS, statisticsDays } from '@/lib/statistics-period'
import { barberStatisticsFixture } from '@/test/barber-statistics'

/**
 * Базовые обработчики: состояние «анонимного посетителя».
 *
 * Сценарные ответы (`signedInUser`, `loginLocked`, …) собираются в самом тесте через
 * `server.use(...)`, общие обработчики не мутируются — иначе тесты влияют друг на друга.
 */

export const testUser = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'client@barbersearch.test',
  role: 'Customer',
  barberProfileId: null,
  isEmailVerified: true,
} as const

/** Настройки напоминаний по умолчанию: те же значения создаёт сервер. */
export const notificationSettings = {
  isEnabled: true,
  digestEnabled: true,
  digestTime: '08:00',
  leadMinutes: 30,
  telegramLinked: false,
  telegramLinkedAt: null,
  botConfigured: true,
} as const

/** Клиентский Telegram по умолчанию: канал включён, бот настроен, чат не привязан. */
export const clientTelegramSettings = {
  telegramLinked: false,
  telegramLinkedAt: null,
  botConfigured: true,
  notificationsEnabled: true,
} as const

/** Ответ выдачи кода привязки: 33 символа (`C` + 32 base32) и deep link на бота. */
export const clientTelegramLink = {
  code: 'CABCDEFGHIJKLMNOPQRSTUVWXYZ234567',
  deepLink:
    'https://t.me/barbersearch_bot?start=CABCDEFGHIJKLMNOPQRSTUVWXYZ234567',
  expiresAt: '2026-11-07T09:10:00Z',
} as const

/**
 * Свой профиль барбера для кабинета: неподтверждённый (чтение работает до
 * верификации), с активной и скрытой услугой — так видно оба состояния прайса.
 */
export const testBarberProfile: BarberProfile = {
  id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
  userId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  avatarUrl: null,
  displayName: 'Иван Петров',
  phoneNumber: '+79991234567',
  telegramUsername: 'ivan_barber',
  isTelegramUsernameVerified: false,
  maxUsername: 'ivan_max',
  grade: 'SeniorBarber',
  bio: 'Стригу с 2015 года.',
  yearsOfExperience: 10,
  languages: ['Ru', 'En'],
  certificatesAndTraining: ['Курс барберинга'],
  rating: 4.9,
  reviewsCount: 12,
  achievements: [],
  paymentMethods: ['Cash', 'Card'],
  communicationFormat: ['В салоне'],
  goodies: [],
  additionalServices: ['Укладка'],
  latePolicy: 'Жду максимум 10 минут.',
  bufferMinutes: 10,
  isActive: true,
  isVerified: false,
  services: [
    {
      barberServiceId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
      hairServiceId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
      name: 'Стрижка',
      category: 'Haircut',
      specializationId: '66666666-7777-4888-8999-aaaaaaaaaaaa',
      specializationName: 'Барберинг',
      defaultDurationMinutes: 45,
      price: 1500,
      durationMinutes: 45,
      isActive: true,
    },
    {
      barberServiceId: 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',
      hairServiceId: 'ffffffff-ffff-4fff-8fff-ffffffffffff',
      name: 'Оформление бороды',
      category: 'Beard',
      specializationId: '88888888-9999-4aaa-8bbb-cccccccccccc',
      specializationName: 'Бритьё',
      defaultDurationMinutes: 30,
      price: 800,
      durationMinutes: 30,
      isActive: false,
    },
  ],
  salons: [],
  specializations: [
    {
      id: '11111111-2222-4333-8444-555555555555',
      specializationId: '66666666-7777-4888-8999-aaaaaaaaaaaa',
      name: 'Барберинг',
      description: null,
    },
  ],
  // Пустое портфолио: тесты с фотографиями собирают ответ через `server.use`.
  photos: [],
}

/** Строка справочника услуг: `defaultDurationMinutes` — стартовое значение диалога. */
export const catalogueHairService = {
  id: '99999999-9999-4999-8999-999999999999',
  name: 'Стрижка',
  category: 'Haircut',
  specializationId: '77777777-7777-4777-8777-777777777777',
  defaultDurationMinutes: 45,
} as const

/** Строка справочника специализаций: описание может отсутствовать. */
export const catalogueSpecialization = {
  id: '77777777-7777-4777-8777-777777777777',
  name: 'Барберинг',
  description: null,
  category: 'Haircut',
} as const

/** Строка админского справочника услуг: категория производная, ссылка обязательна. */
export const adminCatalogueHairService = {
  id: '9a000000-0000-4000-8000-000000000001',
  name: 'Фейд',
  category: 'Haircut',
  defaultDurationMinutes: 45,
  description: null,
  isActive: true,
  usageCount: 2,
  specializationId: '9a000000-0000-4000-8000-000000000101',
  specializationName: 'Барберинг',
} as const

/** Активная строка админского справочника специализаций. */
export const adminCatalogueSpecialization = {
  id: '9a000000-0000-4000-8000-000000000101',
  name: 'Барберинг',
  description: 'Мужские стрижки и борода.',
  isActive: true,
  usageCount: 2,
  category: 'Haircut',
} as const

/** Выключенная строка: остаётся в селекте диалога услуги с пометкой. */
export const adminDisabledSpecialization = {
  id: '9a000000-0000-4000-8000-000000000102',
  name: 'Оформление бороды',
  description: null,
  isActive: false,
  usageCount: 1,
  category: 'Beard',
} as const

/** ProblemDetails, который проходит строгий гард `isProblemDetails` из `lib/api.ts`. */
export function problemDetails(
  status: number,
  options: { detail?: string; errorCodes?: string[]; title?: string } = {}
) {
  return {
    type: `https://httpstatuses.io/${status}`,
    title: options.title ?? 'Ошибка запроса',
    status,
    detail: options.detail,
    errorCodes: options.errorCodes ?? [],
  }
}

/** `401 auth.required` — ответ `/auth/me` для анонимного посетителя. */
export function unauthorized() {
  return HttpResponse.json(
    problemDetails(401, {
      title: 'Unauthorized',
      detail: 'Authentication is required.',
      errorCodes: ['auth.required'],
    }),
    { status: 401 }
  )
}

/** `204` без тела: так отвечают login, logout и refresh. */
export function noContent() {
  return new HttpResponse(null, { status: 204 })
}

/**
 * Снимок админской сводки с честными нулями.
 *
 * Рейл «Разделы» читает сводку на любой странице `/admin/*`, поэтому без этого
 * обработчика строгий `onUnhandledFrame: 'error'` валил бы все админские тесты.
 * Нули означают «работы нет»: бейджей не будет, и имена ссылок остаются текстом
 * пункта, на который опираются существующие проверки.
 */
export const emptyAdminSummary = {
  reviews: { pendingCount: 0, oldest: null },
  barbers: { unverifiedCount: 0 },
  salons: { inactiveCount: 0, pendingModerationCount: 0 },
  photos: { pendingAvatarsCount: 0, pendingPortfolioCount: 0 },
  users: { unverifiedCount: 0 },
  barberRequests: { pendingCount: 0 },
  bookings: { confirmedCount: 0 },
  support: { awaitingCount: 0 },
} as const

export const handlers = [
  http.get('/api/v1/auth/me', () => unauthorized()),
  http.get('/api/v1/auth/csrf', () => HttpResponse.json({ token: 'csrf-token' })),
  http.post('/api/v1/auth/login/cookie', () => noContent()),
  http.post('/api/v1/auth/logout', () => noContent()),
  http.post('/api/v1/auth/refresh', () => noContent()),
  // Подтверждение адреса: по умолчанию оба запроса успешны. Сценарии отказа
  // (`400 invalid`, `409 cooldown`, `429`) собираются в тестах через `server.use`.
  http.post('/api/v1/auth/email-verification', () => noContent()),
  http.post('/api/v1/auth/email-verification/confirm', () => noContent()),
  // Восстановление забытого пароля: оба анонимных запроса по умолчанию успешны.
  // Сценарии `409 unavailable`, `429`, `400 invalid` и коды политики собираются
  // в тестах через `server.use`.
  http.post('/api/v1/auth/password-reset', () => noContent()),
  http.post('/api/v1/auth/password-reset/confirm', () => noContent()),
  // Смена email: запрос письма и подтверждение по умолчанию успешны. Сценарии
  // отказа (`400 sameEmail`, `400 invalidCurrentPassword`, `409 emailTaken`,
  // `409 cooldown`, `409 unavailable`, `400 invalid`, `429`) собираются в тестах.
  http.post('/api/v1/auth/email-change', () => noContent()),
  http.post('/api/v1/auth/email-change/confirm', () => noContent()),
  // Онбординг читает заявку «Стать барбером» перед формой профиля. Без заявки
  // (роль выдана администратором вручную) имя и опыт остаются редактируемыми.
  http.get('/api/v1/barber-requests/mine', () =>
    HttpResponse.json({ request: null })
  ),
  // Избранное — личный список на каждую авторизованную загрузку. По умолчанию
  // пусто; строки, ошибки и 401 собираются в тестах через `server.use`.
  http.get('/api/v1/users/me/favorites', () => HttpResponse.json({ items: [] })),
  // Обращения в поддержку: по умолчанию активного обращения и истории нет, а бейдж
  // кабинета показывает ноль. Сценарии чата, ошибок и 401 собираются через `server.use`.
  http.get('/api/v1/support/active', () =>
    HttpResponse.json({ request: null })
  ),
  http.get('/api/v1/support/requests', () =>
    HttpResponse.json({ items: [], nextCursor: null })
  ),
  http.get('/api/v1/support/unread-count', () =>
    HttpResponse.json({ unreadCount: 0 })
  ),
  // Колокольчик уведомлений живёт в заголовке кабинета, поэтому его счётчик
  // запрашивается на каждой странице кабинета. По умолчанию — непрочитанных нет.
  http.get('/api/v1/barber/notifications/unread-count', () =>
    HttpResponse.json({ count: 0 })
  ),
  http.get('/api/v1/barber/notifications', () =>
    HttpResponse.json({ items: [], nextCursor: null })
  ),
  http.get('/api/v1/barber/notification-settings', () =>
    HttpResponse.json(notificationSettings)
  ),
  // Клиентский Telegram: по умолчанию чат не привязан, бот настроен, канал включён.
  // Привязка, отвязка, `409`/`429`/`401` и выключенный канал собираются в тестах
  // через `server.use`.
  http.get('/api/v1/users/me/telegram', () =>
    HttpResponse.json(clientTelegramSettings)
  ),
  http.post('/api/v1/users/me/telegram/link', () =>
    HttpResponse.json(clientTelegramLink)
  ),
  http.post('/api/v1/users/me/telegram/unlink', () => noContent()),
  // Статистика мастера: экран всегда передаёт `from`/`to`/`compare` явно, поэтому
  // обработчик отдаёт фикстуру ровно за запрошенный период (кривой или слишком
  // длинный период — дефолт в 30 дней). Ошибки, `401` и пустые периоды собираются
  // в тестах через `server.use`.
  http.get('/api/v1/barber/statistics', ({ request }) => {
    const params = new URL(request.url).searchParams
    const from = params.get('from') ?? ''
    const to = params.get('to') ?? ''
    const compare =
      params.get('compare') === 'true' || params.get('compare') === '1'
    const days = statisticsDays(from, to)

    if (days === null || days > STATISTICS_MAX_DAYS) {
      return HttpResponse.json(
        barberStatisticsFixture('2026-10-10', '2026-11-08', compare)
      )
    }

    return HttpResponse.json(barberStatisticsFixture(from, to, compare))
  }),
  // Свой профиль барбера и его прайс: чтение отдаёт и скрытые услуги, мутации
  // отвечают `204`. Сценарии отказа собираются в тестах через `server.use`.
  http.get('/api/v1/barber-profiles/:id', () =>
    HttpResponse.json(testBarberProfile)
  ),
  http.put('/api/v1/barber-profiles/:id', () => noContent()),
  http.post('/api/v1/barber-profiles/:id/services', () => noContent()),
  http.put('/api/v1/barber-profiles/:id/services/:hairServiceId', () =>
    noContent()
  ),
  http.delete('/api/v1/barber-profiles/:id/services/:hairServiceId', () =>
    noContent()
  ),
  http.post(
    '/api/v1/barber-profiles/:id/specializations/:specializationId',
    () => noContent()
  ),
  http.delete(
    '/api/v1/barber-profiles/:id/specializations/:specializationId',
    () => noContent()
  ),
  // Рейл админки читает сводку на каждой странице `/admin/*`. По умолчанию —
  // нули: бейджей нет. Непустые снимки собираются в тестах через `server.use`.
  http.get('/api/v1/admin/summary', () => HttpResponse.json(emptyAdminSummary)),
  // Очередь обращений в поддержку: по умолчанию пуста. Строки, карточка и
  // действия собираются в тестах через `server.use`; карточки по умолчанию нет,
  // чтобы тест не получил «найденное» обращение случайно.
  http.get('/api/v1/admin/support/requests', () =>
    HttpResponse.json({ items: [], nextCursor: null })
  ),
  // Очередь премодерации фото: по умолчанию обе вкладки пусты, решения отвечают
  // `204`. Строки, отказы и конфликты собираются в тестах через `server.use`.
  http.get('/api/v1/admin/photos/avatars', () =>
    HttpResponse.json({ items: [], nextCursor: null })
  ),
  http.get('/api/v1/admin/photos/portfolio', () =>
    HttpResponse.json({ items: [], nextCursor: null })
  ),
  http.post('/api/v1/admin/users/:userId/avatar/approval', () => noContent()),
  http.post('/api/v1/admin/users/:userId/avatar/rejection', () => noContent()),
  http.post(
    '/api/v1/barber-profiles/:barberProfileId/photos/:photoId/approval',
    () => noContent()
  ),
  http.post(
    '/api/v1/barber-profiles/:barberProfileId/photos/:photoId/rejection',
    () => noContent()
  ),
  // Публичные справочники для диалогов профиля: маленькие, без пагинации.
  http.get('/api/v1/hair-services', () =>
    HttpResponse.json([catalogueHairService])
  ),
  http.get('/api/v1/specializations', () =>
    HttpResponse.json([catalogueSpecialization])
  ),
  // Админский каталог: вкладка услуг и справочник специализаций для диалога.
  // Пустые и ошибочные ответы собираются в тестах через `server.use`.
  http.get('/api/v1/admin/catalogue/hair-services', () =>
    HttpResponse.json([adminCatalogueHairService])
  ),
  http.get('/api/v1/admin/catalogue/specializations', () =>
    HttpResponse.json([
      adminCatalogueSpecialization,
      adminDisabledSpecialization,
    ])
  ),
  // Подсказки города и адреса дергает любая форма салона, как только в поле
  // появляется минимальная строка. По умолчанию провайдер «ничего не нашёл»:
  // сценарии с выдачей, `409` и `429` собираются в тестах через `server.use`.
  http.get('/api/v1/addresses/cities', () => HttpResponse.json([])),
  http.get('/api/v1/addresses/suggest', () => HttpResponse.json([])),
]
