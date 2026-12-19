import { useEffect, type MouseEvent } from 'react'
import { ChevronRight, LifeBuoy, MessageCircle, type LucideIcon } from 'lucide-react'

import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { buttonVariants } from '@/components/ui/button'
import { useI18n } from '@/i18n'
import { ACCOUNT_PATH, ACCOUNT_SUPPORT_PATH } from '@/lib/account-path'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * «Сообщения» личного кабинета — хаб раздела (`/account/messages`).
 *
 * Сам чат с поддержкой живёт на отдельной вложенной странице
 * `/account/messages/support`: у раздела будут и другие внутренние экраны,
 * поэтому хаб только перечисляет их и остаётся расширяемым. Личных сообщений в
 * API пока нет, поэтому ниже честный пустой ящик без запросов и фальшивых строк:
 * уведомления о записях остаются в «Записях».
 */

const MESSAGE_SECTIONS: readonly {
  href: string
  title: string
  description: string
  icon: LucideIcon
}[] = [
  {
    href: ACCOUNT_SUPPORT_PATH,
    title: 'Поддержка',
    description: 'Чат с поддержкой: записи, оплата и аккаунт.',
    icon: LifeBuoy,
  },
]

export function AccountMessagesPage() {
  const { locale, t } = useI18n()

  useEffect(() => {
    document.title = t('Сообщения — Klipp')
  }, [locale, t])

  return (
    <AccountAccess
      title={t('Войдите, чтобы открыть сообщения')}
      description={t(
        'Личные сообщения и обращения в поддержку. Выберите раздел, чтобы открыть его. Вход по email и паролю.'
      )}
    >
      {(user) => (
        <AccountShell
          user={user}
          section="messages"
          title={t('Сообщения')}
          description={t(
            'Личные сообщения и обращения в поддержку. Выберите раздел, чтобы открыть его.'
          )}
        >
          <div className="flex flex-col gap-6">
            <nav aria-label={t('Разделы сообщений')}>
              <ul className="flex flex-col gap-3">
                {MESSAGE_SECTIONS.map((item) => {
                  const Icon = item.icon

                  return (
                    <li key={item.href}>
                      <a
                        href={item.href}
                        className="group flex items-center gap-3 rounded-xl border bg-card p-4 text-card-foreground transition-colors outline-none hover:bg-muted/50 focus-visible:ring-3 focus-visible:ring-ring/50"
                        onClick={(event: MouseEvent<HTMLAnchorElement>) => {
                          if (isPlainClick(event)) {
                            event.preventDefault()
                            navigate(item.href)
                          }
                        }}
                      >
                        <span className="flex size-10 shrink-0 items-center justify-center rounded-full bg-muted">
                          <Icon
                            className="size-5 text-muted-foreground"
                            aria-hidden
                          />
                        </span>
                        <span className="min-w-0 flex-1">
                          <span className="block font-medium break-words">
                            {t(item.title)}
                          </span>
                          <span className="mt-0.5 block text-sm break-words text-muted-foreground">
                            {t(item.description)}
                          </span>
                        </span>
                        <ChevronRight
                          className="size-4 shrink-0 text-muted-foreground"
                          aria-hidden
                        />
                      </a>
                    </li>
                  )
                })}
              </ul>
            </nav>

            <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
              <div className="flex size-10 items-center justify-center rounded-full bg-muted">
                <MessageCircle
                  className="size-4 text-muted-foreground"
                  aria-hidden
                />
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
                onClick={(event: MouseEvent<HTMLAnchorElement>) => {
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
          </div>
        </AccountShell>
      )}
    </AccountAccess>
  )
}
