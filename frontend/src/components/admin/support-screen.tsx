import { useEffect, useRef, useState } from 'react'
import { Inbox, TriangleAlert } from 'lucide-react'

import { AdminSignInGate } from '@/components/admin/admin-gate'
import { AdminPageHeader } from '@/components/admin/admin-page-header'
import {
  SupportDetail,
  SupportDetailPlaceholder,
  SupportDetailState,
} from '@/components/admin/support-detail'
import { SupportList } from '@/components/admin/support-list'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import { useAdminSupportList } from '@/hooks/use-admin-support-list'
import { useAdminSupportRequest } from '@/hooks/use-admin-support-request'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { useMediaQuery } from '@/hooks/use-media-query'
import { useI18n } from '@/i18n'
import {
  ADMIN_SUPPORT_FILTER_LABELS,
  ADMIN_SUPPORT_FILTERS,
  isAdminSupportUnauthorized,
  markAdminSupportRequestRead,
  type AdminSupportFilter,
} from '@/lib/admin-support'
import { supportPath } from '@/lib/admin-path'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { navigate } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * `/admin/support` — очередь обращений в поддержку и карточка обращения.
 *
 * Фильтр живёт в `?status=` («Ждут ответа» по умолчанию), выбранное обращение —
 * в пути: перезагрузка не теряет ни фильтр, ни карточку, а карточка не может
 * принадлежать чужой выборке. На широком экране список и карточка стоят рядом,
 * на телефоне карточка заменяет список.
 *
 * Счётчика «всего» нет: API отдаёт курсорную страницу без `total`. После ответа,
 * закрытия или переоткрытия карточка и список тихо перечитываются, а событие
 * `admin:queues-changed` обновляет счётчик «ждут ответа» в рейле и сводке.
 *
 * Отметка прочтения отправляется один раз при открытии карточки с `hasUnread`:
 * опрос с `hasUnread = false` её не повторяет. `401` — существующий гейт входа.
 */
export function SupportScreen({
  requestId,
  status,
}: {
  requestId: string | null
  status: AdminSupportFilter
}) {
  const { t } = useI18n()
  const list = useAdminSupportList(status)
  const isWide = useMediaQuery('(min-width: 1024px)')
  const [requiresSignIn, setRequiresSignIn] = useState(false)
  const [isActing, setIsActing] = useState(false)
  const detail = useAdminSupportRequest(requestId, !isActing)
  // Стабильные колбэки для эффекта отметки прочтения: сам контроллер меняется
  // каждый рендер, а перезапускать запрос на каждом тике опроса нельзя.
  const refreshList = list.refresh
  const refreshDetail = detail.refresh
  const headingRef = useRef<HTMLHeadingElement | null>(null)
  const detailHeadingRef = useRef<HTMLHeadingElement | null>(null)
  const readAttemptedRef = useRef<string | null>(null)

  // Очередь обновляется тихо раз в 30 с и при возврате на вкладку; карточка
  // опрашивается своим хуком чаще (12 с). На время действия опрос стоит.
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
        void detail.refresh()
      }
    },
  })

  // На телефоне карточка заменяет список — переход должен начинаться сверху.
  useEffect(() => {
    if (!requestId || isWide) {
      return
    }

    window.scrollTo({ top: 0 })
  }, [requestId, isWide])

  // На широком экране первая строка открывается сразу: пустая правая колонка
  // выглядит как ошибка загрузки. Автооткрытие — то же открытие карточки.
  useEffect(() => {
    if (
      !isWide ||
      requestId ||
      list.status !== 'ready' ||
      list.items.length === 0
    ) {
      return
    }

    navigate(supportPath(list.items[0].id, status), { replace: true })
  }, [isWide, requestId, list.status, list.items, status])

  // Прочитано: только при открытии карточки с непрочитанным, один раз на
  // обращение за сессию экрана. Опрос с `hasUnread = false` запросов не делает.
  const readRequest = detail.request
  const readRequestId = readRequest?.id ?? null
  const readHasUnread = readRequest?.hasUnread === true

  useEffect(() => {
    if (readRequestId === null || !readHasUnread) {
      return
    }

    if (readAttemptedRef.current === readRequestId) {
      return
    }

    readAttemptedRef.current = readRequestId
    const controller = new AbortController()

    markAdminSupportRequestRead(readRequestId, controller.signal)
      .then(() => {
        if (controller.signal.aborted) {
          return
        }

        // Прочтение снимает точку в очереди и меняет счётчики: перечитываем.
        notifyAdminQueuesChanged()
        refreshList()
        void refreshDetail()
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted) {
          return
        }

        if (isAdminSupportUnauthorized(cause)) {
          setRequiresSignIn(true)
        }
      })

    return () => controller.abort()
  }, [readRequestId, readHasUnread, refreshList, refreshDetail])

  const isEmpty =
    list.status === 'ready' && list.items.length === 0 && requestId === null
  const isMobileDetail = !isWide && requestId !== null
  const showGrid =
    list.status === 'ready' && (list.items.length > 0 || requestId !== null)
  // Локальная константа, а не `detail.request` в JSX: замыкания обработчиков
  // должны видеть уже сужённый тип, а не «может быть null».
  const selectedRequest = detail.request

  function handleFilterChange(next: AdminSupportFilter) {
    if (next === status) {
      return
    }

    // Фильтр — часть выборки: переход в адрес без id закрывает карточку прошлой
    // выборки, а на широком экране автовыбор откроет первую строку новой.
    navigate(supportPath(null, next))
  }

  function handleSelect(id: string) {
    navigate(supportPath(id, status))
  }

  function handleBack() {
    navigate(supportPath(null, status))

    // Фокус возвращается на заголовок, а не в <body>: на телефоне списка ещё нет,
    // пока страница не перерисовалась.
    window.requestAnimationFrame(() => {
      window.requestAnimationFrame(() => headingRef.current?.focus())
    })
  }

  function handleReload() {
    void detail.refresh()
    list.refresh()
  }

  if (list.requiresSignIn || detail.requiresSignIn || requiresSignIn) {
    return (
      <div className="mx-auto w-full max-w-md py-6">
        <AdminSignInGate
          returnTo={supportPath(requestId, status)}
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
      {isMobileDetail && (
        <h1 ref={headingRef} tabIndex={-1} className="sr-only">
          {t('Обращения')}
        </h1>
      )}

      {!isMobileDetail && (
        <AdminPageHeader
          title={t('Обращения')}
          description={t(
            'Очередь обращений клиентов: ответьте, закройте или переоткройте обращение. Сначала самые давно ждущие.'
          )}
          headingRef={headingRef}
          updatedAt={list.updatedAt}
          isRefreshing={list.isRefreshing}
          refreshDisabled={list.isLoadingPage || list.status === 'loading'}
          onRefresh={list.refresh}
        />
      )}

      {list.refreshError && (
        <p role="alert" className="text-sm text-destructive">
          {list.refreshError}
        </p>
      )}

      {detail.refreshError && (
        <p role="alert" className="text-sm text-destructive">
          {detail.refreshError}
        </p>
      )}

      {!isMobileDetail && (
        <div
          role="group"
          aria-label={t('Какие обращения показать')}
          className="inline-flex max-w-full flex-wrap items-center gap-0.5 self-start rounded-lg bg-muted p-0.5"
        >
          {ADMIN_SUPPORT_FILTERS.map((item) => {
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
                {t(ADMIN_SUPPORT_FILTER_LABELS[item])}
              </button>
            )
          })}
        </div>
      )}

      {list.status === 'loading' && <SupportSkeleton />}

      {list.status === 'error' && (
        <SupportError
          message={list.error ?? t('Не удалось загрузить обращения.')}
          onRetry={list.reload}
        />
      )}

      {isEmpty && <SupportEmpty status={status} />}

      {showGrid && (
        <div className="grid gap-5 lg:grid-cols-[minmax(0,1fr)_22rem] lg:items-start xl:grid-cols-[minmax(0,1fr)_26rem]">
          <div className={cn('min-w-0', requestId ? 'hidden lg:block' : 'block')}>
            {list.items.length > 0 ? (
              <SupportList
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
            ) : (
              <p className="text-sm text-muted-foreground">
                {t('В загруженной странице нет обращений.')}
              </p>
            )}
          </div>

          <div className={cn('min-w-0', requestId ? 'block' : 'hidden lg:block')}>
            {selectedRequest ? (
              <SupportDetail
                key={selectedRequest.id}
                request={selectedRequest}
                headingRef={detailHeadingRef}
                onReload={handleReload}
                onRequiresSignIn={() => setRequiresSignIn(true)}
                onActingChange={setIsActing}
                onBack={handleBack}
              />
            ) : requestId ? (
              <SupportDetailState
                status={detail.status}
                error={detail.error}
                onRetry={detail.reload}
                onBack={handleBack}
              />
            ) : (
              <SupportDetailPlaceholder />
            )}
          </div>
        </div>
      )}
    </div>
  )
}

function SupportSkeleton() {
  const { t } = useI18n()

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем обращения…')}
      </p>
      <Skeleton className="h-4 w-32" aria-hidden />
      <Skeleton className="h-96 rounded-xl" aria-hidden />
    </div>
  )
}

function SupportError({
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
        <p className="font-medium">{t('Не удалось загрузить обращения')}</p>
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
 * Пустое состояние: у каждого фильтра своя причина, поэтому и тексты разные.
 * Счётчиков нет — «всего» сервер не отдаёт.
 */
function SupportEmpty({ status }: { status: AdminSupportFilter }) {
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        <Inbox className="size-4 text-muted-foreground" aria-hidden />
      </div>
      <div className="space-y-1">
        <p className="font-medium">
          {status === 'awaiting' && t('Нет обращений, ждущих ответа')}
          {status === 'waiting' && t('Нет обращений, ждущих клиента')}
          {status === 'closed' && t('Закрытых обращений нет')}
          {status === 'all' && t('Обращений нет')}
        </p>
        <p className="mx-auto max-w-sm text-sm text-muted-foreground">
          {status === 'awaiting' &&
            t('Новые обращения появятся здесь, как только клиенты их напишут.')}
          {status === 'waiting' &&
            t(
              'Здесь появятся обращения, на которые поддержка уже ответила и ждёт клиента.'
            )}
          {status === 'closed' &&
            t('Закрытые обращения остаются в истории раздела.')}
          {status === 'all' && t('Обращения клиентов появятся здесь.')}
        </p>
      </div>
    </div>
  )
}
