import { Fragment, type RefObject } from 'react'
import { CalendarX, TriangleAlert } from 'lucide-react'

import {
  CabinetBookingRow,
  type RowHandle,
} from '@/components/barber/cabinet-booking-row'
import { CabinetGapRow } from '@/components/barber/cabinet-gap-row'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import type { BarberDayController } from '@/hooks/use-barber-day'
import { t } from '@/i18n'
import type { DayGap } from '@/lib/barber-day'
import type {
  BarberBooking,
  BarberBookingSalon,
} from '@/lib/barber-bookings'
import {
  placeUpcomingWindows,
  type UpcomingWindow,
} from '@/lib/barber-upcoming'
import {
  formatBookingsCount,
  formatCountdown,
  formatGapsCount,
  formatLongDay,
  formatTime,
} from '@/lib/format'

const SKELETON_KEYS = [
  'day-skeleton-1',
  'day-skeleton-2',
  'day-skeleton-3',
]

/**
 * Лента дня в кабинете барбера.
 *
 * Экран отвечает на один вопрос — «кто придёт сегодня и что у меня в ближайший
 * час». День читается сверху вниз: строки записей вперемешку с окнами до, между и
 * после них. Окна приходят готовыми из контроллера — с учётом расписания, когда оно
 * загружено, — а пустое окно сразу открывает диалог записи с этим временем.
 *
 * Действия — те же пять, через тот же `CabinetBookingRow`: второй реализации
 * статусов не появляется.
 */
export function BarberDay({
  day,
  now,
  headingRef,
  onFillGap,
  onCreate,
  onConfirm,
  onComplete,
  onOpenCancel,
  onOpenNoShow,
  onOpenNote,
  onOpenReschedule,
  onOpenPrice,
  onReload,
  registerRow,
}: {
  day: BarberDayController
  now: number
  headingRef: RefObject<HTMLHeadingElement | null>
  /** Клик по окну: экран открывает диалог с датой и салоном записи-якоря. */
  onFillGap: (gap: DayGap, date: string, salon: BarberBookingSalon) => void
  /** Пустое состояние: кнопка «Записать клиента» открывает тот же диалог. */
  onCreate: () => void
  onConfirm: (id: string) => Promise<void>
  onComplete: (id: string) => Promise<void>
  onOpenCancel: (booking: BarberBooking) => void
  onOpenNoShow: (booking: BarberBooking) => void
  onOpenNote: (booking: BarberBooking) => void
  onOpenReschedule: (booking: BarberBooking) => void
  onOpenPrice: (booking: BarberBooking) => void
  onReload: () => void
  registerRow: (id: string, handle: RowHandle | null) => void
}) {
  const isLoading = day.status === 'loading'
  const isEmpty = day.status === 'ready' && day.items.length === 0
  const liveMessage = isLoading
    ? t('Загружаем записи…')
    : isEmpty
      ? t('На сегодня записей нет.')
      : ''

  const { before, after } = placeUpcomingWindows(day.windows)
  const nextLine = describeNext(day.nextBooking, now)
  // Дата — в поясе браузера: день у мастера один, независимо от салона строки.
  const longDay = formatLongDay(new Date(now).toISOString())
  const countParts: string[] = []

  if (day.items.length > 0) {
    countParts.push(formatBookingsCount(day.items.length))
  }

  if (day.windows.length > 0) {
    countParts.push(formatGapsCount(day.windows.length))
  }

  const countText = countParts.join(' · ')

  return (
    <section aria-labelledby="barber-day-heading" className="space-y-3">
      <p aria-live="polite" className="sr-only">
        {liveMessage}
      </p>

      <div className="space-y-1">
        <h2
          id="barber-day-heading"
          ref={headingRef}
          tabIndex={-1}
          className="scroll-mt-20 rounded-md font-heading text-lg font-semibold tracking-tight focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
        >
          {t('Сегодня')}
        </h2>
        {nextLine !== null && <p className="text-sm">{nextLine}</p>}
      </div>

      {day.partialError !== null && (
        <div
          role="alert"
          className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-destructive/30 px-3 py-2 text-sm"
        >
          <p className="flex items-start gap-2 text-muted-foreground">
            <TriangleAlert
              className="mt-0.5 size-4 shrink-0 text-destructive"
              aria-hidden
            />
            <span>{day.partialError}</span>
          </p>
          <Button
            variant="outline"
            size="sm"
            className="h-11 sm:h-8"
            onClick={day.retryFailed}
          >
            {t('Повторить')}
          </Button>
        </div>
      )}

      {isLoading && <DaySkeleton />}

      {!isLoading && (
        <div className="space-y-2">
          {/* Липкая шапка дня — как в «Ближайших»: та же лента и тот же рельс. */}
          <div className="sticky top-14 z-10 -mx-1 flex items-baseline justify-between gap-3 border-b bg-background/90 px-1 py-2 backdrop-blur-sm">
            <p className="min-w-0 text-sm font-semibold">{longDay}</p>
            {countText !== '' && (
              <p className="shrink-0 text-xs text-muted-foreground tabular-nums">
                {countText}
              </p>
            )}
          </div>

          {day.status === 'error' && (
            <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed bg-muted/20 px-6 py-10 text-center">
              <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
                <TriangleAlert className="size-4 text-destructive" aria-hidden />
              </div>
              <div className="space-y-1">
                <p className="font-medium">{t('Не удалось загрузить записи.')}</p>
                <p
                  role="alert"
                  className="mx-auto max-w-sm text-sm text-muted-foreground"
                >
                  {day.error ?? t('Не удалось загрузить записи.')}
                </p>
              </div>
              <Button
                variant="outline"
                size="sm"
                className="h-11 sm:h-8"
                onClick={day.retryFailed}
              >
                {t('Повторить')}
              </Button>
            </div>
          )}

          {isEmpty && (
            <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed bg-muted/20 px-6 py-10 text-center">
              <div className="flex size-10 items-center justify-center rounded-full bg-muted">
                <CalendarX className="size-4 text-muted-foreground" aria-hidden />
              </div>
              <div className="space-y-1">
                <p className="font-medium">{t('На сегодня записей нет.')}</p>
                <p className="mx-auto max-w-sm text-sm text-muted-foreground">
                  {t('Запишите клиента, если он придёт без записи.')}
                </p>
              </div>
              <Button
                variant="outline"
                size="sm"
                className="h-11 sm:h-8"
                onClick={onCreate}
              >
                {t('Записать клиента')}
              </Button>
            </div>
          )}

          {day.status === 'ready' && day.items.length > 0 && (
            <>
              <ol
                aria-label={t('Расписание на сегодня')}
                role="list"
                className="space-y-2"
              >
                {day.items.map((booking) => {
                  const beforeWindows = before.get(booking.id) ?? []
                  const afterWindows = after.get(booking.id) ?? []
                  const renderGap = (window: UpcomingWindow) => (
                    <CabinetGapRow
                      key={`${window.placement}-${window.startAt}-${window.endAt}`}
                      gap={window}
                      timeZoneId={booking.salon.timeZoneId}
                      onFill={(currentGap) =>
                        onFillGap(
                          {
                            startAt: currentGap.startAt,
                            endAt: currentGap.endAt,
                            minutes: currentGap.minutes,
                          },
                          window.date,
                          booking.salon
                        )
                      }
                    />
                  )

                  return (
                    <Fragment key={booking.id}>
                      {beforeWindows.map(renderGap)}
                      <CabinetBookingRow
                        booking={booking}
                        scope="upcoming"
                        layout="timeline"
                        now={now}
                        onConfirm={onConfirm}
                        onComplete={onComplete}
                        onOpenCancel={onOpenCancel}
                        onOpenNoShow={onOpenNoShow}
                        onOpenNote={onOpenNote}
                        onOpenReschedule={onOpenReschedule}
                        onOpenPrice={onOpenPrice}
                        onReload={onReload}
                        registerRow={registerRow}
                      />
                      {afterWindows.map(renderGap)}
                    </Fragment>
                  )
                })}
              </ol>

              {day.isTruncated && (
                <p className="text-sm text-muted-foreground">
                  {t('Показаны первые 20 записей дня.')}
                </p>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}

/**
 * Строка «следующего клиента».
 *
 * Обратный отсчёт не в `aria-live`: он тикает каждую минуту и не должен
 * проговариваться. Идущий визит важнее отсчёта — у него нет «через».
 */
function describeNext(
  booking: BarberBooking | null,
  now: number
): string | null {
  if (booking === null) {
    return null
  }

  if (Date.parse(booking.startAt) <= now) {
    return t('Идёт визит до {time}', {
      time: formatTime(booking.endAt, booking.salon.timeZoneId),
    })
  }

  const countdown = formatCountdown(booking.startAt, now)

  if (countdown !== null) {
    return t('Следующий клиент {countdown}', { countdown })
  }

  return t('Следующий клиент в {time}', {
    time: formatTime(booking.startAt, booking.salon.timeZoneId),
  })
}

function DaySkeleton() {
  return (
    <div aria-hidden="true" className="space-y-2">
      <div className="flex items-baseline justify-between gap-3 border-b py-2">
        <Skeleton className="h-4 w-32" />
        <Skeleton className="h-3 w-14" />
      </div>
      <div className="space-y-2">
        {SKELETON_KEYS.map((key) => (
          <div key={key} className="flex gap-3 sm:gap-4">
            <div className="w-14 shrink-0 space-y-2 pt-3 text-right sm:w-16">
              <Skeleton className="ml-auto h-4 w-10" />
              <Skeleton className="ml-auto h-3 w-12" />
            </div>
            <div className="min-w-0 flex-1 space-y-2 rounded-xl border bg-card p-3 sm:p-4">
              <Skeleton className="h-4 w-1/2" />
              <Skeleton className="h-3 w-2/3" />
              <Skeleton className="h-3 w-1/3" />
            </div>
          </div>
        ))}
      </div>
    </div>
  )
}
