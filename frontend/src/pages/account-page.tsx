import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { X } from 'lucide-react'

import {
  AccountAccess,
  BookingsErrorState,
  SignInGate,
} from '@/components/account/account-gates'
import { AccountShell } from '@/components/account/account-shell'
import { BarberRequestCard } from '@/components/account/barber-request-card'
import { BookingList, type BookingsTab } from '@/components/account/booking-list'
import { buildBookingView, type BookingView } from '@/components/account/booking-view'
import { CancelBookingDialog } from '@/components/account/cancel-booking-dialog'
import { FavoriteBarbers } from '@/components/account/favorite-barbers'
import { NextBookingCard } from '@/components/account/next-booking-card'
import { ReviewDialog } from '@/components/account/review-dialog'
import { RescheduleBookingDialog } from '@/components/reschedule-booking-dialog'
import { Skeleton } from '@/components/ui/skeleton'
import { useAutoRefresh } from '@/hooks/use-auto-refresh'
import { useBarberProfiles } from '@/hooks/use-barber-profiles'
import { useCustomerBookings } from '@/hooks/use-bookings'
import { useI18n } from '@/i18n'
import { ACCOUNT_PATH } from '@/lib/account-path'
import { type BarberSlot } from '@/lib/barber-slots'
import { describeCustomerBookingsChange } from '@/lib/booking-changes'
import type { Booking } from '@/lib/bookings'
import { formatDateTime } from '@/lib/format'
import { formatPageRange } from '@/lib/paging'

/**
 * Кабинет: «Мои записи».
 *
 * Страница отвечает на один вопрос — «что у меня с визитами» — и не пытается быть
 * дашбордом: сверху ближайшая запись, ниже «Предстоящие» и «История». Вкладки — два
 * независимых серверных списка: скоуп (`upcoming`/`past`) определяет сервер, клиент
 * только переключает вкладку и листает страницы.
 *
 * Кабинет один для всех ролей: барбер и администратор тоже могут записаться к мастеру,
 * а их рабочие зоны открываются из каркаса отдельной ссылкой.
 */
export function AccountPage() {
  const { locale, t } = useI18n()

  useEffect(() => {
    document.title = t('Мои записи — BarberSearch')
  }, [locale, t])

  return (
    <AccountAccess
      title={t('Войдите, чтобы увидеть записи')}
      description={t(
        'Здесь собраны ваши визиты: время, статус и отмена. Вход по email и паролю.'
      )}
    >
      {(user) => (
        <AccountShell
          user={user}
          section="bookings"
          title={t('Мои записи')}
          description={t(
            'Ближайший визит, история и отмена — без звонков в салон.'
          )}
        >
          <BookingsCabinet role={user.role} userId={user.id} />
        </AccountShell>
      )}
    </AccountAccess>
  )
}

function BookingsCabinet({ role, userId }: { role: string; userId: string }) {
  const { t } = useI18n()
  const [tab, setTab] = useState<BookingsTab>('upcoming')
  // История ленивая: на входе в кабинет грузятся только «Предстоящие».
  const historyEnabled = tab === 'history'
  // id передаётся и в «Предстоящие», и в «Историю»: у администратора сервер без
  // этого фильтра возвращает все брони системы, а не только его собственные.
  const { upcoming, history, cancelBooking, refreshUpcoming, isCancelling, reschedule, isRescheduling } =
    useCustomerBookings({
      historyEnabled,
      userId,
    })

  // Активный список задаёт и строки, и пагинатор: у вкладок разные курсоры.
  const list = tab === 'history' ? history : upcoming
  const heroBooking = upcoming.items[0] ?? null

  const { profiles, failed: profilesFailed } = useBarberProfiles([
    ...upcoming.items.map((booking) => booking.barberProfileId),
    ...history.items.map((booking) => booking.barberProfileId),
    ...(heroBooking ? [heroBooking.barberProfileId] : []),
  ])

  const [now, setNow] = useState(() => Date.now())
  const [announcement, setAnnouncement] = useState<string | null>(null)
  const [cancelTarget, setCancelTarget] = useState<BookingView | null>(null)
  const [rescheduleTarget, setRescheduleTarget] = useState<BookingView | null>(
    null
  )
  const [reviewTarget, setReviewTarget] = useState<BookingView | null>(null)
  const [reviewedIds, setReviewedIds] = useState<ReadonlySet<string>>(
    () => new Set()
  )

  const panelRef = useRef<HTMLDivElement>(null)

  // «через 2 часа» и «сегодня» устаревают молча: пересчитываем раз в минуту,
  // а не на каждый рендер.
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 60_000)
    return () => window.clearInterval(timer)
  }, [])

  // Своя карточка на каждой строке: имя и адрес приходят из профиля барбера,
  // а не из брони, поэтому вид собирается после профилей.
  const hero = useMemo(
    () =>
      heroBooking
        ? buildBookingView(heroBooking, profiles[heroBooking.barberProfileId])
        : null,
    [heroBooking, profiles]
  )

  const listViews = useMemo(
    () =>
      list.items.map((booking) =>
        buildBookingView(booking, profiles[booking.barberProfileId])
      ),
    [list.items, profiles]
  )

  // Пояс салона живёт в карточке барбера, а не в брони: для баннера его собираем
  // тем же способом, что и строку списка.
  const timeZoneOf = useCallback(
    (booking: Booking) =>
      buildBookingView(booking, profiles[booking.barberProfileId]).timeZoneId,
    [profiles]
  )

  const handleUpcomingRefresh = useCallback(async () => {
    const change = await refreshUpcoming()

    if (change === null) {
      return
    }

    const message = describeCustomerBookingsChange(change, Date.now(), timeZoneOf)

    if (message !== null) {
      setAnnouncement(message)
    }
  }, [refreshUpcoming, timeZoneOf])

  const refreshHistory = history.refresh

  // «Обновить» перечитывает показанный список; опрос — только «Предстоящие»:
  // история — лог прошедших визитов, ему хватает загрузки при открытии вкладки.
  const handleManualRefresh = useCallback(() => {
    if (tab === 'upcoming') {
      void handleUpcomingRefresh()
      return
    }

    refreshHistory()
  }, [tab, handleUpcomingRefresh, refreshHistory])

  // Пока открыт диалог отмены/переноса или идёт мутация, список не трогаем: ответ,
  // прочитанный до коммита, вернул бы строку обратно.
  useAutoRefresh({
    enabled:
      upcoming.status === 'ready' &&
      !upcoming.requiresSignIn &&
      cancelTarget === null &&
      rescheduleTarget === null &&
      !isCancelling &&
      !isRescheduling,
    onRefresh: handleUpcomingRefresh,
  })

  function handleCancelled(view: BookingView) {
    setAnnouncement(
      t('Запись на {when} отменена.', {
        when: formatDateTime(view.booking.startAt, view.timeZoneId),
      })
    )
  }

  function handleReviewed(view: BookingView) {
    setReviewedIds((current) => new Set(current).add(view.booking.id))
    setAnnouncement(
      t(
        'Спасибо! Отзыв отправлен на проверку: он появится на карточке барбера после модерации.'
      )
    )
  }

  /**
   * Перенос выполняет хук: запрос, затем правка строки без перезагрузки списка.
   * Объявление строится по времени слота — сервер ответил `204` без тела.
   */
  async function handleRescheduled(slot: BarberSlot) {
    if (rescheduleTarget === null) {
      return
    }

    await reschedule(rescheduleTarget.booking.id, slot)
    setAnnouncement(
      t('Визит перенесён на {when}.', {
        when: formatDateTime(slot.startAt, rescheduleTarget.timeZoneId),
      })
    )
  }

  function handleSignedIn() {
    upcoming.reload()
    list.reload()
  }

  const requiresSignIn = upcoming.requiresSignIn || list.requiresSignIn
  const isHeroLoading = upcoming.status === 'loading' || upcoming.status === 'idle'
  const isListLoading = list.status === 'loading' || list.status === 'idle'

  return (
    <div className="space-y-5">
      {/* Карточка заявки — только клиенту: барберу и администратору она не нужна.
          У неё своя загрузка и своя ошибка, поэтому список записей она не блокирует. */}
      {role === 'Customer' && <BarberRequestCard />}

      {announcement && (
        <div
          role="status"
          className="flex items-start justify-between gap-3 rounded-lg border bg-muted/50 px-3 py-2 text-sm"
        >
          <p>{announcement}</p>
          <button
            type="button"
            aria-label={t('Скрыть сообщение')}
            className="rounded-md p-0.5 text-muted-foreground transition-colors hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none"
            onClick={() => setAnnouncement(null)}
          >
            <X className="size-3.5" aria-hidden />
          </button>
        </div>
      )}

      {requiresSignIn ? (
        <div className="flex min-h-[45vh] items-center justify-center py-6">
          <SignInGate
            title={t('Сессия истекла')}
            description={t(
              'Войдите снова, чтобы увидеть свои записи: cookie-сессия закончилась, пока страница была открыта.'
            )}
            redirectTo={ACCOUNT_PATH}
            onSignedIn={handleSignedIn}
          />
        </div>
      ) : (
        <div className="space-y-6">
          {/* Личный список идёт выше записей: это быстрый возврат к мастеру,
              а не ещё одна серверная вкладка кабинета. */}
          <FavoriteBarbers userId={userId} />

          {isHeroLoading && <Skeleton className="h-64 rounded-xl" />}

          {upcoming.status === 'error' && (
            <BookingsErrorState
              message={upcoming.error ?? t('Не удалось загрузить записи.')}
              onRetry={upcoming.reload}
            />
          )}

          {upcoming.status === 'ready' && hero && (
            <NextBookingCard
              view={hero}
              now={now}
              onRequestCancel={() => setCancelTarget(hero)}
            />
          )}

          {isListLoading && <ListSkeleton />}

          {list.status === 'error' && (
            <BookingsErrorState
              message={list.error ?? t('Не удалось загрузить записи.')}
              onRetry={list.reload}
            />
          )}

          {list.status === 'ready' && (
            <BookingList
              items={listViews}
              tab={tab}
              onTabChange={setTab}
              reviewedIds={reviewedIds}
              rangeLabel={formatPageRange(list.offset, list.items.length)}
              hasPrev={list.hasPrev}
              hasNext={list.hasNext}
              isLoadingPage={list.isLoadingPage}
              pageError={list.pageError}
              onPrev={list.goPrev}
              onNext={list.goNext}
              pageIndex={list.pageIndex}
              focusTargetRef={panelRef}
              updatedAt={list.updatedAt}
              isRefreshing={list.isRefreshing}
              refreshError={list.refreshError}
              onRefresh={handleManualRefresh}
              now={now}
              onRequestReschedule={setRescheduleTarget}
              onRequestCancel={setCancelTarget}
              onRequestReview={setReviewTarget}
            />
          )}

          {profilesFailed && (
            <p className="text-xs text-muted-foreground">
              {t(
                'Часть карточек барберов не загрузилась — имена и адреса могут быть неполными.'
              )}
            </p>
          )}
        </div>
      )}

      <CancelBookingDialog
        view={cancelTarget}
        onClose={() => setCancelTarget(null)}
        onConfirm={cancelBooking}
        onCancelled={handleCancelled}
      />

      <RescheduleBookingDialog
        variant="customer"
        target={
          rescheduleTarget === null
            ? null
            : {
                bookingId: rescheduleTarget.booking.id,
                startAt: rescheduleTarget.booking.startAt,
                endAt: rescheduleTarget.booking.endAt,
                timeZoneId: rescheduleTarget.timeZoneId,
                serviceName: rescheduleTarget.serviceName,
              }
        }
        onClose={() => setRescheduleTarget(null)}
        onRescheduled={handleRescheduled}
      />

      <ReviewDialog
        view={reviewTarget}
        onClose={() => setReviewTarget(null)}
        onSubmitted={handleReviewed}
      />
    </div>
  )
}

/** Скелетон активной вкладки: строки списка, а не всей страницы. */
function ListSkeleton() {
  const { t } = useI18n()

  return (
    <>
      <p role="status" className="sr-only">
        {t('Загружаем записи…')}
      </p>
      <div className="space-y-3" aria-hidden>
        <Skeleton className="h-8 w-64 rounded-lg" />
        <Skeleton className="h-52 rounded-xl" />
      </div>
    </>
  )
}
