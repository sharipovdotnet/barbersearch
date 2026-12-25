import { render, screen } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { SessionUser } from '@/lib/auth'
import type { BarberSearchItem } from '@/lib/barber-search'
import { HomePage } from '@/pages/home-page'
import { server } from '@/test/msw/server'

const OWN_BARBER_ID = '33333333-3333-4333-8333-333333333333'

const OTHER_ITEM: BarberSearchItem = {
  id: '22222222-2222-4222-8222-222222222222',
  displayName: 'Алексей Смирнов',
  grade: 'SeniorBarber',
  yearsOfExperience: 8,
  languages: ['Ru'],
  rating: null,
  reviewsCount: 0,
  isVerified: true,
  primarySalonId: null,
  primarySalonName: null,
  primaryPlaceKind: null,
  city: null,
  additionalServices: [],
  avatarUrl: null,
}

/** Своя карточка мастера: id совпадает с `barberProfileId` сессии. */
const OWN_ITEM: BarberSearchItem = {
  ...OTHER_ITEM,
  id: OWN_BARBER_ID,
  displayName: 'Иван Петров',
}

const LAST_ITEM: BarberSearchItem = {
  ...OTHER_ITEM,
  id: '44444444-4444-4444-8444-444444444444',
  displayName: 'Рустам Каримов',
}

const BARBER_USER: SessionUser = {
  id: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  email: 'barber@barbersearch.test',
  role: 'Barber',
  barberProfileId: OWN_BARBER_ID,
  isEmailVerified: true,
}

const CLIENT_USER: SessionUser = {
  ...BARBER_USER,
  id: '11111111-1111-4111-8111-111111111111',
  email: 'client@barbersearch.test',
  role: 'Customer',
  barberProfileId: null,
}

/**
 * Витрина внутри сессии: справочники фильтров ищутся в общих обработчиках,
 * выдача и подсказки дополнительных услуг задаются тестом.
 */
function renderPage(user: SessionUser) {
  const value: SessionContextValue = {
    status: 'authenticated',
    user,
    signIn: async () => user,
    signOut: async () => {},
    retrySession: () => {},
  }

  server.use(
    http.get('/api/v1/barbers', () =>
      HttpResponse.json({
        items: [OTHER_ITEM, OWN_ITEM, LAST_ITEM],
        nextCursor: null,
      })
    ),
    http.get('/api/v1/barbers/additional-services', () => HttpResponse.json([]))
  )

  return render(
    <SessionContext.Provider value={value}>
      <HomePage />
    </SessionContext.Provider>
  )
}

describe('HomePage, карточка самого мастера', () => {
  it('прячет свою карточку из выдачи и считает счётчик по видимым', async () => {
    renderPage(BARBER_USER)

    expect(await screen.findByText('Алексей Смирнов')).toBeInTheDocument()
    expect(screen.getByText('Рустам Каримов')).toBeInTheDocument()
    expect(screen.queryByText('Иван Петров')).toBeNull()
    // Счётчик и живой регион печатают одну строку, поэтому берём видимый абзац.
    expect(
      screen.getByText('Показаны 2 мастера', { selector: 'p:not(.sr-only)' })
    ).toBeInTheDocument()
  })

  it('клиент без профиля барбера видит всю выдачу', async () => {
    renderPage(CLIENT_USER)

    expect(await screen.findByText('Иван Петров')).toBeInTheDocument()
    expect(
      screen.getByText('Показаны 3 мастера', { selector: 'p:not(.sr-only)' })
    ).toBeInTheDocument()
  })
})

/**
 * Приглашение для мастеров стоит между объяснением записи и выдачей: клиентский
 * поиск остаётся первым, а мастер видит вход в заявку, не листая до подвала.
 */
describe('HomePage, блок для мастеров', () => {
  it('стоит после «Как это работает» и перед выдачей', () => {
    renderPage(CLIENT_USER)

    const howItWorks = screen.getByRole('heading', { name: 'Найдите мастера' })
    const masters = screen.getByRole('heading', {
      name: 'Вы мастер? Принимайте клиентов',
    })
    const results = screen.getByRole('heading', { name: 'Мастера рядом' })

    expect(
      howItWorks.compareDocumentPosition(masters) &
        Node.DOCUMENT_POSITION_FOLLOWING
    ).toBeTruthy()
    expect(
      masters.compareDocumentPosition(results) &
        Node.DOCUMENT_POSITION_FOLLOWING
    ).toBeTruthy()
    expect(
      screen.getByRole('link', { name: 'Подать заявку' })
    ).toHaveAttribute('href', '/become-a-barber')
  })
})
