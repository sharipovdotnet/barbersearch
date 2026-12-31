import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'

import { SiteFooter } from '@/components/site-footer'
import { BECOME_A_BARBER_PATH } from '@/lib/barber-request-path'

/**
 * Подвал несёт правовую ссылку: Политика должна открываться с любой страницы.
 */
describe('SiteFooter', () => {
  beforeEach(() => {
    window.history.replaceState(null, '', '/')
  })

  it('ссылается на Политику', () => {
    render(<SiteFooter />)

    expect(
      screen.getByRole('navigation', { name: 'Правовая информация' })
    ).toBeInTheDocument()
    expect(
      screen.getByRole('link', { name: 'Политика обработки данных' })
    ).toHaveAttribute('href', '/privacy')
  })

  it('ведёт в Политику без якоря', async () => {
    const user = userEvent.setup()

    render(<SiteFooter />)
    await user.click(
      screen.getByRole('link', { name: 'Политика обработки данных' })
    )

    expect(window.location.pathname).toBe('/privacy')
    expect(window.location.hash).toBe('')
  })
})

/**
 * «Принимайте клиентов» — вход для публичного посетителя. В личных зонах и на самой
 * заявке ссылка либо ведёт в чужую роль, либо дублирует открытый экран, поэтому
 * её там нет. Публичные страницы — витрина, карточка мастера, Политика — её
 * показывают.
 */
describe('SiteFooter, ссылка для мастеров', () => {
  beforeEach(() => {
    window.history.replaceState(null, '', '/')
  })

  afterEach(() => {
    window.history.replaceState(null, '', '/')
  })

  it.each(['/', '/barbers/22222222-2222-4222-8222-222222222222', '/privacy'])(
    'показывает на публичной странице %s',
    (pathname) => {
      window.history.replaceState(null, '', pathname)

      render(<SiteFooter />)

      expect(
        screen.getByRole('link', { name: 'Принимайте клиентов' })
      ).toHaveAttribute('href', BECOME_A_BARBER_PATH)
    }
  )

  it.each([
    '/account',
    '/account/favorites',
    '/account/reviews',
    '/account/profile',
    '/account/messages',
    '/account/messages/support',
    '/account/security',
    '/barber',
    '/barber/schedule',
    '/barber/salons',
    '/barber/profile',
    '/barber/statistics',
    '/barber/onboarding',
    '/barber/import',
    '/barber/notifications',
    '/barber/support',
    '/admin',
    '/admin/photos',
    '/become-a-barber',
  ])('скрывает в личной зоне %s', (pathname) => {
    window.history.replaceState(null, '', pathname)

    render(<SiteFooter />)

    expect(
      screen.queryByRole('link', { name: 'Принимайте клиентов' })
    ).not.toBeInTheDocument()
  })

  it('ведёт в заявку и прячется на ней же', async () => {
    const user = userEvent.setup()

    render(<SiteFooter />)
    await user.click(screen.getByRole('link', { name: 'Принимайте клиентов' }))

    expect(window.location.pathname).toBe(BECOME_A_BARBER_PATH)
    expect(
      screen.queryByRole('link', { name: 'Принимайте клиентов' })
    ).not.toBeInTheDocument()
  })
})
