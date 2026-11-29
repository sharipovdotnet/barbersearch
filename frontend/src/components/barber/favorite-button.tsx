import { useEffect, useRef, useState } from 'react'
import { Heart, Loader2 } from 'lucide-react'

import { LoginDialog } from '@/components/login-dialog'
import { Button } from '@/components/ui/button'
import { useFavorites } from '@/hooks/use-favorites'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import type { BarberProfile } from '@/lib/catalog'
import { cn } from '@/lib/utils'

/**
 * Сердце «В избранное» на публичной карточке барбера.
 *
 * Состояние приходит из общего магазина (`useFavorites`): тот же id-набор читает
 * блок «Избранные» в кабинете, поэтому сердце и список не расходятся. Гость
 * не видит ошибку — клик открывает существующий `LoginDialog`, а после входа
 * отложенное добавление выполняется само: `pendingAdd` ждёт появления `user`.
 *
 * Свою карточку добавлять некуда, поэтому для владельца профиля кнопки нет:
 * это дешевле и честнее, чем disabled-кнопка с объяснением.
 */
export function FavoriteButton({ profile }: { profile: BarberProfile }) {
  const { t } = useI18n()
  const { status: sessionStatus, user } = useSession()
  const favorites = useFavorites(user?.id ?? null)
  const { toggle } = favorites

  const [isLoginOpen, setIsLoginOpen] = useState(false)
  const [isPending, setIsPending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  /** Гость кликнул сердце: после входа добавим именно этого барбера. */
  const [pendingAdd, setPendingAdd] = useState<string | null>(null)
  /** StrictMode запускает эффекты дважды: одно отложенное добавление — один POST. */
  const handledPendingRef = useRef<string | null>(null)

  // Вход завершился, и в сессии появился пользователь: доделываем клик гостя.
  useEffect(() => {
    if (pendingAdd === null || user === null) {
      return
    }

    if (handledPendingRef.current === pendingAdd) {
      return
    }

    const target = pendingAdd
    handledPendingRef.current = target
    setPendingAdd(null)
    setError(null)
    setIsPending(true)

    void toggle(target).then((result) => {
      setIsPending(false)

      if (!result.ok) {
        setError(result.message)
      }
    })
  }, [pendingAdd, user, toggle])

  // Своя карточка: избранное — про других барберов.
  if (user !== null && user.id === profile.userId) {
    return null
  }

  const isFavorite = favorites.isFavorite(profile.id)
  const isDisabled =
    isPending ||
    sessionStatus === 'loading' ||
    favorites.status === 'loading'

  async function runToggle(barberProfileId: string) {
    setError(null)
    setIsPending(true)

    const result = await toggle(barberProfileId)

    setIsPending(false)

    if (!result.ok) {
      // `requiresSignIn` тоже показываем текстом: если cookie-сессия истекла,
      // транспорт уже попробовал её продлить, и второй диалог входа здесь не нужен.
      setError(result.message)
    }
  }

  function handleClick() {
    if (isDisabled) {
      return
    }

    setError(null)

    if (sessionStatus !== 'authenticated' || user === null) {
      handledPendingRef.current = null
      setPendingAdd(profile.id)
      setIsLoginOpen(true)
      return
    }

    void runToggle(profile.id)
  }

  return (
    <div className="flex w-full flex-col gap-2 sm:w-auto sm:items-end">
      <Button
        type="button"
        variant="outline"
        aria-pressed={isFavorite}
        aria-busy={isPending}
        disabled={isDisabled}
        className="h-11 w-full sm:h-8 sm:w-auto"
        onClick={handleClick}
      >
        {isPending ? (
          <Loader2
            data-icon="inline-start"
            aria-hidden
            className="animate-spin"
          />
        ) : (
          <Heart
            data-icon="inline-start"
            aria-hidden
            className={cn(isFavorite && 'fill-current')}
          />
        )}
        {isFavorite ? t('В избранном') : t('В избранное')}
      </Button>

      {error !== null && (
        <p role="alert" className="text-sm text-destructive sm:max-w-60">
          {error}
        </p>
      )}

      <LoginDialog
        trigger={null}
        open={isLoginOpen}
        onOpenChange={setIsLoginOpen}
        redirectTo={null}
      />
    </div>
  )
}
