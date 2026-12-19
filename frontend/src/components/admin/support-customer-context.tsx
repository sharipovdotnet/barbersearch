import { ExternalLink } from 'lucide-react'
import type { MouseEvent, ReactNode } from 'react'

import { useI18n } from '@/i18n'
import {
  getAdminSupportCustomerName,
  type AdminSupportCustomer,
  type AdminSupportRecentBooking,
} from '@/lib/admin-support'
import { ADMIN_USER_ROLE_LABELS } from '@/lib/admin-users'
import { bookingsPath, usersPath } from '@/lib/admin-path'
import { bookingStatusLabel } from '@/lib/booking-status'
import { formatDateTime, formatShortDateTime } from '@/lib/format'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * Контекст клиента в карточке обращения.
 *
 * Здесь единственное место админки поддержки, где видны полные данные клиента:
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
  const userLink = usersPath(customer.id)
  const bookingsLink = bookingsPath()

  return (
    <section
      aria-labelledby="support-customer-heading"
      className="space-y-3 border-t pt-4"
    >
      <h3 id="support-customer-heading" className="text-sm font-medium">
        {t('Клиент')}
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

      <div className="flex flex-wrap gap-x-4 gap-y-1">
        <AdminLink href={userLink} label={t('Открыть пользователя')} />
        <AdminLink href={bookingsLink} label={t('Открыть брони')} />
      </div>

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
      <p className="font-medium break-words">{booking.serviceName}</p>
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
      <a
        href={path}
        className="mt-1 inline-flex min-h-11 items-center rounded-md text-sm font-medium underline-offset-4 hover:underline focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none sm:min-h-8"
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
    </li>
  )
}

/** Внутренняя ссылка админки: настоящий `href`, SPA-переход только на левый клик. */
function AdminLink({ href, label }: { href: string; label: string }) {
  return (
    <a
      href={href}
      className={cn(
        'inline-flex min-h-11 items-center gap-1 rounded-md text-sm font-medium',
        'underline-offset-4 hover:underline focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none sm:min-h-8'
      )}
      onClick={(event: MouseEvent<HTMLAnchorElement>) => {
        if (!isPlainClick(event)) {
          return
        }

        event.preventDefault()
        navigate(href)
      }}
    >
      {label}
      <ExternalLink className="size-3.5" aria-hidden />
    </a>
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
