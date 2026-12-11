import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  ADMIN_AUDIT_ACTOR_MAX_LENGTH,
  ADMIN_AUDIT_ENTITY_LABELS,
  ADMIN_AUDIT_ENTITY_TYPES,
  ADMIN_AUDIT_FIELD_LABELS,
  ADMIN_AUDIT_PAGE_SIZE,
  describeAdminAuditError,
  fetchAdminAuditEntries,
  formatAuditAction,
  formatAuditValue,
} from '@/lib/admin-audit'
import { problemDetails } from '@/test/msw/handlers'
import { formatDateTime, formatPrice } from '@/lib/format'
import { server } from '@/test/msw/server'

/**
 * Транспорт и форматирование админского журнала.
 *
 * Контракт списка: `entityType` уходит всегда, `actor`/`from`/`to` — только
 * непустыми, `cursor` — только при наличии. Фильтры живут в состоянии React,
 * поэтому email автора в URL попадает только как параметр запроса, а не как
 * часть адреса страницы.
 */

const AUDIT_URL = '/api/v1/admin/audit'

/** Перехватывает GET журнала и складывает параметры каждого запроса. */
function captureAudit(): URLSearchParams[] {
  const captured: URLSearchParams[] = []

  server.use(
    http.get(AUDIT_URL, ({ request }) => {
      captured.push(new URL(request.url).searchParams)

      return HttpResponse.json({ items: [], nextCursor: null })
    })
  )

  return captured
}

function entries(params: URLSearchParams): [string, string][] {
  return [...params.entries()]
}

/** Полная строка ответа: ровно то, что читает экран. */
const ENTRY = {
  id: '9e700000-0000-4000-8000-000000000020',
  occurredAt: '2026-09-10T10:20:00+00:00',
  action: 'user.updated',
  entityType: 'user',
  entityId: '9e000000-0000-4000-8000-000000000002',
  actor: { id: '9e000000-0000-4000-8000-000000000001', email: 'e2e-admin@barbersearch.test' },
  changes: [{ field: 'role', from: 'Customer', to: 'Admin' }],
}

describe('fetchAdminAuditEntries', () => {
  it('по умолчанию отправляет только entityType=all', async () => {
    const captured = captureAudit()

    await expect(
      fetchAdminAuditEntries({ entityType: 'all' })
    ).resolves.toStrictEqual({ items: [], nextCursor: null })

    expect(captured).toHaveLength(1)
    expect(entries(captured[0])).toStrictEqual([['entityType', 'all']])
  })

  it('передаёт фильтры в порядке entityType, actor, from, to', async () => {
    const captured = captureAudit()

    await fetchAdminAuditEntries({
      entityType: 'review',
      actor: 'e2e-admin',
      from: '2026-09-10',
      to: '2026-09-10',
    })

    expect(entries(captured[0])).toStrictEqual([
      ['entityType', 'review'],
      ['actor', 'e2e-admin'],
      ['from', '2026-09-10'],
      ['to', '2026-09-10'],
    ])
  })

  it('не отправляет пустые фильтры', async () => {
    const captured = captureAudit()

    await fetchAdminAuditEntries({
      entityType: 'user',
      actor: '',
      from: '',
      to: '',
    })

    expect(entries(captured[0])).toStrictEqual([['entityType', 'user']])
  })

  it('добавляет курсор последним параметром', async () => {
    const captured = captureAudit()

    await fetchAdminAuditEntries({
      entityType: 'barber_profile',
      actor: 'e2e-admin',
      cursor: 'opaque-cursor',
    })

    expect(entries(captured[0])).toStrictEqual([
      ['entityType', 'barber_profile'],
      ['actor', 'e2e-admin'],
      ['cursor', 'opaque-cursor'],
    ])
  })

  it('битый ответ списка — ошибка', async () => {
    server.use(
      http.get(AUDIT_URL, () =>
        HttpResponse.json({ items: [{ id: '' }], nextCursor: null })
      )
    )

    await expect(
      fetchAdminAuditEntries({ entityType: 'all' })
    ).rejects.toThrow(ApiError)
  })

  it('лишние поля ответа не ломают guard', async () => {
    server.use(
      http.get(AUDIT_URL, () =>
        HttpResponse.json({
          items: [
            {
              ...ENTRY,
              databaseRowId: 42,
              actor: { ...ENTRY.actor, role: 'Admin' },
              changes: [{ ...ENTRY.changes[0], fieldType: 'enum' }],
            },
          ],
          nextCursor: 'next',
          totalCount: 21,
        })
      )
    )

    const page = await fetchAdminAuditEntries({ entityType: 'all' })

    expect(page.nextCursor).toBe('next')
    expect(page.items).toHaveLength(1)
    expect(page.items[0].id).toBe(ENTRY.id)
    expect(page.items[0].entityType).toBe('user')
    expect(page.items[0].actor?.email).toBe('e2e-admin@barbersearch.test')
    // Guard терпит лишние поля, но не вычищает их: проверяем прочитанный контракт.
    expect(page.items[0].changes[0]).toMatchObject({
      field: 'role',
      from: 'Customer',
      to: 'Admin',
    })
  })

  it('скалярное правило строгое: объект в from — битый ответ', async () => {
    server.use(
      http.get(AUDIT_URL, () =>
        HttpResponse.json({
          items: [
            {
              ...ENTRY,
              changes: [{ field: 'role', from: { value: 'Customer' }, to: 'Admin' }],
            },
          ],
          nextCursor: null,
        })
      )
    )

    await expect(
      fetchAdminAuditEntries({ entityType: 'all' })
    ).rejects.toThrow(ApiError)
  })
})

describe('formatAuditValue', () => {
  it('null — прочерк', () => {
    expect(formatAuditValue('text', null)).toBe('—')
  })

  it('boolean — «Да» и «Нет»', () => {
    expect(formatAuditValue('isActive', true)).toBe('Да')
    expect(formatAuditValue('isActive', false)).toBe('Нет')
  })

  it('скрытое значение не раскрывается', () => {
    expect(formatAuditValue('passwordHash', '[redacted]')).toBe('скрыто')
  })

  it('роль — русская подпись, неизвестная роль — исходная строка', () => {
    expect(formatAuditValue('role', 'Admin')).toBe('Администратор')
    expect(formatAuditValue('role', 'Owner')).toBe('Owner')
  })

  it('грейд — русская подпись', () => {
    expect(formatAuditValue('grade', 'SeniorBarber')).toBe('Старший мастер')
  })

  it('статус брони — русская подпись, неизвестный — исходная строка', () => {
    expect(formatAuditValue('status', 'Pending')).toBe('Ждёт подтверждения')
    expect(formatAuditValue('status', 'Confirmed')).toBe('Подтверждена')
    expect(formatAuditValue('status', 'Cancelled')).toBe('Отменена')
    expect(formatAuditValue('status', 'Completed')).toBe('Завершена')
    expect(formatAuditValue('status', 'NoShow')).toBe('Неявка')
    expect(formatAuditValue('status', 'Scheduled')).toBe('Scheduled')
  })

  it('категория услуги — русская подпись, неизвестная — исходная строка', () => {
    expect(formatAuditValue('category', 'Haircut')).toBe('Стрижка')
    expect(formatAuditValue('category', 'Beard')).toBe('Борода')
    expect(formatAuditValue('category', 'Massage')).toBe('Massage')
  })

  it('статус проверки портфолио — подпись фото-модерации', () => {
    expect(formatAuditValue('moderationStatus', 'Approved', 'portfolio_photo')).toBe(
      'Одобрено'
    )
    expect(formatAuditValue('moderationStatus', 'Pending', 'portfolio_photo')).toBe(
      'На проверке'
    )
    expect(formatAuditValue('moderationStatus', 'Rejected', 'portfolio_photo')).toBe(
      'Отклонено'
    )
  })

  it('статус проверки салона — русская подпись, неизвестное значение — серверная строка', () => {
    expect(formatAuditValue('moderationStatus', 'Active', 'salon')).toBe('Одобрен')
    expect(formatAuditValue('moderationStatus', 'Pending', 'salon')).toBe(
      'На проверке'
    )
    expect(formatAuditValue('moderationStatus', 'Rejected', 'salon')).toBe('Отклонён')
    expect(formatAuditValue('moderationStatus', 'Mystery', 'salon')).toBe('Mystery')
  })

  it('moderationStatus без известного типа сущности остаётся серверной строкой', () => {
    expect(formatAuditValue('moderationStatus', 'Approved')).toBe('Approved')
    expect(formatAuditValue('moderationStatus', 'Approved', 'coupon')).toBe(
      'Approved'
    )
  })

  it('статус проверки фото — подпись фото-модерации, неизвестное значение — как пришло', () => {
    expect(formatAuditValue('avatarModerationStatus', 'Approved')).toBe('Одобрено')
    expect(formatAuditValue('avatarModerationStatus', 'Pending', 'user')).toBe(
      'На проверке'
    )
    expect(formatAuditValue('avatarModerationStatus', 'Queued')).toBe('Queued')
  })

  it('url и avatarUrl остаются строкой сервера', () => {
    expect(formatAuditValue('url', '/api/media/portfolio/x/y.jpg')).toBe(
      '/api/media/portfolio/x/y.jpg'
    )
    expect(formatAuditValue('avatarUrl', '/api/media/avatars/x/y.jpg')).toBe(
      '/api/media/avatars/x/y.jpg'
    )
  })

  it('телефон, сайт и координаты остаются как пришли', () => {
    expect(formatAuditValue('phoneNumber', '+70000000009')).toBe('+70000000009')
    expect(formatAuditValue('websiteUrl', 'https://studio.test')).toBe(
      'https://studio.test'
    )
    expect(formatAuditValue('latitude', 55.7558)).toBe('55.7558')
  })

  it('число и неизвестное поле остаются как есть', () => {
    expect(formatAuditValue('rating', 5)).toBe('5')
    expect(formatAuditValue('favouriteColor', 'green')).toBe('green')
  })

  it('время переноса показывается в UTC с явной подписью', () => {
    const value = '2026-11-05T21:30:00Z'

    expect(formatAuditValue('startAt', value)).toBe(
      `${formatDateTime(value, 'UTC')} UTC`
    )
    expect(formatAuditValue('endAt', value)).toBe(
      `${formatDateTime(value, 'UTC')} UTC`
    )
  })

  it('битое время остаётся строкой сервера', () => {
    expect(formatAuditValue('startAt', 'не дата')).toBe('не дата')
  })
})

describe('formatAuditAction', () => {
  it('подпись берётся по хвосту после последней точки', () => {
    expect(formatAuditAction('user.updated')).toBe('Изменено')
    expect(formatAuditAction('review.created')).toBe('Создано')
    expect(formatAuditAction('barber_profile.deleted')).toBe('Удалено')
  })

  it('неизвестное действие — исходный хвост, без выдумки', () => {
    expect(formatAuditAction('user.archived')).toBe('archived')
  })
})

describe('подписи и константы контракта', () => {
  it('типы сущностей — десять значений (all + девять), новые дописаны после прежних', () => {
    expect(ADMIN_AUDIT_ENTITY_TYPES).toStrictEqual([
      'all',
      'user',
      'barber_profile',
      'review',
      'salon',
      'hair_service',
      'specialization',
      'booking',
      'portfolio_photo',
      'barber_service',
    ])
  })

  it('подписи типов сущностей — русские', () => {
    expect(ADMIN_AUDIT_ENTITY_LABELS).toStrictEqual({
      all: 'Все сущности',
      user: 'Пользователь',
      barber_profile: 'Мастер',
      review: 'Отзыв',
      salon: 'Салон',
      hair_service: 'Услуга',
      specialization: 'Специализация',
      booking: 'Бронь',
      portfolio_photo: 'Фото портфолио',
      barber_service: 'Услуга мастера',
    })
  })

  it('подписи полей каталога, салона и брони — русские', () => {
    expect(ADMIN_AUDIT_FIELD_LABELS).toMatchObject({
      name: 'Название',
      description: 'Описание',
      category: 'Категория',
      defaultDurationMinutes: 'Длительность, мин',
      address: 'Адрес',
      city: 'Город',
      postalCode: 'Индекс',
      country: 'Страна',
      timeZoneId: 'Пояс салона',
      latitude: 'Широта',
      longitude: 'Долгота',
      phoneNumber: 'Телефон',
      websiteUrl: 'Сайт',
      status: 'Статус',
      startAt: 'Начало',
      endAt: 'Окончание',
      barberNote: 'Заметка мастера',
      cancellationReason: 'Причина отмены',
      isActive: 'Активность',
      isAvatarBlocked: 'Фото скрыто администратором',
    })
  })

  it('подписи полей карточки и прайса барбера — русские', () => {
    expect(ADMIN_AUDIT_FIELD_LABELS).toMatchObject({
      bio: 'О себе',
      latePolicy: 'Правила опоздания',
      price: 'Цена',
      durationMinutes: 'Длительность, мин',
      hairServiceId: 'Услуга каталога',
      specializationId: 'Специализация',
    })
  })

  it('категория специализации рендерится общей подписью категории', () => {
    // Поле `category` одно у услуги и у специализации: подпись не зависит от типа.
    expect(formatAuditValue('category', 'Haircut', 'specialization')).toBe(
      'Стрижка'
    )
    expect(formatAuditValue('category', 'Beard', 'hair_service')).toBe('Борода')
    expect(formatAuditValue('category', 'Massage', 'specialization')).toBe(
      'Massage'
    )
  })

  it('идентификатор специализации остаётся строкой сервера', () => {
    const id = '44444444-4444-4444-8444-444444444444'

    expect(formatAuditValue('specializationId', id, 'hair_service')).toBe(id)
  })

  it('displayName не подписан: сервер его не присылает (#96 D4)', () => {
    // Owned-тип теряет снимок старого значения, поэтому имени в журнале нет.
    // Подпись поля, которого в журнале не бывает, обещала бы данные, которых нет.
    expect(ADMIN_AUDIT_FIELD_LABELS.displayName).toBeUndefined()
  })

  it('цена услуги барбера рендерится в рублях', () => {
    expect(formatAuditValue('price', 5000, 'barber_service')).toBe(
      formatPrice(5000)
    )
    expect(formatAuditValue('price', '5000', 'barber_service')).toBe(
      formatPrice(5000)
    )
  })

  it('цена визита тоже рендерится в рублях (#97)', () => {
    expect(formatAuditValue('price', 2000, 'booking')).toBe(formatPrice(2000))
    // Сервер иногда отдаёт число строкой — показываем ту же сумму.
    expect(formatAuditValue('price', '2000', 'booking')).toBe(formatPrice(2000))
  })

  it('цена другого типа и битая цена барбера — строка сервера', () => {
    expect(formatAuditValue('price', '5000', 'salon')).toBe('5000')
    expect(formatAuditValue('price', 'битая цена', 'barber_service')).toBe(
      'битая цена'
    )
  })

  it('подписи полей фото портфолио и аватара — русские', () => {
    expect(ADMIN_AUDIT_FIELD_LABELS).toMatchObject({
      url: 'Файл',
      avatarUrl: 'Фото профиля',
      sortOrder: 'Порядок',
      isBlocked: 'Скрыто администратором',
      moderationStatus: 'Статус проверки',
      avatarModerationStatus: 'Статус проверки фото',
    })
  })

  it('флаг модерации аватара рендерится как «Да»/«Нет»', () => {
    expect(formatAuditValue('isAvatarBlocked', false)).toBe('Нет')
    expect(formatAuditValue('isAvatarBlocked', true)).toBe('Да')
  })

  it('размер страницы и лимит автора совпадают с сервером', () => {
    expect(ADMIN_AUDIT_PAGE_SIZE).toBe(20)
    expect(ADMIN_AUDIT_ACTOR_MAX_LENGTH).toBe(100)
  })
})

describe('describeAdminAuditError', () => {
  it('403 объясняет роль', () => {
    const error = new ApiError(403, problemDetails(403), 'Forbidden.')

    expect(describeAdminAuditError(error, 'Не удалось загрузить журнал.')).toBe(
      'Раздел доступен только администратору.'
    )
  })

  it('устаревший курсор предлагает начать с первой страницы', () => {
    const error = new ApiError(
      400,
      problemDetails(400, { errorCodes: ['admin.audit.cursor.invalid'] }),
      'Invalid.'
    )

    expect(describeAdminAuditError(error, 'Не удалось загрузить журнал.')).toBe(
      'Список устарел. Обновите и начните с первой страницы.'
    )
  })

  it('429 просит подождать минуту', () => {
    const error = new ApiError(429, problemDetails(429), 'Too many.')

    expect(describeAdminAuditError(error, 'Не удалось загрузить журнал.')).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
  })

  it('на неизвестной ошибке отдаёт запасной текст', () => {
    expect(
      describeAdminAuditError(new Error('сеть'), 'Не удалось загрузить журнал.')
    ).toBe('Не удалось загрузить журнал.')
  })
})
