import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import { RegisterPage } from '@/pages/register-page'

/**
 * `/register`: клиентский сценарий остаётся прежним, а `?master=1` переключает
 * копию, ссылки и возврат после входа на заявку мастера.
 */

const CUSTOMER: SessionUser = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'client@barbersearch.test',
  role: 'Customer',
  barberProfileId: null,
  isEmailVerified: true,
}

const BARBER: SessionUser = {
  ...CUSTOMER,
  role: 'Barber',
  barberProfileId: '22222222-2222-4222-8222-222222222222',
}

const ADMIN: SessionUser = { ...CUSTOMER, role: 'Admin' }

function sessionValue(
  status: SessionContextValue['status'],
  user: SessionContextValue['user']
): SessionContextValue {
  return {
    status,
    user,
    signIn: async () => CUSTOMER,
    signOut: async () => {},
    retrySession: () => {},
  }
}

function renderPage(
  path: string,
  status: SessionContextValue['status'] = 'anonymous',
  user: SessionContextValue['user'] = null
) {
  window.history.replaceState(null, '', path)

  return render(
    <SessionContext.Provider value={sessionValue(status, user)}>
      <RegisterPage />
    </SessionContext.Provider>
  )
}

describe('RegisterPage', () => {
  it('без мастер-флага сохраняет клиентскую копию и прежний title', () => {
    renderPage('/register')

    expect(document.title).toBe('Регистрация — Klipp')
    expect(
      screen.getByRole('heading', { name: 'Регистрация', level: 1 })
    ).toBeInTheDocument()
    expect(
      screen.getByText('Создайте аккаунт, чтобы записываться к мастерам.')
    ).toBeInTheDocument()
  })

  it('с ?master=1 показывает регистрацию мастера и объясняет следующий шаг', () => {
    renderPage('/register?master=1')

    expect(document.title).toBe('Регистрация мастера — Klipp')
    expect(
      screen.getByRole('heading', {
        name: 'Регистрация мастера',
        level: 1,
      })
    ).toBeInTheDocument()
    expect(
      screen.getByText(
        'Создайте аккаунт Klipp, чтобы подать заявку мастера. После регистрации сразу откроется анкета, а после проверки — кабинет мастера.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Зарегистрироваться' })
    ).toBeInTheDocument()
  })

  it('в мастер-режиме вход в диалоге ведёт на заявку и сохраняет мастер-регистрацию', async () => {
    const user = userEvent.setup()

    renderPage('/register?master=1')

    await user.click(screen.getByRole('button', { name: 'Войти' }))

    const dialog = await screen.findByRole('dialog')
    expect(
      within(dialog).getByText('Войдите, чтобы подать заявку мастера.')
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('link', { name: 'Зарегистрироваться' })
    ).toHaveAttribute('href', '/register?master=1')

    await user.type(within(dialog).getByLabelText('Email'), CUSTOMER.email)
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(within(dialog).getByRole('button', { name: 'Войти' }))

    await waitFor(() => {
      expect(window.location.pathname).toBe('/become-a-barber')
    })
  })

  it('без мастер-флага диалог входа ведёт в клиентский кабинет и на /register', async () => {
    const user = userEvent.setup()

    renderPage('/register')

    await user.click(screen.getByRole('button', { name: 'Войти' }))

    const dialog = await screen.findByRole('dialog')
    expect(
      within(dialog).getByText(
        'Войдите, чтобы записываться к мастерам и управлять бронированиями.'
      )
    ).toBeInTheDocument()
    expect(
      within(dialog).getByRole('link', { name: 'Зарегистрироваться' })
    ).toHaveAttribute('href', '/register')

    await user.type(within(dialog).getByLabelText('Email'), CUSTOMER.email)
    await user.type(within(dialog).getByLabelText('Пароль'), 'secret-pass')
    await user.click(within(dialog).getByRole('button', { name: 'Войти' }))

    await waitFor(() => {
      expect(window.location.pathname).toBe('/account')
    })
  })

  it('вошедшему клиенту в мастер-режиме предлагает продолжить заявку мастера', async () => {
    const user = userEvent.setup()

    renderPage('/register?master=1', 'authenticated', CUSTOMER)

    expect(
      screen.getByText(
        'Вы уже вошли. Продолжите заявку мастера — создавать второй аккаунт не нужно.'
      )
    ).toBeInTheDocument()

    await user.click(
      screen.getByRole('button', { name: 'Продолжить заявку мастера' })
    )

    await waitFor(() => {
      expect(window.location.pathname).toBe('/become-a-barber')
    })
  })

  it('вошедшему клиенту без мастер-флага оставляет «Мои записи»', async () => {
    const user = userEvent.setup()

    renderPage('/register', 'authenticated', CUSTOMER)

    await user.click(screen.getByRole('button', { name: 'Мои записи' }))

    await waitFor(() => {
      expect(window.location.pathname).toBe('/account')
    })
  })

  it.each([
    { role: 'Barber', user: BARBER, actionLabel: 'Кабинет мастера' },
    { role: 'Admin', user: ADMIN, actionLabel: 'Администрирование' },
  ])(
    'мастер-режим сохраняет раздел роли $role',
    ({ user, actionLabel }) => {
      renderPage('/register?master=1', 'authenticated', user)

      expect(
        screen.getByRole('button', { name: actionLabel })
      ).toBeInTheDocument()
    }
  )
})
