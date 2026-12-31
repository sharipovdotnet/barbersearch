import type { RefObject } from 'react'

import { ListPager } from '@/components/list-pager'
import { Badge } from '@/components/ui/badge'
import { useNow } from '@/hooks/use-now'
import { useI18n } from '@/i18n'
import {
  getAdminSupportCustomerName,
  getAdminSupportRequesterLabel,
  type AdminSupportFilter,
  type AdminSupportRequestSummary,
} from '@/lib/admin-support'
import { SUPPORT_STATUS_LABELS, SUPPORT_TOPIC_LABELS } from '@/lib/admin-support'
import type { SupportMessageSender, SupportRequestStatus } from '@/lib/support'
import { supportPath } from '@/lib/admin-path'
import { formatShortDateTime, formatWaitingSince } from '@/lib/format'
import { formatPageRange } from '@/lib/paging'
import { cn } from '@/lib/utils'

/**
 * Список обращений: клиент, тема, превью последнего сообщения, ожидание,
 * статус и точка непрочитанного.
 *
 * Счётчика «всего» нет: API отдаёт только страницу, поэтому в подписи «Показано N».
 * Ссылка в строке остаётся настоящей ссылкой — средний клик и «открыть в новой
 * вкладке» работают. Перелистывание — общий `ListPager`: диапазон без «из N».
 */
export function SupportList({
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
  items: AdminSupportRequestSummary[]
  /** Фильтр списка: уходит в ссылку строки, чтобы карточка открылась в своей выборке. */
  status: AdminSupportFilter
  selectedId: string | null
  offset: number
  pageIndex: number
  hasPrev: boolean
  hasNext: boolean
  isLoadingPage: boolean
  pageError: string | null
  focusTargetRef: RefObject<HTMLElement | null>
  onSelect: (requestId: string) => void
  onPrev: () => void
  onNext: () => void
}) {
  const { t } = useI18n()
  const now = useNow()

  return (
    <section aria-label={t('Обращения')} className="space-y-3">
      <div className="flex items-center justify-between gap-2 px-1 text-xs text-muted-foreground">
        <span>{t('Показано {count}', { count: items.length })}</span>
        {/* «Ждут ответа» сервер отдаёт старыми сверху (FIFO), остальные — новыми. */}
        <span>
          {status === 'awaiting' ? t('Сначала старые') : t('Сначала новые')}
        </span>
      </div>

      <ul
        aria-label={t('Список обращений')}
        className="divide-y rounded-xl bg-card ring-1 ring-foreground/10"
      >
        {items.map((request) => {
          const isSelected = request.id === selectedId
          const customerName = getAdminSupportCustomerName(request.customer)

          return (
            <li key={request.id}>
              <a
                href={supportPath(request.id, status)}
                aria-current={isSelected ? 'page' : undefined}
                className={cn(
                  'block space-y-2 p-3 transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50',
                  isSelected ? 'bg-muted/60' : 'hover:bg-muted/30'
                )}
                onClick={(event) => {
                  event.preventDefault()
                  onSelect(request.id)
                }}
              >
                <span className="flex items-start justify-between gap-2">
                  <span className="flex min-w-0 items-start gap-1.5">
                    {request.hasUnread && (
                      <span
                        aria-hidden="true"
                        className="mt-1.5 size-2 shrink-0 rounded-full bg-destructive-solid"
                      />
                    )}
                    {request.hasUnread && (
                      <span className="sr-only">
                        {t('Есть непрочитанные сообщения.')}
                      </span>
                    )}
                    <span className="min-w-0">
                      <span className="block truncate font-medium">
                        {customerName}
                      </span>
                      <span className="block truncate text-xs text-muted-foreground">
                        {request.customer.email}
                      </span>
                    </span>
                  </span>
                  <SupportStatusBadge status={request.status} />
                </span>

                <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
                  <Badge variant="secondary">
                    {t(SUPPORT_TOPIC_LABELS[request.topic])}
                  </Badge>
                  <span className="text-xs text-muted-foreground tabular-nums">
                    {request.status === 'AwaitingSupport' ? (
                      <time dateTime={request.lastMessageAt}>
                        {formatWaitingSince(request.lastMessageAt, now)}
                      </time>
                    ) : (
                      t('Обновлено {date}', {
                        date: formatShortDateTime(request.lastMessageAt),
                      })
                    )}
                  </span>
                </span>

                <span className="line-clamp-2 block text-sm break-words">
                  <span className="text-muted-foreground">
                    {t(
                      senderLabel(
                        request.lastMessageSender,
                        request.customer.role
                      )
                    )}
                    {': '}
                  </span>
                  {request.lastMessagePreview}
                </span>
              </a>
            </li>
          )
        })}
      </ul>

      <ListPager
        label={t('Страницы обращений')}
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

/** Кто написал последнее сообщение — подпись, а не имя администратора. */
function senderLabel(
  sender: SupportMessageSender,
  role: AdminSupportRequestSummary['customer']['role']
): string {
  return sender === 'Operator'
    ? 'Оператор'
    : getAdminSupportRequesterLabel(role)
}

/**
 * Статус обращения. Цвет не единственный сигнал: у каждого состояния свой текст.
 */
export function SupportStatusBadge({
  status,
  className,
}: {
  status: SupportRequestStatus
  className?: string
}) {
  const { t } = useI18n()
  const variant = status === 'AwaitingSupport' ? 'secondary' : 'outline'

  return (
    <Badge variant={variant} className={className}>
      {t(SUPPORT_STATUS_LABELS[status])}
    </Badge>
  )
}
