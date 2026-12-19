import { useEffect, type MouseEvent } from 'react'
import { ArrowLeft } from 'lucide-react'

import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { SupportChat } from '@/components/account/support-chat'
import { buttonVariants } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { ACCOUNT_MESSAGES_PATH } from '@/lib/account-path'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * «Поддержка» личного кабинета — вложенная страница раздела «Сообщения»
 * (`/account/messages/support`).
 *
 * Чат остаётся отдельным экраном, а не блоком хаба: у раздела «Сообщения»
 * будут и другие внутренние страницы. Переписка живёт на сервере, а `SupportChat`
 * получает id пользователя: при смене аккаунта тело `AccountShell`
 * пересобирается по id, поэтому чужая переписка не остаётся на экране. Ссылка
 * назад ведёт на хаб `/account/messages`.
 */
export function AccountSupportPage() {
  const { locale, t } = useI18n()

  useEffect(() => {
    document.title = t('Поддержка — Klipp')
  }, [locale, t])

  return (
    <AccountAccess
      title={t('Войдите, чтобы открыть поддержку')}
      description={t(
        'Чат с поддержкой доступен после входа. Вход по email и паролю.'
      )}
    >
      {(user) => (
        <AccountShell
          user={user}
          section="messages"
          title={t('Поддержка')}
          description={t(
            'Обращения в поддержку: опишите вопрос — переписка сохранится здесь.'
          )}
        >
          <div className="flex flex-col gap-4">
            <a
              href={ACCOUNT_MESSAGES_PATH}
              className={cn(
                buttonVariants({ variant: 'ghost', size: 'sm' }),
                'h-11 self-start px-3 sm:h-9'
              )}
              onClick={(event: MouseEvent<HTMLAnchorElement>) => {
                // Ctrl/Cmd-клик не перехватываем: ссылка должна открываться в новой вкладке.
                if (!isPlainClick(event)) {
                  return
                }

                event.preventDefault()
                navigate(ACCOUNT_MESSAGES_PATH)
              }}
            >
              <ArrowLeft data-icon="inline-start" aria-hidden />
              {t('Назад к сообщениям')}
            </a>

            <SupportChat userId={user.id} />
          </div>
        </AccountShell>
      )}
    </AccountAccess>
  )
}
