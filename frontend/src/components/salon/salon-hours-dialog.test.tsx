import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'

import { BarberSalonCard } from '@/components/barber/barber-salon-card'
import { SalonHoursDialog } from '@/components/salon/salon-hours-dialog'
import type { BarberSalonSummary } from '@/lib/barber-salons'
import type { BarberScheduleDay } from '@/lib/barber-schedule'
import { problemDetails } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const SALON_ID = '22222222-2222-4222-8222-222222222222'
const PROFILE_ID = '11111111-1111-4111-8111-111111111111'
const OWNER_ID = '33333333-3333-4333-8333-333333333333'

const HOURS_URL = `/api/v1/salons/${SALON_ID}/working-hours`

/** Полная неделя: будни 10:00–20:00, выходные закрыты. */
const WORKING_HOURS: BarberScheduleDay[] = [
  {
    dayOfWeek: 'Monday',
    isDayOff: false,
    startTime: '10:00:00',
    endTime: '20:00:00',
  },
  {
    dayOfWeek: 'Tuesday',
    isDayOff: false,
    startTime: '10:00:00',
    endTime: '20:00:00',
  },
  {
    dayOfWeek: 'Wednesday',
    isDayOff: false,
    startTime: '10:00:00',
    endTime: '20:00:00',
  },
  {
    dayOfWeek: 'Thursday',
    isDayOff: false,
    startTime: '10:00:00',
    endTime: '20:00:00',
  },
  {
    dayOfWeek: 'Friday',
    isDayOff: false,
    startTime: '10:00:00',
    endTime: '20:00:00',
  },
  {
    dayOfWeek: 'Saturday',
    isDayOff: true,
    startTime: '00:00:00',
    endTime: '00:00:00',
  },
  {
    dayOfWeek: 'Sunday',
    isDayOff: true,
    startTime: '00:00:00',
    endTime: '00:00:00',
  },
]

const SALON: BarberSalonSummary = {
  salonId: SALON_ID,
  name: 'Барбершоп на Ленина',
  city: 'Екатеринбург',
  address: 'ул. Ленина, 1',
  timeZoneId: 'Asia/Yekaterinburg',
  workingHours: WORKING_HOURS,
  kind: 'Salon',
  isListed: true,
  isPrimary: true,
  country: 'Russia',
  postalCode: '620000',
  latitude: 56.8389,
  longitude: 60.6057,
  phoneNumber: '+73430000000',
  websiteUrl: 'https://barbershop.example',
  ownerUserId: OWNER_ID,
  moderationStatus: 'Active',
  rejectionReason: null,
}

function renderDialog(onSaved: (message: string) => void = () => {}) {
  return render(
    <SalonHoursDialog salon={SALON} onClose={() => {}} onSaved={onSaved} />
  )
}

describe('SalonHoursDialog', () => {
  it('предзаполняет семь дней из часов салона', () => {
    renderDialog()

    expect(screen.getAllByRole('checkbox')).toHaveLength(7)
    expect(
      screen.getByLabelText('Начало работы, Понедельник')
    ).toHaveValue('10:00')
    expect(
      screen.getByLabelText('Окончание работы, Понедельник')
    ).toHaveValue('20:00')

    // Суббота седьмая в неделе и в ответе выходная: форма сохраняет порядок.
    expect(screen.getAllByRole('checkbox')[5]).toBeChecked()
    expect(screen.getByLabelText('Начало работы, Суббота')).toHaveValue('10:00')
  })

  it('сохраняет ровно семь дней и объявляет успех', async () => {
    const user = userEvent.setup()
    const onSaved = vi.fn()
    const puts = countRequests(HOURS_URL)
    let body: unknown = null

    server.use(
      http.put(HOURS_URL, async ({ request }) => {
        body = await request.json()

        return HttpResponse.json({ affected: [] })
      })
    )

    renderDialog(onSaved)

    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledWith('Часы работы сохранены.')
    })

    const days = (body as { days: BarberScheduleDay[] }).days

    expect(days).toHaveLength(7)
    expect(days.map((day) => day.dayOfWeek)).toStrictEqual([
      'Monday',
      'Tuesday',
      'Wednesday',
      'Thursday',
      'Friday',
      'Saturday',
      'Sunday',
    ])
    expect(days[0]).toStrictEqual({
      dayOfWeek: 'Monday',
      isDayOff: false,
      startTime: '10:00:00',
      endTime: '20:00:00',
    })
    // Выходной уходит с осмысленными временами, а не с пустыми `00:00`.
    expect(days[5]).toStrictEqual({
      dayOfWeek: 'Saturday',
      isDayOff: true,
      startTime: '10:00:00',
      endTime: '20:00:00',
    })
    expect(puts()).toBe(1)
  })

  it('блокирует сохранение, если конец дня раньше начала', async () => {
    const user = userEvent.setup()
    const onSaved = vi.fn()
    const puts = countRequests(HOURS_URL)

    renderDialog(onSaved)

    const end = screen.getByLabelText('Окончание работы, Понедельник')

    fireEvent.change(end, { target: { value: '09:00' } })

    const error = await screen.findByText('Конец должен быть позже начала.')

    expect(end).toHaveAttribute('aria-invalid', 'true')
    expect(end).toHaveAttribute('aria-describedby', error.id)
    expect(screen.getByRole('button', { name: 'Сохранить' })).toBeDisabled()

    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(puts()).toBe(0)
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('показывает мастеров, вышедших за новую рамку', async () => {
    const user = userEvent.setup()
    const onSaved = vi.fn()

    server.use(
      http.put(HOURS_URL, () =>
        HttpResponse.json({
          affected: [
            {
              barberProfileId: PROFILE_ID,
              displayName: 'Иван Петров',
              days: ['Tuesday', 'Friday'],
            },
            {
              barberProfileId: '55555555-5555-4555-8555-555555555555',
              displayName: 'Пётр Сидоров',
              days: ['Saturday'],
            },
          ],
        })
      )
    )

    renderDialog(onSaved)

    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledWith(
        'Часы сохранены. За новую рамку вышли: Иван Петров (вт, пт), Пётр Сидоров (сб). Попросите их поправить график.'
      )
    })
  })

  it('Esc закрывает диалог без запроса', async () => {
    const user = userEvent.setup()
    const onClose = vi.fn()
    const puts = countRequests(HOURS_URL)

    render(
      <SalonHoursDialog salon={SALON} onClose={onClose} onSaved={() => {}} />
    )

    await user.keyboard('{Escape}')

    await waitFor(() => {
      expect(onClose).toHaveBeenCalledTimes(1)
    })
    expect(puts()).toBe(0)
  })

  it('403 объясняет, что часы меняет только владелец', async () => {
    const user = userEvent.setup()

    server.use(
      http.put(HOURS_URL, () =>
        HttpResponse.json(
          problemDetails(403, { errorCodes: ['auth.forbidden'] }),
          { status: 403 }
        )
      )
    )

    renderDialog()

    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Нет доступа к салону.'
    )
  })

  it('старый бэкенд без workingHours не показывает «Часы работы» в карточке', () => {
    render(
      <BarberSalonCard
        salon={{ ...SALON, workingHours: null }}
        canEdit
        onEdit={() => {}}
        onEditHours={() => {}}
        onManageBarbers={() => {}}
      />
    )

    expect(
      screen.queryByRole('button', { name: 'Часы работы' })
    ).not.toBeInTheDocument()
  })
})
