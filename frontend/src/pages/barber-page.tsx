import { useEffect, useState } from 'react'
import { ArrowLeft } from 'lucide-react'

import { BarberAbout } from '@/components/barber/barber-about'
import { BarberHero } from '@/components/barber/barber-hero'
import { BarberPortfolio } from '@/components/barber/barber-portfolio'
import { BarberReviews } from '@/components/barber/barber-reviews'
import { BarberSalons } from '@/components/barber/barber-salons'
import { BarberServices } from '@/components/barber/barber-services'
import { BarberSlots } from '@/components/barber/barber-slots'
import { BarberSpecializations } from '@/components/barber/barber-specializations'
import {
  BarberProfileError,
  BarberProfileNotFound,
  BarberProfileSkeleton,
} from '@/components/barber/barber-state'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent } from '@/components/ui/card'
import { useBarberProfile } from '@/hooks/use-barber-profile'
import { parseBarberPrefill } from '@/lib/barber-booking-prefill'
import { PAYMENT_METHOD_LABELS } from '@/lib/barber-profile-labels'
import type { BarberProfile } from '@/lib/catalog'
import {
  getPathname,
  goToSection,
  isPlainClick,
  navigate,
} from '@/lib/router'
import { useI18n } from '@/i18n'

/**
 * Публичная карточка барбера.
 *
 * Свободное время и запись живут в `BarberSlots`: клиент выбирает слот и отправляет
 * бронь, не уходя со страницы. Опубликованные отзывы барбера показывает `BarberReviews`
 * (создание отзыва осталось в кабинете). Страница собирается из секций, а состояния
 * профиля (загрузка, ошибка, скрытый профиль) живут в `use-barber-profile`.
 *
 * Query `date`/`time`/`service` приходит из выдачи поиска. Значения читаются один раз
 * до загрузки профиля (иначе поздний ответ сервера пришёл бы к уже очищенному адресу)
 * и сразу вырезаются из строки браузера: обновление страницы и возврат «назад» не
 * должны применять подстановку заново. Прямая ссылка без query работает как раньше.
 */
export function BarberPage({ id }: { id: string }) {
  const { t, locale } = useI18n()
  const { profile, status, error, retry } = useBarberProfile(id)
  const [prefill] = useState(() =>
    parseBarberPrefill(window.location.search)
  )
  const title = profile
    ? `${profile.displayName} — Hairo`
    : t('Мастер — Hairo')

  useEffect(() => {
    document.title = title
  }, [title, locale])

  useEffect(() => {
    // Подстановка одноразовая. Адрес карточки принадлежит ей, чужих query здесь нет.
    if (window.location.search === '') {
      return
    }

    navigate(getPathname(), { replace: true })
  }, [])

  return (
    <div className="mx-auto max-w-5xl px-4 py-10">
      <a
        href="/#barbers"
        className="inline-flex items-center gap-1.5 rounded-md text-sm text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
        onClick={(event) => {
          if (!isPlainClick(event)) {
            return
          }

          event.preventDefault()
          goToSection('barbers')
        }}
      >
        <ArrowLeft className="size-4" aria-hidden />
        {t('К поиску мастеров')}
      </a>

      {status === 'loading' && <BarberProfileSkeleton />}

      {status === 'notFound' && <BarberProfileNotFound />}

      {status === 'error' && (
        <BarberProfileError
          message={error ?? t('Попробуйте ещё раз.')}
          onRetry={retry}
        />
      )}

      {status === 'ready' && profile && (
        <div className="mt-6 space-y-6">
          <BarberHero profile={profile} />

          <BarberPortfolio
            photos={profile.photos}
            barberName={profile.displayName}
          />

          <div className="grid gap-6 lg:grid-cols-3">
            <div className="space-y-6 lg:col-span-2">
              <BarberSlots profile={profile} prefill={prefill} />
              <BarberAbout profile={profile} />
              <BarberSpecializations profile={profile} />
              <BarberServices profile={profile} />
              <BarberReviews profile={profile} />
              <BarberSalons profile={profile} />
            </div>

            <BarberTerms profile={profile} />
          </div>
        </div>
      )}
    </div>
  )
}

/** Оплата и правило опозданий; при пустых данных колонки нет вовсе. */
function BarberTerms({ profile }: { profile: BarberProfile }) {
  const { t } = useI18n()
  const hasPayments = profile.paymentMethods.length > 0
  const latePolicy = profile.latePolicy.trim()

  if (!hasPayments && latePolicy === '') {
    return null
  }

  return (
    <aside aria-label={t('Условия')} className="space-y-6">
      {hasPayments && (
        <Card>
          <CardContent className="space-y-3">
            <h2 className="font-heading text-base leading-snug font-medium tracking-tight">
              {t('Оплата')}
            </h2>
            <ul className="flex flex-wrap gap-2">
              {profile.paymentMethods.map((method) => (
                <li key={method}>
                  <Badge variant="secondary">
                    {t(PAYMENT_METHOD_LABELS[method])}
                  </Badge>
                </li>
              ))}
            </ul>
          </CardContent>
        </Card>
      )}

      {latePolicy !== '' && (
        <Card>
          <CardContent className="space-y-3">
            <h2 className="font-heading text-base leading-snug font-medium tracking-tight">
              {t('Правила визита')}
            </h2>
            <p className="text-sm leading-relaxed break-words">
              {t('Опоздания:')} {latePolicy}
            </p>
          </CardContent>
        </Card>
      )}
    </aside>
  )
}
