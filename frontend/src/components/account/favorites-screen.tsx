import { useCallback, useEffect, useRef, useState } from 'react'
import { Heart, X } from 'lucide-react'

import { BookingsErrorState, SignInGate } from '@/components/account/account-gates'
import { FavoriteBarberCard } from '@/components/account/favorite-barber-card'
import { buttonVariants } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import { useFavorites } from '@/hooks/use-favorites'
import { useI18n } from '@/i18n'
import { ACCOUNT_FAVORITES_PATH } from '@/lib/account-path'
import type { FavoriteBarber } from '@/lib/favorites'
import { goToSection, isPlainClick } from '@/lib/router'
import { cn } from '@/lib/utils'

/** Шесть заглушек повторяют сетку будущих карточек, чтобы высота не прыгала. */
const SKELETON_CARDS = [0, 1, 2, 3, 4, 5] as const

/**
 * Список избранного на странице кабинета.
 *
 * Монтируется только после проверки сессии (`AccountAccess`): анонимный экран
 * иначе сходил бы за списком и получил `401` вместо гейта.
 *
 * Видимый список — это пересечение ответа сервера и id-набора общего стора:
 * после удаления сервер отвечает `204` без строки, поэтому сама строка исчезает
 * за счёт фильтра, а не локальной правки массива.
 *
 * Фокус после удаления возвращается на кнопку следующей карточки в прежнем
 * порядке (или предыдущей, если удалили последнюю в ряду), а на опустевшем
 * списке — на заголовок пустого состояния: иначе он упал бы в `<body>`.
 * Неудачное удаление возвращает фокус на кнопку той же карточки: пока шёл
 * запрос, она была `disabled`, и браузер уже сбросил фокус на `<body>`.
 */
export function FavoritesScreen({ userId }: { userId: string }) {
  const { t } = useI18n()
  const favorites = useFavorites(userId)
  const [announcement, setAnnouncement] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [removingId, setRemovingId] = useState<string | null>(null)
  /** Ошибка удаления с `requiresSignIn`: показываем тот же гейт, что и на входе. */
  const [isSessionExpired, setIsSessionExpired] = useState(false)

  const removeButtonsRef = useRef(new Map<string, HTMLButtonElement>())
  const emptyHeadingRef = useRef<HTMLHeadingElement>(null)
  /** Куда вернуть фокус после удаления: id барбера или заголовок пустого списка. */
  const pendingFocusRef = useRef<string | null>(null)

  const visible = favorites.items.filter(
    (barber) =>
      barber.isActive && favorites.isFavorite(barber.barberProfileId)
  )
  const visibleIds = visible
    .map((barber) => barber.barberProfileId)
    .join(',')

  const registerRemoveButton = useCallback(
    (id: string, element: HTMLButtonElement | null) => {
      if (element) {
        removeButtonsRef.current.set(id, element)
      } else {
        removeButtonsRef.current.delete(id)
      }
    },
    []
  )

  // Эффект срабатывает на смену видимого списка, то есть уже после того, как
  // удалённая строка исчезла, а кнопки соседей отрисовались.
  useEffect(() => {
    const pending = pendingFocusRef.current

    if (pending === null) {
      return
    }

    pendingFocusRef.current = null

    if (pending === 'empty') {
      emptyHeadingRef.current?.focus()
      return
    }

    const button = removeButtonsRef.current.get(pending)

    if (button) {
      button.focus()
      return
    }

    emptyHeadingRef.current?.focus()
  }, [visibleIds])

  function handleSignedIn() {
    setIsSessionExpired(false)
    favorites.reload()
  }

  async function handleRemove(barber: FavoriteBarber) {
    if (removingId !== null) {
      return
    }

    const barberProfileId = barber.barberProfileId
    const index = visible.findIndex(
      (item) => item.barberProfileId === barberProfileId
    )
    const next =
      index >= 0 ? (visible[index + 1] ?? visible[index - 1] ?? null) : null

    // Цель фокуса фиксируем до запроса: стор уведомляет подписчиков внутри
    // `await`, и эффект выше может сработать раньше продолжения обработчика.
    pendingFocusRef.current = next?.barberProfileId ?? 'empty'
    // Неудачное удаление вернёт фокус на эту же кнопку: пока шёл запрос, она
    // была `disabled`, и браузер уже сбросил фокус на `<body>`. При переходе
    // на гейт входа кнопки не останется, поэтому там восстановление не нужно.
    let restoreFocusId: string | null = null
    setRemovingId(barberProfileId)
    setAnnouncement(null)
    setActionError(null)

    try {
      const result = await favorites.toggle(barberProfileId)

      if (!result.ok) {
        pendingFocusRef.current = null

        if (result.requiresSignIn) {
          setIsSessionExpired(true)
        } else {
          setActionError(result.message)
          restoreFocusId = barberProfileId
        }
        return
      }

      setAnnouncement(
        t('{name} удалён из избранного.', { name: barber.displayName })
      )
    } finally {
      setRemovingId(null)

      if (restoreFocusId !== null) {
        const target = restoreFocusId

        window.requestAnimationFrame(() => {
          removeButtonsRef.current.get(target)?.focus()
        })
      }
    }
  }

  if (favorites.requiresSignIn || isSessionExpired) {
    return (
      <div className="flex min-h-[45vh] items-center justify-center py-6">
        <SignInGate
          title={t('Сессия истекла')}
          description={t(
            'Войдите снова, чтобы увидеть избранное: cookie-сессия закончилась, пока страница была открыта.'
          )}
          redirectTo={ACCOUNT_FAVORITES_PATH}
          onSignedIn={handleSignedIn}
        />
      </div>
    )
  }

  if (favorites.status === 'loading' || favorites.status === 'idle') {
    return (
      <div className="space-y-3">
        <p role="status" className="sr-only">
          {t('Загружаем избранное…')}
        </p>
        <div aria-hidden className="grid gap-2 sm:grid-cols-2">
          {SKELETON_CARDS.map((card) => (
            <Skeleton key={card} className="h-16 rounded-xl" />
          ))}
        </div>
      </div>
    )
  }

  if (favorites.status === 'error') {
    return (
      <BookingsErrorState
        title={t('Избранное недоступно')}
        message={favorites.error ?? t('Не удалось загрузить избранное.')}
        onRetry={favorites.reload}
      />
    )
  }

  // Объявление и ошибка делят одну полосу, но ошибка важнее и не закрывается:
  // её нужно прочитать и повторить удаление.
  const messageBar =
    actionError !== null ? (
      <div
        role="alert"
        className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-sm text-destructive"
      >
        <p>{actionError}</p>
      </div>
    ) : announcement !== null ? (
      <div
        role="status"
        className="flex items-start justify-between gap-3 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
      >
        <p>{announcement}</p>
        <button
          type="button"
          aria-label={t('Скрыть сообщение')}
          className="flex size-6 shrink-0 items-center justify-center rounded-md text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
          onClick={() => setAnnouncement(null)}
        >
          <X className="size-3.5" aria-hidden />
        </button>
      </div>
    ) : null

  if (visible.length === 0) {
    return (
      <div className="space-y-3">
        {messageBar}
        <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
          <div className="flex size-10 items-center justify-center rounded-full bg-muted">
            <Heart className="size-4 text-muted-foreground" aria-hidden />
          </div>
          <div className="space-y-1">
            <h2
              ref={emptyHeadingRef}
              tabIndex={-1}
              className="scroll-mt-20 rounded-md font-heading text-lg font-semibold tracking-tight focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
            >
              {t('Пока никого нет')}
            </h2>
            <p className="mx-auto max-w-sm text-sm text-muted-foreground">
              {t(
                'Добавляйте мастеров в избранное сердцем на их карточке — они появятся здесь.'
              )}
            </p>
          </div>
          <a
            href="/#barbers"
            className={cn(
              buttonVariants({ variant: 'outline', size: 'sm' }),
              'h-11 px-4 sm:h-9'
            )}
            onClick={(event) => {
              if (!isPlainClick(event)) {
                return
              }

              event.preventDefault()
              goToSection('barbers')
            }}
          >
            {t('Найти мастера')}
          </a>
        </div>
      </div>
    )
  }

  return (
    <div className="space-y-3">
      {messageBar}
      <ul className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        {visible.map((barber) => (
          <li key={barber.barberProfileId} className="min-w-0">
            <FavoriteBarberCard
              barber={barber}
              onRemove={() => {
                void handleRemove(barber)
              }}
              isRemoving={removingId === barber.barberProfileId}
              removeButtonRef={(element) =>
                registerRemoveButton(barber.barberProfileId, element)
              }
            />
          </li>
        ))}
      </ul>
    </div>
  )
}
