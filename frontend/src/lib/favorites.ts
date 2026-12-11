import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import type { BarberGrade } from '@/lib/barber-grade'
import { mutateWithCsrf } from '@/lib/csrf'
import { describeApiFailure } from '@/lib/errors'
import type { PlaceKind } from '@/lib/place-kind'
import { isFavoriteBarbersResponse } from '@/lib/response-guards'

/**
 * Избранные барберы клиента.
 *
 * Список личный и ограниченный, поэтому без пагинации: сервер отдаёт его целиком,
 * новые сверху. DTO — снимок карточки, а не полный профиль: имени, рейтинга и места
 * достаточно для компактного блока в кабинете, а сам профиль открывается ссылкой.
 *
 * Запись идёт через `POST`/`DELETE` с CSRF. Повторное добавление и повторное
 * удаление — не ошибка: сервер отвечает `409 user.addFavorite.duplicate` и
 * `404 user.removeFavorite.notFound`, а переключатель должен просто остаться в
 * нужном состоянии (идемпотентность важнее кода ответа).
 */

export type FavoriteBarber = {
  barberProfileId: string
  displayName: string
  /** Уже замаскирован сервером: скрытый или неодобренный кадр приходит `null`. */
  avatarUrl: string | null
  grade: BarberGrade
  rating: number | null
  reviewsCount: number
  isVerified: boolean
  /** Скрытый или удалённый профиль остаётся в списке, но кабинет его не рисует. */
  isActive: boolean
  primarySalonName: string | null
  city: string | null
  primaryPlaceKind: PlaceKind | null
  /** ISO-момент добавления; порядок задаёт сервер, клиент его не сортирует. */
  addedAt: string
}

export type FavoritesResponse = {
  items: FavoriteBarber[]
}

/**
 * Guard тела списка — общий с `response-guards.ts`.
 *
 * Отдельное имя оставлено рядом с транспортом: `fetchFavorites` читает ровно этот
 * ответ, и модулю не нужно знать о внутренних helper'ах общего файла guard'ов.
 */
export const isFavoritesResponse = isFavoriteBarbersResponse

/** Сообщения-заглушки: конкретную причину уточняет `describeFavoriteFailure`. */
export const FAVORITES_LOAD_FALLBACK = 'Не удалось загрузить избранное.'
export const FAVORITE_TOGGLE_FALLBACK = 'Не удалось обновить избранное.'

/** `GET api/v1/users/me/favorites`; `401` для анонимного посетителя. */
export async function fetchFavorites(
  signal?: AbortSignal
): Promise<FavoriteBarber[]> {
  const { items } = await apiRequest<FavoritesResponse>(
    '/users/me/favorites',
    signal ? { signal } : {},
    { validate: isFavoritesResponse }
  )

  return items
}

/** Добавление в избранное; `204` без тела. Повторный `POST` — тоже успех. */
export async function addFavorite(
  userId: string,
  barberProfileId: string
): Promise<void> {
  try {
    await mutateWithCsrf<void>(favoritePath(userId, barberProfileId), {
      method: 'POST',
    })
  } catch (error) {
    if (
      error instanceof ApiError &&
      error.hasCode('user.addFavorite.duplicate')
    ) {
      return
    }

    throw error
  }
}

/** Удаление из избранного; `204` без тела. Повторный `DELETE` — тоже успех. */
export async function removeFavorite(
  userId: string,
  barberProfileId: string
): Promise<void> {
  try {
    await mutateWithCsrf<void>(favoritePath(userId, barberProfileId), {
      method: 'DELETE',
    })
  } catch (error) {
    if (
      error instanceof ApiError &&
      error.hasCode('user.removeFavorite.notFound')
    ) {
      return
    }

    throw error
  }
}

export type FavoriteFailure = {
  message: string
  /** `401`: cookie-сессия закончилась — без входа переключать нечего. */
  requiresSignIn: boolean
}

/**
 * Ошибки избранного в русский текст.
 *
 * `401` — единственный случай, который экран трактует как «нужен вход», а не как
 * сбой: гость уже видит кнопку входа, а карточка кабинета прячется за гейтом.
 * `user.addFavorite.self` возможен только при рассинхронизации карточки и сессии,
 * поэтому текст объясняет причину, а не просит повторить. Остальное — общий
 * маппер `describeApiFailure` (сеть, `429`, fallback).
 */
export function describeFavoriteFailure(
  error: unknown,
  fallback: string
): FavoriteFailure {
  if (!(error instanceof ApiError)) {
    return { message: t(fallback), requiresSignIn: false }
  }

  if (error.status === 401) {
    return {
      message: t('Сессия истекла — войдите снова.'),
      requiresSignIn: true,
    }
  }

  if (error.hasCode('user.addFavorite.self')) {
    return {
      message: t('Собственный профиль нельзя добавить в избранное.'),
      requiresSignIn: false,
    }
  }

  return {
    message: describeApiFailure(error, fallback),
    requiresSignIn: false,
  }
}

/** Путь пары (пользователь, барбер): оба сегмента кодируются отдельно. */
function favoritePath(userId: string, barberProfileId: string): string {
  return `/users/${encodeURIComponent(userId)}/favorites/${encodeURIComponent(
    barberProfileId
  )}`
}
