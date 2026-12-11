import { Clock } from 'lucide-react'

import { Badge } from '@/components/ui/badge'
import { Card, CardContent } from '@/components/ui/card'
import { BarberSectionHeading } from '@/components/barber/barber-section'
import { SERVICE_CATEGORY_LABELS } from '@/lib/barber-profile-labels'
import { sortBarberServices } from '@/lib/barber-services-order'
import type { BarberProfile } from '@/lib/catalog'
import { formatDuration, formatPrice } from '@/lib/format'
import { useI18n } from '@/i18n'

/**
 * Прайс мастера: категория и специализация услуги, цена и длительность.
 *
 * Строки отсортированы категорией, специализацией и названием, чтобы услуги
 * одного направления шли подряд. Кнопок записи здесь нет: слоты и
 * `POST /api/v1/bookings` живут в «Свободном времени» выше, а кнопка-пустышка хуже,
 * чем её отсутствие.
 */
export function BarberServices({ profile }: { profile: BarberProfile }) {
  const { t } = useI18n()
  const services = sortBarberServices(
    profile.services.filter((service) => service.isActive)
  )

  return (
    <section aria-labelledby="barber-services-heading">
      <Card>
        <BarberSectionHeading id="barber-services-heading">
          {t('Услуги')}
        </BarberSectionHeading>

        <CardContent>
          {services.length === 0 ? (
            <p className="text-sm text-muted-foreground">
              {t('Услуги пока не добавлены.')}
            </p>
          ) : (
            <ul className="divide-y">
              {services.map((service) => {
                const duration = formatDuration(service.durationMinutes)

                return (
                  <li
                    key={service.barberServiceId}
                    className="flex flex-col gap-1 py-3 first:pt-0 last:pb-0 sm:flex-row sm:items-start sm:justify-between sm:gap-6"
                  >
                    <div className="min-w-0 space-y-1.5">
                      <p className="font-medium break-words">{service.name}</p>
                      <p className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
                        <Badge variant="outline">
                          {t(SERVICE_CATEGORY_LABELS[service.category])}
                        </Badge>
                        <Badge variant="outline">
                          {service.specializationName}
                        </Badge>
                        {duration !== '' && (
                          <span className="inline-flex items-center gap-1">
                            <Clock className="size-3.5" aria-hidden />
                            {duration}
                          </span>
                        )}
                      </p>
                    </div>
                    <p className="font-medium tabular-nums sm:shrink-0">
                      {formatPrice(service.price)}
                    </p>
                  </li>
                )
              })}
            </ul>
          )}
        </CardContent>
      </Card>
    </section>
  )
}
