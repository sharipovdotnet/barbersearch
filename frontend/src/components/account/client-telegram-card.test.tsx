import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { ClientTelegramCard } from '@/components/account/client-telegram-card'
import type { ClientTelegramSettings } from '@/lib/client-telegram'
import {
  clientTelegramLink,
  clientTelegramSettings,
  noContent,
  problemDetails,
  unauthorized,
} from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const SETTINGS_URL = '/api/v1/users/me/telegram'
const LINK_URL = '/api/v1/users/me/telegram/link'
const UNLINK_URL = '/api/v1/users/me/telegram/unlink'

function settings(
  overrides: Partial<ClientTelegramSettings> = {}
): ClientTelegramSettings {
  return { ...clientTelegramSettings, ...overrides }
}

function linked(
  overrides: Partial<ClientTelegramSettings> = {}
): ClientTelegramSettings {
  return settings({
    telegramLinked: true,
    telegramLinkedAt: '2026-11-07T09:00:00Z',
    ...overrides,
  })
}

function errorResponse(status: number, code?: string) {
  return HttpResponse.json(
    problemDetails(status, { errorCodes: code ? [code] : [] }),
    { status }
  )
}

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((next) => {
    resolve = next
  })

  return { promise, resolve }
}

describe('ClientTelegramCard: загрузка', () => {
  it('показывает скелетон, пока GET не ответил, и затем — «не подключён»', async () => {
    const gate = deferred<Response>()

    server.use(http.get(SETTINGS_URL, () => gate.promise))

    render(<ClientTelegramCard />)

    expect(
      screen.getByRole('heading', { name: 'Уведомления в Telegram' })
    ).toBeInTheDocument()
    expect(
      screen.getByText('Загружаем настройки Telegram…')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'В сообщении — время, услуга, салон и мастер. Телефон, заметки и причина отмены не отправляются.'
      )
    ).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Подключить' })
    ).not.toBeInTheDocument()

    gate.resolve(HttpResponse.json(clientTelegramSettings))

    expect(await screen.findByText('не подключён')).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Подключить' })
    ).toBeEnabled()
    expect(
      screen.queryByText('Загружаем настройки Telegram…')
    ).not.toBeInTheDocument()
  })

  it('при ошибке загрузки показывает alert и перечитывает GET по «Повторить»', async () => {
    const user = userEvent.setup()
    const calls = countRequests(SETTINGS_URL)
    let failures = 1

    server.use(
      http.get(SETTINGS_URL, () => {
        if (failures > 0) {
          failures -= 1

          return errorResponse(500)
        }

        return HttpResponse.json(clientTelegramSettings)
      })
    )

    render(<ClientTelegramCard />)

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось загрузить настройки Telegram.'
    )

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(
      await screen.findByRole('button', { name: 'Подключить' })
    ).toBeEnabled()
    expect(calls()).toBe(2)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('401 при загрузке показывает истёкшую сессию', async () => {
    server.use(http.get(SETTINGS_URL, () => unauthorized()))

    render(<ClientTelegramCard />)

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Сессия истекла — войдите снова.'
    )
    expect(
      screen.getByRole('button', { name: 'Повторить' })
    ).toBeInTheDocument()
  })
})

describe('ClientTelegramCard: доступность канала', () => {
  it('без настроенного бота показывает предупреждение и выключает «Подключить»', async () => {
    const linkCalls = countRequests(LINK_URL)

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(settings({ botConfigured: false }))
      )
    )

    render(<ClientTelegramCard />)

    expect(
      await screen.findByText('Telegram не настроен на сервере.')
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Подключить' })
    ).toBeDisabled()
    expect(linkCalls()).toBe(0)
  })

  it('при выключенном канале показывает уведомление и выключает «Подключить»', async () => {
    const linkCalls = countRequests(LINK_URL)

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(settings({ notificationsEnabled: false }))
      )
    )

    render(<ClientTelegramCard />)

    expect(
      await screen.findByText('Уведомления в Telegram временно отключены.')
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Подключить' })
    ).toBeDisabled()
    expect(linkCalls()).toBe(0)
  })

  it('оба ограничения показаны одновременно', async () => {
    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(
          settings({ botConfigured: false, notificationsEnabled: false })
        )
      )
    )

    render(<ClientTelegramCard />)

    expect(
      await screen.findByText('Telegram не настроен на сервере.')
    ).toBeInTheDocument()
    expect(
      screen.getByText('Уведомления в Telegram временно отключены.')
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Подключить' })
    ).toBeDisabled()
  })

  it('при привязанном чате и без бота «Отключить» остаётся доступной', async () => {
    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(linked({ botConfigured: false }))
      )
    )

    render(<ClientTelegramCard />)

    expect(
      await screen.findByText('Telegram не настроен на сервере.')
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Отключить' })).toBeEnabled()
    expect(
      screen.queryByRole('button', { name: 'Подключить' })
    ).not.toBeInTheDocument()
  })
})

describe('ClientTelegramCard: привязка', () => {
  it('«Подключить» получает код и показывает код, deep link, «Открыть Telegram» и «Проверить»', async () => {
    const user = userEvent.setup()
    const linkCalls = countRequests(LINK_URL)

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () => HttpResponse.json(clientTelegramLink))
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    expect(
      await screen.findByText(clientTelegramLink.code)
    ).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(
      'Код готов. Откройте Telegram и нажмите «Запустить».'
    )

    const anchor = screen.getByRole('link', { name: 'Открыть Telegram' })

    expect(anchor).toHaveAttribute('href', clientTelegramLink.deepLink)
    expect(anchor).toHaveAttribute('target', '_blank')
    expect(anchor).toHaveAttribute('rel', 'noreferrer noopener')
    expect(
      screen.getByRole('button', { name: 'Проверить' })
    ).toBeInTheDocument()
    expect(linkCalls()).toBe(1)
  })

  it('во время выдачи кода кнопка занята и показывает спиннер', async () => {
    const user = userEvent.setup()
    const gate = deferred<Response>()

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () => gate.promise)
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    const pending = screen.getByRole('button', { name: 'Подключить' })

    expect(pending).toBeDisabled()
    expect(pending).toHaveAttribute('aria-busy', 'true')
    expect(pending.querySelector('svg')).toHaveAttribute(
      'aria-hidden',
      'true'
    )

    gate.resolve(HttpResponse.json(clientTelegramLink))

    expect(
      await screen.findByText(clientTelegramLink.code)
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Подключить' })).toBeEnabled()
  })

  it('«Проверить» перечитывает GET и после привязки скрывает код', async () => {
    const user = userEvent.setup()
    let linkedNow = false
    let settingsCalls = 0

    server.use(
      http.get(SETTINGS_URL, () => {
        settingsCalls += 1

        return HttpResponse.json(linkedNow ? linked() : clientTelegramSettings)
      }),
      http.post(LINK_URL, () => {
        linkedNow = true

        return HttpResponse.json(clientTelegramLink)
      })
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )
    await screen.findByText(clientTelegramLink.code)
    await user.click(screen.getByRole('button', { name: 'Проверить' }))

    expect(await screen.findByText('Подключён')).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(
      'Telegram подключён.'
    )
    expect(
      screen.queryByText(clientTelegramLink.code)
    ).not.toBeInTheDocument()
    expect(settingsCalls).toBe(2)
  })

  it('409 alreadyLinked объясняет, что чат уже привязан, и не показывает код', async () => {
    const user = userEvent.setup()

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () =>
        errorResponse(409, 'notification.telegram.alreadyLinked')
      )
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Telegram уже подключён. Обновите страницу.'
    )
    expect(
      screen.queryByRole('link', { name: 'Открыть Telegram' })
    ).not.toBeInTheDocument()
  })

  it('409 notConfigured объясняет, что бот не настроен', async () => {
    const user = userEvent.setup()

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () =>
        errorResponse(409, 'notification.telegram.notConfigured')
      )
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Telegram не настроен на сервере.'
    )
    expect(
      screen.queryByRole('link', { name: 'Открыть Telegram' })
    ).not.toBeInTheDocument()
  })

  it('401 при выдаче кода показывает истёкшую сессию', async () => {
    const user = userEvent.setup()

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () => errorResponse(401))
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Сессия истекла — войдите снова.'
    )
  })

  it('403 при выдаче кода не говорит про мастера', async () => {
    const user = userEvent.setup()
    let alert = ''

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () => errorResponse(403))
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    alert = (await screen.findByRole('alert')).textContent ?? ''

    expect(alert).toBe(
      'Нет доступа к настройкам Telegram. Войдите снова.'
    )
    expect(alert).not.toContain('мастер')
  })

  it('429 при выдаче кода просит подождать минуту', async () => {
    const user = userEvent.setup()

    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json(clientTelegramSettings)
      ),
      http.post(LINK_URL, () => errorResponse(429))
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Подключить' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
  })
})

describe('ClientTelegramCard: отвязка', () => {
  it('показывает дату подключения и отвязывает чат, перечитывая GET', async () => {
    const user = userEvent.setup()
    let linkedNow = true
    let unlinkCalls = 0
    let settingsCalls = 0

    server.use(
      http.get(SETTINGS_URL, () => {
        settingsCalls += 1

        return HttpResponse.json(linkedNow ? linked() : clientTelegramSettings)
      }),
      http.post(UNLINK_URL, () => {
        unlinkCalls += 1
        linkedNow = false

        return noContent()
      })
    )

    render(<ClientTelegramCard />)

    expect(await screen.findByText('Подключён')).toBeInTheDocument()
    expect(screen.getByText(/^Подключён /)).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Отключить' }))

    expect(await screen.findByText('не подключён')).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(
      'Telegram отключён.'
    )
    expect(
      screen.getByRole('button', { name: 'Подключить' })
    ).toBeEnabled()
    expect(unlinkCalls).toBe(1)
    expect(settingsCalls).toBe(2)
  })

  it('ошибка отвязки оставляет чат подключённым', async () => {
    const user = userEvent.setup()

    server.use(
      http.get(SETTINGS_URL, () => HttpResponse.json(linked())),
      http.post(UNLINK_URL, () => errorResponse(500))
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Отключить' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось отключить Telegram.'
    )
    expect(screen.getByText('Подключён')).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Отключить' })
    ).toBeEnabled()
  })

  it('ошибка перечитывания после отвязки показывает баннер и «Повторить»', async () => {
    const user = userEvent.setup()
    let reads = 0

    server.use(
      http.get(SETTINGS_URL, () => {
        reads += 1

        if (reads === 1) {
          return HttpResponse.json(linked())
        }

        if (reads === 2) {
          return errorResponse(500)
        }

        return HttpResponse.json(clientTelegramSettings)
      }),
      http.post(UNLINK_URL, () => noContent())
    )

    render(<ClientTelegramCard />)

    await user.click(
      await screen.findByRole('button', { name: 'Отключить' })
    )

    expect(
      await screen.findByText('Не удалось загрузить настройки Telegram.')
    ).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent(
      'Telegram отключён.'
    )

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(await screen.findByText('не подключён')).toBeInTheDocument()
    expect(
      screen.queryByText('Не удалось загрузить настройки Telegram.')
    ).not.toBeInTheDocument()
  })

  it('не показывает chatId, даже если сервер прислал лишнее поле', async () => {
    server.use(
      http.get(SETTINGS_URL, () =>
        HttpResponse.json({ ...linked(), chatId: '123456789' })
      )
    )

    render(<ClientTelegramCard />)

    expect(await screen.findByText('Подключён')).toBeInTheDocument()
    expect(document.body.textContent).not.toContain('123456789')
  })
})
