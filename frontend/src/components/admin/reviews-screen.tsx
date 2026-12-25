import { useEffect, useRef, useState } from 'react'
import { CheckCircle2, Inbox, TriangleAlert, X } from 'lucide-react'

import { AdminDetailDialog } from '@/components/admin/admin-detail-dialog'
import { AdminSignInGate } from '@/components/admin/admin-gate'
import { AdminPageHeader } from '@/components/admin/admin-page-header'
import { ModerationRulesDialog } from '@/components/admin/moderation-rules-dialog'
import { ReviewDetail } from '@/components/admin/review-detail'
import { ReviewQueue } from '@/components/admin/review-queue'
import { ReviewTabs } from '@/components/admin/review-tabs'
import { Button } from '@/components/ui/button'
import { Skeleton } from '@/components/ui/skeleton'
import { useAdminReview } from '@/hooks/use-admin-review'
import { useAdminReviewList } from '@/hooks/use-admin-review-list'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { useNow } from '@/hooks/use-now'
import { useI18n } from '@/i18n'
import {
  describeAdminReviewActionError,
  hideReview,
  isReviewGone,
  isUnauthorized,
  publishReview,
  type AdminReview,
} from '@/lib/admin-reviews'
import type { AdminTab } from '@/lib/admin-path'
import { reviewsPath } from '@/lib/admin-path'
import { notifyAdminQueuesChanged } from '@/lib/admin-queues'
import { navigate } from '@/lib/router'

type Announcement = {
  text: string
  undo?: {
    label: string
    action: 'publish' | 'hide'
    reviewId: string
  }
}

type PendingAction = {
  kind: 'publish' | 'hide'
  reviewId: string
} | null

/**
 * Экран «Отзывы»: очередь, деталь и действия модерации.
 *
 * Выбранный отзыв живёт в адресе, поэтому перезагрузка не теряет контекст.
 * Список занимает всю ширину на любой ширине экрана, а карточка открывается
 * поверх него модальным диалогом; закрытие убирает id из адреса и сохраняет вкладку.
 */
export function ReviewsScreen({
  tab,
  reviewId,
}: {
  tab: AdminTab
  reviewId: string | null
}) {
  const { t } = useI18n()
  const list = useAdminReviewList(tab)
  const listItem =
    reviewId === null
      ? null
      : (list.items.find((review) => review.id === reviewId) ?? null)
  // Карточка по прямому адресу читается и при ошибке очереди: иначе диалог
  // остался бы на скелетоне и закрыл собой «Повторить» у списка.
  const detail = useAdminReview(
    reviewId,
    reviewId !== null &&
      listItem === null &&
      (list.status === 'ready' || list.status === 'error')
  )
  const review = listItem ?? detail.review
  const now = useNow()
  const headingRef = useRef<HTMLHeadingElement | null>(null)
  // Контейнер карточки: после действия фокус может потеряться из-за disabled
  // на кнопке — возвращаем его сюда.
  const detailRef = useRef<HTMLElement | null>(null)
  // Строка, открывшая диалог: на неё возвращается фокус после закрытия.
  const triggerRef = useRef<HTMLElement | null>(null)
  // Было ли действие в процессе: отличает завершение от первого рендера.
  const wasActingRef = useRef(false)

  const [pendingAction, setPendingAction] = useState<PendingAction>(null)
  const [actionFailure, setActionFailure] = useState<{
    reviewId: string
    message: string
  } | null>(null)
  const [announcement, setAnnouncement] = useState<Announcement | null>(null)
  const [requiresSignIn, setRequiresSignIn] = useState(false)

  const actionError =
    review && actionFailure?.reviewId === review.id
      ? actionFailure.message
      : null

  // Chromium снимает фокус с кнопки, когда она становится disabled. После
  // завершения действия возвращаем его в карточку, если он потерялся; если
  // пользователь уже перевёл фокус на другой элемент диалога, не перехватываем.
  useEffect(() => {
    const wasActing = wasActingRef.current
    wasActingRef.current = pendingAction !== null

    if (!wasActing || pendingAction !== null) {
      return
    }

    const card = detailRef.current

    if (card === null || !card.isConnected) {
      return
    }

    const dialog = card.closest('[role="dialog"]')
    const active = document.activeElement

    if (active instanceof HTMLElement && dialog?.contains(active) === true) {
      return
    }

    card.focus({ preventScroll: true })
  }, [pendingAction])

  // Очередь модерации меняется и без текущего администратора: новый отзыв от
  // клиента или решение второго админа. Пока идёт действие или загрузка страницы,
  // список не трогаем — ответ, прочитанный до коммита, вернул бы строку обратно.
  useAutoRefresh({
    enabled:
      list.status === 'ready' &&
      !list.requiresSignIn &&
      !list.isLoadingPage &&
      !requiresSignIn &&
      pendingAction === null,
    onRefresh: () => {
      list.refresh()

      // Карточка вне загруженной страницы живёт отдельным чтением: без него
      // прямой адрес `/admin/reviews/{id}` остался бы устаревшим. Если отзыв
      // уже разобрали (`notFound`), повторять запрос каждые 30 секунд незачем.
      if (
        reviewId !== null &&
        listItem === null &&
        detail.status !== 'notFound'
      ) {
        detail.reload()
      }
    },
  })

  function nextIdFor(target: AdminReview): string | null {
    const index = list.items.findIndex((item) => item.id === target.id)

    if (index === -1) {
      return null
    }

    return list.items[index + 1]?.id ?? list.items[index - 1]?.id ?? null
  }

  function selectAfterRemoval(target: AdminReview) {
    const nextId = nextIdFor(target)

    list.removeItem(target.id)
    navigate(
      nextId ? reviewsPath(tab, nextId) : reviewsPath(tab),
      { replace: true }
    )
  }

  async function handlePublish(target: AdminReview) {
    if (pendingAction) {
      return
    }

    setPendingAction({ kind: 'publish', reviewId: target.id })
    setActionFailure(null)

    try {
      await publishReview(target.id)
      selectAfterRemoval(target)
      setAnnouncement({
        text: t('Отзыв опубликован. Рейтинг мастера пересчитан.'),
        undo: {
          label: t('Скрыть отзыв'),
          action: 'hide',
          reviewId: target.id,
        },
      })
      notifyAdminQueuesChanged()
      list.refresh()
    } catch (cause) {
      if (isUnauthorized(cause)) {
        setRequiresSignIn(true)
        return
      }

      if (isReviewGone(cause)) {
        selectAfterRemoval(target)
        setAnnouncement({ text: t('Этот отзыв уже не в очереди.') })
        return
      }

      setActionFailure({
        reviewId: target.id,
        message: describeAdminReviewActionError(cause, 'publish'),
      })
    } finally {
      setPendingAction(null)
    }
  }

  async function handleHide(target: AdminReview) {
    if (pendingAction) {
      return
    }

    setPendingAction({ kind: 'hide', reviewId: target.id })
    setActionFailure(null)

    try {
      await hideReview(target.id)
      selectAfterRemoval(target)
      setAnnouncement({
        text: t('Отзыв скрыт. Он снова в очереди модерации.'),
        undo: {
          label: t('Опубликовать снова'),
          action: 'publish',
          reviewId: target.id,
        },
      })
      notifyAdminQueuesChanged()
      list.refresh()
    } catch (cause) {
      if (isUnauthorized(cause)) {
        setRequiresSignIn(true)
        return
      }

      if (isReviewGone(cause)) {
        selectAfterRemoval(target)
        setAnnouncement({ text: t('Этот отзыв уже не в очереди.') })
        return
      }

      setActionFailure({
        reviewId: target.id,
        message: describeAdminReviewActionError(cause, 'hide'),
      })
    } finally {
      setPendingAction(null)
    }
  }

  async function handleUndo(entry: Announcement) {
    if (!entry.undo || pendingAction) {
      return
    }

    const { action, reviewId: targetId } = entry.undo
    setPendingAction({ kind: action, reviewId: targetId })
    setAnnouncement(null)
    setActionFailure(null)

    try {
      if (action === 'publish') {
        await publishReview(targetId)
      } else {
        await hideReview(targetId)
      }

      setAnnouncement({
        text:
          action === 'publish'
            ? t('Отзыв снова опубликован.')
            : t('Отзыв снова скрыт и вернулся в очередь.'),
      })
      notifyAdminQueuesChanged()
      list.refresh()
    } catch (cause) {
      if (isUnauthorized(cause)) {
        setRequiresSignIn(true)
        return
      }

      if (isReviewGone(cause)) {
        setAnnouncement({ text: t('Этот отзыв уже не в очереди.') })
        return
      }

      setActionFailure({
        reviewId: targetId,
        message: describeAdminReviewActionError(cause, action),
      })
    } finally {
      setPendingAction(null)
    }
  }

  function handleSkip() {
    if (!review) {
      return
    }

    setActionFailure(null)

    const index = list.items.findIndex((item) => item.id === review.id)
    const nextId =
      index >= 0 ? list.items[index + 1]?.id : list.items[0]?.id

    if (nextId) {
      navigate(reviewsPath(tab, nextId))
      return
    }

    // Последний отзыв пропущен: дальше идти некуда, возвращаемся к очереди,
    // а объявление покажется уже в списке, когда диалог закроется.
    setAnnouncement({
      text: t('Это последний отзыв в загруженной очереди.'),
    })
    navigate(reviewsPath(tab))
  }

  function handleSelect(id: string) {
    // Запоминаем строку-триггер: после закрытия диалога фокус вернётся на неё,
    // а не в <body> (при прямом заходе — на заголовок страницы).
    const active = document.activeElement
    triggerRef.current =
      active instanceof HTMLElement && active !== document.body ? active : null
    setActionFailure(null)
    navigate(reviewsPath(tab, id))
  }

  function handleClose() {
    navigate(reviewsPath(tab))
  }

  function handleRefresh() {
    setActionFailure(null)
    list.refresh()
  }

  const announcementNode =
    announcement === null ? null : (
      <ReviewsAnnouncement
        announcement={announcement}
        pendingAction={pendingAction}
        onUndo={() => {
          void handleUndo(announcement)
        }}
        onDismiss={() => setAnnouncement(null)}
      />
    )
  // Ошибка тихого обновления списка видна и с открытой карточкой: фон под
  // модалкой инертен, поэтому тот же alert рендерится внутри диалога.
  const refreshAlert =
    list.refreshError === null ? null : (
      <p role="alert" className="text-sm text-destructive">
        {list.refreshError}
      </p>
    )

  const returnTo = reviewId ? reviewsPath(tab, reviewId) : reviewsPath(tab)

  if (list.requiresSignIn || requiresSignIn) {
    return (
      <div className="mx-auto w-full max-w-md py-6">
        <AdminSignInGate
          returnTo={returnTo}
          onSignedIn={() => {
            setRequiresSignIn(false)
            list.reload()
          }}
        />
      </div>
    )
  }

  const isEmpty =
    list.status === 'ready' && list.items.length === 0 && reviewId === null

  return (
    <div className="space-y-5">
      <AdminPageHeader
        title={t('Отзывы')}
        description={
          tab === 'pending'
            ? t(
                'Скрытые отзывы ждут решения. Пока отзыв скрыт, он не влияет на рейтинг мастера.'
              )
            : t(
                'Опубликованные отзывы можно скрыть: он исчезнет с карточки мастера и вернётся на модерацию.'
              )
        }
        headingRef={headingRef}
        updatedAt={list.updatedAt}
        isRefreshing={list.isRefreshing}
        refreshDisabled={list.status === 'loading'}
        onRefresh={handleRefresh}
      />

      {reviewId === null && refreshAlert}

      {reviewId === null && announcementNode}

      <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
        <ReviewTabs
          tab={tab}
          onChange={(next) => {
            triggerRef.current = null
            setAnnouncement(null)
            setActionFailure(null)
            navigate(reviewsPath(next))
          }}
        />
        <ModerationRulesDialog />
      </div>

      {list.status === 'loading' && <ReviewsSkeleton />}

      {list.status === 'error' && (
        <ReviewsError
          message={list.error ?? t('Не удалось загрузить отзывы.')}
          onRetry={list.reload}
        />
      )}

      {isEmpty && (
        <ReviewsEmpty
          tab={tab}
          onRefresh={list.refresh}
          onGoPending={() => navigate(reviewsPath('pending'))}
        />
      )}

      {list.status === 'ready' &&
        (list.items.length > 0 || reviewId !== null) && (
          <div
            id="reviews-panel"
            role="tabpanel"
            aria-labelledby={`reviews-tab-${tab}`}
          >
            {list.items.length > 0 ? (
              <ReviewQueue
                items={list.items}
                selectedId={reviewId}
                tab={tab}
                now={now}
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
                {t('В загруженной очереди нет отзывов.')}
              </p>
            )}
          </div>
        )}

      {reviewId !== null && (
        <AdminDetailDialog
          title={t('Отзыв')}
          onClose={handleClose}
          finalFocus={() => {
            const trigger = triggerRef.current

            return trigger !== null && trigger.isConnected
              ? trigger
              : headingRef.current
          }}
        >
          {(refreshAlert !== null || announcementNode !== null) && (
            <div className="space-y-3 pt-4 pr-12 pl-4 sm:pt-5 sm:pr-14 sm:pl-5">
              {refreshAlert}
              {announcementNode}
            </div>
          )}

          {review ? (
            <ReviewDetail
              detailRef={detailRef}
              review={review}
              tab={tab}
              pendingAction={
                pendingAction?.reviewId === review.id
                  ? pendingAction.kind
                  : null
              }
              actionError={actionError}
              onPublish={() => {
                void handlePublish(review)
              }}
              onSkip={handleSkip}
              onHide={() => {
                void handleHide(review)
              }}
            />
          ) : (
            <div className="p-4 sm:p-5">
              <DetailState
                status={detail.status}
                error={detail.error}
                onRetry={detail.reload}
              />
            </div>
          )}
        </AdminDetailDialog>
      )}
    </div>
  )
}

function ReviewsSkeleton() {
  const { t } = useI18n()

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем отзывы…')}
      </p>
      <Skeleton className="h-4 w-32" aria-hidden />
      <Skeleton className="h-96 rounded-xl" aria-hidden />
    </div>
  )
}

function ReviewsError({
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
        <p className="font-medium">{t('Не удалось загрузить отзывы')}</p>
        <p role="alert" className="mx-auto max-w-sm text-sm text-muted-foreground">
          {message}
        </p>
      </div>
      <Button size="sm" variant="outline" className="h-11 sm:h-7" onClick={onRetry}>
        {t('Повторить')}
      </Button>
    </div>
  )
}

function ReviewsEmpty({
  tab,
  onRefresh,
  onGoPending,
}: {
  tab: AdminTab
  onRefresh: () => void
  onGoPending: () => void
}) {
  const isPending = tab === 'pending'
  const { t } = useI18n()

  return (
    <div className="flex flex-col items-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
      <div className="flex size-10 items-center justify-center rounded-full bg-muted">
        {isPending ? (
          <CheckCircle2 className="size-4 text-success" aria-hidden />
        ) : (
          <Inbox className="size-4 text-muted-foreground" aria-hidden />
        )}
      </div>
      <div className="space-y-1">
        <p className="font-medium">
          {isPending
            ? t('Очередь пуста')
            : t('Опубликованных отзывов пока нет')}
        </p>
        <p className="mx-auto max-w-sm text-sm text-muted-foreground">
          {isPending
            ? t(
                'Все отзывы проверены. Новые появятся здесь, как только клиенты их оставят.'
              )
            : t(
                'Когда отзыв опубликуют, он появится здесь — и его можно будет скрыть.'
              )}
        </p>
      </div>
      <div className="flex flex-wrap items-center justify-center gap-2">
        {isPending ? (
          <Button
            size="sm"
            variant="outline"
            className="h-11 sm:h-7"
            onClick={onRefresh}
          >
            {t('Обновить')}
          </Button>
        ) : (
          <Button
            size="sm"
            variant="outline"
            className="h-11 sm:h-7"
            onClick={onGoPending}
          >
            {t('К очереди')}
          </Button>
        )}
      </div>
    </div>
  )
}

/**
 * Результат действия и отмена. Один и тот же блок живёт в списке и внутри
 * открытого диалога: фон под модалкой инертен, поэтому объявление должно быть
 * в диалоге. Одновременно рендерится только один экземпляр.
 */
function ReviewsAnnouncement({
  announcement,
  pendingAction,
  onUndo,
  onDismiss,
}: {
  announcement: Announcement
  pendingAction: PendingAction
  onUndo: () => void
  onDismiss: () => void
}) {
  const { t } = useI18n()

  return (
    <div
      role="status"
      className="flex flex-wrap items-start justify-between gap-2 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
    >
      <p className="min-w-0 flex-1">{announcement.text}</p>
      <div className="flex items-center gap-1">
        {announcement.undo && (
          <Button
            variant="outline"
            size="sm"
            disabled={pendingAction !== null}
            onClick={onUndo}
          >
            {announcement.undo.label}
          </Button>
        )}
        <button
          type="button"
          aria-label={t('Скрыть сообщение')}
          className="rounded-md p-1 text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
          onClick={onDismiss}
        >
          <X className="size-3.5" aria-hidden />
        </button>
      </div>
    </div>
  )
}

function DetailState({
  status,
  error,
  onRetry,
}: {
  status: 'idle' | 'loading' | 'ready' | 'error' | 'notFound'
  error: string | null
  onRetry: () => void
}) {
  const { t } = useI18n()

  if (status === 'notFound') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <CheckCircle2 className="size-4 text-muted-foreground" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Этот отзыв уже разобрали')}</p>
          <p className="mx-auto max-w-sm text-sm text-muted-foreground">
            {t(
              'Возможно, его опубликовал другой администратор. Вернитесь к очереди — она обновится.'
            )}
          </p>
        </div>
        <Button
          size="sm"
          variant="outline"
          className="h-11 sm:h-7"
          onClick={() => {
            navigate(reviewsPath('pending'))
          }}
        >
          {t('К очереди')}
        </Button>
      </div>
    )
  }

  if (status === 'error') {
    return (
      <div className="flex min-h-64 flex-col items-center justify-center gap-3 rounded-xl border border-dashed px-6 py-10 text-center">
        <div className="flex size-10 items-center justify-center rounded-full bg-destructive/10">
          <TriangleAlert className="size-4 text-destructive" aria-hidden />
        </div>
        <div className="space-y-1">
          <p className="font-medium">{t('Не удалось загрузить отзыв')}</p>
          <p role="alert" className="mx-auto max-w-sm text-sm text-muted-foreground">
            {error ?? t('Попробуйте ещё раз.')}
          </p>
        </div>
        <Button size="sm" variant="outline" className="h-11 sm:h-7" onClick={onRetry}>
          {t('Повторить')}
        </Button>
      </div>
    )
  }

  return (
    <div className="space-y-3" aria-busy="true">
      <p role="status" className="sr-only">
        {t('Загружаем отзыв…')}
      </p>
      <Skeleton className="h-12 w-40" aria-hidden />
      <Skeleton className="h-6 w-80" aria-hidden />
      <Skeleton className="h-64 rounded-xl" aria-hidden />
    </div>
  )
}
