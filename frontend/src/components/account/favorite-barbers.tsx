import { Star } from 'lucide-react'

import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Skeleton } from '@/components/ui/skeleton'
import { useFavorites } from '@/hooks/use-favorites'
import { useI18n } from '@/i18n'
import { barberPath } from '@/lib/barber-path'
import type { FavoriteBarber } from '@/lib/favorites'
import { formatRating, getInitials } from '@/lib/format'
import { avatarImageSource } from '@/lib/media'
import { placeKindCaption } from '@/lib/place-kind'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * Компактный блок «Избранные» в кабинете.
 *
 * Намеренно без страницы и без навигации: избранное — личный список на несколько
 * мастеров, а не раздел кабинета. Строка — обычная ссылка на публичную карточку,
 * поэтому работают средняя кнопка и «открыть в новой вкладке». Скрытые и удалённые
 * профили сервер отдаёт с `isActive: false` — их не рисуем, но из списка не теряем:
 * вернувшийся барбер снова появится здесь.
 *
 * Пустой готовый список не показывает даже заголовок: блок не должен занимать
 * место, пока избранного нет. Загрузка показывает скелетон, ошибка — тихую строку
 * с «Повторить», а `401` прячется за гейтом входа кабинета.
 */
export function FavoriteBarbers({ userId }: { userId: string }) {
  const { t } = useI18n()
  const favorites = useFavorites(userId)

  if (favorites.requiresSignIn) {
    return null
  }

  if (favorites.status === 'loading' || favorites.status === 'idle') {
    return (
      <section aria-labelledby="favorite-barbers-title" className="space-y-3">
        <h2
          id="favorite-barbers-title"
          className="font-heading text-base leading-snug font-medium tracking-tight"
        >
          {t('Избранные')}
        </h2>
        <p role="status" className="sr-only">
          {t('Загружаем избранное…')}
        </p>
        <div className="grid gap-2 sm:grid-cols-2" aria-hidden>
          <Skeleton className="h-16 rounded-xl" />
          <Skeleton className="h-16 rounded-xl" />
        </div>
      </section>
    )
  }

  if (favorites.status === 'error') {
    return (
      <section aria-labelledby="favorite-barbers-title" className="space-y-2">
        <h2
          id="favorite-barbers-title"
          className="font-heading text-base leading-snug font-medium tracking-tight"
        >
          {t('Избранные')}
        </h2>
        <p role="alert" className="text-sm text-muted-foreground">
          {favorites.error ?? t('Не удалось загрузить избранное.')}{' '}
          <button
            type="button"
            className="rounded-sm font-medium text-foreground underline underline-offset-4 hover:text-foreground/80 focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
            onClick={favorites.reload}
          >
            {t('Повторить')}
          </button>
        </p>
      </section>
    )
  }

  // `ids` — источник истины для сердца: удалённый здесь же барбер исчезает сразу,
  // не дожидаясь тихого обновления полного списка.
  const active = favorites.items.filter(
    (barber) =>
      barber.isActive && favorites.isFavorite(barber.barberProfileId)
  )

  if (active.length === 0) {
    return null
  }

  return (
    <section aria-labelledby="favorite-barbers-title" className="space-y-3">
      <h2
        id="favorite-barbers-title"
        className="font-heading text-base leading-snug font-medium tracking-tight"
      >
        {t('Избранные')}
      </h2>

      <ul className="grid gap-2 sm:grid-cols-2">
        {active.map((barber) => (
          <li key={barber.barberProfileId} className="min-w-0">
            <FavoriteBarberLink barber={barber} />
          </li>
        ))}
      </ul>
    </section>
  )
}

function FavoriteBarberLink({ barber }: { barber: FavoriteBarber }) {
  const { t } = useI18n()
  const href = barberPath(barber.barberProfileId)
  const location =
    barber.primaryPlaceKind === null
      ? [barber.primarySalonName, barber.city].filter(Boolean).join(' · ')
      : placeKindCaption(
          barber.primaryPlaceKind,
          barber.primarySalonName,
          barber.city
        )

  return (
    <a
      href={href}
      className="flex h-full min-h-16 items-center gap-3 rounded-xl bg-card p-3 ring-1 ring-foreground/10 transition-colors outline-none hover:bg-muted/50 focus-visible:ring-3 focus-visible:ring-ring/50"
      onClick={(event) => {
        if (!isPlainClick(event)) {
          return
        }

        event.preventDefault()
        navigate(href)
      }}
    >
      <Avatar size="lg" aria-hidden>
        {barber.avatarUrl !== null && (
          <AvatarImage {...avatarImageSource(barber.avatarUrl)} alt="" />
        )}
        <AvatarFallback>{getInitials(barber.displayName)}</AvatarFallback>
      </Avatar>

      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-medium">{barber.displayName}</p>
        <p className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-xs text-muted-foreground">
          <span className="inline-flex items-center gap-1">
            <Star className="size-3 fill-current" aria-hidden />
            {barber.rating === null
              ? t('Пока нет отзывов')
              : formatRating(barber.rating)}
          </span>
          {location !== '' && (
            <span className="min-w-0 truncate">{location}</span>
          )}
        </p>
      </div>
    </a>
  )
}
