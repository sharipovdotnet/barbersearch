import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import { BarberStatisticsPage } from '@/pages/barber-statistics-page'
import { countRequests } from '@/test/msw/requests'

/**
 * Страница статистики мастера: те же гейты, что у профиля и салонов, свой `h1`,
 * подпись и пункт навигации. Пока сессия, роль и профиль не проверены, запрос
 * статистики не уходит.
 */

const ENDPOINT = '/api/v1/barber/statistics'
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
      <BarberStatisticsPage />
    </SessionContext.Provider>
  )
}

beforeEach(() => {
  window.history.replaceState(null, '', '/barber/statistics')
  document.title = ''
})

describe('BarberStatisticsPage: гейты', () => {
  it('загрузка сессии: скелетон, статус и ноль запросов статистики', () => {
    const requests = countRequests(ENDPOINT)

    const { container } = renderPage('loading', null)

    expect(screen.getByRole('status')).toHaveTextContent(
      'Загружаем статистику…'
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

  it('аноним видит гейт входа и не запрашивает статистику', () => {
    const requests = countRequests(ENDPOINT)

    renderPage('anonymous', null)

    expect(
      screen.getByText('Войдите, чтобы увидеть статистику')
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Войдите, чтобы видеть визиты, оборот, клиентов и услуги.'
      )
    ).toBeInTheDocument()
    expect(requests()).toBe(0)
  })

  it('после входа аноним возвращается на /barber/statistics', async () => {
    const user = userEvent.setup()

    // Уходим с целевого адреса, чтобы переход после входа был наблюдаем.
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
      expect(window.location.pathname).toBe('/barber/statistics')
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

describe('BarberStatisticsPage: готовый экран', () => {
  it('показывает заголовок, подпись, активный пункт навигации и данные', async () => {
    renderPage()

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Статистика' })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Как идут дела за период: визиты, деньги, клиенты и услуги.'
      )
    ).toBeInTheDocument()

    const nav = screen.getByRole('navigation', {
      name: 'Разделы кабинета мастера',
    })
    const link = within(nav).getByRole('link', { name: 'Статистика' })

    expect(link).toHaveAttribute('href', '/barber/statistics')
    expect(link).toHaveAttribute('aria-current', 'page')

    expect(await screen.findByText('47 визитов')).toBeInTheDocument()

    await waitFor(() => {
      expect(document.title).toBe('Статистика — Hairo')
    })
  })
})
