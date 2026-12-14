import { Fragment, type RefObject } from 'react'
import { CalendarX, TriangleAlert } from 'lucide-react'

import {
  CabinetBookingRow,
  type RowHandle,
} from '@/components/barber/cabinet-booking-row'
import { CabinetGapRow } from '@/components/barber/cabinet-gap-row'
import { ListPager } from '@/components/list-pager'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import type { PagedListStatus } from '@/hooks/use-paged-list'
import { useI18n } from '@/i18n'
import type {
  BarberBooking,
  BarberBookingSalon,
  BarberBookingScope,
} from '@/lib/barber-bookings'
import type { DayGap } from '@/lib/barber-day'
import {
  findUpcomingWindows,
  groupUpcomingByDay,
  sortUpcomingBookings,
  type UpcomingWindow,
} from '@/lib/barber-upcoming'
import type { BarberSchedule } from '@/lib/barber-schedule'
import type { ScheduleDateRange } from '@/lib/barber-upcoming-hours'
import {
  formatBookingsCount,
  formatGapsCount,
  formatLongDay,
  relativeDayLabel,
} from '@/lib/format'
import { formatPageRange } from '@/lib/paging'

const SKELETON_KEYS = ['booking-skeleton-1', 'booking-skeleton-2', 'booking-skeleton-3']
const UPCOMING_SKELETON_DAYS = [
  { key: 'upcoming-skeleton-day-1', rows: ['a', 'b'] },
  { key: 'upcoming-skeleton-day-2', rows: ['c'] },
] as const

/**
 * Список записей клиентов: строки, страницы и состояния одного скоупа.
 *
 * Вкладки живут на уровне страницы вместе с лентой дня: здесь только содержимое
 * панели, без второго `tablist` и без панели `role="tabpanel"`. Счётчиков на
 * вкладках нет: сервер не отдаёт общее число записей.
 *
 * «Ближайшие» группируются по дням салона и рисуются лентой-расписанием: в ней
 * есть окна между записями, а при загруженном расписании — ещё и окна до и после
 * записей в пределах рабочих часов. «История» остаётся плоским списком. Строка,
 * статусы и действия у обоих видов общие.
 */
export function CabinetBookingList({
  view,
  items,
  status,
  error,
  pageIndex,
  offset,
  hasPrev,
  hasNext,
  isLoadingPage,
  pageError,
  now,
  hasPastItems,
  headingRef,
  onRetry,
  onPrev,
  onNext,
  onReload,
  onOpenPast,
  onConfirm,
  onComplete,
  onOpenCancel,
  onOpenNoShow,
  onOpenNote,
  onOpenReschedule,
  onOpenPrice,
  onFillGap,
  registerRow,
  schedule,
  scheduleRange,
}: {
  view: BarberBookingScope
  items: BarberBooking[]
  status: PagedListStatus
  error: string | null
  pageIndex: number
  offset: number
  hasPrev: boolean
  hasNext: boolean
  isLoadingPage: boolean
  pageError: string | null
  now: number
  /** История уже отдала хотя бы одну строку — можно предложить её открыть. */
  hasPastItems: boolean
  headingRef: RefObject<HTMLHeadingElement | null>
  onRetry: () => void
  onPrev: () => void
  onNext: () => void
  onReload: () => void
  onOpenPast: () => void
  onConfirm: (id: string) => Promise<void>
  onComplete: (id: string) => Promise<void>
  onOpenCancel: (booking: BarberBooking) => void
  onOpenNoShow: (booking: BarberBooking) => void
  onOpenNote: (booking: BarberBooking) => void
  onOpenReschedule: (booking: BarberBooking) => void
  onOpenPrice: (booking: BarberBooking) => void
  /** Окно «Ближайших»: дата и салон — от записи-якоря. */
  onFillGap: (
    gap: DayGap,
    date: string,
    salon: BarberBookingSalon
  ) => void
  registerRow: (id: string, handle: RowHandle | null) => void
  /**
   * Расписание барбера: с ним края окон ограничены рабочими часами. Без него
   * (загрузка, ошибка) остаются прежние окна между записями.
   */
  schedule?: BarberSchedule | null
  /** Диапазон дат, за который загружены исключения расписания. */
  scheduleRange?: ScheduleDateRange | null
}) {
  const { t } = useI18n()
  const isLoading = status === 'loading' || status === 'idle'
  const isEmpty = status === 'ready' && items.length === 0
  const emptyTitle =
    view === 'upcoming'
      ? t('Ближайших записей нет.')
      : t('История пуста.')

  // Диапазон объявляет пагинатор: второй такой же озвучки на экране быть не должно.
  const liveMessage = isLoading
    ? t('Загружаем записи…')
    : isEmpty
      ? emptyTitle
      : ''

  // Локально перенесённая строка не должна оставаться в старом месте: группы и
  // окна считаются по защищённому порядку, входной массив не меняется.
  const orderedItems =
    view === 'upcoming' ? sortUpcomingBookings(items) : items
  const groups = view === 'upcoming' ? groupUpcomingByDay(orderedItems) : []
  const upcomingWindows =
    view === 'upcoming'
      ? findUpcomingWindows(orderedItems, now, {
          schedule,
          scheduleRange,
          pageIndex,
          hasNext,
        })
      : []
  const gapsBefore = new Map<string, UpcomingWindow[]>()
  const gapsAfter = new Map<string, UpcomingWindow[]>()

  for (const window of upcomingWindows) {
    const target = window.placement === 'before' ? gapsBefore : gapsAfter
    const anchored = target.get(window.bookingId)

    if (anchored === undefined) {
      target.set(window.bookingId, [window])
    } else {
      anchored.push(window)
    }
  }

  return (
    <section aria-labelledby="barber-bookings-heading" className="space-y-3">
      <p aria-live="polite" className="sr-only">
        {liveMessage}
      </p>

      <h2
        id="barber-bookings-heading"
        ref={headingRef}
        tabIndex={-1}
        className="scroll-mt-20 rounded-md font-heading text-lg font-semibold tracking-tight focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
      >
        {view === 'upcoming' ? t('Ближайшие записи') : t('История записей')}
      </h2>

      {isLoading && <BookingsSkeleton view={view} />}

      {status === 'error' && (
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
              {error ?? t('Не удалось загрузить записи.')}
            </p>
          </div>
          <Button
            variant="outline"
            size="sm"
            className="h-11 sm:h-8"
            onClick={onRetry}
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
            <p className="font-medium">{emptyTitle}</p>
            {view === 'upcoming' && (
              <p className="mx-auto max-w-sm text-sm text-muted-foreground">
                {hasPastItems
                  ? t(
                      'Прошлые визиты остались в истории — их можно открыть в соседней вкладке.'
                    )
                  : t(
                      'Новые заявки появятся здесь, как только клиент запишется.'
                    )}
              </p>
            )}
          </div>
          {view === 'upcoming' && hasPastItems && (
            <Button
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              onClick={onOpenPast}
            >
              {t('Открыть историю')}
            </Button>
          )}
        </div>
      )}

      {status === 'ready' && items.length > 0 && (
        <div className="space-y-4">
          {view === 'upcoming' ? (
            <div className="space-y-5">
              {groups.map((group, index) => {
                const anchor = group.items[0]
                const relative = relativeDayLabel(
                  anchor.startAt,
                  now,
                  group.timeZoneId
                )
                // Заголовок дня — обычный h3 вне списка, а не li: в списке живут и
                // записи, и окна, поэтому E2E считает записи через
                // `li[data-booking-id]`, а окна — через `li[data-gap-row]`.
                const headingId = `barber-upcoming-day-${index}`
                const gapCount = group.items.reduce(
                  (count, booking) =>
                    count
                    + (gapsBefore.get(booking.id)?.length ?? 0)
                    + (gapsAfter.get(booking.id)?.length ?? 0),
                  0
                )
                const countParts = [formatBookingsCount(group.items.length)]

                if (gapCount > 0) {
                  countParts.push(formatGapsCount(gapCount))
                }

                return (
                  <div key={group.key} className="space-y-2">
                    {/* Липкая шапка живёт под 56-пиксельной шапкой сайта и не
                        перекрывает первую строку дня. */}
                    <div className="sticky top-14 z-10 -mx-1 flex items-baseline justify-between gap-3 border-b bg-background/90 px-1 py-2 backdrop-blur-sm">
                      <h3
                        id={headingId}
                        className="flex min-w-0 flex-wrap items-baseline gap-x-2 text-sm"
                      >
                        {relative !== null && (
                          <span className="font-semibold">{relative}</span>
                        )}
                        <span
                          className={
                            relative !== null
                              ? 'text-muted-foreground'
                              : 'font-semibold'
                          }
                        >
                          {formatLongDay(anchor.startAt, group.timeZoneId)}
                        </span>
                      </h3>
                      <span className="shrink-0 text-xs text-muted-foreground tabular-nums">
                        {countParts.join(' · ')}
                      </span>
                    </div>

                    <ul
                      aria-labelledby={headingId}
                      role="list"
                      className="space-y-2"
                    >
                      {group.items.map((booking) => {
                        const before = gapsBefore.get(booking.id) ?? []
                        const after = gapsAfter.get(booking.id) ?? []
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
                                group.date,
                                booking.salon
                              )
                            }
                          />
                        )

                        return (
                          <Fragment key={booking.id}>
                            {before.map(renderGap)}
                            <CabinetBookingRow
                              booking={booking}
                              scope={view}
                              now={now}
                              layout="timeline"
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
                            {after.map(renderGap)}
                          </Fragment>
                        )
                      })}
                    </ul>
                  </div>
                )
              })}
            </div>
          ) : (
            <ul role="list" className="divide-y rounded-xl border bg-card">
              {items.map((booking) => (
                <CabinetBookingRow
                  key={booking.id}
                  booking={booking}
                  scope={view}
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
              ))}
            </ul>
          )}

          <ListPager
            label={t('Страницы записей')}
            rangeLabel={
              items.length === 0 ? '' : formatPageRange(offset, items.length)
            }
            hasPrev={hasPrev}
            hasNext={hasNext}
            isLoading={isLoadingPage}
            error={pageError}
            onPrev={onPrev}
            onNext={onNext}
            pageIndex={pageIndex}
            focusTargetRef={headingRef}
          />
        </div>
      )}
    </section>
  )
}

/**
 * Скелетон повторяет ритм списка: у «Ближайших» — шапки дней и рельс времени,
 * у «Истории» — прежние плоские строки. Разметка скрыта от скринридера.
 */
function BookingsSkeleton({ view }: { view: BarberBookingScope }) {
  if (view === 'past') {
    return (
      <ul aria-hidden="true" className="divide-y rounded-xl border bg-card">
        {SKELETON_KEYS.map((key) => (
          <li key={key} className="space-y-2 p-4">
            <Skeleton className="h-4 w-40" />
            <Skeleton className="h-4 w-56" />
            <Skeleton className="h-4 w-full max-w-sm" />
          </li>
        ))}
      </ul>
    )
  }

  return (
    <div aria-hidden="true" className="space-y-5">
      {UPCOMING_SKELETON_DAYS.map((day) => (
        <div key={day.key} className="space-y-2">
          <div className="flex items-baseline justify-between gap-3 border-b py-2">
            <Skeleton className="h-4 w-32" />
            <Skeleton className="h-3 w-14" />
          </div>
          <div className="space-y-2">
            {day.rows.map((row) => (
              <div key={row} className="flex gap-3 sm:gap-4">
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
      ))}
    </div>
  )
}
