import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { CalendarClock, Loader2, Pencil, Phone } from 'lucide-react'

import { BookingStatusBadge } from '@/components/booking-status-badge'
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Button } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import type {
  BarberBooking,
  BarberBookingScope,
} from '@/lib/barber-bookings'
import { bookingDurationMinutes } from '@/lib/barber-upcoming'
import {
  canChangeBookingPrice,
  canRescheduleBooking,
} from '@/lib/booking-status'
import {
  describeBarberBookingFailure,
  type BarberActionFailure,
} from '@/lib/errors'
import {
  formatDateTime,
  formatDuration,
  formatPrice,
  formatTime,
  getInitials,
} from '@/lib/format'
import { avatarImageSource } from '@/lib/media'
import { cn } from '@/lib/utils'

/** Как показать строку: плоским списком или в ленте-расписании по дням. */
export type CabinetBookingRowLayout = 'list' | 'timeline'

/** Что именно должно получить фокус после действия: первая кнопка, «Отменить» или «Заметка». */
export type RowHandle = {
  focusPrimary: () => void
  focusAfterConfirm: () => void
  focusNote: () => void
}

/**
 * Строка записи клиента.
 *
 * Каждое действие показывает своё состояние ожидания и свою ошибку: `409` на одной
 * строке не должен выглядеть как поломка списка. Телефон — единственное место, где
 * PII попадает в DOM, и только как `tel:`-ссылка.
 *
 * `timeline` добавляет слева рельс времени и карточку; логика статусов, действий и
 * фокуса у обоих видов одна, чтобы «Ближайшие», «История» и лента дня не разошлись.
 */
export function CabinetBookingRow({
  booking,
  scope,
  now,
  layout = 'list',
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
  booking: BarberBooking
  scope: BarberBookingScope
  now: number
  layout?: CabinetBookingRowLayout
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
  const { t } = useI18n()
  const [pendingAction, setPendingAction] = useState<
    'confirm' | 'complete' | null
  >(null)
  const [failure, setFailure] = useState<BarberActionFailure | null>(null)

  const itemRef = useRef<HTMLLIElement>(null)
  const firstActionRef = useRef<HTMLButtonElement>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const noteRef = useRef<HTMLButtonElement>(null)

  const isTimeline = layout === 'timeline'
  const isPendingStatus = booking.status === 'Pending'
  const isConfirmed = booking.status === 'Confirmed'
  // «Завершить» и «Неявка» — только после начала визита; минута тикает снаружи.
  const hasStarted = Date.parse(booking.startAt) <= now
  const canComplete = isConfirmed && hasStarted
  // Подтверждённую запись отменяют только в «Ближайших»: в истории визит уже прошёл.
  const canCancel = isPendingStatus || (isConfirmed && scope === 'upcoming')
  // Перенос — как у клиента: активная и ещё не начавшаяся запись.
  const canReschedule = canRescheduleBooking(
    booking.status,
    booking.startAt,
    now
  )
  // Цену правят только в «Ближайших» (и в ленте дня, которая тоже передаёт `upcoming`):
  // в «Истории» визит уже состоялся, сумма заморожена, и кнопки там нет.
  const canChangePrice =
    scope === 'upcoming' && canChangeBookingPrice(booking.status)

  const focusPrimary = useCallback(() => {
    ;(
      firstActionRef.current ??
      cancelRef.current ??
      noteRef.current ??
      itemRef.current
    )?.focus()
  }, [])
  const focusAfterConfirm = useCallback(() => {
    // Будущую запись логично отменять, у начавшейся — писать заметку.
    const target = (!hasStarted ? cancelRef.current : null) ?? noteRef.current

    ;(target ?? itemRef.current)?.focus()
  }, [hasStarted])
  const focusNote = useCallback(() => {
    ;(noteRef.current ?? itemRef.current)?.focus()
  }, [])

  const handle = useMemo<RowHandle>(
    () => ({ focusPrimary, focusAfterConfirm, focusNote }),
    [focusPrimary, focusAfterConfirm, focusNote]
  )

  useEffect(() => {
    registerRow(booking.id, handle)

    return () => registerRow(booking.id, null)
  }, [booking.id, handle, registerRow])

  async function runAction(
    kind: 'confirm' | 'complete',
    action: (id: string) => Promise<void>,
    fallback: string
  ) {
    if (pendingAction !== null) {
      return
    }

    setPendingAction(kind)
    setFailure(null)

    try {
      await action(booking.id)
    } catch (cause) {
      setFailure(describeBarberBookingFailure(cause, fallback))
    } finally {
      setPendingAction(null)
    }
  }

  const timeZone = booking.salon.timeZoneId
  const when = formatDateTime(booking.startAt, timeZone)
  const endTime = formatTime(booking.endAt, timeZone)
  const duration = formatDuration(bookingDurationMinutes(booking))
  const phone = booking.customer.phoneNumber
  // Точка на рельсе: ожидание подтверждения — предупреждение, подтверждённый визит —
  // успех. Цвет дублирует бейдж статуса и не единственный носитель смысла.
  const dotTone = isPendingStatus
    ? 'bg-warning'
    : isConfirmed
      ? 'bg-success'
      : 'bg-muted-foreground'

  return (
    <li
      ref={itemRef}
      tabIndex={-1}
      data-booking-id={booking.id}
      className={cn(
        'outline-none transition-colors focus-visible:ring-3 focus-visible:ring-ring/50',
        isTimeline
          ? 'scroll-mt-28 rounded-xl'
          : 'space-y-3 p-4 hover:bg-muted/30'
      )}
    >
      <div className={cn(isTimeline && 'flex gap-3 sm:gap-4')}>
        {isTimeline && (
          // Рельс тянется на всю высоту строки: `border-r` даёт непрерывную ось
          // расписания, а точка отмечает начало визита.
          <div className="relative w-14 shrink-0 border-r pr-2 pt-2.5 text-right sm:w-16">
            <p className="text-base leading-5 font-semibold tabular-nums">
              {formatTime(booking.startAt, timeZone)}
            </p>
            <p className="mt-1 text-xs leading-4 text-muted-foreground tabular-nums">
              <span aria-hidden>– {endTime}</span>
              <span className="sr-only">
                {t('до {time}', { time: endTime })}
              </span>
            </p>
            <span
              aria-hidden
              className={cn(
                'absolute top-4 right-0 size-1.5 translate-x-1/2 rounded-full ring-2 ring-background',
                dotTone
              )}
            />
          </div>
        )}

        <div
          className={cn(
            'min-w-0 space-y-3',
            isTimeline &&
              'flex-1 rounded-xl border bg-card p-3 transition-colors hover:bg-muted/30 sm:p-4',
            isTimeline && isPendingStatus && 'border-warning/40'
          )}
        >
          <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
            <div className="min-w-0 space-y-1">
              {!isTimeline && (
                <p className="text-sm font-medium tabular-nums">{when}</p>
              )}
              {/* Имя и телефон делят одну flex-строку с аватаром: на 320 px телефон
                  переносится, а не растягивает список по горизонтали. Аватар едет
                  вместе с именем, иконка трубки — вместе с номером, поэтому на узком
                  экране не остаётся висящего разделителя. */}
              <div
                className={cn(
                  'flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1',
                  isTimeline ? 'text-base' : 'text-sm'
                )}
              >
                <span className="flex min-w-0 items-center gap-2">
                  <Avatar size="sm" aria-hidden>
                    {booking.customer.avatarUrl && (
                      <AvatarImage
                        {...avatarImageSource(booking.customer.avatarUrl)}
                        alt=""
                      />
                    )}
                    <AvatarFallback>
                      {getInitials(booking.customer.displayName)}
                    </AvatarFallback>
                  </Avatar>
                  <span className="min-w-0 font-semibold break-words">
                    {booking.customer.displayName}
                  </span>
                </span>
                {phone && (
                  <a
                    href={`tel:${phone.replace(/[^\d+]/g, '')}`}
                    className="inline-flex min-w-0 items-center gap-x-1 text-sm text-muted-foreground underline-offset-3 hover:text-foreground hover:underline focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
                  >
                    <Phone className="size-3.5 shrink-0" aria-hidden />
                    <span className="min-w-0 break-words">{phone}</span>
                  </a>
                )}
              </div>
              {isTimeline ? (
                <>
                  <p className="break-words text-sm">
                    {booking.service.name}
                    {duration !== '' && (
                      <>
                        <span aria-hidden className="px-1.5 text-muted-foreground">
                          ·
                        </span>
                        <span className="text-xs text-muted-foreground tabular-nums">
                          {duration}
                        </span>
                      </>
                    )}
                  </p>
                  <p className="break-words text-xs text-muted-foreground">
                    {booking.salon.name} · {booking.salon.city},{' '}
                    {booking.salon.address}
                  </p>
                </>
              ) : (
                <>
                  <p className="break-words text-sm text-muted-foreground">
                    {booking.service.name} · {booking.salon.name}
                  </p>
                  <p className="break-words text-xs text-muted-foreground">
                    {booking.salon.city}, {booking.salon.address}
                  </p>
                </>
              )}
            </div>

            <div className="flex shrink-0 flex-wrap items-center gap-2 sm:flex-col sm:items-end">
              <div className="flex items-center gap-1">
                <span
                  className={cn(
                    'tabular-nums',
                    isTimeline ? 'text-base font-semibold' : 'text-sm'
                  )}
                >
                  {formatPrice(booking.price)}
                </span>
                {canChangePrice && (
                  <Button
                    size="icon"
                    variant="ghost"
                    className="size-11 text-muted-foreground hover:text-foreground sm:size-8"
                    disabled={pendingAction !== null}
                    aria-label={t('Изменить цену визита {when}', { when })}
                    title={t('Изменить цену визита')}
                    onClick={() => onOpenPrice(booking)}
                  >
                    <Pencil aria-hidden />
                  </Button>
                )}
              </div>
              <BookingStatusBadge status={booking.status} />
            </div>
          </div>

          {booking.customerNote && (
            <p className="break-words rounded-lg bg-muted/60 px-3 py-2 text-sm leading-snug">
              <span className="text-muted-foreground">
                {t('Комментарий клиента:')}{' '}
              </span>
              {booking.customerNote}
            </p>
          )}

          {booking.barberNote && (
            <p className="break-words text-sm">
              <span className="text-muted-foreground">
                {t('Ваша заметка:')}{' '}
              </span>
              {booking.barberNote}
            </p>
          )}

          {booking.status === 'Cancelled' && (
            <p className="break-words text-sm">
              {booking.cancellationReason ? (
                <>
                  <span className="text-muted-foreground">
                    {t('Причина отмены:')}{' '}
                  </span>
                  {booking.cancellationReason}
                </>
              ) : (
                <span className="text-muted-foreground">
                  {t('Причина отмены не указана')}
                </span>
              )}
            </p>
          )}

          {(isPendingStatus || isConfirmed) && (
            <div className="flex flex-wrap items-center gap-2">
              {isPendingStatus && (
                <Button
                  ref={firstActionRef}
                  size="sm"
                  className="h-11 sm:h-8"
                  disabled={pendingAction !== null}
                  aria-busy={pendingAction === 'confirm'}
                  onClick={() =>
                    void runAction(
                      'confirm',
                      onConfirm,
                      t('Не удалось подтвердить запись.')
                    )
                  }
                >
                  {pendingAction === 'confirm' && (
                    <Loader2
                      data-icon="inline-start"
                      aria-hidden
                      className="animate-spin"
                    />
                  )}
                  {t('Подтвердить')}
                </Button>
              )}

              {canComplete && (
                <Button
                  ref={firstActionRef}
                  size="sm"
                  variant={isTimeline ? 'default' : 'outline'}
                  className="h-11 sm:h-8"
                  disabled={pendingAction !== null}
                  aria-busy={pendingAction === 'complete'}
                  onClick={() =>
                    void runAction(
                      'complete',
                      onComplete,
                      t('Не удалось завершить визит.')
                    )
                  }
                >
                  {pendingAction === 'complete' && (
                    <Loader2
                      data-icon="inline-start"
                      aria-hidden
                      className="animate-spin"
                    />
                  )}
                  {t('Завершить')}
                </Button>
              )}

              {canComplete && (
                <Button
                  size="sm"
                  variant="ghost"
                  className="h-11 text-destructive hover:text-destructive sm:h-8"
                  disabled={pendingAction !== null}
                  onClick={() => onOpenNoShow(booking)}
                >
                  {t('Неявка')}
                </Button>
              )}

              {canReschedule && (
                <Button
                  size="icon"
                  variant="ghost"
                  className="size-11 text-muted-foreground hover:text-foreground sm:size-8"
                  disabled={pendingAction !== null}
                  aria-label={t('Перенести запись {when}', { when })}
                  title={t('Перенести запись')}
                  onClick={() => onOpenReschedule(booking)}
                >
                  <CalendarClock aria-hidden />
                </Button>
              )}

              {canCancel && (
                <Button
                  ref={cancelRef}
                  size="sm"
                  variant="outline"
                  className="h-11 sm:h-8"
                  disabled={pendingAction !== null}
                  onClick={() => onOpenCancel(booking)}
                >
                  {t('Отменить')}
                </Button>
              )}

              <Button
                ref={noteRef}
                size="sm"
                variant="ghost"
                className="h-11 sm:h-8"
                disabled={pendingAction !== null}
                onClick={() => onOpenNote(booking)}
              >
                {t('Заметка')}
              </Button>
            </div>
          )}

          {failure && (
            <div
              role="alert"
              className="flex flex-wrap items-center gap-2 rounded-lg bg-destructive/10 px-3 py-2 text-sm text-destructive"
            >
              <p>{failure.message}</p>
              {failure.canReload && (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-11 sm:h-8"
                  onClick={onReload}
                >
                  {t('Обновить')}
                </Button>
              )}
            </div>
          )}
        </div>
      </div>
    </li>
  )
}
