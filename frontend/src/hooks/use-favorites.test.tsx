import { act, renderHook, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import {
  resetFavoritesStore,
  useFavorites,
} from '@/hooks/use-favorites'
import type { FavoriteBarber } from '@/lib/favorites'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'
const OTHER_USER_ID = '33333333-3333-4333-8333-333333333333'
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

beforeEach(() => {
  // Магазин модульный: без сброса второй тест увидел бы кэш первого.
  resetFavoritesStore()
})

/** Один GET избранного — сколько бы компонентов ни подписалось. */
describe('useFavorites: один запрос на сессию', () => {
  it('два подписчика делят один GET и одно состояние', async () => {
    const fetches = countRequests('/api/v1/users/me/favorites')

    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [favorite] })
      )
    )

    const profile = renderHook(() => useFavorites(USER_ID))
    const cabinet = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(profile.result.current.status).toBe('ready')
      expect(cabinet.result.current.status).toBe('ready')
    })

    expect(fetches()).toBe(1)
    expect(profile.result.current.items).toStrictEqual([favorite])
    expect(cabinet.result.current.items).toStrictEqual([favorite])
    expect(profile.result.current.isFavorite(BARBER_ID)).toBe(true)
  })

  it('гостю список не нужен: запроса нет, состояние idle', async () => {
    const fetches = countRequests('/api/v1/users/me/favorites')

    const { result } = renderHook(() => useFavorites(null))

    await waitFor(() => {
      expect(result.current.status).toBe('idle')
    })

    expect(fetches()).toBe(0)
    expect(result.current.items).toStrictEqual([])
  })

  it('401 — requiresSignIn, а не сообщение об ошибке', async () => {
    server.use(http.get('/api/v1/users/me/favorites', () => unauthorized()))

    const { result } = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(result.current.requiresSignIn).toBe(true)
    })

    expect(result.current.items).toStrictEqual([])
  })

  it('ошибка чтения отдаёт русский текст и не прячет его за 401', async () => {
    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    const { result } = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(result.current.status).toBe('error')
    })

    expect(result.current.requiresSignIn).toBe(false)
    expect(result.current.error).toBe('Не удалось загрузить избранное.')
  })
})

/** Переключатель: локальный id-набор обновляется без повторного GET. */
describe('useFavorites: toggle', () => {
  function serveEmptyListAndWrites(
    writes: { method: string; path: string; csrfToken: string | null }[]
  ): void {
    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [] })
      ),
      http.get('/api/v1/auth/csrf', () =>
        HttpResponse.json({ token: 'csrf-token' })
      ),
      http.post(
        '/api/v1/users/:userId/favorites/:barberProfileId',
        ({ request }) => {
          writes.push({
            method: request.method,
            path: new URL(request.url).pathname,
            csrfToken: request.headers.get('X-CSRF-TOKEN'),
          })

          return new HttpResponse(null, { status: 204 })
        }
      ),
      http.delete(
        '/api/v1/users/:userId/favorites/:barberProfileId',
        ({ request }) => {
          writes.push({
            method: request.method,
            path: new URL(request.url).pathname,
            csrfToken: request.headers.get('X-CSRF-TOKEN'),
          })

          return new HttpResponse(null, { status: 204 })
        }
      )
    )
  }

  it('добавляет и удаляет через один идемпотентный toggle', async () => {
    const writes: { method: string; path: string; csrfToken: string | null }[] =
      []

    serveEmptyListAndWrites(writes)

    const { result } = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    const added = await act(async () => result.current.toggle(BARBER_ID))

    expect(added).toStrictEqual({ ok: true, isFavorite: true })
    expect(result.current.isFavorite(BARBER_ID)).toBe(true)

    const removed = await act(async () => result.current.toggle(BARBER_ID))

    expect(removed).toStrictEqual({ ok: true, isFavorite: false })
    expect(result.current.isFavorite(BARBER_ID)).toBe(false)
    expect(writes.map((write) => write.method)).toStrictEqual([
      'POST',
      'DELETE',
    ])
    expect(writes[0].csrfToken).toBe('csrf-token')
    expect(writes[0].path).toBe(
      `/api/v1/users/${USER_ID}/favorites/${BARBER_ID}`
    )
  })

  it('409 duplicate считается успехом: барбер уже в избранном', async () => {
    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [] })
      ),
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', () =>
        HttpResponse.json(
          problemDetails(409, { errorCodes: ['user.addFavorite.duplicate'] }),
          { status: 409 }
        )
      )
    )

    const { result } = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    const added = await act(async () => result.current.toggle(BARBER_ID))

    expect(added).toStrictEqual({ ok: true, isFavorite: true })
    expect(result.current.isFavorite(BARBER_ID)).toBe(true)
  })

  it('401 на переключении отдаёт requiresSignIn, не меняя состояние', async () => {
    server.use(http.post('/api/v1/users/:userId/favorites/:barberProfileId', () => unauthorized()))

    const { result } = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    const toggled = await act(async () => result.current.toggle(BARBER_ID))

    expect(toggled).toStrictEqual({
      ok: false,
      message: 'Сессия истекла — войдите снова.',
      requiresSignIn: true,
    })
    expect(result.current.isFavorite(BARBER_ID)).toBe(false)
  })
})

/** Смена сессии: чужой кэш не показывается, новый пользователь читается заново. */
describe('useFavorites: смена пользователя', () => {
  it('сбрасывает список при выходе и читает заново при входе', async () => {
    const fetches = countRequests('/api/v1/users/me/favorites')

    server.use(
      http.get('/api/v1/users/me/favorites', () =>
        HttpResponse.json({ items: [favorite] })
      )
    )

    const { result, rerender } = renderHook(
      ({ userId }: { userId: string | null }) => useFavorites(userId),
      { initialProps: { userId: USER_ID as string | null } }
    )

    await waitFor(() => {
      expect(result.current.items).toHaveLength(1)
    })

    rerender({ userId: null })

    await waitFor(() => {
      expect(result.current.status).toBe('idle')
    })

    expect(result.current.items).toStrictEqual([])

    rerender({ userId: OTHER_USER_ID })

    await waitFor(() => {
      expect(result.current.items).toHaveLength(1)
    })

    expect(fetches()).toBe(2)
  })

  it('догоняет список после добавления с карточки барбера', async () => {
    let reads = 0

    server.use(
      http.get('/api/v1/users/me/favorites', () => {
        reads += 1

        return HttpResponse.json({
          items: reads === 1 ? [] : [favorite],
        })
      }),
      http.post('/api/v1/users/:userId/favorites/:barberProfileId', () =>
        new HttpResponse(null, { status: 204 })
      )
    )

    const profile = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(profile.result.current.status).toBe('ready')
    })

    await act(async () => profile.result.current.toggle(BARBER_ID))

    expect(profile.result.current.isFavorite(BARBER_ID)).toBe(true)

    // Кабинет монтируется позже и тихо догоняет полный список: DTO строки
    // клиент сам не собирает, поэтому имя и место появятся только из ответа.
    const cabinet = renderHook(() => useFavorites(USER_ID))

    await waitFor(() => {
      expect(cabinet.result.current.items).toStrictEqual([favorite])
    })

    expect(reads).toBe(2)
  })
})
