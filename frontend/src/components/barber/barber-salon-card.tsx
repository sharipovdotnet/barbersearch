import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent } from '@/components/ui/card'
import { useI18n } from '@/i18n'
import type { BarberSalonSummary } from '@/lib/barber-salons'
import { PLACE_KIND_LABELS } from '@/lib/place-kind'
import {
  SALON_MODERATION_LABELS,
  type SalonModerationStatus,
} from '@/lib/salon-moderation'

/**
 * Карточка привязанного салона в «Моих салонах».
 *
 * Статус модерации — словом, а не только цветом: барбер должен понимать, почему
 * салона нет в поиске. Правка и состав доступны только владельцу (`ownerUserId`),
 * в том числе для салона на проверке; у салона, созданного администратором,
 * владельца нет, и кнопок управления нет. Активации здесь нет — видимостью
 * управляет администратор.
 */
export function BarberSalonCard({
  salon,
  canEdit,
  onEdit,
  onEditHours,
  onManageBarbers,
}: {
  salon: BarberSalonSummary
  /** `ownerUserId === user.id`: чужой салон правит только администратор. */
  canEdit: boolean
  onEdit: (focus: 'location' | 'contacts') => void
  /** Часы работы салона; при `workingHours === null` действия нет. */
  onEditHours: () => void
  /** Состав салона: владелец прикрепляет и открепляет других барберов. */
  onManageBarbers: () => void
}) {
  const { t } = useI18n()

  return (
    <Card>
      <CardContent className="space-y-2 pt-6">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="font-medium break-words">{salon.name}</h2>
          <Badge variant="outline">
            {t(PLACE_KIND_LABELS[salon.kind])}
          </Badge>
          {salon.isPrimary && (
            <Badge variant="secondary">{t('Основной')}</Badge>
          )}
          {salon.isListed ? (
            <Badge variant={moderationVariant(salon.moderationStatus)}>
              {t(SALON_MODERATION_LABELS[salon.moderationStatus])}
            </Badge>
          ) : (
            <Badge variant="secondary">{t('Не в каталоге')}</Badge>
          )}
        </div>

        <p className="text-sm break-words text-muted-foreground">
          {salon.city}
          {salon.address ? `, ${salon.address}` : ''}
        </p>

        <p className="text-sm text-muted-foreground">
          {t('Часовой пояс:')}{' '}
          <span className="text-foreground">{salon.timeZoneId}</span>
        </p>

        {salon.isListed && salon.moderationStatus === 'Pending' && (
          <p className="text-sm text-muted-foreground">
            {t('Салон появится в поиске после проверки администратором.')}
          </p>
        )}

        {salon.moderationStatus === 'Rejected' && (
          <p className="text-sm text-destructive">
            {t('Причина отказа:')}{' '}
            <span className="text-foreground">
              {salon.rejectionReason ?? t('не указана')}
            </span>
          </p>
        )}

        {canEdit && (
          <div className="flex flex-wrap gap-2 pt-1">
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              onClick={onManageBarbers}
            >
              {t('Мастера салона')}
            </Button>
            {salon.workingHours !== null && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-11 sm:h-8"
                onClick={onEditHours}
              >
                {t('Часы работы')}
              </Button>
            )}
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              onClick={() => onEdit('location')}
            >
              {t('Изменить адрес')}
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-11 sm:h-8"
              onClick={() => onEdit('contacts')}
            >
              {t('Изменить контакты')}
            </Button>
          </div>
        )}
      </CardContent>
    </Card>
  )
}

function moderationVariant(
  status: SalonModerationStatus
): 'secondary' | 'outline' | 'destructive' {
  switch (status) {
    case 'Active':
      return 'secondary'
    case 'Pending':
      return 'outline'
    case 'Rejected':
      return 'destructive'
  }
}
