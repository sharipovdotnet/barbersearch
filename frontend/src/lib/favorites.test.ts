import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  addFavorite,
  describeFavoriteFailure,
  fetchFavorites,
  FAVORITE_TOGGLE_FALLBACK,
  FAVORITES_LOAD_FALLBACK,
  removeFavorite,
  type FavoriteBarber,
} from '@/lib/favorites'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'
const BARBER_ID = '22222222-2222-4222-8222-222222222222'

const favorite: FavoriteBarber = {
  barberProfileId: BARBER_ID,
  displayName: 'Иван Петров',
  avatarUrl: null,
  grade: 'SeniorBarber',
  rating: 4.87,
  reviewsCount: 12,
  isVerified: true,
  isActive: true,
  primarySalonName: 'Барбершоп на Ленина',
  city: 'Екатеринбург',
  primaryPlaceKind: 'Salon',
  addedAt: '2026-11-30T09:00:00Z',
}

async function apiErrorOf(request: Promise<unknown>): Promise<ApiError> {
  try {
    await request
  } catch (error) {
    if (error instanceof ApiError) {
      return error
    }

    throw error
  }

  throw new Error('ожидался ApiError, но запрос завершился успешно')
}

describe('fetchFavorites', () => {
  it('читает { items } и отдаёт список как есть', async () => {
    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [favorite] })
      )
    )

    await expect(fetchFavorites()).resolves.toStrictEqual([favorite])
  })

  it('пустой список — честный ответ, а не ошибка', async () => {
    await expect(fetchFavorites()).resolves.toStrictEqual([])
  })

  it('401 отдаёт ApiError со статусом 401: решает экран, а не guard', async () => {
    server.use(http.get('/api/v1/users/me/favorites', () => unauthorized()))

    const error = await apiErrorOf(fetchFavorites())

    expect(error.status).toBe(401)
  })

  it('битое тело отклоняет guard, текст — русский fallback', async () => {
    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({
          items: [{ ...favorite, grade: 'UnknownGrade' }],
        })
      )
    )

    const error = await apiErrorOf(fetchFavorites())

    expect(error.status).toBe(200)
    expect(error.message).toBe('Сервер вернул неожиданный ответ.')
  })

  it('передаёт signal отмены в запрос', async () => {
    const controller = new AbortController()
    controller.abort()

    await expect(fetchFavorites(controller.signal)).rejects.toThrow()
  })
})

type CapturedWrite = {
  userId: string
  barberProfileId: string
  method: string
  csrfToken: string | null
}

function serveWrite(
  method: 'POST' | 'DELETE',
  respond: () => Response,
  captured: CapturedWrite[]
): void {
  if (method === 'POST') {
    server.use(
      http.get('/api/v1/auth/csrf', () =>
        HttpResponse.json({ token: 'csrf-token' })
      ),
      http.post(
        '/api/v1/users/:userId/favorites/:barberProfileId',
        ({ params, request }) => {
          captured.push(capture(params, request))
          return respond()
        }
      )
    )
    return
  }

  server.use(
    http.get('/api/v1/auth/csrf', () => HttpResponse.json({ token: 'csrf-token' })),
    http.delete(
      '/api/v1/users/:userId/favorites/:barberProfileId',
      ({ params, request }) => {
        captured.push(capture(params, request))
        return respond()
      }
    )
  )
}

function capture(
  params: { userId?: string | readonly string[]; barberProfileId?: string | readonly string[] },
  request: Request
): CapturedWrite {
  return {
    userId: String(params.userId),
    barberProfileId: String(params.barberProfileId),
    method: request.method,
    csrfToken: request.headers.get('X-CSRF-TOKEN'),
  }
}

describe('addFavorite', () => {
  it('шлёт POST с CSRF-заголовком на пару пользователь/барбер', async () => {
    const csrfCalls = countRequests('/api/v1/auth/csrf')
    const writes: CapturedWrite[] = []

    serveWrite('POST', () => new HttpResponse(null, { status: 204 }), writes)

    await expect(addFavorite(USER_ID, BARBER_ID)).resolves.toBeUndefined()

    expect(csrfCalls()).toBe(1)
    expect(writes).toStrictEqual([
      {
        userId: USER_ID,
        barberProfileId: BARBER_ID,
        method: 'POST',
        csrfToken: 'csrf-token',
      },
    ])
  })

  it('409 user.addFavorite.duplicate — успех: барбер уже в избранном', async () => {
    const writes: CapturedWrite[] = []

    serveWrite(
      'POST',
      () =>
        HttpResponse.json(
          problemDetails(409, { errorCodes: ['user.addFavorite.duplicate'] }),
          { status: 409 }
        ),
      writes
    )

    await expect(addFavorite(USER_ID, BARBER_ID)).resolves.toBeUndefined()
    expect(writes).toHaveLength(1)
  })

  it('другой 409 не глотается и отдаётся наверх', async () => {
    server.use(
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', () =>
        HttpResponse.json(
          problemDetails(409, { errorCodes: ['user.addFavorite.inactive'] }),
          { status: 409 }
        )
      )
    )

    const error = await apiErrorOf(addFavorite(USER_ID, BARBER_ID))

    expect(error.status).toBe(409)
    expect(error.hasCode('user.addFavorite.inactive')).toBe(true)
  })
})

describe('removeFavorite', () => {
  it('шлёт DELETE с CSRF-заголовком на пару пользователь/барбер', async () => {
    const writes: CapturedWrite[] = []

    serveWrite('DELETE', () => new HttpResponse(null, { status: 204 }), writes)

    await expect(removeFavorite(USER_ID, BARBER_ID)).resolves.toBeUndefined()

    expect(writes).toStrictEqual([
      {
        userId: USER_ID,
        barberProfileId: BARBER_ID,
        method: 'DELETE',
        csrfToken: 'csrf-token',
      },
    ])
  })

  it('404 user.removeFavorite.notFound — успех: барбера уже нет в избранном', async () => {
    const writes: CapturedWrite[] = []

    serveWrite(
      'DELETE',
      () =>
        HttpResponse.json(
          problemDetails(404, {
            errorCodes: ['user.removeFavorite.notFound'],
          }),
          { status: 404 }
        ),
      writes
    )

    await expect(removeFavorite(USER_ID, BARBER_ID)).resolves.toBeUndefined()
    expect(writes).toHaveLength(1)
  })

  it('404 без ожидаемого кода — ошибка', async () => {
    server.use(
      http.delete('/api/v1/users/:userId/favorites/:barberProfileId', () =>
        HttpResponse.json(problemDetails(404, { errorCodes: ['user.notFound'] }), {
          status: 404,
        })
      )
    )

    const error = await apiErrorOf(removeFavorite(USER_ID, BARBER_ID))

    expect(error.status).toBe(404)
    expect(error.hasCode('user.notFound')).toBe(true)
  })
})

describe('describeFavoriteFailure: русская копия', () => {
  it('401 — «нужен вход», а не сбой', () => {
    const failure = describeFavoriteFailure(
      new ApiError(401, null, 'x'),
      FAVORITES_LOAD_FALLBACK
    )

    expect(failure).toStrictEqual({
      message: 'Сессия истекла — войдите снова.',
      requiresSignIn: true,
    })
  })

  it('своя карточка объясняет причину отказа', () => {
    const failure = describeFavoriteFailure(
      new ApiError(
        400,
        { status: 400, errorCodes: ['user.addFavorite.self'] },
        'x'
      ),
      FAVORITE_TOGGLE_FALLBACK
    )

    expect(failure.message).toBe(
      'Собственный профиль нельзя добавить в избранное.'
    )
    expect(failure.requiresSignIn).toBe(false)
  })

  it('429 просит подождать', () => {
    const failure = describeFavoriteFailure(
      new ApiError(429, null, 'x'),
      FAVORITES_LOAD_FALLBACK
    )

    expect(failure.message).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
  })

  it('сеть без сервера — «нет связи»', () => {
    const failure = describeFavoriteFailure(
      new ApiError(0, null, 'x'),
      FAVORITE_TOGGLE_FALLBACK
    )

    expect(failure.message).toBe(
      'Нет связи с сервером. Проверьте подключение и повторите попытку.'
    )
  })

  it('неизвестная ошибка — fallback экрана, без английского detail', () => {
    const failure = describeFavoriteFailure(
      new ApiError(
        500,
        { status: 500, detail: 'Server diagnostic text.' },
        'Server diagnostic text.'
      ),
      FAVORITE_TOGGLE_FALLBACK
    )

    expect(failure.message).toBe('Не удалось обновить избранное.')
    expect(failure.message).not.toContain('Server diagnostic')
  })
})
