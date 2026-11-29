import { FavoriteBarberCard } from '@/components/account/favorite-barber-card'
import { Skeleton } from '@/components/ui/skeleton'
import { useFavorites } from '@/hooks/use-favorites'
import { useI18n } from '@/i18n'
import { ACCOUNT_FAVORITES_PATH } from '@/lib/account-path'
import { isPlainClick, navigate } from '@/lib/router'

/** Сколько карточек превью показывает кабинет: дальше — только страница. */
const PREVIEW_LIMIT = 6

/**
 * Превью «Избранные» в кабинете.
 *
 * Это именно превью страницы `/account/favorites`, а не весь список: не больше
 * шести карточек в одном ряду с горизонтальной прокруткой, поэтому высота блока
 * не зависит от числа избранных и десяток мастеров не отодвигает записи вниз.
 * Заголовок показывает общее количество, а когда избранных больше шести, справа
 * появляется ссылка «Все избранные» на страницу с сеткой и удалением.
 *
 * Строка — обычная ссылка на публичную карточку, поэтому работают средняя кнопка
 * и «открыть в новой вкладке». Скрытые и удалённые профили сервер отдаёт с
 * `isActive: false` — их не рисуем, но из списка не теряем: вернувшийся барбер
 * снова появится здесь.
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
      <section aria-labelledby="favorite-barbers-title" className="space-y-2">
        <h2
          id="favorite-barbers-title"
          className="font-heading text-base leading-snug font-medium tracking-tight"
        >
          {t('Избранные')}
        </h2>
        <p role="status" className="sr-only">
          {t('Загружаем избранное…')}
        </p>
        <div
          className="-mx-1 flex gap-2 overflow-hidden px-1 py-1"
          aria-hidden
        >
          <Skeleton className="h-16 w-64 shrink-0 rounded-xl sm:w-72" />
          <Skeleton className="h-16 w-64 shrink-0 rounded-xl sm:w-72" />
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

  const visible = active.slice(0, PREVIEW_LIMIT)

  return (
    <section aria-labelledby="favorite-barbers-title" className="space-y-2">
      {/* `min-h-6` держит строку заголовка одной высоты и без ссылки: иначе
          «Все избранные» добавляет пару пикселей, и высота блока зависит от
          числа избранных. */}
      <div className="flex min-h-6 flex-wrap items-center justify-between gap-x-3 gap-y-1">
        <h2
          id="favorite-barbers-title"
          className="font-heading text-base leading-snug font-medium tracking-tight"
        >
          {t('Избранные')}{' '}
          <span className="font-normal text-muted-foreground tabular-nums">
            ({active.length})
          </span>
        </h2>

        {active.length > PREVIEW_LIMIT && (
          <a
            href={ACCOUNT_FAVORITES_PATH}
            className="inline-flex min-h-6 items-center rounded-sm text-sm font-medium whitespace-nowrap text-muted-foreground underline underline-offset-4 transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
            onClick={(event) => {
              if (!isPlainClick(event)) {
                return
              }

              event.preventDefault()
              navigate(ACCOUNT_FAVORITES_PATH)
            }}
          >
            {t('Все избранные')}
          </a>
        )}
      </div>

      <ul className="-mx-1 flex snap-x snap-mandatory gap-2 overflow-x-auto overscroll-x-contain px-1 py-1 [scrollbar-width:thin]">
        {visible.map((barber) => (
          <li
            key={barber.barberProfileId}
            className="w-64 shrink-0 snap-start sm:w-72"
          >
            <FavoriteBarberCard barber={barber} />
          </li>
        ))}
      </ul>
    </section>
  )
}
