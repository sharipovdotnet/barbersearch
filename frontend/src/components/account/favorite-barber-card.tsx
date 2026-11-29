import { HeartOff, Star } from 'lucide-react'

import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { useI18n } from '@/i18n'
import { barberPath } from '@/lib/barber-path'
import type { FavoriteBarber } from '@/lib/favorites'
import { formatRating, getInitials } from '@/lib/format'
import { avatarImageSource } from '@/lib/media'
import { placeKindCaption } from '@/lib/place-kind'
import { isPlainClick, navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * Карточка одного избранного барбера.
 *
 * Строка целиком — ссылка на публичную карточку, поэтому работают средняя кнопка
 * и «открыть в новой вкладке». Кнопка удаления живёт рядом со ссылкой, а не
 * внутри неё: вложенный `<button>` в `<a>` — невалидный HTML и ломает клавиатуру,
 * поэтому обёртка `relative`, а сама кнопка абсолютно справа.
 *
 * Без `onRemove` карточка остаётся чистой ссылкой — так её рисует превью на
 * `/account`. Ширину задаёт вызывающий: в превью это `w-64 sm:w-72` у `<li>`,
 * в сетке страницы — колонка. `h-full` держит одинаковую высоту в ряду.
 *
 * `removeButtonRef` — колбэк-реф кнопки удаления: страница хранит кнопки по id,
 * чтобы вернуть на них фокус после удаления соседней строки.
 */
export function FavoriteBarberCard({
  barber,
  onRemove,
  isRemoving = false,
  removeButtonRef,
}: {
  barber: FavoriteBarber
  onRemove?: () => void
  isRemoving?: boolean
  removeButtonRef?: (element: HTMLButtonElement | null) => void
}) {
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

  const link = (
    <a
      href={href}
      // Правый отступ освобождает место кнопке удаления, чтобы текст не уезжал
      // под неё и не обрезался раньше времени.
      className={cn(
        'flex h-full min-h-16 items-center gap-3 rounded-xl bg-card p-3 ring-1 ring-foreground/10 transition-colors outline-none hover:bg-muted/50 focus-visible:ring-3 focus-visible:ring-ring/50',
        onRemove !== undefined && 'pr-14 sm:pr-12'
      )}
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

  if (onRemove === undefined) {
    return link
  }

  return (
    <div className="relative h-full">
      {link}
      <button
        type="button"
        ref={removeButtonRef}
        aria-label={t('Убрать {name} из избранного', {
          name: barber.displayName,
        })}
        aria-busy={isRemoving}
        disabled={isRemoving}
        className="absolute top-1/2 right-1 flex size-11 shrink-0 -translate-y-1/2 items-center justify-center rounded-lg text-muted-foreground transition-colors hover:bg-muted hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none disabled:opacity-50 sm:size-8"
        onClick={onRemove}
      >
        <HeartOff className="size-4" aria-hidden />
      </button>
    </div>
  )
}
