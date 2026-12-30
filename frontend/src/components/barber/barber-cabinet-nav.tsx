import type { MouseEvent } from 'react'
import {
  CalendarCheck,
  CalendarClock,
  ChartNoAxesColumn,
  LifeBuoy,
  MapPin,
  UserRound,
  type LucideIcon,
} from 'lucide-react'

import { useSupportUnread } from '@/hooks/use-support-unread'
import {
  BARBER_CABINET_PATH,
  BARBER_PROFILE_PATH,
  BARBER_SALONS_PATH,
  BARBER_SCHEDULE_PATH,
  BARBER_STATISTICS_PATH,
  BARBER_SUPPORT_PATH,
} from '@/lib/barber-cabinet-path'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'
import { useI18n } from '@/i18n'

type Section =
  | 'bookings'
  | 'statistics'
  | 'schedule'
  | 'salons'
  | 'profile'
  | 'support'

const ITEMS: readonly {
  section: Section
  href: string
  label: string
  icon: LucideIcon
}[] = [
  {
    section: 'bookings',
    href: BARBER_CABINET_PATH,
    label: 'Записи',
    icon: CalendarCheck,
  },
  {
    section: 'statistics',
    href: BARBER_STATISTICS_PATH,
    label: 'Статистика',
    icon: ChartNoAxesColumn,
  },
  {
    section: 'schedule',
    href: BARBER_SCHEDULE_PATH,
    label: 'Расписание',
    icon: CalendarClock,
  },
  {
    section: 'salons',
    href: BARBER_SALONS_PATH,
    label: 'Салоны',
    icon: MapPin,
  },
  {
    section: 'profile',
    href: BARBER_PROFILE_PATH,
    label: 'Профиль',
    icon: UserRound,
  },
  {
    section: 'support',
    href: BARBER_SUPPORT_PATH,
    label: 'Поддержка',
    icon: LifeBuoy,
  },
]

/**
 * Шесть разделов кабинета барбера: записи клиентов, статистика, расписание, салоны,
 * профиль и поддержка.
 *
 * Ссылки настоящие, поэтому средний клик и «открыть в новой вкладке» работают;
 * `aria-current` помечает текущий раздел. На 320 px шесть подписей в строку не
 * влезают, поэтому там сетка `grid-cols-3` (3 + 3) с ячейками 44 px; с `sm:` —
 * прежняя строка `inline-flex` с переносом. У «Поддержки» тот же бейдж
 * непрочитанных, что у «Сообщений» в кабинете клиента: число видно, а доступное
 * имя ссылки хранит точный счётчик.
 */
export function BarberCabinetNav({
  active,
  userId,
}: {
  active: Section
  userId: string
}) {
  const { t } = useI18n()
  const supportUnread = useSupportUnread(userId)

  return (
    <nav aria-label={t('Разделы кабинета мастера')} className="mb-5">
      <ul className="grid w-full grid-cols-3 gap-1 rounded-lg border bg-muted/40 p-1 sm:inline-flex sm:w-auto sm:flex-wrap">
        {ITEMS.map((item) => {
          const Icon = item.icon
          const isCurrent = item.section === active
          const unreadCount =
            item.section === 'support' ? supportUnread.count : null
          const hasUnread = unreadCount !== null && unreadCount > 0
          const label = t(item.label)

          return (
            <li key={item.section} className="min-w-0 sm:flex-none">
              <a
                href={item.href}
                aria-current={isCurrent ? 'page' : undefined}
                className={cn(
                  'relative flex h-11 min-w-0 items-center justify-center gap-1.5 rounded-md px-1 text-sm transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-8 sm:gap-2 sm:px-3',
                  isCurrent
                    ? 'bg-background font-medium text-foreground shadow-sm'
                    : 'text-muted-foreground hover:text-foreground'
                )}
                onClick={(event: MouseEvent<HTMLAnchorElement>) => {
                  if (isPlainClick(event)) {
                    event.preventDefault()
                    navigate(item.href)
                  }
                }}
              >
                <Icon className="hidden size-4 shrink-0 sm:block" aria-hidden />
                <span
                  aria-hidden={hasUnread ? true : undefined}
                  className="truncate"
                >
                  {label}
                </span>
                {hasUnread && (
                  <span className="sr-only">
                    {t('Поддержка, непрочитанных: {count}', {
                      count: unreadCount,
                    })}
                  </span>
                )}
                {hasUnread && (
                  <span
                    aria-hidden
                    className="absolute -top-1 -right-1 inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-xs leading-none font-medium text-primary-foreground tabular-nums sm:static sm:ml-1"
                  >
                    {unreadCount > 99 ? '99+' : unreadCount}
                  </span>
                )}
              </a>
            </li>
          )
        })}
      </ul>
    </nav>
  )
}
