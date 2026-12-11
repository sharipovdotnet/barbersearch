import { apiRequest } from '@/lib/api'
import { mutateWithCsrf } from '@/lib/csrf'
import type { Page } from '@/lib/paging'
import { isBookingPage, isCreatedId } from '@/lib/response-guards'

/**
 * Брони клиента.
 *
 * Контракт `GET api/v1/bookings` отдаёт только идентификаторы связанных агрегатов —
 * имя барбера, услуга и салон догружаются из карточки барбера (`lib/catalog.ts`).
 * Пагинация курсорная: `nextCursor` возвращается как есть и не разбирается на клиенте.
 * Скоуп вкладок определяет сервер: `all` (по умолчанию), `upcoming` и `past` — разные
 * выборки, у каждой свой курсор и своё направление сравнения. `userId` — фильтр
 * «только мои»: без него администратор по контракту получает все брони системы,
 * поэтому личный кабинет всегда передаёт id вошедшего пользователя.
 */

export type BookingStatus =
  | 'Pending'
  | 'Confirmed'
  | 'Cancelled'
  | 'Completed'
  | 'NoShow'

/** Скоуп списка броней; `all` — прежнее поведение и значение по умолчанию. */
export type BookingScope = 'all' | 'upcoming' | 'past'

export type Booking = {
  id: string
  /** `null` — запись создана барбером для человека без аккаунта. */
  userId: string | null
  barberProfileId: string
  barberServiceId: string
  salonId: string
  startAt: string
  endAt: string
  price: number
  status: BookingStatus
  idempotencyKey: string
  customerNote: string | null
  barberNote: string | null
  /** Причина отмены барбера; у отмены клиентом и у старых записей — `null`. */
  cancellationReason: string | null
  /**
   * По визиту уже оставлен отзыв (в любом статусе модерации).
   *
   * Флаг приходит с сервера, поэтому звезда «Оставить отзыв» не возвращается после
   * перезагрузки страницы. Удаление отзыва освобождает визит и снова даёт `false`.
   */
  hasReview: boolean
  createdAt: string
}

/** Размер страницы совпадает с дефолтом сервера: кабинет не запрашивает больше. */
export const BOOKINGS_PAGE_SIZE = 20

export async function fetchBookings(
  scope: BookingScope = 'all',
  cursor: string | null = null,
  signal?: AbortSignal,
  userId?: string | null
): Promise<Page<Booking>> {
  const query = new URLSearchParams({
    scope,
    pageSize: String(BOOKINGS_PAGE_SIZE),
  })

  // Кабинет всегда сужает выборку до своего пользователя. Для администратора это
  // единственный способ не получить в «Моих записях» чужие брони: сервер без
  // `userId` отдаёт ему весь список.
  if (userId) {
    query.set('userId', userId)
  }

  if (cursor) {
    query.set('cursor', cursor)
  }

  return apiRequest<Page<Booking>>(
    `/bookings?${query.toString()}`,
    signal ? { signal } : {},
    { validate: isBookingPage }
  )
}

/** Отмена возможна только для `Pending` и `Confirmed` — это же проверяет домен. */
export async function cancelBooking(bookingId: string): Promise<void> {
  await mutateWithCsrf<void>(`/bookings/${bookingId}/cancellation`, {
    method: 'POST',
  })
}

/**
 * Перенос визита: меняются только начало и конец, сервер отвечает `204`.
 *
 * `startAt` отправляется ровно таким, каким пришёл из `reschedule-slots`: сервер
 * сравнивает абсолютные моменты и сам берёт `endAt` у слота. Новое время клиент уже
 * знает из ответа слотов, поэтому тело ответа не читается — список обновится опросом.
 */
export async function rescheduleBooking(
  bookingId: string,
  startAt: string
): Promise<void> {
  await mutateWithCsrf<void>(
    `/bookings/${encodeURIComponent(bookingId)}/reschedule`,
    {
      method: 'POST',
      body: JSON.stringify({ startAt }),
    }
  )
}

/**
 * Правка цены визита; сервер отвечает `204` без тела.
 *
 * Одна функция на оба кабинета: барбер и администратор идут в одну и ту же ручку
 * `PUT /bookings/{id}/price` — права проверяет сервер (владелец профиля или админ).
 * `price` — число, а не строка: контракт ждёт `decimal`, и строка «1500» прошла бы
 * только через биндер. CSRF-повтор безопасен: фильтр отклоняет запрос до действия,
 * а значение в теле не меняется. Тело ответа не читается — строку списка обновляет
 * владелец экрана (локальная правка или повторное чтение).
 */
export async function updateBookingPrice(
  bookingId: string,
  price: number
): Promise<void> {
  await mutateWithCsrf<void>(
    `/bookings/${encodeURIComponent(bookingId)}/price`,
    {
      method: 'PUT',
      body: JSON.stringify({ price }),
    }
  )
}

export type CreateBookingInput = {
  barberProfileId: string
  barberServiceId: string
  salonId: string
  startAt: string
  endAt: string
  idempotencyKey: string
  customerNote: string | null
}

/**
 * Создание брони; возвращает `id` созданной записи.
 *
 * `startAt`/`endAt` отправляются ровно такими, какими пришли из `/slots`: сервер не
 * сверяет время с расписанием, поэтому пересчёт длительности или пояса создал бы
 * бронь не на тот слот. С #35 это cookie-мутация, поэтому запрос идёт через
 * `mutateWithCsrf`: один повтор на `auth.csrf.invalid` безопасен, потому что фильтр
 * отклоняет запрос до действия, а `idempotencyKey` в теле не меняется.
 */
export async function createBooking(
  input: CreateBookingInput
): Promise<string> {
  const created = await mutateWithCsrf<{ id: string }>('/bookings', {
    method: 'POST',
    body: JSON.stringify(input),
    validate: isCreatedId,
  })

  return created.id
}

export type CreateReviewInput = {
  bookingId: string
  rating: number
  text: string | null
}

/**
 * Отзыв создаётся скрытым и уходит на модерацию: рейтинг барбера меняется
 * только после публикации администратором.
 */
export async function createReview(input: CreateReviewInput): Promise<string> {
  const created = await mutateWithCsrf<{ id: string }>('/reviews', {
    method: 'POST',
    body: JSON.stringify(input),
    validate: isCreatedId,
  })

  return created.id
}
