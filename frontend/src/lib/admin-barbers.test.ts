import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import {
  hideBarberFromSearch,
  returnBarberToSearch,
} from '@/lib/admin-barbers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

/**
 * «Скрыть из поиска» и «Вернуть в поиск» — это выключение и включение профиля.
 *
 * Сервер трактует `DELETE .../activation` как выключение (`IsActive = false`),
 * а `POST` — как включение. Перепутанные методы делают действие наоборот,
 * поэтому тест проверяет и метод, и CSRF-обвязку мутации.
 */

const BARBER_ID = '11111111-1111-4111-8111-111111111111'
const ACTIVATION_URL = `/api/v1/barber-profiles/${BARBER_ID}/activation`

type CapturedMutation = {
  method: string
  path: string
  csrfToken: string | null
}

/**
 * Перехватывает оба метода на одном адресе и складывает запросы.
 *
 * Регистрируются оба, чтобы неверный метод не упал на «незамоканном запросе»,
 * а был виден в `calls`: тест должен показать именно подмену `DELETE`/`POST`.
 */
function captureActivation(): CapturedMutation[] {
  const calls: CapturedMutation[] = []

  const capture = ({ request }: { request: Request }) => {
    calls.push({
      method: request.method,
      path: new URL(request.url).pathname,
      csrfToken: request.headers.get('X-CSRF-TOKEN'),
    })

    return new HttpResponse(null, { status: 204 })
  }

  server.use(http.post(ACTIVATION_URL, capture), http.delete(ACTIVATION_URL, capture))

  return calls
}

describe('hideBarberFromSearch', () => {
  it('скрывает профиль DELETE-запросом с CSRF-заголовком', async () => {
    const csrfCalls = countRequests('/api/v1/auth/csrf')
    const calls = captureActivation()

    await expect(hideBarberFromSearch(BARBER_ID)).resolves.toBeUndefined()

    expect(calls).toStrictEqual([
      {
        method: 'DELETE',
        path: ACTIVATION_URL,
        csrfToken: 'csrf-token',
      },
    ])
    expect(csrfCalls()).toBe(1)
  })
})

describe('returnBarberToSearch', () => {
  it('возвращает профиль POST-запросом на тот же адрес', async () => {
    const csrfCalls = countRequests('/api/v1/auth/csrf')
    const calls = captureActivation()

    await expect(returnBarberToSearch(BARBER_ID)).resolves.toBeUndefined()

    expect(calls).toStrictEqual([
      {
        method: 'POST',
        path: ACTIVATION_URL,
        csrfToken: 'csrf-token',
      },
    ])
    expect(csrfCalls()).toBe(1)
  })
})
