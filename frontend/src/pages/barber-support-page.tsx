import { useEffect } from 'react'
import { LifeBuoy } from 'lucide-react'

import { SignInGate } from '@/components/account/account-gates'
import { BarberCabinetNav } from '@/components/barber/barber-cabinet-nav'
import {
  BarberCabinetSkeleton,
  BarberProfileMissingGate,
  BarberRoleGate,
  BarberUnreadBell,
} from '@/components/barber/barber-cabinet-gates'
import { SessionUnavailable } from '@/components/session-unavailable'
import { SupportChat } from '@/components/support/support-chat'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import { BARBER_SUPPORT_PATH } from '@/lib/barber-cabinet-path'

/**
 * `/barber/support` — поддержка в кабинете мастера.
 *
 * Тот же чат, что в кабинете клиента: `SupportChat` получает id пользователя, а
 * сервер сам определяет владельца переписки. Гейты те же, что у остальных
 * разделов кабинета, поэтому аноним, клиент и мастер без профиля не уходят в
 * `/support/*` и не получают `401`/`403` вместо объяснения. Страница не обещает
 * личной переписки с клиентами — только ответ поддержки.
 */
export function BarberSupportPage() {
  const { status, user } = useSession()
  const { t, locale } = useI18n()

  useEffect(() => {
    document.title = t('Поддержка — Klipp')
  }, [t, locale])

  return (
    <div className="mx-auto w-full max-w-5xl px-4 py-8 sm:py-10">
      {status === 'loading' && (
        <div className="space-y-5">
          <p role="status" className="sr-only">
            {t('Загружаем поддержку…')}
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
            title={t('Войдите, чтобы открыть поддержку')}
            description={t(
              'Чат с поддержкой доступен после входа. Вход по email и паролю.'
            )}
            redirectTo={BARBER_SUPPORT_PATH}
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
                <LifeBuoy
                  className="size-5 text-muted-foreground"
                  aria-hidden
                />
              </div>
              <div className="min-w-0 flex-1">
                <h1 className="font-heading text-2xl font-semibold tracking-tight break-words sm:text-3xl">
                  {t('Поддержка')}
                </h1>
                <p className="mt-1 text-sm text-muted-foreground">
                  {t(
                    'Опишите вопрос — поддержка ответит здесь. Переписка сохранится.'
                  )}
                </p>
              </div>
              <BarberUnreadBell />
            </header>

            <BarberCabinetNav active="support" userId={user.id} />

            <SupportChat userId={user.id} />
          </div>
        )
      )}
    </div>
  )
}
