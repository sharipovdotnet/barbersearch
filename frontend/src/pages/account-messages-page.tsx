import { useEffect, type MouseEvent } from 'react'
import { ChevronRight, LifeBuoy, type LucideIcon } from 'lucide-react'

import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { useI18n } from '@/i18n'
import { ACCOUNT_SUPPORT_PATH } from '@/lib/account-path'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * «Сообщения» личного кабинета — хаб раздела (`/account/messages`).
 *
 * Сам чат с поддержкой живёт на отдельной вложенной странице
 * `/account/messages/support`: у раздела будут и другие внутренние экраны,
 * поэтому хаб только перечисляет внутренние страницы (сейчас — «Поддержка»)
 * и остаётся расширяемым для будущих разделов.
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
        </AccountShell>
      )}
    </AccountAccess>
  )
}
