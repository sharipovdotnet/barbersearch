import { useEffect } from 'react'
import { MessageCircle } from 'lucide-react'

import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { buttonVariants } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { ACCOUNT_PATH } from '@/lib/account-path'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * «Сообщения» личного кабинета.
 *
 * Страница — честный пустой ящик: API личных сообщений и пользовательских
 * уведомлений нет, поэтому экран не делает запросов и не рисует фальшивые
 * строки. Уведомления о записях остаются в «Записях», куда ведёт единственное
 * действие пустого состояния.
 */
export function AccountMessagesPage() {
  const { locale, t } = useI18n()

  useEffect(() => {
    document.title = t('Сообщения — Klipp')
  }, [locale, t])

  return (
    <AccountAccess
      title={t('Войдите, чтобы открыть сообщения')}
      description={t(
        'Личной переписки пока нет, а уведомления о записях доступны в «Записях» после входа. Вход по email и паролю.'
      )}
    >
      {(user) => (
        <AccountShell
          user={user}
          section="messages"
          title={t('Сообщения')}
          description={t(
            'Личные сообщения появятся здесь, когда переписка станет доступна. Уведомления о записях остаются в «Записях».'
          )}
        >
          <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
            <div className="flex size-10 items-center justify-center rounded-full bg-muted">
              <MessageCircle className="size-4 text-muted-foreground" aria-hidden />
            </div>
            <div className="space-y-1">
              <h2 className="font-heading text-lg font-semibold tracking-tight">
                {t('Сообщений пока нет')}
              </h2>
              <p className="mx-auto max-w-sm text-sm text-muted-foreground">
                {t(
                  'Личной переписки в Klipp пока нет. Уведомления о записях и их изменениях остаются в «Записях».'
                )}
              </p>
            </div>
            <a
              href={ACCOUNT_PATH}
              className={cn(
                buttonVariants({ variant: 'outline', size: 'sm' }),
                'h-11 px-4 sm:h-9'
              )}
              onClick={(event) => {
                // Ctrl/Cmd-клик не перехватываем: ссылка должна открываться в новой вкладке.
                if (!isPlainClick(event)) {
                  return
                }

                event.preventDefault()
                navigate(ACCOUNT_PATH)
              }}
            >
              {t('Открыть записи')}
            </a>
          </div>
        </AccountShell>
      )}
    </AccountAccess>
  )
}
