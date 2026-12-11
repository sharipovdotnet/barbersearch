import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'

import { ApiError, apiRequest, setUnauthorizedHandler } from '@/lib/api'
import { isSessionUser } from '@/lib/response-guards'
import { noContent, problemDetails, unauthorized } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

/** Гарантированный `ApiError` в тесте: иначе падаем с внятным сообщением. */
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

describe('apiRequest', () => {
  // Обработчик `401` — модульное состояние: без сброса тесты влияют друг на друга.
  afterEach(() => {
    setUnauthorizedHandler(null)
  })

  it('возвращает тело 200 как есть', async () => {
    server.use(
      http.get('/api/v1/thing', () =>
        HttpResponse.json({ id: '1', nested: { ok: true } })
      )
    )

    const body = await apiRequest<{ id: string; nested: { ok: boolean } }>(
      '/thing'
    )

    expect(body).toStrictEqual({ id: '1', nested: { ok: true } })
  })

  it('на 204 без тела отдаёт null', async () => {
    server.use(http.delete('/api/v1/thing', () => noContent()))

    await expect(apiRequest('/thing', { method: 'DELETE' })).resolves.toBeNull()
  })

  it('на 200 с невалидным JSON отдаёт null — документированное поведение readJson', async () => {
    server.use(
      http.get('/api/v1/broken', () =>
        new HttpResponse('<html>not json</html>', {
          status: 200,
          headers: { 'Content-Type': 'text/html' },
        })
      )
    )

    await expect(apiRequest('/broken')).resolves.toBeNull()
  })

  it('оборванное тело не прячет статус: 413 остаётся 413, а не сырым TypeError', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => ({
        ok: false,
        status: 413,
        text: () => Promise.reject(new TypeError('terminated')),
      }))
    )

    const error = await apiErrorOf(apiRequest('/upload', { method: 'POST' }))

    expect(error.status).toBe(413)
    expect(error.problem).toBeNull()
    expect(error.codes).toStrictEqual([])
  })

  it('отмену запроса не превращает в пустое тело', async () => {
    const abort = new DOMException('Aborted', 'AbortError')

    vi.stubGlobal(
      'fetch',
      vi.fn(async () => ({
        ok: false,
        status: 413,
        text: () => Promise.reject(abort),
      }))
    )

    await expect(apiRequest('/upload', { method: 'POST' })).rejects.toBe(abort)
  })

  it('превращает non-2xx ProblemDetails в ApiError с кодами и текстом detail', async () => {
    const problem = problemDetails(409, {
      detail: 'Barber already has a booking in this slot.',
      errorCodes: ['booking.overlap'],
    })

    server.use(
      http.post('/api/v1/bookings', () => HttpResponse.json(problem, { status: 409 }))
    )

    const error = await apiErrorOf(
      apiRequest('/bookings', { method: 'POST', body: '{}' })
    )

    expect(error.status).toBe(409)
    expect(error.problem).toStrictEqual(problem)
    expect(error.codes).toStrictEqual(['booking.overlap'])
    expect(error.hasCode('booking.overlap')).toBe(true)
    expect(error.hasCode('booking.unknown')).toBe(false)
    expect(error.message).toBe('Barber already has a booking in this slot.')
  })

  it('без detail отдаёт нейтральный русский текст', async () => {
    server.use(
      http.get('/api/v1/thing', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    const error = await apiErrorOf(apiRequest('/thing'))

    expect(error.status).toBe(500)
    expect(error.message).toBe('Запрос не выполнен.')
  })

  it('на HTML вместо ProblemDetails не доверяет телу: problem null, codes пусты', async () => {
    server.use(
      http.get('/api/v1/thing', () =>
        new HttpResponse('<html>500</html>', {
          status: 500,
          headers: { 'Content-Type': 'text/html' },
        })
      )
    )

    const error = await apiErrorOf(apiRequest('/thing'))

    expect(error.problem).toBeNull()
    expect(error.codes).toStrictEqual([])
    expect(error.message).toBe('Запрос не выполнен.')
  })

  it('на JSON-массив в теле ошибки не доверяет телу: problem null', async () => {
    server.use(
      http.get('/api/v1/thing', () =>
        HttpResponse.json([{ errorCodes: ['fake.code'] }], { status: 400 })
      )
    )

    const error = await apiErrorOf(apiRequest('/thing'))

    expect(error.problem).toBeNull()
    expect(error.codes).toStrictEqual([])
    expect(error.hasCode('fake.code')).toBe(false)
  })

  it('принимает расширение conflicts: массив визитов остаётся кодам и диалогу', async () => {
    const conflict = {
      id: '9e100000-0000-4000-8000-000000000031',
      startAt: '2026-11-20T09:00:00+00:00',
      endAt: '2026-11-20T09:30:00+00:00',
      timeZoneId: 'Asia/Yekaterinburg',
      customerName: 'Иван Петров',
      serviceName: 'Стрижка',
      status: 'Confirmed',
    }
    const problem = {
      ...problemDetails(409, { errorCodes: ['barberSchedule.conflict'] }),
      conflicts: [conflict],
    }

    server.use(
      http.put('/api/v1/schedule', () =>
        HttpResponse.json(problem, { status: 409 })
      )
    )

    const error = await apiErrorOf(
      apiRequest('/schedule', { method: 'PUT', body: '{}' })
    )

    expect(error.status).toBe(409)
    expect(error.problem?.conflicts).toStrictEqual([conflict])
    expect(error.hasCode('barberSchedule.conflict')).toBe(true)
  })

  it('не считает ProblemDetails битый conflicts: problem null, коды не читаются', async () => {
    // Без этой проверки «мусорный» JSON ошибки стал бы валидным ProblemDetails,
    // и диалог показал бы пустой список вместо общего текста (§10.9).
    const brokenBodies = [
      { conflicts: 'nope' },
      { conflicts: { items: [] } },
      { conflicts: [{ id: 'booking-1', customerName: 'Анна' }] },
      { conflicts: [null] },
    ]

    for (const broken of brokenBodies) {
      server.use(
        http.put('/api/v1/schedule', () =>
          HttpResponse.json(
            {
              ...problemDetails(409, {
                errorCodes: ['barberSchedule.conflict'],
              }),
              ...broken,
            },
            { status: 409 }
          )
        )
      )

      const error = await apiErrorOf(
        apiRequest('/schedule', { method: 'PUT', body: '{}' })
      )

      expect(error.status).toBe(409)
      expect(error.problem).toBeNull()
      expect(error.codes).toStrictEqual([])
    }
  })

  it('на недоступной сети отдаёт статус 0 и текст про связь', async () => {
    server.use(http.get('/api/v1/thing', () => HttpResponse.error()))

    const error = await apiErrorOf(apiRequest('/thing'))

    expect(error.status).toBe(0)
    expect(error.problem).toBeNull()
    expect(error.message).toBe('Нет связи с сервером.')
  })

  it('на непрошедшее validate тело отдаёт ApiError с фактическим статусом', async () => {
    server.use(
      http.post('/api/v1/thing', () =>
        HttpResponse.json({ id: 1 }, { status: 201 })
      )
    )

    const error = await apiErrorOf(
      apiRequest('/thing', { method: 'POST', body: '{}' }, { validate: isSessionUser })
    )

    expect(error.status).toBe(201)
    expect(error.problem).toBeNull()
    expect(error.codes).toStrictEqual([])
    expect(error.message).toBe('Сервер вернул неожиданный ответ.')
  })

  it('на 401 без зарегистрированного обработчика бросает ошибку без повтора', async () => {
    const requests = countRequests('/api/v1/bookings')

    server.use(http.get('/api/v1/bookings', () => unauthorized()))
    setUnauthorizedHandler(null)

    const error = await apiErrorOf(apiRequest('/bookings'))

    expect(error.status).toBe(401)
    expect(error.hasCode('auth.required')).toBe(true)
    expect(requests()).toBe(1)
  })

  it('после 401 с решением retry повторяет запрос ровно один раз и отдаёт успех', async () => {
    let attempts = 0

    server.use(
      http.get('/api/v1/bookings', () => {
        attempts += 1

        return attempts === 1
          ? unauthorized()
          : HttpResponse.json([{ id: 'booking-1' }])
      })
    )
    setUnauthorizedHandler(async () => ({ retry: true }))

    await expect(apiRequest('/bookings')).resolves.toStrictEqual([
      { id: 'booking-1' },
    ])
    expect(attempts).toBe(2)
  })

  it('после 401 с решением retry false сразу отдаёт исходную ошибку', async () => {
    const requests = countRequests('/api/v1/bookings')

    server.use(
      http.get('/api/v1/bookings', () =>
        HttpResponse.json(
          problemDetails(401, {
            detail: 'Session expired.',
            errorCodes: ['auth.required'],
          }),
          { status: 401 }
        )
      )
    )
    setUnauthorizedHandler(async () => ({ retry: false }))

    const error = await apiErrorOf(apiRequest('/bookings'))

    expect(error.status).toBe(401)
    expect(error.message).toBe('Session expired.')
    expect(requests()).toBe(1)
  })

  it('не продлевает сессию на 401 от /auth/*', async () => {
    const requests = countRequests('/api/v1/auth/me')
    let handlerCalls = 0

    server.use(http.get('/api/v1/auth/me', () => unauthorized()))
    setUnauthorizedHandler(async () => {
      handlerCalls += 1
      return { retry: true }
    })

    const error = await apiErrorOf(apiRequest('/auth/me'))

    expect(error.status).toBe(401)
    expect(handlerCalls).toBe(0)
    expect(requests()).toBe(1)
  })

  it('не продлевает сессию при retryOnUnauthorized: false', async () => {
    const requests = countRequests('/api/v1/bookings')
    let handlerCalls = 0

    server.use(http.get('/api/v1/bookings', () => unauthorized()))
    setUnauthorizedHandler(async () => {
      handlerCalls += 1
      return { retry: true }
    })

    const error = await apiErrorOf(
      apiRequest('/bookings', {}, { retryOnUnauthorized: false })
    )

    expect(error.status).toBe(401)
    expect(handlerCalls).toBe(0)
    expect(requests()).toBe(1)
  })
})

describe('apiRequest, заголовки тела', () => {
  it('для FormData не ставит JSON Content-Type: boundary выставляет браузер', async () => {
    let contentType: string | null = null
    let accept: string | null = null

    server.use(
      http.post('/api/v1/upload', ({ request }) => {
        contentType = request.headers.get('content-type')
        accept = request.headers.get('accept')

        return HttpResponse.json({ id: 'photo-1' }, { status: 201 })
      })
    )

    const form = new FormData()
    form.append('description', 'Работа')

    await expect(
      apiRequest('/upload', { method: 'POST', body: form })
    ).resolves.toStrictEqual({ id: 'photo-1' })

    expect(contentType).not.toBe('application/json')
    expect(contentType).toMatch(/^multipart\/form-data; boundary=/)
    expect(accept).toBe('application/json')
  })

  it('для обычного тела оставляет JSON Content-Type и Accept', async () => {
    let contentType: string | null = null
    let accept: string | null = null

    server.use(
      http.post('/api/v1/thing', ({ request }) => {
        contentType = request.headers.get('content-type')
        accept = request.headers.get('accept')

        return HttpResponse.json({ ok: true })
      })
    )

    await apiRequest('/thing', { method: 'POST', body: '{"a":1}' })

    expect(contentType).toBe('application/json')
    expect(accept).toBe('application/json')
  })
})

describe('apiRequest, версия API', () => {
  it('шлёт запрос на /api/v1: версия входит в URL, а не только в путь вызова', async () => {
    const urls: string[] = []

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: string) => {
        urls.push(input)

        return {
          ok: true,
          status: 200,
          text: () => Promise.resolve('{"ok":true}'),
        }
      })
    )

    await expect(apiRequest('/thing')).resolves.toStrictEqual({ ok: true })

    // Без сегмента версии запрос ушёл бы на устаревший префикс без `/v1`, за который
    // backend отвечает `Deprecation: true`, поэтому проверяется сам URL, переданный в fetch.
    expect(urls).toHaveLength(1)
    expect(urls[0]).toMatch(/^\/api\/v1\//)
  })
})
