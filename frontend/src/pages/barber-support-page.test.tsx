import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import { BarberSupportPage } from '@/pages/barber-support-page'
import { countRequests } from '@/test/msw/requests'

/**
 * Поддержка в кабинете мастера: те же гейты, что у остальных разделов кабинета,
 * свой `h1` и тот же чат `SupportChat`, что у клиента. Пока сессия, роль и профиль
 * не проверены, запрос активного обращения не уходит.
 */

const ENDPOINT = '/api/v1/support/active'
const PROFILE_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'

const BARBER = {
  id: '33333333-3333-4333-8333-333333333333',
  email: 'barber@barbersearch.test',
  role: 'Barber',
  barberProfileId: PROFILE_ID,
  isEmailVerified: true,
} as const

function sessionValue(
  status: SessionContextValue['status'],
  user: SessionContextValue['user']
): SessionContextValue {
  return {
    status,
    user,
    signIn: async () => BARBER,
    signOut: async () => {},
    retrySession: () => {},
  }
}

function renderPage(
  status: SessionContextValue['status'] = 'authenticated',
  user: SessionContextValue['user'] = BARBER
) {
  return render(
    <SessionContext.Provider value={sessionValue(status, user)}>
      <BarberSupportPage />
    </SessionContext.Provider>
  )
}

beforeEach(() => {
  window.history.replaceState(null, '', '/barber/support')
  document.title = ''
})

describe('BarberSupportPage: гейты', () => {
  it('загрузка сессии: скелетон, статус и ноль запросов поддержки', () => {
    const requests = countRequests(ENDPOINT)

    const { container } = renderPage('loading', null)

    expect(screen.getByRole('status')).toHaveTextContent(
      'Загружаем поддержку…'
    )
    expect(container.querySelector('[aria-busy="true"]')).not.toBeNull()
    expect(requests()).toBe(0)
  })

  it('недоступная сессия показывает свой гейт без запросов', () => {
    const requests = countRequests(ENDPOINT)

    renderPage('unavailable', null)

    expect(screen.getByText('Не удалось проверить сессию')).toBeInTheDocument()
    expect(requests()).toBe(0)
  })

  it('аноним видит гейт входа и не запрашивает переписку', () => {
    const requests = countRequests(ENDPOINT)

    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы открыть поддержку')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Чат с поддержкой доступен после входа. Вход по email и паролю.'
      )
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(requests()).toBe(0)
  })

  it('после входа аноним возвращается на /barber/support', async () => {
    const user = userEvent.setup()

    window.history.replaceState(null, '', '/')

    renderPage('anonymous', null)

    await user.click(screen.getByRole('button', { name: 'Войти' }))

    const dialog = await screen.findByRole('dialog')

    await user.type(
      within(dialog).getByLabelText('Email'),
      'barber@barbersearch.test'
    )
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(within(dialog).getByRole('button', { name: 'Войти' }))

    await waitFor(() => {
      expect(window.location.pathname).toBe('/barber/support')
    })
  })

  it('клиент видит гейт роли без запросов', () => {
    const requests = countRequests(ENDPOINT)

    renderPage('authenticated', {
      ...BARBER,
      role: 'Customer',
      barberProfileId: null,
    })

    expect(screen.getByText('Это кабинет мастера')).toBeInTheDocument()
    expect(requests()).toBe(0)
  })

  it('барбер без профиля видит свой гейт без запросов', () => {
    const requests = countRequests(ENDPOINT)

    renderPage('authenticated', { ...BARBER, barberProfileId: null })

    expect(screen.getByText('Профиль ещё не создан')).toBeInTheDocument()
    expect(requests()).toBe(0)
  })
})

describe('BarberSupportPage: готовый экран', () => {
  it('показывает заголовок, подпись, активный пункт навигации и чат поддержки', async () => {
    renderPage()

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Поддержка' })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Опишите вопрос — поддержка ответит здесь. Переписка сохранится.'
      )
    ).toBeInTheDocument()

    const nav = screen.getByRole('navigation', {
      name: 'Разделы кабинета мастера',
    })
    const link = within(nav).getByRole('link', { name: 'Поддержка' })

    expect(link).toHaveAttribute('href', '/barber/support')
    expect(link).toHaveAttribute('aria-current', 'page')

    expect(
      await screen.findByRole('radio', { name: 'Оплата' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('heading', { name: 'Чат с поддержкой', level: 2 })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('textbox', { name: 'Ваше сообщение' })
    ).toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Поддержка — Klipp')
    })
  })
})
