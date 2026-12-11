import { useState, type ReactNode, type RefObject } from 'react'
import { ArrowLeft, Circle, Loader2, TriangleAlert } from 'lucide-react'

import { BookingStatusBadge } from '@/components/booking-status-badge'
import { BookingPriceDialog } from '@/components/booking-price-dialog'
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { Skeleton } from '@/components/ui/skeleton'
import type { AdminBookingDetailStatus } from '@/hooks/use-admin-booking'
import { useNow } from '@/hooks/use-now'
import { useI18n } from '@/i18n'
import {
  cancelAdminBooking,
  describeAdminBookingActionError,
  formatAdminBookingTime,
  getAdminBookingCustomerContact,
  getAdminBookingCustomerName,
  markAdminBookingNoShow,
  type AdminBooking,
} from '@/lib/admin-bookings'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { ApiError } from '@/lib/api'
import {
  canCancelBooking,
  canChangeBookingPrice,
} from '@/lib/booking-status'
import { updateBookingPrice } from '@/lib/bookings'
import {
  formatDateTime,
  formatDuration,
  formatPrice,
  formatShortDateTime,
  getInitials,
} from '@/lib/format'
import { avatarImageSource } from '@/lib/media'

export type BookingActionKind = 'cancel' | 'noShow'

/**
 * Карточка брони: контекст клиента, барбера, услуги и салона плюс две
 * существующие операции поддержки и правка цены визита.
 *
 * Время показывается только в поясе салона: `startAt`/`endAt` приходят в UTC,
 * и подпись «Время в поясе салона» говорит об этом прямо. «Отменить бронь»
 * доступна `Pending`/`Confirmed`, «Отметить неявку» — только `Confirmed` после
 * начала визита (клиентская проверка для UX, сервер проверит ещё раз). Обе
 * необратимы и подтверждаются `alertdialog`'ом. Цену визита меняет общая ручка
 * `PUT api/v1/bookings/{id}/price`: сумма доступна в любом статусе, кроме отмены и
 * неявки, а каждая правка пишет `booking.updated` с `changes.price` — экран
 * этого не обещает словами, но журнал её показывает.
 */
export function BookingDetail({
  booking,
  headingRef,
  onReload,
  onBack,
  onRequiresSignIn,
  onActingChange,
}: {
  booking: AdminBooking
  headingRef: RefObject<HTMLHeadingElement | null>
  /** Перечитать карточку и список: статус в строке списка уже устарел. */
  onReload: () => void
  onBack: () => void
  onRequiresSignIn: () => void
  /** Экран останавливает опрос, пока идёт отмена или неявка. */
  onActingChange?: (isActing: boolean) => void
}) {
  const { t } = useI18n()
  const [target, setTarget] = useState<BookingActionKind | null>(null)
  const [pending, setPending] = useState<BookingActionKind | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [announcement, setAnnouncement] = useState<string | null>(null)
  // Правка цены: свой диалог, своё ожидание и своя ошибка — они не смешиваются
  // с подтверждением отмены/неявки.
  const [isPriceOpen, setIsPriceOpen] = useState(false)
  const [isPricePending, setIsPricePending] = useState(false)
  const [priceError, setPriceError] = useState<string | null>(null)

  const now = useNow()
  const durationMinutes = Math.round(
    (Date.parse(booking.endAt) - Date.parse(booking.startAt)) / 60_000
  )

  // Клиентская проверка для UX: сервер всё равно откажет в неявке раньше визита.
  const canMarkNoShow =
    booking.status === 'Confirmed' && Date.parse(booking.startAt) <= now
  const canCancel = canCancelBooking(booking.status)
  // Сумма доступна у предстоящего и у завершённого визита — как в домене.
  const canChangePrice = canChangeBookingPrice(booking.status)
  const hasActions = canCancel || canMarkNoShow || canChangePrice
  const customerName = getAdminBookingCustomerName(booking.customer)

  function openAction(kind: BookingActionKind) {
    setActionError(null)
    setTarget(kind)
  }

  function closeAction() {
    if (pending !== null) {
      return
    }

    setTarget(null)
    setActionError(null)
  }

  async function confirmAction(kind: BookingActionKind) {
    if (pending !== null) {
      return
    }

    setPending(kind)
    setActionError(null)
    onActingChange?.(true)

    try {
      if (kind === 'cancel') {
        await cancelAdminBooking(booking.id)
      } else {
        await markAdminBookingNoShow(booking.id)
      }

      setTarget(null)
      setAnnouncement(
        kind === 'cancel' ? t('Бронь отменена.') : t('Неявка отмечена.')
      )
      // Обе операции уводят бронь из `Confirmed` — счётчик раздела меняется.
      notifyAdminQueuesChanged()
      onReload()

      // Кнопка-триггер исчезает вместе со старым статусом: фокус возвращаем
      // на заголовок карточки, а не оставляем в закрытом диалоге.
      window.requestAnimationFrame(() => headingRef.current?.focus())
    } catch (cause) {
      if (cause instanceof ApiError && cause.status === 401) {
        onRequiresSignIn()
        return
      }

      setActionError(
        describeAdminBookingActionError(
          cause,
          kind === 'cancel'
            ? t('Не удалось отменить бронь. Попробуйте ещё раз.')
            : t('Не удалось отметить неявку. Попробуйте ещё раз.')
        )
      )
    } finally {
      setPending(null)
      onActingChange?.(false)
    }
  }

  function openPrice() {
    setPriceError(null)
    setIsPriceOpen(true)
  }

  function closePrice() {
    if (isPricePending) {
      return
    }

    setIsPriceOpen(false)
    setPriceError(null)
  }

  /**
   * Правка цены: общая ручка двух кабинетов, ответ `204`. Список перечитывается
   * целиком (`onReload`), потому что строка в нём показывает ту же сумму.
   */
  async function submitPrice(price: number) {
    if (isPricePending) {
      return
    }

    setIsPricePending(true)
    setPriceError(null)
    onActingChange?.(true)

    try {
      await updateBookingPrice(booking.id, price)
      setIsPriceOpen(false)
      setAnnouncement(t('Цена визита обновлена.'))
      onReload()
    } catch (cause) {
      if (cause instanceof ApiError && cause.status === 401) {
        onRequiresSignIn()
        return
      }

      setPriceError(
        describeAdminBookingActionError(
          cause,
          t('Не удалось изменить цену визита. Попробуйте ещё раз.')
        )
      )
    } finally {
      setIsPricePending(false)
      onActingChange?.(false)
    }
  }

  return (
    <section
      id="booking-detail"
      aria-labelledby="booking-detail-title"
      aria-busy={pending !== null}
      className="overflow-hidden rounded-xl bg-card ring-1 ring-foreground/10"
    >
      <div className="space-y-5 p-4 sm:p-5">
        <div className="flex items-center justify-between gap-3">
          <Button
            variant="ghost"
            size="sm"
            className="h-11 sm:h-7 lg:hidden"
            onClick={onBack}
          >
            <ArrowLeft data-icon="inline-start" aria-hidden />
            {t('Назад')}
          </Button>
          <div className="ml-auto">
            <BookingStatusBadge status={booking.status} />
          </div>
        </div>

        <div className="min-w-0">
          <h2
            id="booking-detail-title"
            ref={headingRef}
            tabIndex={-1}
            className="scroll-mt-20 font-heading text-xl leading-tight font-semibold tracking-tight"
          >
            {t('Бронь')}
          </h2>
          <p className="mt-0.5 text-sm break-words text-muted-foreground">
            {formatAdminBookingTime(booking)} · {customerName}
          </p>
        </div>

        {announcement && (
          <p
            role="status"
            className="rounded-lg border bg-muted/50 px-3 py-2 text-sm"
          >
            {announcement}
          </p>
        )}

        <dl className="grid gap-4 border-t pt-4 sm:grid-cols-2">
          <ContextItem label={t('Начало')}>
            <time dateTime={booking.startAt}>
              {formatAdminBookingTime(booking)}
            </time>
          </ContextItem>

          <ContextItem label={t('Окончание')}>
            <time dateTime={booking.endAt}>
              {formatShortDateTime(booking.endAt, booking.salon.timeZoneId)}
            </time>
          </ContextItem>

          <ContextItem label={t('Длительность')}>
            {formatDuration(durationMinutes) || '—'}
          </ContextItem>

          <ContextItem label={t('Цена')}>{formatPrice(booking.price)}</ContextItem>

          <ContextItem label={t('Клиент')}>
            <div className="flex min-w-0 items-start gap-2.5">
              <Avatar size="sm" aria-hidden>
                {booking.customer.avatarUrl && (
                  <AvatarImage
                    {...avatarImageSource(booking.customer.avatarUrl)}
                    alt=""
                  />
                )}
                <AvatarFallback>{getInitials(customerName)}</AvatarFallback>
              </Avatar>
              <div className="min-w-0">
                <span className="block break-words">{customerName}</span>
                <span className="block break-all text-muted-foreground">
                  {getAdminBookingCustomerContact(booking.customer)}
                </span>
                {booking.customer.phoneNumber &&
                  booking.customer.phoneNumber !==
                    getAdminBookingCustomerContact(booking.customer) && (
                    <span className="block text-muted-foreground tabular-nums">
                      {booking.customer.phoneNumber}
                    </span>
                  )}
                {booking.customer.id === null && (
                  <span className="mt-1 block text-xs text-muted-foreground">
                    {t('Записан без аккаунта')}
                  </span>
                )}
              </div>
            </div>
          </ContextItem>

          <ContextItem label={t('Мастер')}>
            <div className="flex min-w-0 items-center gap-2.5">
              <Avatar size="sm" aria-hidden>
                {booking.barber.avatarUrl && (
                  <AvatarImage
                    {...avatarImageSource(booking.barber.avatarUrl)}
                    alt=""
                  />
                )}
                <AvatarFallback>
                  {getInitials(booking.barber.displayName)}
                </AvatarFallback>
              </Avatar>
              <span className="min-w-0 break-words">
                {booking.barber.displayName}
              </span>
            </div>
          </ContextItem>

          <ContextItem label={t('Услуга')}>
            <span className="break-words">{booking.service.name}</span>
          </ContextItem>

          <ContextItem label={t('Салон')}>
            <span className="block break-words">{booking.salon.name}</span>
            <span className="block break-words text-muted-foreground">
              {booking.salon.city}, {booking.salon.address}
            </span>
            <span className="mt-1 block text-xs text-muted-foreground">
              {t('Время в поясе салона: {timeZone}', {
                timeZone: booking.salon.timeZoneId,
              })}
            </span>
          </ContextItem>

          <ContextItem label={t('Создана')}>
            {formatDateTime(booking.createdAt, booking.salon.timeZoneId)}
          </ContextItem>

          <ContextItem label={t('Номер брони')}>
            <span className="break-all">{booking.id}</span>
          </ContextItem>
        </dl>

        {(booking.customerNote ||
          booking.barberNote ||
          booking.cancellationReason) && (
          <section
            aria-labelledby="booking-notes-title"
            className="space-y-3 border-t pt-4"
          >
            <h3 id="booking-notes-title" className="text-sm font-medium">
              {t('Заметки')}
            </h3>

            {booking.customerNote && (
              <Note label={t('Клиент')} text={booking.customerNote} />
            )}
            {booking.barberNote && (
              <Note label={t('Мастер')} text={booking.barberNote} />
            )}
            {booking.cancellationReason && (
              <Note
                label={t('Причина отмены')}
                text={booking.cancellationReason}
              />
            )}
          </section>
        )}

        {hasActions && (
          <section
            aria-labelledby="booking-actions-title"
            className="space-y-3 border-t pt-4"
          >
            <h3 id="booking-actions-title" className="text-sm font-medium">
              {t('Действия')}
            </h3>

            <div className="flex flex-col gap-2 sm:flex-row sm:flex-wrap">
              {canChangePrice && (
                <Button
                  variant="outline"
                  className="h-11 sm:h-9"
                  onClick={openPrice}
                >
                  {t('Изменить цену визита')}
                </Button>
              )}
              {canCancel && (
                <Button
                  variant="outline"
                  className="h-11 sm:h-9"
                  onClick={() => openAction('cancel')}
                >
                  {t('Отменить бронь')}
                </Button>
              )}
              {canMarkNoShow && (
                <Button
                  variant="destructive"
                  className="h-11 sm:h-9"
                  onClick={() => openAction('noShow')}
                >
                  {t('Отметить неявку')}
                </Button>
              )}
            </div>

            <p className="text-xs text-muted-foreground">
              {t(
                'Цену визита можно изменить в любом статусе, кроме отмены и неявки. Отмена и отметка неявки необратимы; заметку мастера администратор не меняет.'
              )}
            </p>
          </section>
        )}
      </div>

      {isPriceOpen && (
        <BookingPriceDialog
          description={`${formatAdminBookingTime(booking)} · ${customerName}`}
          currentPrice={booking.price}
          isPending={isPricePending}
          error={priceError}
          onSubmit={(price) => {
            void submitPrice(price)
          }}
          onClose={closePrice}
        />
      )}

      {target !== null && (
        <BookingActionDialog
          kind={target}
          booking={booking}
          isPending={pending !== null}
          error={actionError}
          onClose={closeAction}
          onConfirm={() => {
            void confirmAction(target)
          }}
        />
      )}
    </section>
  )
}

/**
 * Подтверждение действия: `alertdialog`, потому что оба действия необратимы.
 *
 * Содержимое монтируется на каждое открытие вместе с диалогом, поэтому ошибка
 * прошлой брони не появляется над следующей.
 */
function BookingActionDialog({
  kind,
  booking,
  isPending,
  error,
  onClose,
  onConfirm,
}: {
  kind: BookingActionKind
  booking: AdminBooking
  isPending: boolean
  error: string | null
  onClose: () => void
  onConfirm: () => void
}) {
  const { t } = useI18n()
  const isCancel = kind === 'cancel'

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        // Пока запрос в полёте, диалог не закрывается: результат должен быть виден.
        if (!open && !isPending) {
          onClose()
        }
      }}
    >
      <DialogContent role="alertdialog" className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>
            {isCancel ? t('Отменить бронь?') : t('Отметить неявку?')}
          </DialogTitle>
          <DialogDescription>
            {formatAdminBookingTime(booking)} ·{' '}
            {getAdminBookingCustomerName(booking.customer)}
          </DialogDescription>
        </DialogHeader>

        <div className="flex gap-2.5 rounded-lg bg-destructive/10 p-3">
          <TriangleAlert
            className="mt-0.5 size-4 shrink-0 text-destructive"
            aria-hidden
          />
          <p className="text-sm text-foreground/80">
            {isCancel
              ? t('Бронь будет отменена. Клиент и мастер увидят новый статус.')
              : t(
                  'Визит будет отмечен как неявка. Отменить это действие нельзя.'
                )}
          </p>
        </div>

        {error && (
          <p role="alert" className="text-sm text-destructive">
            {error}
          </p>
        )}

        <DialogFooter className="flex-col sm:flex-row">
          <Button
            type="button"
            variant="outline"
            className="h-11 sm:h-8"
            disabled={isPending}
            onClick={onClose}
          >
            {t('Оставить как есть')}
          </Button>
          <Button
            type="button"
            variant="destructive"
            className="h-11 sm:h-8"
            disabled={isPending}
            aria-busy={isPending}
            onClick={onConfirm}
          >
            {isPending && (
              <Loader2
                data-icon="inline-start"
                aria-hidden
                className="animate-spin"
              />
            )}
            {isCancel ? t('Отменить бронь') : t('Отметить неявку')}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

/** Заглушка правой колонки, пока бронь не выбрана. */
export function BookingDetailPlaceholder() {
  const { t } = useI18n()

  return (
    <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        <Circle className="size-4 text-muted-foreground" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{t('Выберите бронь')}</p>
        <p className="mx-auto max-w-sm text-sm text-muted-foreground">
          {t(
            'Слева список: откройте строку, чтобы увидеть клиента, мастера и действия поддержки.'
          )}
        </p>
      </div>
    </div>
  )
}

/** Состояние правой колонки: загрузка, ошибка или потерянная бронь. */
export function BookingDetailState({
  status,
  error,
  onRetry,
  onBack,
}: {
  status: AdminBookingDetailStatus
  error: string | null
  onRetry: () => void
  onBack: () => void
}) {
  const { t } = useI18n()

  if (status === 'notFound') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <Circle className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Бронь не найдена.')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Возможно, ссылка устарела. Вернитесь к списку — он покажет актуальные брони.'
            )}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={onBack}
        >
          {t('К списку')}
        </Button>
      </div>
    )
  }

  if (status === 'error') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
          <TriangleAlert className="size-4 text-destructive" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Не удалось загрузить бронь')}</p>
          <p
            role="alert"
            className="mx-auto max-w-sm text-sm text-muted-foreground"
          >
            {error ?? t('Попробуйте ещё раз.')}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={onRetry}
        >
          {t('Повторить')}
        </Button>
      </div>
    )
  }

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем бронь…')}
      </p>
      <Skeleton className="h-12 w-40" aria-hidden />
      <Skeleton className="h-6 w-60" aria-hidden />
      <Skeleton className="h-64 rounded-xl" aria-hidden />
    </div>
  )
}

function Note({ label, text }: { label: string; text: string }) {
  return (
    <div className="rounded-lg border bg-muted/40 p-3">
      <p className="text-xs font-medium tracking-wide text-muted-foreground uppercase">
        {label}
      </p>
      <p className="mt-1 text-sm break-words whitespace-pre-line">{text}</p>
    </div>
  )
}

function ContextItem({
  label,
  children,
}: {
  label: string
  children: ReactNode
}) {
  return (
    <div className="min-w-0">
      <dt className="text-xs font-medium tracking-wide text-muted-foreground uppercase">
        {label}
      </dt>
      <dd className="mt-1 text-sm">{children}</dd>
    </div>
  )
}
