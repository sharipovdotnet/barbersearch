import { Languages, MapPin, Star } from 'lucide-react'

import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { buildBarberPrefillQuery } from '@/lib/barber-booking-prefill'
import { BARBER_GRADE_LABELS } from '@/lib/barber-grade'
import { barberPath } from '@/lib/barber-path'
import { LANGUAGE_LABELS } from '@/lib/barber-profile-labels'
import type { BarberSearchFilters, BarberSearchItem } from '@/lib/barber-search'
import { useI18n } from '@/i18n'
import {
  formatExperience,
  formatRating,
  formatReviewsCount,
  getInitials,
} from '@/lib/format'
import { avatarImageSource } from '@/lib/media'
import { placeKindCaption } from '@/lib/place-kind'
import { isPlainClick, navigate } from '@/lib/router'

/**
 * Карточка результата поиска — настоящая ссылка на профиль.
 *
 * Ссылка без `preventDefault` на модифицированный клик оставляет браузеру средний клик
 * и «открыть в новой вкладке»; обычный клик перехватывает SPA. Цены, услуг и кнопки
 * записи внутри нет: DTO поиска их не отдаёт. Языки приходят в строке выдачи, поэтому
 * клиент видит их до перехода в профиль.
 *
 * Последняя отправленная выдача переносит в карточку дату, время и услугу: ссылка
 * получает query, а профиль подставляет их в «Свободное время». Город, специализация,
 * дополнительная услуга и тип заведения остаются за поиском — на карточке им нечего
 * делать.
 */
export function BarberCard({
  barber,
  filters,
}: {
  barber: BarberSearchItem
  /** Отправленные фильтры поиска; без них ссылка остаётся прежней. */
  filters?: BarberSearchFilters
}) {
  const { t } = useI18n()

  // `primaryPlaceKind` есть только у места из нового контракта: у барбера без
  // места он `null`, и тогда остаётся прежняя подпись «название · город».
  const location =
    barber.primaryPlaceKind === null
      ? [barber.primarySalonName, barber.city].filter(Boolean).join(' · ')
      : placeKindCaption(
          barber.primaryPlaceKind,
          barber.primarySalonName,
          barber.city
        )
  const languages = barber.languages
    .map((language) => LANGUAGE_LABELS[language])
    .join(', ')
  const prefillQuery =
    filters === undefined ? '' : buildBarberPrefillQuery(filters)
  const href = `${barberPath(barber.id)}${prefillQuery}`

  return (
    <a
      href={href}
      className="group block h-full rounded-2xl focus-visible:ring-3 focus-visible:ring-brand-ink focus-visible:outline-none"
      onClick={(event) => {
        if (!isPlainClick(event)) {
          return
        }

        event.preventDefault()
        navigate(href)
      }}
    >
      <Card className="h-full rounded-2xl motion-safe:transition-shadow motion-safe:duration-200 group-hover:shadow-lg group-hover:ring-brand/30 group-focus-visible:shadow-lg group-focus-visible:ring-brand-ink">
        <CardHeader>
          <div className="flex items-start gap-3">
            <Avatar
              size="lg"
              aria-hidden
              className="ring-2 ring-brand/15 ring-offset-2 ring-offset-card"
            >
              {barber.avatarUrl && (
                <AvatarImage {...avatarImageSource(barber.avatarUrl)} alt="" />
              )}
              <AvatarFallback className="bg-brand-soft text-brand-ink">
                {getInitials(barber.displayName)}
              </AvatarFallback>
            </Avatar>
            <div className="min-w-0 flex-1">
              <CardTitle className="font-semibold break-words">
                {barber.displayName}
              </CardTitle>
              <p className="mt-1 flex items-start gap-1 text-sm text-muted-foreground">
                <MapPin className="mt-0.5 size-3.5 shrink-0" aria-hidden />
                <span className="min-w-0 break-words">
                  {location || t('Салон не указан')}
                </span>
              </p>
            </div>
          </div>
        </CardHeader>

        <CardContent className="space-y-3">
          <div className="flex flex-wrap items-center gap-2">
            <Badge
              variant="outline"
              className="border-brand/20 bg-brand-soft text-brand-ink"
            >
              {t(BARBER_GRADE_LABELS[barber.grade])}
            </Badge>
            <p className="flex items-center gap-1.5 text-sm">
              <Star
                className="size-3.5 fill-brand-accent text-brand-accent"
                aria-hidden
              />
              {barber.rating === null ? (
                <span className="text-muted-foreground">
                  {t('Пока нет отзывов')}
                </span>
              ) : (
                <>
                  <span className="font-medium">
                    {formatRating(barber.rating)}
                  </span>
                  <span className="text-muted-foreground">
                    · {formatReviewsCount(barber.reviewsCount)}
                  </span>
                </>
              )}
            </p>
          </div>

          <p className="text-sm text-muted-foreground">
            {t('Стаж:')} {formatExperience(barber.yearsOfExperience)}
          </p>

          {languages !== '' && (
            <p className="flex items-start gap-1 text-sm text-muted-foreground">
              <Languages className="mt-0.5 size-3.5 shrink-0" aria-hidden />
              <span className="min-w-0 break-words">
                <span className="sr-only">{t('Языки:')} </span>
                {languages}
              </span>
            </p>
          )}

          {barber.additionalServices.length > 0 && (
            <ul
              aria-label={t('Дополнительные услуги')}
              className="flex flex-wrap gap-1.5"
            >
              {barber.additionalServices.slice(0, 3).map((service) => (
                <li key={service} className="max-w-full">
                  <Badge variant="outline" className="whitespace-normal">
                    {service}
                  </Badge>
                </li>
              ))}
              {barber.additionalServices.length > 3 && (
                <li>
                  <Badge variant="outline" className="text-muted-foreground">
                    +{barber.additionalServices.length - 3}
                    {' '}
                    <span className="sr-only">
                      {t('ещё дополнительных услуг')}
                    </span>
                  </Badge>
                </li>
              )}
            </ul>
          )}
        </CardContent>
      </Card>
    </a>
  )
}
