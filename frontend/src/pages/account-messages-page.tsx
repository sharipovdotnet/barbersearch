import { useEffect } from 'react'

import { SupportChat } from '@/components/account/support-chat'
import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { useI18n } from '@/i18n'

/**
 * «Поддержка» личного кабинета (маршрут `/account/messages`).
 *
 * Раздел в рейле по-прежнему называется «Сообщения»: маршрут и `section` не
 * меняем, чтобы не ломать ссылки и историю. Сам экран — чат с поддержкой:
 * переписка хранится в состоянии `SupportChat` и сбрасывается при смене
 * аккаунта, потому что `AccountShell` пересобирает тело по id пользователя.
 */
export function AccountMessagesPage() {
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
            'Задайте вопрос о записях, оплате или аккаунте — поддержка ответит в этом окне.'
          )}
        >
          <SupportChat />
        </AccountShell>
      )}
    </AccountAccess>
  )
}
