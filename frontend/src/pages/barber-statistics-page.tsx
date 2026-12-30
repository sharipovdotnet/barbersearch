import { useEffect } from 'react'
import { ChartNoAxesColumn } from 'lucide-react'

import { SignInGate } from '@/components/account/account-gates'
import { BarberCabinetNav } from '@/components/barber/barber-cabinet-nav'
import {
  BarberCabinetSkeleton,
  BarberProfileMissingGate,
  BarberRoleGate,
  BarberUnreadBell,
} from '@/components/barber/barber-cabinet-gates'
import { BarberStatisticsScreen } from '@/components/barber/statistics/barber-statistics-screen'
import { SessionUnavailable } from '@/components/session-unavailable'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import { BARBER_STATISTICS_PATH } from '@/lib/barber-cabinet-path'

/**
 * `/barber/statistics` — страница статистики мастера.
 *
 * Гейты те же, что у профиля и салонов: пока сессия, роль и привязанный профиль
 * не проверены, запрос статистики не уходит. Свой заголовок, а не
 * `BarberCabinetHeading`: тот про записи. Ширина — как у остальных страниц кабинета.
 */
export function BarberStatisticsPage() {
  const { status, user } = useSession()
  const { t, locale } = useI18n()

  useEffect(() => {
    document.title = t('Статистика — Klipp')
  }, [t, locale])

  return (
    <div className="mx-auto w-full max-w-5xl px-4 py-8 sm:py-10">
      {status === 'loading' && (
        <div className="space-y-5">
          <p role="status" className="sr-only">
            {t('Загружаем статистику…')}
          </p>
          <BarberCabinetSkeleton />
        </div>
      )}

      {status === 'unavailable' && (
        <div className="flex min-h-[55vh] items-center justify-center py-6">
          <SessionUnavailable />
        </div>
      )}

      {status === 'anonymous' && (
        <div className="flex min-h-[55vh] items-center justify-center py-6">
          <SignInGate
            title={t('Войдите, чтобы увидеть статистику')}
            description={t(
              'Войдите, чтобы видеть визиты, оборот, клиентов и услуги.'
            )}
            redirectTo={BARBER_STATISTICS_PATH}
          />
        </div>
      )}

      {status === 'authenticated' && user && user.role !== 'Barber' && (
        <div className="flex min-h-[55vh] items-center justify-center py-6">
          <BarberRoleGate role={user.role} />
        </div>
      )}

      {status === 'authenticated' && user && user.role === 'Barber' && (
        user.barberProfileId === null ? (
          <div className="flex min-h-[55vh] items-center justify-center py-6">
            <BarberProfileMissingGate />
          </div>
        ) : (
          <div className="space-y-5">
            <header className="flex items-start gap-3">
              <div className="flex size-10 shrink-0 items-center justify-center rounded-full bg-muted">
                <ChartNoAxesColumn
                  className="size-5 text-muted-foreground"
                  aria-hidden
                />
              </div>
              <div className="min-w-0 flex-1">
                <h1 className="font-heading text-2xl font-semibold tracking-tight break-words sm:text-3xl">
                  {t('Статистика')}
                </h1>
                <p className="mt-1 text-sm text-muted-foreground">
                  {t(
                    'Как идут дела за период: визиты, деньги, клиенты и услуги.'
                  )}
                </p>
              </div>
              <BarberUnreadBell />
            </header>

            <BarberCabinetNav active="statistics" userId={user.id} />

            <BarberStatisticsScreen
              key={user.barberProfileId}
              barberProfileId={user.barberProfileId}
            />
          </div>
        )
      )}
    </div>
  )
}
