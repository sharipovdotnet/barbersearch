import type { RefObject } from 'react'

import { ListPager } from '@/components/list-pager'
import { Avatar, AvatarFallback, AvatarImage } from '@/components/ui/avatar'
import { Badge } from '@/components/ui/badge'
import { useI18n } from '@/i18n'
import type { AdminBarber, AdminBarberStatusFilter } from '@/lib/admin-barbers'
import { BARBER_GRADE_LABELS } from '@/lib/admin-barbers'
import { barbersPath } from '@/lib/admin-path'
import { formatRating, formatReviewsCount, getInitials } from '@/lib/format'
import { avatarImageSource } from '@/lib/media'
import { formatPageRange } from '@/lib/paging'
import { isPlainClick } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * Список барберов: таблица на широком экране и карточки на телефоне.
 *
 * Счётчика «всего» нет: API отдаёт только страницу, поэтому в подписи «Показано N»,
 * а не выдуманное общее число. Выбранная строка подсвечивается, а ссылка в имени
 * остаётся настоящей ссылкой: средний клик и «открыть в новой вкладке» работают.
 * Перелистывание — общий `ListPager`: диапазон без выдуманного «из N».
 */
export function BarberList({
  items,
  status,
  selectedId,
  offset,
  pageIndex,
  hasPrev,
  hasNext,
  isLoadingPage,
  pageError,
  focusTargetRef,
  onSelect,
  onPrev,
  onNext,
}: {
  items: AdminBarber[]
  /** Фильтр списка: уходит в ссылку строки, чтобы карточка открылась в своей выборке. */
  status: AdminBarberStatusFilter
  selectedId: string | null
  offset: number
  pageIndex: number
  hasPrev: boolean
  hasNext: boolean
  isLoadingPage: boolean
  pageError: string | null
  focusTargetRef: RefObject<HTMLElement | null>
  onSelect: (barberId: string) => void
  onPrev: () => void
  onNext: () => void
}) {
  const { t } = useI18n()

  return (
    <section aria-label={t('Мастера')} className="space-y-3">
      <div className="flex items-center justify-between gap-2 px-1 text-xs text-muted-foreground">
        <span>{t('Показано {count}', { count: items.length })}</span>
        <span>{t('Сначала новые')}</span>
      </div>

      <div className="overflow-hidden rounded-xl bg-card ring-1 ring-foreground/10">
        <table className="hidden w-full text-left text-sm lg:table">
          <caption className="sr-only">
            {t('Мастера: имя, email, грейд, рейтинг и статус профиля')}
          </caption>
          <thead className="border-b bg-muted/40 text-xs text-muted-foreground">
            <tr>
              <th scope="col" className="px-3 py-2 font-medium">
                {t('Мастер')}
              </th>
              <th scope="col" className="px-3 py-2 font-medium">
                {t('Грейд')}
              </th>
              <th scope="col" className="px-3 py-2 font-medium">
                {t('Рейтинг')}
              </th>
              <th scope="col" className="px-3 py-2 font-medium">
                {t('Статус')}
              </th>
            </tr>
          </thead>
          <tbody>
            {items.map((barber) => {
              const isSelected = barber.id === selectedId
              const rowId = `barber-row-${barber.id}`
              // Ссылка занимает только первую ячейку, а видимая строка шире:
              // имя из остальных ячеек собираем тем же текстом.

              return (
                <tr
                  key={barber.id}
                  data-selected={isSelected ? 'true' : undefined}
                  className={cn(
                    'cursor-pointer border-b transition-colors last:border-b-0',
                    isSelected ? 'bg-muted/60' : 'hover:bg-muted/30'
                  )}
                  onClick={(event) => {
                    if (!isPlainClick(event)) {
                      return
                    }

                    // Клик по ячейке вне ссылки: фокусируем ссылку строки,
                    // чтобы экран запомнил её как триггер возврата фокуса.
                    event.currentTarget
                      .querySelector('a')
                      ?.focus({ preventScroll: true })
                    onSelect(barber.id)
                  }}
                >
                  <td className="px-3 py-3 align-middle">
                    <a
                      href={barbersPath(barber.id, status)}
                      aria-current={isSelected ? 'true' : undefined}
                      aria-labelledby={`${rowId}-identity ${rowId}-grade ${rowId}-rating ${rowId}-status`}
                      className="block rounded-md outline-none focus-visible:ring-3 focus-visible:ring-ring/50"
                      onClick={(event) => {
                        if (!isPlainClick(event)) {
                          return
                        }

                        event.preventDefault()
                        // Ссылка сама обрабатывает обычный клик: не даём
                        // обработчику строки выбрать того же барбера второй раз.
                        event.stopPropagation()
                        event.currentTarget.focus({ preventScroll: true })
                        onSelect(barber.id)
                      }}
                    >
                      <BarberIdentity
                        barber={barber}
                        id={`${rowId}-identity`}
                      />
                    </a>
                  </td>
                  <td className="px-3 py-3 align-middle whitespace-nowrap">
                    <span id={`${rowId}-grade`}>
                      {t(BARBER_GRADE_LABELS[barber.grade])}
                    </span>
                  </td>
                  <td className="px-3 py-3 align-middle whitespace-nowrap">
                    <span id={`${rowId}-rating`}>
                      <BarberRating barber={barber} />
                    </span>
                  </td>
                  <td className="px-3 py-3 align-middle">
                    <span id={`${rowId}-status`}>
                      <BarberStatusBadge barber={barber} />
                    </span>
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>

        <ul className="divide-y lg:hidden">
          {items.map((barber) => (
            <li key={barber.id}>
              <a
                href={barbersPath(barber.id, status)}
                aria-current={barber.id === selectedId ? 'true' : undefined}
                className="block space-y-2 p-3 transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50 hover:bg-muted/30"
                onClick={(event) => {
                  if (!isPlainClick(event)) {
                    return
                  }

                  event.preventDefault()
                  // Safari и тач не фокусируют ссылку кликом: ставим фокус
                  // сами, чтобы экран запомнил строку-триггер для возврата.
                  event.currentTarget.focus({ preventScroll: true })
                  onSelect(barber.id)
                }}
              >
                <BarberIdentity barber={barber} />
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
                  <span>{t(BARBER_GRADE_LABELS[barber.grade])}</span>
                  <BarberRating barber={barber} />
                </div>
                <BarberStatusBadge barber={barber} />
              </a>
            </li>
          ))}
        </ul>
      </div>

      <ListPager
        label={t('Страницы мастеров')}
        rangeLabel={
          items.length === 0 ? '' : formatPageRange(offset, items.length)
        }
        hasPrev={hasPrev}
        hasNext={hasNext}
        isLoading={isLoadingPage}
        error={pageError}
        onPrev={onPrev}
        onNext={onNext}
        pageIndex={pageIndex}
        focusTargetRef={focusTargetRef}
      />
    </section>
  )
}

/**
 * Аватар с инициалами, имя и email: одна и та же строка в таблице и карточке.
 *
 * Фото владельца профиля показывается и при блокировке: это админская поверхность,
 * а бейджи говорят, что публично кадра нет. Приоритет: скрыто администратором →
 * отклонено → на проверке.
 */
export function BarberIdentity({
  barber,
  id,
}: {
  barber: AdminBarber
  id?: string
}) {
  const { t } = useI18n()

  return (
    <div id={id} className="flex min-w-0 items-center gap-2.5">
      <Avatar size="sm">
        {barber.avatarUrl && (
          <AvatarImage {...avatarImageSource(barber.avatarUrl)} alt="" />
        )}
        <AvatarFallback className="text-xs">
          {getInitials(barber.displayName)}
        </AvatarFallback>
      </Avatar>
      <span className="min-w-0">
        <span className="block truncate font-medium">{barber.displayName}</span>
        <span className="block truncate text-xs text-muted-foreground">
          {barber.email}
        </span>
        {barber.isAvatarBlocked ? (
          <Badge variant="outline" className="mt-1">
            {t('Фото скрыто')}
          </Badge>
        ) : barber.avatarModerationStatus === 'Rejected' ? (
          <Badge variant="destructive" className="mt-1">
            {t('Отклонено')}
          </Badge>
        ) : barber.avatarModerationStatus === 'Pending' ? (
          <Badge variant="outline" className="mt-1">
            {t('На проверке')}
          </Badge>
        ) : null}
      </span>
    </div>
  )
}

function BarberRating({ barber }: { barber: AdminBarber }) {
  const { t } = useI18n()

  return (
    <span className="text-muted-foreground tabular-nums">
      {barber.rating === null ? (
        t('Нет отзывов')
      ) : (
        <>
          {formatRating(barber.rating)} ·{' '}
          {formatReviewsCount(barber.reviewsCount)}
        </>
      )}
    </span>
  )
}

/**
 * Бейдж статуса. Цвет не единственный сигнал: у каждого состояния свой текст,
 * а «Скрыт из поиска» ещё и объясняет последствие.
 */
export function BarberStatusBadge({
  barber,
  className,
}: {
  barber: { isActive: boolean; isVerified: boolean }
  className?: string
}) {
  const { t } = useI18n()

  if (!barber.isActive) {
    return (
      <Badge variant="outline" className={className}>
        {t('Скрыт из поиска')}
      </Badge>
    )
  }

  if (!barber.isVerified) {
    return (
      <Badge variant="outline" className={className}>
        {t('На проверке')}
      </Badge>
    )
  }

  return (
    <Badge variant="secondary" className={className}>
      {t('Подтверждён')}
    </Badge>
  )
}
