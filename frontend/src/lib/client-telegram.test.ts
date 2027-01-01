import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  createClientTelegramLink,
  describeClientTelegramLinkError,
  describeClientTelegramLoadError,
  describeClientTelegramUnlinkError,
  fetchClientTelegramSettings,
  unlinkClientTelegram,
} from '@/lib/client-telegram'
import {
  clientTelegramLink,
  clientTelegramSettings,
  problemDetails,
} from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const SETTINGS_URL = '/api/v1/users/me/telegram'
const LINK_URL = '/api/v1/users/me/telegram/link'
const UNLINK_URL = '/api/v1/users/me/telegram/unlink'

function apiError(status: number, codes: string[] = []): ApiError {
  return new ApiError(
    status,
    problemDetails(status, { errorCodes: codes }),
    'Error.'
  )
}

describe('fetchClientTelegramSettings', () => {
  it('читает состояние привязки по контракту users/me/telegram', async () => {
    await expect(fetchClientTelegramSettings()).resolves.toStrictEqual(
      clientTelegramSettings
    )
  })

  it('отвергает ответ без обязательных полей', async () => {
    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json({
          ...clientTelegramSettings,
          notificationsEnabled: 'yes',
        })
      )
    )

    await expect(fetchClientTelegramSettings()).rejects.toMatchObject({
      status: 200,
      message: 'Сервер вернул неожиданный ответ.',
    })
  })

  it('пропускает 401 наверх как ApiError', async () => {
    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(
          problemDetails(401, { errorCodes: ['auth.required'] }),
          { status: 401 }
        )
      )
    )

    await expect(fetchClientTelegramSettings()).rejects.toMatchObject({
      status: 401,
    })
  })
})

describe('createClientTelegramLink', () => {
  it('POST-ит link с CSRF-заголовком и возвращает код, deep link и срок', async () => {
    let method = ''
    let path = ''
    let csrf: string | null = null

    server.use(
      http.post(LINK_URL, ({ request }) => {
        method = request.method
        path = new URL(request.url).pathname
        csrf = request.headers.get('x-csrf-token')

        return HttpResponse.json(clientTelegramLink)
      })
    )

    await expect(createClientTelegramLink()).resolves.toStrictEqual(
      clientTelegramLink
    )
    expect(method).toBe('POST')
    expect(path).toBe(LINK_URL)
    expect(csrf).toBe('csrf-token')
  })

  it('отвергает ответ с пустым deep link', async () => {
    server.use(
      http.post(LINK_URL, () =>
        HttpResponse.json({ ...clientTelegramLink, deepLink: '' })
      )
    )

    await expect(createClientTelegramLink()).rejects.toMatchObject({
      status: 200,
      message: 'Сервер вернул неожиданный ответ.',
    })
  })

  it('передаёт доменные коды 409 наверх без подмены сообщения', async () => {
    server.use(
      http.post(LINK_URL, () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['notification.telegram.alreadyLinked'],
          }),
          { status: 409 }
        )
      )
    )

    await expect(createClientTelegramLink()).rejects.toMatchObject({
      status: 409,
      codes: ['notification.telegram.alreadyLinked'],
    })
  })
})

describe('unlinkClientTelegram', () => {
  it('POST-ит unlink с CSRF-заголовком и принимает 204', async () => {
    let method = ''
    let path = ''
    let csrf: string | null = null

    server.use(
      http.post(UNLINK_URL, ({ request }) => {
        method = request.method
        path = new URL(request.url).pathname
        csrf = request.headers.get('x-csrf-token')

        return new HttpResponse(null, { status: 204 })
      })
    )

    await expect(unlinkClientTelegram()).resolves.toBeUndefined()
    expect(method).toBe('POST')
    expect(path).toBe(UNLINK_URL)
    expect(csrf).toBe('csrf-token')
  })
})

describe('describeClientTelegramLinkError', () => {
  it('объясняет уже привязанный чат по коду 409', () => {
    expect(
      describeClientTelegramLinkError(
        apiError(409, ['notification.telegram.alreadyLinked'])
      )
    ).toBe('Telegram уже подключён. Обновите страницу.')
  })

  it('объясняет выключенного на сервере бота по коду 409', () => {
    expect(
      describeClientTelegramLinkError(
        apiError(409, ['notification.telegram.notConfigured'])
      )
    ).toBe('Telegram не настроен на сервере.')
  })

  it('не говорит «только мастер» при 403', () => {
    const message = describeClientTelegramLinkError(apiError(403))

    expect(message).toBe(
      'Нет доступа к настройкам Telegram. Войдите снова.'
    )
    expect(message).not.toContain('мастер')
  })

  it('объясняет 429, 401 и сеть общими текстами', () => {
    expect(describeClientTelegramLinkError(apiError(429))).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(describeClientTelegramLinkError(apiError(401))).toBe(
      'Сессия истекла — войдите снова.'
    )
    expect(
      describeClientTelegramLinkError(new ApiError(0, null, 'Network'))
    ).toBe(
      'Нет связи с сервером. Проверьте подключение и повторите попытку.'
    )
  })

  it('оставляет неизвестную ошибку общим русским фолбэком', () => {
    expect(describeClientTelegramLinkError(apiError(500))).toBe(
      'Не удалось подключить Telegram.'
    )
    expect(describeClientTelegramLinkError(new Error('boom'))).toBe(
      'Не удалось подключить Telegram.'
    )
  })
})

describe('describeClientTelegramUnlinkError', () => {
  it('объясняет 403, 401 и 429', () => {
    expect(describeClientTelegramUnlinkError(apiError(403))).toBe(
      'Нет доступа к настройкам Telegram. Войдите снова.'
    )
    expect(describeClientTelegramUnlinkError(apiError(401))).toBe(
      'Сессия истекла — войдите снова.'
    )
    expect(describeClientTelegramUnlinkError(apiError(429))).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
  })

  it('оставляет неизвестную ошибку своим фолбэком', () => {
    expect(describeClientTelegramUnlinkError(apiError(500))).toBe(
      'Не удалось отключить Telegram.'
    )
  })
})

describe('describeClientTelegramLoadError', () => {
  it('объясняет 401, 403 и 429', () => {
    expect(describeClientTelegramLoadError(apiError(401))).toBe(
      'Сессия истекла — войдите снова.'
    )
    expect(describeClientTelegramLoadError(apiError(403))).toBe(
      'Нет доступа к настройкам Telegram. Войдите снова.'
    )
    expect(describeClientTelegramLoadError(apiError(429))).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
  })

  it('оставляет неизвестную ошибку фолбэком загрузки', () => {
    expect(describeClientTelegramLoadError(apiError(500))).toBe(
      'Не удалось загрузить настройки Telegram.'
    )
    expect(describeClientTelegramLoadError(new Error('boom'))).toBe(
      'Не удалось загрузить настройки Telegram.'
    )
  })
})
