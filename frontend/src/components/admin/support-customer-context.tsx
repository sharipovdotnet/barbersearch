import type { MouseEvent, ReactNode } from 'react'

import { useI18n } from '@/i18n'
import {
  getAdminSupportCustomerName,
  getAdminSupportRequesterLabel,
  type AdminSupportCustomer,
  type AdminSupportRecentBooking,
} from '@/lib/admin-support'
import { ADMIN_USER_ROLE_LABELS } from '@/lib/admin-users'
import { bookingsPath } from '@/lib/admin-path'
import { bookingStatusLabel } from '@/lib/booking-status'
import { formatDateTime, formatShortDateTime } from '@/lib/format'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * Контекст автора обращения в карточке.
 *
 * Здесь единственное место админки поддержки, где видны полные данные автора:
 * имя, email, роль, регистрация, подтверждение email, активность и последние брони.
 * Список очереди несёт только имя и email. Время брони показывается в поясе салона
 * (`salonTimeZoneId`), а не браузера — иначе оно разошлось бы с тем, что видел клиент.
 */
export function SupportCustomerContext({
  customer,
  recentBookings,
}: {
  customer: AdminSupportCustomer
  recentBookings: AdminSupportRecentBooking[]
}) {
  const { t } = useI18n()
  const customerName = getAdminSupportCustomerName(customer)

  return (
    <section
      aria-labelledby="support-customer-heading"
      className="space-y-3 border-t pt-4 lg:border-t-0 lg:pt-0"
    >
      <h3 id="support-customer-heading" className="text-sm font-medium">
        {t(getAdminSupportRequesterLabel(customer.role))}
      </h3>

      <dl className="grid gap-3 sm:grid-cols-2">
        <ContextItem label={t('ФИО')}>
          <span className="break-words">{customerName}</span>
        </ContextItem>

        <ContextItem label={t('Email')}>
          <span className="break-all">{customer.email}</span>
        </ContextItem>

        <ContextItem label={t('Роль')}>
          {t(ADMIN_USER_ROLE_LABELS[customer.role])}
        </ContextItem>

        <ContextItem label={t('Регистрация')}>
          <time dateTime={customer.createdAt}>
            {formatDateTime(customer.createdAt)}
          </time>
        </ContextItem>

        <ContextItem label={t('Email подтверждён')}>
          {customer.isEmailVerified ? t('Да') : t('Нет')}
        </ContextItem>

        <ContextItem label={t('Доступ')}>
          {customer.isActive ? t('Активен') : t('Заблокирован')}
        </ContextItem>
      </dl>

      <div className="space-y-2">
        <h4 className="text-sm font-medium">{t('Последние брони')}</h4>
        {recentBookings.length === 0 ? (
          <p className="text-sm text-muted-foreground">{t('Броней нет')}</p>
        ) : (
          <ul className="space-y-2">
            {recentBookings.map((booking) => (
              <RecentBookingItem key={booking.id} booking={booking} />
            ))}
          </ul>
        )}
      </div>
    </section>
  )
}

/**
 * Одна последняя бронь: услуга, мастер, салон, время в поясе салона и статус.
 * Ссылка на карточку брони — `href` в админке, средний клик работает.
 */
function RecentBookingItem({
  booking,
}: {
  booking: AdminSupportRecentBooking
}) {
  const { t } = useI18n()
  const path = bookingsPath(booking.id)

  return (
    <li className="min-w-0 rounded-lg border p-3 text-sm">
      <div className="flex items-start justify-between gap-2">
        <p className="min-w-0 font-medium break-words">
          {booking.serviceName}
        </p>
        <a
          href={path}
          className="inline-flex min-h-11 shrink-0 items-center rounded-md text-sm font-medium underline-offset-4 hover:underline focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none sm:min-h-8"
          onClick={(event: MouseEvent<HTMLAnchorElement>) => {
            if (!isPlainClick(event)) {
              return
            }

            event.preventDefault()
            navigate(path)
          }}
        >
          {t('Открыть бронь')}
        </a>
      </div>
      <p className="mt-0.5 text-xs break-words text-muted-foreground">
        {t('{barber} · {salon}', {
          barber: booking.barberName,
          salon: booking.salonName,
        })}
      </p>
      <p className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-xs">
        <time dateTime={booking.startAt} className="tabular-nums">
          {formatShortDateTime(booking.startAt, booking.salonTimeZoneId)}
        </time>
        <span className="text-muted-foreground">
          {bookingStatusLabel(booking.status)}
        </span>
      </p>
    </li>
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
