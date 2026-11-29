import { useEffect } from 'react'

import { AccountAccess } from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { FavoritesScreen } from '@/components/account/favorites-screen'
import { useI18n } from '@/i18n'

/**
 * «Избранное» в личном кабинете.
 *
 * Отдельный адрес, а не блок на `/account`: у списка есть удаление и пустое
 * состояние с переходом к поиску, на него можно дать ссылку, а блок на записях
 * остаётся коротким превью. Экран списка монтируется только после проверки
 * сессии — до этого видны общие гейты кабинета.
 */
export function AccountFavoritesPage() {
  const { locale, t } = useI18n()

  useEffect(() => {
    document.title = t('Избранное — BarberSearch')
  }, [locale, t])

  return (
    <AccountAccess
      title={t('Войдите, чтобы увидеть избранное')}
      description={t(
        'Здесь мастера, которых вы отметили сердцем: откройте карточку, чтобы записаться. Вход по email и паролю.'
      )}
    >
      {(user) => (
        <AccountShell
          user={user}
          section="favorites"
          title={t('Избранное')}
          description={t(
            'Мастера, к которым хочется вернуться. Откройте карточку, чтобы записаться.'
          )}
        >
          <FavoritesScreen userId={user.id} />
        </AccountShell>
      )}
    </AccountAccess>
  )
}
