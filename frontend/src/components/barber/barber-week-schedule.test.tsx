import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'

import { BarberWeekSchedule } from '@/components/barber/barber-week-schedule'
import type {
  BarberScheduleDay,
  BarberScheduleSalon,
} from '@/lib/barber-schedule'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const PROFILE_ID = '11111111-1111-4111-8111-111111111111'
const SALON_ID = '22222222-2222-4222-8222-222222222222'
const ENDPOINT = `/api/v1/barber-profiles/${PROFILE_ID}/salons/${SALON_ID}/working-schedules`

const SALON: BarberScheduleSalon = {
  salonId: SALON_ID,
  name: 'Барбершоп на Ленина',
  city: 'Екатеринбург',
  timeZoneId: 'Asia/Yekaterinburg',
  isPrimary: true,
  kind: 'Salon',
  // Часы не заданы: рамки нет, поведение прежнее.
  workingHours: [],
  weekly: [
    { dayOfWeek: 'Monday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
    { dayOfWeek: 'Tuesday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
    { dayOfWeek: 'Wednesday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
    { dayOfWeek: 'Thursday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
    { dayOfWeek: 'Friday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
    { dayOfWeek: 'Saturday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
    { dayOfWeek: 'Sunday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
  ],
  exceptions: [],
}

/** Полная неделя салона: будни 10:00–20:00, суббота 11:00–18:00, вс — выходной. */
const SALON_HOURS: BarberScheduleDay[] = [
  { dayOfWeek: 'Monday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
  { dayOfWeek: 'Tuesday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
  { dayOfWeek: 'Wednesday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
  { dayOfWeek: 'Thursday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
  { dayOfWeek: 'Friday', isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' },
  { dayOfWeek: 'Saturday', isDayOff: false, startTime: '11:00:00', endTime: '18:00:00' },
  { dayOfWeek: 'Sunday', isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' },
]

const FRAME_SALON: BarberScheduleSalon = {
  ...SALON,
  kind: 'Salon',
  workingHours: SALON_HOURS,
}

function renderSchedule(salon: BarberScheduleSalon) {
  const onSaved = vi.fn()

  render(
    <BarberWeekSchedule
      barberProfileId={PROFILE_ID}
      salon={salon}
      onSaved={onSaved}
    />
  )
}

/** Классы строки дня: подсветка рамки — единственный визуальный признак. */
function scheduleRowClasses(dayLabel: string): string {
  return (
    screen
      .getByLabelText(`Начало работы, ${dayLabel}`)
      .closest<HTMLElement>('div.grid')?.className ?? ''
  )
}

const CONFLICT = {
  id: '9e100000-0000-4000-8000-000000000031',
  startAt: '2026-11-20T09:00:00+00:00',
  endAt: '2026-11-20T09:30:00+00:00',
  timeZoneId: 'Asia/Yekaterinburg',
  customerName: 'Иван Петров',
  serviceName: 'Стрижка',
  status: 'Confirmed',
}

function conflictResponse() {
  return HttpResponse.json(
    {
      ...problemDetails(409, { errorCodes: ['barberSchedule.conflict'] }),
      conflicts: [CONFLICT],
    },
    { status: 409 }
  )
}

describe('BarberWeekSchedule, конфликт сохранения', () => {
  it('на 409 открывает диалог, а после подтверждения шлёт force и объявляет успех', async () => {
    const onSaved = vi.fn()
    const searches: string[] = []
    let calls = 0

    server.use(
      http.put(ENDPOINT, ({ request }) => {
        calls += 1
        searches.push(new URL(request.url).search)

        return calls === 1
          ? conflictResponse()
          : new HttpResponse(null, { status: 204 })
      })
    )

    render(
      <BarberWeekSchedule
        barberProfileId={PROFILE_ID}
        salon={SALON}
        onSaved={onSaved}
      />
    )

    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '18:00' },
    })
    await userEvent.click(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    )

    await waitFor(() => {
      expect(searches).toStrictEqual([''])
    })

    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveAccessibleName('Записи вне новых часов')
    expect(onSaved).not.toHaveBeenCalled()

    await userEvent.click(
      screen.getByRole('button', { name: 'Всё равно сохранить' })
    )

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledWith('Расписание сохранено.')
    })

    expect(searches).toStrictEqual(['', '?force=true'])
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
  })

  it('«Отмена» оставляет введённое и не отправляет второй запрос', async () => {
    const onSaved = vi.fn()
    let calls = 0

    server.use(
      http.put(ENDPOINT, () => {
        calls += 1

        return conflictResponse()
      })
    )

    render(
      <BarberWeekSchedule
        barberProfileId={PROFILE_ID}
        salon={SALON}
        onSaved={onSaved}
      />
    )

    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '18:00' },
    })
    await userEvent.click(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    )

    await screen.findByRole('alertdialog')
    await userEvent.click(screen.getByRole('button', { name: 'Отмена' }))

    await waitFor(() => {
      expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    })

    expect(calls).toBe(1)
    expect(onSaved).not.toHaveBeenCalled()
    expect(screen.getByLabelText('Окончание работы, Понедельник')).toHaveValue(
      '18:00'
    )
  })
})

describe('BarberWeekSchedule, рамка часов салона', () => {
  it('показывает свёрнутые часы салона над строками', () => {
    renderSchedule(FRAME_SALON)

    expect(
      screen.getByText(
        'Салон «Барбершоп на Ленина»: '
          + 'пн–пт 10:00–20:00, сб 11:00–18:00, вс — закрыт'
      )
    ).toBeInTheDocument()
  })

  it('подсвечивает день за рамкой и блокирует сохранение для салона', () => {
    renderSchedule(FRAME_SALON)

    fireEvent.change(screen.getByLabelText('Начало работы, Понедельник'), {
      target: { value: '09:00' },
    })
    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '21:00' },
    })

    expect(screen.getByText('Салон открывается в 10:00')).toBeInTheDocument()
    expect(screen.getByText('Салон закрывается в 20:00')).toBeInTheDocument()
    expect(scheduleRowClasses('Понедельник')).toContain('bg-destructive/5')
    expect(
      screen.getByText(
        'Расписание выходит за часы работы салона. Поправьте отмеченные дни.'
      )
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    ).toBeDisabled()
  })

  it('для мягкого типа места оставляет сохранение доступным', () => {
    renderSchedule({ ...FRAME_SALON, kind: 'Home' })

    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '21:00' },
    })

    expect(screen.getByText('Салон закрывается в 20:00')).toBeInTheDocument()
    expect(scheduleRowClasses('Понедельник')).toContain('bg-muted/60')
    expect(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    ).toBeEnabled()
    expect(
      screen.queryByText(
        'Расписание выходит за часы работы салона. Поправьте отмеченные дни.'
      )
    ).not.toBeInTheDocument()
  })

  it('без часов салона работает как раньше', () => {
    renderSchedule(SALON)

    expect(
      screen.getByText(
        'Часы салона не заданы. Попросите владельца салона их заполнить.'
      )
    ).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '21:00' },
    })

    expect(screen.queryByText('Салон закрывается в 20:00')).not.toBeInTheDocument()
    expect(
      screen.queryByText(
        'Расписание выходит за часы работы салона. Поправьте отмеченные дни.'
      )
    ).not.toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    ).toBeEnabled()
  })

  it('отмечает рабочий день мастера в выходной салона', () => {
    const sundayWorker: BarberScheduleSalon = {
      ...FRAME_SALON,
      weekly: FRAME_SALON.weekly.map((day) =>
        day.dayOfWeek === 'Sunday'
          ? { ...day, isDayOff: false, startTime: '10:00:00', endTime: '20:00:00' }
          : day
      ),
    }

    renderSchedule(sundayWorker)

    expect(screen.getByText('Салон в этот день не работает')).toBeInTheDocument()
    expect(scheduleRowClasses('Воскресенье')).toContain('bg-destructive/5')
  })

  it('на 409 outsideSalonHours показывает серверный текст в alert', async () => {
    server.use(
      http.put(ENDPOINT, () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['barberSchedule.outsideSalonHours'],
          }),
          { status: 409 }
        )
      )
    )

    renderSchedule(SALON)

    fireEvent.change(screen.getByLabelText('Окончание работы, Понедельник'), {
      target: { value: '18:00' },
    })
    await userEvent.click(
      screen.getByRole('button', { name: 'Сохранить расписание' })
    )

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Расписание выходит за часы работы салона. Поправьте отмеченные дни.'
    )
  })
})
