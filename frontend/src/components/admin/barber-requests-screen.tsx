import { useRef, useState } from 'react'
import { Inbox, TriangleAlert, X } from 'lucide-react'

import { AdminDetailDialog } from '@/components/admin/admin-detail-dialog'
import { AdminSignInGate } from '@/components/admin/admin-gate'
import { AdminPageHeader } from '@/components/admin/admin-page-header'
import {
  BarberRequestDetail,
  BarberRequestDetailState,
} from '@/components/admin/barber-request-detail'
import { BarberRequestList } from '@/components/admin/barber-request-list'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import { useAdminBarberRequest } from '@/hooks/use-admin-barber-request'
import { useAdminBarberRequestList } from '@/hooks/use-admin-barber-request-list'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { useI18n } from '@/i18n'
import {
  ADMIN_BARBER_REQUEST_FILTER_LABELS,
  ADMIN_BARBER_REQUEST_FILTERS,
  approveBarberRequest,
  describeAdminBarberRequestActionError,
  isBarberRequestGone,
  isBarberRequestUnauthorized,
  rejectBarberRequest,
  type AdminBarberRequest,
  type AdminBarberRequestAction,
  type AdminBarberRequestFilter,
} from '@/lib/admin-barber-requests'
import { barberRequestsPath } from '@/lib/admin-path'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * `/admin/barber-requests` — очередь заявок «Стать барбером» и все заявки.
 *
 * Фильтр живёт в `?status=` (очередь — по умолчанию, все заявки — `all`), выбранная
 * заявка — в пути: перезагрузка не теряет ни фильтр, ни карточку, а карточка не
 * может принадлежать чужой выборке. Список занимает всю ширину, а карточка
 * открывается поверх него модальным диалогом на любой ширине; закрытие убирает id
 * из адреса и возвращает к списку с тем же фильтром.
 *
 * Счётчиков нет: API отдаёт курсорную страницу без `total`. После решения строка
 * обновляется локально (в очереди — исчезает), затем список и карточка тихо
 * перечитываются, а результат объявляется `role="status"`.
 */
export function BarberRequestsScreen({
  requestId,
  status,
}: {
  requestId: string | null
  status: AdminBarberRequestFilter
}) {
  const { t } = useI18n()
  const list = useAdminBarberRequestList(status)
  const detail = useAdminBarberRequest(requestId)
  const headingRef = useRef<HTMLHeadingElement | null>(null)
  const detailHeadingRef = useRef<HTMLHeadingElement | null>(null)
  // Строка, открывшая диалог: на неё возвращается фокус после закрытия.
  const triggerRef = useRef<HTMLElement | null>(null)

  const [requiresSignIn, setRequiresSignIn] = useState(false)
  const [announcement, setAnnouncement] = useState<string | null>(null)
  const [isActing, setIsActing] = useState(false)

  // Новая заявка от клиента и решение второго администратора должны появляться
  // без ручного обновления. На время решения опрос стоит: ответ, прочитанный
  // до коммита, вернул бы заявке прошлый статус.
  useAutoRefresh({
    enabled:
      list.status === 'ready' &&
      !list.requiresSignIn &&
      !list.isLoadingPage &&
      !requiresSignIn &&
      !isActing,
    onRefresh: () => {
      list.refresh()

      if (requestId !== null && detail.status !== 'notFound') {
        detail.reload()
      }
    },
  })

  const isEmpty =
    list.status === 'ready' && list.items.length === 0 && requestId === null
  // Локальная константа, а не `detail.request` в JSX: замыкания обработчиков
  // должны видеть уже сужённый тип, а не «может быть null».
  const selectedRequest = detail.request
  // Объявление ставится внутрь модального диалога, пока он открыт: фон под ним
  // `aria-hidden`, и `role="status"` там был бы недоступен скринридеру. Когда
  // диалог закрыт, то же объявление живёт в списке. Одновременно оно одно.
  const announcementNode =
    announcement === null ? null : (
      <RequestsAnnouncement
        message={announcement}
        onDismiss={() => setAnnouncement(null)}
      />
    )
  // Ошибка тихого обновления списка видна и с открытой заявкой: фон под
  // модалкой инертен, поэтому тот же alert рендерится внутри диалога.
  const refreshAlert =
    list.refreshError === null ? null : (
      <p role="alert" className="text-sm text-destructive">
        {list.refreshError}
      </p>
    )

  function handleFilterChange(next: AdminBarberRequestFilter) {
    if (next === status) {
      return
    }

    // Фильтр — часть выборки: переход в адрес без id закрывает карточку прошлой
    // выборки и сбрасывает строку-триггер.
    triggerRef.current = null
    setAnnouncement(null)
    navigate(barberRequestsPath(null, next))
  }

  function handleSelect(id: string) {
    // Запоминаем строку-триггер: после закрытия диалога фокус вернётся на неё,
    // а не в <body> (при прямом заходе — на заголовок страницы).
    const active = document.activeElement
    triggerRef.current =
      active instanceof HTMLElement && active !== document.body ? active : null
    navigate(barberRequestsPath(id, status))
  }

  function handleClose() {
    navigate(barberRequestsPath(null, status))
  }

  /**
   * Решение по заявке. Возвращает текст ошибки для диалога или `null` при успехе.
   *
   * Строка списка обновляется сразу: в очереди одобренная или отклонённая заявка
   * больше не `Pending`, в «Всех» она остаётся с новым статусом. Затем карточка и
   * список перечитываются — сервер остаётся источником правды. `404` на решение
   * значит, что заявку уже удалили: строку убираем молча, а не показываем ошибку.
   */
  async function runAction(
    kind: AdminBarberRequestAction,
    request: AdminBarberRequest,
    reason: string | null
  ): Promise<string | null> {
    setIsActing(true)

    try {
      const updated =
        kind === 'approve'
          ? await approveBarberRequest(request.id)
          : await rejectBarberRequest(request.id, reason ?? '')

      setAnnouncement(
        kind === 'approve'
          ? t(
              'Заявка «{name}» одобрена: роль мастера выдана, сессии заявителя завершены.',
              { name: request.displayName }
            )
          : t('Заявка «{name}» отклонена. Заявитель увидит причину.', {
              name: request.displayName,
            })
      )

      if (status === 'pending' && updated.status !== 'Pending') {
        list.removeItem(updated.id)
      } else {
        list.replaceItem(updated.id, updated)
      }

      notifyAdminQueuesChanged()
      detail.reload()
      list.refresh()

      return null
    } catch (cause) {
      if (isBarberRequestUnauthorized(cause)) {
        setRequiresSignIn(true)
        return null
      }

      if (isBarberRequestGone(cause)) {
        list.removeItem(request.id)
        setAnnouncement(
          t('Заявка «{name}» больше не существует — список обновлён.', {
            name: request.displayName,
          })
        )
        detail.reload()
        list.refresh()

        return null
      }

      return describeAdminBarberRequestActionError(cause, kind)
    } finally {
      setIsActing(false)
    }
  }

  if (list.requiresSignIn || requiresSignIn) {
    return (
      <div className="mx-auto w-full max-w-md py-6">
        <AdminSignInGate
          returnTo={barberRequestsPath(requestId, status)}
          onSignedIn={() => {
            setRequiresSignIn(false)
            list.reload()
            detail.reload()
          }}
        />
      </div>
    )
  }

  return (
    <div className="space-y-5">
      <AdminPageHeader
        title={t('Заявки')}
        description={t(
          'Клиенты просят роль мастера: проверьте заявку и примите решение. Одобрение сразу меняет роль, отказ требует причину.'
        )}
        headingRef={headingRef}
        updatedAt={list.updatedAt}
        isRefreshing={list.isRefreshing}
        refreshDisabled={list.isLoadingPage || list.status === 'loading'}
        onRefresh={list.refresh}
      />

      {requestId === null && refreshAlert}

      {requestId === null && announcementNode}

      <div
        role="group"
        aria-label={t('Какие заявки показать')}
        className="inline-flex items-center gap-0.5 self-start rounded-lg bg-muted p-0.5"
      >
        {ADMIN_BARBER_REQUEST_FILTERS.map((item) => {
          const isSelected = item === status

          return (
            <button
              key={item}
              type="button"
              aria-pressed={isSelected}
              onClick={() => handleFilterChange(item)}
              className={cn(
                'inline-flex h-11 items-center rounded-md px-3 text-sm transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/50 sm:h-7',
                isSelected
                  ? 'bg-background font-medium text-foreground shadow-sm ring-1 ring-foreground/10'
                  : 'text-muted-foreground hover:text-foreground'
              )}
            >
              {t(ADMIN_BARBER_REQUEST_FILTER_LABELS[item])}
            </button>
          )
        })}
      </div>

      {list.status === 'loading' && <RequestsSkeleton />}

      {list.status === 'error' && (
        <RequestsError
          message={list.error ?? t('Не удалось загрузить заявки.')}
          onRetry={list.reload}
        />
      )}

      {isEmpty && <RequestsEmpty status={status} />}

      {list.status === 'ready' && list.items.length > 0 && (
        <BarberRequestList
          items={list.items}
          status={status}
          selectedId={requestId}
          offset={list.offset}
          pageIndex={list.pageIndex}
          hasPrev={list.hasPrev}
          hasNext={list.hasNext}
          isLoadingPage={list.isLoadingPage}
          pageError={list.pageError}
          focusTargetRef={headingRef}
          onSelect={handleSelect}
          onPrev={list.goPrev}
          onNext={list.goNext}
        />
      )}

      {list.status === 'ready' &&
        list.items.length === 0 &&
        requestId !== null && (
          <p className="text-sm text-muted-foreground">
            {t('В загруженной странице нет заявок.')}
          </p>
        )}

      {requestId !== null && (
        <AdminDetailDialog
          title={t('Заявка')}
          onClose={handleClose}
          finalFocus={() => {
            const trigger = triggerRef.current

            return trigger !== null && trigger.isConnected
              ? trigger
              : headingRef.current
          }}
        >
          {(refreshAlert !== null || announcementNode !== null) && (
            <div className="space-y-3 pt-4 pr-12 pb-0 pl-4 sm:pt-5 sm:pr-12 sm:pb-0 sm:pl-5">
              {refreshAlert}
              {announcementNode}
            </div>
          )}

          {selectedRequest ? (
            <BarberRequestDetail
              key={selectedRequest.id}
              request={selectedRequest}
              headingRef={detailHeadingRef}
              onApprove={() => runAction('approve', selectedRequest, null)}
              onReject={(reason) =>
                runAction('reject', selectedRequest, reason)
              }
            />
          ) : (
            <div className="p-4 sm:p-5">
              <BarberRequestDetailState
                status={detail.status}
                error={detail.error}
                onRetry={detail.reload}
                onBack={handleClose}
              />
            </div>
          )}
        </AdminDetailDialog>
      )}
    </div>
  )
}

/**
 * Объявление о результате решения. Одна и та же разметка живёт и в списке, и
 * внутри открытого диалога — в зависимости от того, где сейчас фокус.
 */
function RequestsAnnouncement({
  message,
  onDismiss,
}: {
  message: string
  onDismiss: () => void
}) {
  const { t } = useI18n()

  return (
    <div
      role="status"
      className="flex flex-wrap items-start justify-between gap-2 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
    >
      <p className="min-w-0 flex-1">{message}</p>
      <button
        type="button"
        aria-label={t('Скрыть сообщение')}
        className="rounded-md p-1 text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
        onClick={onDismiss}
      >
        <X className="size-3.5" aria-hidden />
      </button>
    </div>
  )
}

function RequestsSkeleton() {
  const { t } = useI18n()

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем заявки…')}
      </p>
      <Skeleton className="h-4 w-32" aria-hidden />
      <Skeleton className="h-96 rounded-xl" aria-hidden />
    </div>
  )
}

function RequestsError({
  message,
  onRetry,
}: {
  message: string
  onRetry: () => void
}) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
        <TriangleAlert className="size-4 text-destructive" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">{t('Не удалось загрузить заявки')}</p>
        <p
          role="alert"
          className="mx-auto max-w-sm text-sm text-muted-foreground"
        >
          {message}
        </p>
      </div>
      <Button
        size="sm"
        variant="outline"
        className="h-11 sm:h-8"
        onClick={onRetry}
      >
        {t('Повторить')}
      </Button>
    </div>
  )
}

/**
 * Пустое состояние: у очереди и всех заявок разные причины, поэтому и тексты разные.
 * Счётчиков нет — «всего» сервер не отдаёт.
 */
function RequestsEmpty({ status }: { status: AdminBarberRequestFilter }) {
  const { t } = useI18n()
  const isQueue = status === 'pending'

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        <Inbox className="size-4 text-muted-foreground" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">
          {isQueue ? t('Заявок нет') : t('Заявок с таким статусом нет')}
        </p>
        <p className="mx-auto max-w-sm text-sm text-muted-foreground">
          {isQueue
            ? t(
                'Очередь пуста: новые заявки появятся здесь, как только клиенты их подадут.'
              )
            : t('Попробуйте очередь — она показывает неразобранные заявки.')}
        </p>
      </div>
    </div>
  )
}
