import { useEffect, type ReactNode } from 'react'

import {
  AdminForbidden,
  AdminNotFound,
  AdminPageSkeleton,
  AdminSignInGate,
} from '@/components/admin/admin-gate'
import { AdminRail } from '@/components/admin/admin-rail'
import { AdminQueuesProvider } from '@/components/admin/admin-queues-provider'
import { AuditScreen } from '@/components/admin/audit-screen'
import { BarberRequestsScreen } from '@/components/admin/barber-requests-screen'
import { BarbersScreen } from '@/components/admin/barbers-screen'
import { BookingsScreen } from '@/components/admin/bookings-screen'
import { CatalogueScreen } from '@/components/admin/catalogue-screen'
import { PhotosScreen } from '@/components/admin/photos-screen'
import { ReviewsScreen } from '@/components/admin/reviews-screen'
import { StatisticsScreen } from '@/components/admin/statistics-screen'
import { SummaryScreen } from '@/components/admin/summary-screen'
import { SupportScreen } from '@/components/admin/support-screen'
import { UsersScreen } from '@/components/admin/users-screen'
import { SessionUnavailable } from '@/components/session-unavailable'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import {
  isAdminPath,
  parseAdminPath,
  reviewsPath,
  type AdminRoute,
} from '@/lib/admin-path'
import { navigate, useLocation } from '@/lib/router'

const ADMIN_TITLES = {
  summary: 'Сводка — администрирование Klipp',
  statistics: 'Статистика — администрирование Klipp',
  reviews: 'Отзывы — администрирование Klipp',
  photos: 'Фото — администрирование Klipp',
  barbers: 'Мастера — администрирование Klipp',
  catalogue: 'Каталог — администрирование Klipp',
  users: 'Пользователи — администрирование Klipp',
  barberRequests: 'Заявки — администрирование Klipp',
  bookings: 'Брони — администрирование Klipp',
  support: 'Обращения — администрирование Klipp',
  audit: 'Журнал — администрирование Klipp',
} as const

/** Заголовок вкладки по маршруту: `notFound` показывается как отзывы. */
function titleFor(route: AdminRoute): string {
  switch (route.kind) {
    case 'summary':
      return ADMIN_TITLES.summary
    case 'statistics':
      return ADMIN_TITLES.statistics
    case 'barbers':
      return ADMIN_TITLES.barbers
    case 'users':
      return ADMIN_TITLES.users
    case 'barberRequests':
      return ADMIN_TITLES.barberRequests
    case 'catalogue':
      return ADMIN_TITLES.catalogue
    case 'photos':
      return ADMIN_TITLES.photos
    case 'bookings':
      return ADMIN_TITLES.bookings
    case 'support':
      return ADMIN_TITLES.support
    case 'audit':
      return ADMIN_TITLES.audit
    default:
      return ADMIN_TITLES.reviews
  }
}

function splitLocation(location: string): { pathname: string; search: string } {
  const index = location.indexOf('?')

  return index === -1
    ? { pathname: location, search: '' }
    : { pathname: location.slice(0, index), search: location.slice(index) }
}

/**
 * Раздел администрирования.
 *
 * Клиентская проверка роли — только UX: действия всё равно закрыты политикой
 * `AdminOnly` на сервере. Аноним видит вход, пользователь без роли — отказ,
 * и данные при этом не запрашиваются.
 */
export function AdminPage() {
  const location = useLocation()
  const { pathname, search } = splitLocation(location)
  const route = parseAdminPath(pathname, search)
  const { status, user } = useSession()
  const { locale, t } = useI18n()
  const tab = route.kind === 'reviews' ? route.tab : 'pending'
  const title = t(titleFor(route))

  // `/admin` — тот же экран, но канонический адрес ведёт на очередь отзывов.
  useEffect(() => {
    if (pathname !== '/admin') {
      return
    }

    navigate(reviewsPath(tab), { replace: true })
  }, [pathname, tab])

  useEffect(() => {
    document.title = title

    // noindex не защищает данные — API закрыт ролью; это только гигиена выдачи.
    const meta = document.createElement('meta')
    meta.name = 'robots'
    meta.content = 'noindex, nofollow'
    document.head.append(meta)

    return () => meta.remove()
  }, [title, locale])

  if (status === 'loading') {
    return <AdminPageSkeleton />
  }

  // До проверки роли: иначе неизвестная сессия выглядела бы как «Нет доступа».
  if (status === 'unavailable') {
    return (
      <div className="mx-auto flex min-h-[60vh] w-full max-w-md items-center px-4 py-8">
        <SessionUnavailable />
      </div>
    )
  }

  if (status === 'anonymous') {
    return (
      <div className="mx-auto flex min-h-[60vh] w-full max-w-md items-center px-4 py-8">
        <AdminSignInGate returnTo={location} />
      </div>
    )
  }

  if (!user || user.role !== 'Admin') {
    return (
      <div className="mx-auto flex min-h-[60vh] w-full max-w-md items-center px-4 py-8">
        <AdminForbidden />
      </div>
    )
  }

  if (!isAdminPath(pathname) || route.kind === 'notFound') {
    return (
      <AdminShell>
        <AdminNotFound />
      </AdminShell>
    )
  }

  if (route.kind === 'summary') {
    // Полноэкранной карточки у сводки нет, поэтому рейл остаётся и на мобильном.
    return (
      <AdminShell>
        <SummaryScreen />
      </AdminShell>
    )
  }

  if (route.kind === 'statistics') {
    // У статистики тоже нет карточки: период и секции живут на одной странице.
    return (
      <AdminShell>
        <StatisticsScreen />
      </AdminShell>
    )
  }

  if (route.kind === 'barbers') {
    return (
      <AdminShell hideRailOnMobile={route.barberId !== null}>
        <BarbersScreen barberId={route.barberId} status={route.status} />
      </AdminShell>
    )
  }

  if (route.kind === 'users') {
    return (
      <AdminShell hideRailOnMobile={route.userId !== null}>
        <UsersScreen userId={route.userId} />
      </AdminShell>
    )
  }

  if (route.kind === 'barberRequests') {
    return (
      <AdminShell hideRailOnMobile={route.requestId !== null}>
        <BarberRequestsScreen
          requestId={route.requestId}
          status={route.status}
        />
      </AdminShell>
    )
  }

  if (route.kind === 'catalogue') {
    return (
      <AdminShell>
        <CatalogueScreen tab={route.tab} />
      </AdminShell>
    )
  }

  if (route.kind === 'photos') {
    return (
      <AdminShell>
        <PhotosScreen tab={route.tab} />
      </AdminShell>
    )
  }

  if (route.kind === 'bookings') {
    return (
      <AdminShell hideRailOnMobile={route.bookingId !== null}>
        <BookingsScreen bookingId={route.bookingId} />
      </AdminShell>
    )
  }

  if (route.kind === 'support') {
    return (
      <AdminShell hideRailOnMobile={route.requestId !== null}>
        <SupportScreen requestId={route.requestId} status={route.status} />
      </AdminShell>
    )
  }

  if (route.kind === 'audit') {
    return (
      <AdminShell>
        <AuditScreen />
      </AdminShell>
    )
  }

  return (
    <AdminShell hideRailOnMobile={route.reviewId !== null}>
      <ReviewsScreen tab={route.tab} reviewId={route.reviewId} />
    </AdminShell>
  )
}

/**
 * Каркас раздела администрирования: рейл и экран.
 *
 * Внутри — `AdminQueuesProvider`: один опрос сводки обслуживает и счётчики рейла,
 * и экран «Сводка». Провайдер стоит здесь, а не на каждом экране, потому что
 * переходы между разделами не должны заводить новый запрос; ветки `AdminPage`
 * возвращают один и тот же `AdminShell`, поэтому его состояние переживает навигацию.
 */
function AdminShell({
  children,
  hideRailOnMobile = false,
}: {
  children: ReactNode
  hideRailOnMobile?: boolean
}) {
  return (
    <AdminQueuesProvider>
      <div className="mx-auto grid w-full max-w-6xl gap-6 px-4 py-6 lg:grid-cols-[13rem_minmax(0,1fr)] lg:items-start lg:py-8">
        {/* `min-w-0` на обоих столбцах: без него горизонтальный рейл растягивает
            grid-элемент по min-content, и страница получает горизонтальный скролл на 320. */}
        <div className={hideRailOnMobile ? 'hidden min-w-0 lg:block' : 'min-w-0'}>
          <AdminRail />
        </div>
        <div className="min-w-0">{children}</div>
      </div>
    </AdminQueuesProvider>
  )
}
