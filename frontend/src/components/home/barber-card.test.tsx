import { render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it } from 'vitest'

import { BarberCard } from '@/components/home/barber-card'
import { setCurrentLocale } from '@/i18n'
import {
  emptyBarberSearchFilters,
  type BarberSearchItem,
} from '@/lib/barber-search'
import { stubImageLoading } from '@/test/image'

const BARBER: BarberSearchItem = {
  id: '11111111-1111-4111-8111-111111111111',
  displayName: 'Тимур Барберов',
  grade: 'SeniorBarber',
  yearsOfExperience: 8,
  languages: ['Ru'],
  rating: null,
  reviewsCount: 0,
  isVerified: true,
  primarySalonId: '22222222-2222-4222-8222-222222222222',
  primarySalonName: 'Барбершоп на Ленина',
  primaryPlaceKind: 'Salon',
  city: 'Екатеринбург',
  additionalServices: [],
  avatarUrl: null,
}

/**
 * Подпись места в результате поиска: название и тип, а для дома и выезда —
 * понятная фраза вместо выдуманного названия «салона».
 */
describe('BarberCard: тип места', () => {
  it('для салона показывает название, город и тип', () => {
    render(<BarberCard barber={BARBER} />)

    expect(
      screen.getByText('Барбершоп на Ленина · Екатеринбург · Салон')
    ).toBeInTheDocument()
  })

  it('для приёма на дому — «На дому в <город>»', () => {
    render(
      <BarberCard
        barber={{ ...BARBER, primaryPlaceKind: 'Home', primarySalonName: 'Дом' }}
      />
    )

    expect(screen.getByText('На дому в Екатеринбург')).toBeInTheDocument()
  })

  it('для выезда — «Выезд по городу»', () => {
    render(
      <BarberCard
        barber={{
          ...BARBER,
          primaryPlaceKind: 'Mobile',
          primarySalonName: 'Выезд',
        }}
      />
    )

    expect(screen.getByText('Выезд по городу')).toBeInTheDocument()
  })

  it('без места оставляет прежний прочерк', () => {
    render(
      <BarberCard
        barber={{
          ...BARBER,
          primarySalonId: null,
          primarySalonName: null,
          primaryPlaceKind: null,
          city: null,
        }}
      />
    )

    expect(screen.getByText('Салон не указан')).toBeInTheDocument()
  })

  it('на английском переводит тип места, грейд и стаж, но не данные API', () => {
    setCurrentLocale('en')

    render(
      <BarberCard
        barber={{ ...BARBER, primaryPlaceKind: 'Home', primarySalonName: 'Дом' }}
      />
    )

    expect(
      screen.getByText('At home in Екатеринбург')
    ).toBeInTheDocument()
    expect(screen.getByText('Senior barber')).toBeInTheDocument()
    expect(screen.getByText(/Experience:/)).toHaveTextContent(
      'Experience: 8 years'
    )
    expect(screen.getByText('No reviews yet')).toBeInTheDocument()
  })
})

const AVATAR_URL =
  '/api/media/avatars/9e000000-0000-4000-8000-000000000115/0192f0c4e5b67c8d9a0b1c2d3e4f5a6b.jpg'

describe('BarberCard: аватар', () => {
  it('показывает изображение профиля, когда avatarUrl задан', async () => {
    stubImageLoading()

    const { container } = render(
      <BarberCard barber={{ ...BARBER, avatarUrl: AVATAR_URL }} />
    )

    await waitFor(() => {
      const image = container.querySelector('[data-slot="avatar-image"]')

      expect(image).toHaveAttribute('src', AVATAR_URL)
      // Изображение декоративно: имя рядом текстом, `alt` пустой.
      expect(image).toHaveAttribute('alt', '')
    })

    // Инициалы не дублируют фото.
    expect(screen.queryByText('ТБ')).not.toBeInTheDocument()
  })

  it('без аватара показывает инициалы и не рендерит изображение', () => {
    render(<BarberCard barber={BARBER} />)

    expect(screen.getByText('ТБ')).toBeInTheDocument()
    expect(document.querySelector('[data-slot="avatar-image"]')).toBeNull()
  })
})

const SERVICE_ID = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd'

/**
 * Ссылка карточки несёт дату, время и услугу выполненного поиска; остальные
 * фильтры остаются на витрине. Средний клик и «открыть в новой вкладке» получают
 * тот же адрес с query, поэтому подстановка не зависит от способа перехода.
 */
describe('BarberCard: подстановка поиска в ссылке', () => {
  it('переносит только дату, время и услугу', () => {
    render(
      <BarberCard
        barber={BARBER}
        filters={{
          ...emptyBarberSearchFilters(),
          city: 'Екатеринбург',
          date: '2026-12-11',
          time: '14:30',
          specializationId: '66666666-7777-4888-8999-aaaaaaaaaaaa',
          hairServiceId: SERVICE_ID,
          additionalService: 'борода',
          salonType: 'Barbershop',
        }}
      />
    )

    expect(screen.getByRole('link')).toHaveAttribute(
      'href',
      `/barbers/${BARBER.id}?date=2026-12-11&time=14%3A30&service=${SERVICE_ID}`
    )
  })

  it('без фильтров или с пустыми полями оставляет прямой адрес', () => {
    const { rerender } = render(<BarberCard barber={BARBER} />)

    expect(screen.getByRole('link')).toHaveAttribute(
      'href',
      `/barbers/${BARBER.id}`
    )

    rerender(
      <BarberCard
        barber={BARBER}
        filters={{ ...emptyBarberSearchFilters(), city: 'Москва' }}
      />
    )

    expect(screen.getByRole('link')).toHaveAttribute(
      'href',
      `/barbers/${BARBER.id}`
    )
  })
})
