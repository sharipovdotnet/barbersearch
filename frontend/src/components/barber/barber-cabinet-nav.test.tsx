import { render, screen, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { BarberCabinetNav } from '@/components/barber/barber-cabinet-nav'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '33333333-3333-4333-8333-333333333333'

const SECTIONS = [
  ['Записи', '/barber'],
  ['Статистика', '/barber/statistics'],
  ['Расписание', '/barber/schedule'],
  ['Салоны', '/barber/salons'],
  ['Профиль', '/barber/profile'],
  ['Поддержка', '/barber/support'],
] as const

/**
 * Навигация кабинета мастера: шесть разделов, «Поддержка» с бейджем
 * непрочитанных и сетка 3×2 на узком экране.
 */

function renderNav(active: 'bookings' | 'support' = 'bookings') {
  return render(<BarberCabinetNav active={active} userId={USER_ID} />)
}

function nav(): HTMLElement {
  return screen.getByRole('navigation', {
    name: 'Разделы кабинета мастера',
  })
}

describe('BarberCabinetNav', () => {
  it('показывает шесть разделов с точными адресами и метками', () => {
    renderNav()

    const links = within(nav()).getAllByRole('link')

    expect(links).toHaveLength(SECTIONS.length)

    for (const [index, [label, href]] of SECTIONS.entries()) {
      expect(links[index]).toHaveAccessibleName(label)
      expect(links[index]).toHaveAttribute('href', href)
    }
  })

  it('держит ячейки 44 px и сетку 3 колонки на узком экране', () => {
    renderNav()

    const list = nav().querySelector('ul')

    expect(list).toHaveClass('grid-cols-3')

    for (const link of within(nav()).getAllByRole('link')) {
      expect(link).toHaveClass('h-11')
    }
  })

  it('помечает «Поддержку» текущим разделом', () => {
    renderNav('support')

    expect(
      within(nav()).getByRole('link', { name: 'Поддержка' })
    ).toHaveAttribute('aria-current', 'page')
    expect(
      within(nav()).getByRole('link', { name: 'Записи' })
    ).not.toHaveAttribute('aria-current')
  })

  it('показывает число непрочитанных и точный счётчик в доступном имени', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 3 })
      )
    )

    renderNav()

    const link = await screen.findByRole('link', {
      name: 'Поддержка, непрочитанных: 3',
    })

    expect(within(link).getByText('3')).toBeInTheDocument()
  })

  it('при числе больше 99 показывает «99+», а имя хранит точное число', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 150 })
      )
    )

    renderNav()

    const link = await screen.findByRole('link', {
      name: 'Поддержка, непрочитанных: 150',
    })

    expect(within(link).getByText('99+')).toBeInTheDocument()
  })

  it('при ошибке счётчика скрывает бейдж и оставляет «Поддержку»', async () => {
    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    renderNav()

    const link = await screen.findByRole('link', { name: 'Поддержка' })

    expect(link).toHaveAccessibleName('Поддержка')
    expect(within(link).queryByText('99+')).not.toBeInTheDocument()
  })
})
