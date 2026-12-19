import { useCallback, useEffect, useSyncExternalStore } from 'react'

import { fetchSupportUnreadCount } from '@/lib/support'

/**
 * Один стор счётчика непрочитанных поддержки на всё приложение.
 *
 * Бейдж у пункта «Сообщения» в кабинете — глобальный: он нужен на любом экране
 * кабинета и должен обновляться после прочтения переписки. Данные живут на
 * уровне модуля, а не в контексте, поэтому хук не нужно поднимать в провайдеры,
 * а счётчик переживает переходы между страницами. Сеть — лёгкий `GET
 * /support/unread-count`, без загрузки самой переписки.
 *
 * Ошибка и `401` не всплывают: счётчик становится `null`, и бейдж просто
 * исчезает. Запросы не накладываются друг на друга, а поздний ответ прошлого
 * пользователя отсекается поколением.
 */

export type SupportUnreadSnapshot = {
  userId: string | null
  /** `null` — счётчик неизвестен: запрос ещё не ответил или упал. */
  count: number | null
}

export type SupportUnreadController = {
  count: number | null
  /** Тихое обновление по действию (возврат на вкладку, после прочтения). */
  refresh: () => void
}

const INITIAL: SupportUnreadSnapshot = { userId: null, count: null }

let snapshot: SupportUnreadSnapshot = INITIAL
/** Поколение отсекает поздний ответ прошлого пользователя и сброс тестов. */
let generation = 0
let inFlightGeneration: number | null = null
/** Обновление попросили, пока запрос уже шёл: дочитаем сразу после ответа. */
let pendingRefresh = false

const listeners = new Set<() => void>()

function notify(): void {
  for (const listener of listeners) {
    listener()
  }
}

function publish(next: SupportUnreadSnapshot): void {
  snapshot = next
  notify()
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener)

  return () => {
    listeners.delete(listener)
  }
}

function getSnapshot(): SupportUnreadSnapshot {
  return snapshot
}

/** Сброс модульного стора между тестами. */
export function resetSupportUnreadStore(): void {
  generation += 1
  inFlightGeneration = null
  pendingRefresh = false
  snapshot = INITIAL
  notify()
}

/** Смена пользователя: чужой счётчик не показывается даже на время загрузки. */
function switchUser(userId: string | null): void {
  if (snapshot.userId === userId) {
    return
  }

  generation += 1
  inFlightGeneration = null
  pendingRefresh = false
  publish({ userId, count: null })
}

/**
 * Тихое чтение счётчика. Ошибка (включая `401` и сеть) прячет бейдж, а не
 * ломает каркас кабинета; следующий вызов попробует снова.
 */
export function refreshSupportUnread(userId: string | null): void {
  switchUser(userId)

  if (userId === null) {
    return
  }

  if (inFlightGeneration === generation) {
    pendingRefresh = true
    return
  }

  const currentGeneration = generation
  inFlightGeneration = currentGeneration
  pendingRefresh = false

  void fetchSupportUnreadCount()
    .then((count) => {
      if (generation !== currentGeneration) {
        return
      }

      publish({ userId, count })
    })
    .catch(() => {
      if (generation !== currentGeneration) {
        return
      }

      publish({ userId, count: null })
    })
    .finally(() => {
      if (inFlightGeneration !== currentGeneration) {
        return
      }

      inFlightGeneration = null

      if (pendingRefresh) {
        pendingRefresh = false
        refreshSupportUnread(snapshot.userId)
      }
    })
}

/**
 * Счётчик непрочитанных для бейджа «Сообщений».
 *
 * Один `GET` при монтировании, затем обновление при возврате на вкладку и в окно
 * (`visibilitychange` и `focus`). Периодического таймера нет: бейдж не должен
 * тратить запросы на каждом экране кабинета, а свежесть после прочтения даёт
 * явный `refresh` из чата.
 */
export function useSupportUnread(
  userId: string | null
): SupportUnreadController {
  const store = useSyncExternalStore(subscribe, getSnapshot, getSnapshot)
  const count = store.userId === userId ? store.count : null

  useEffect(() => {
    if (userId === null) {
      switchUser(null)
      return
    }

    refreshSupportUnread(userId)

    const handleVisibility = () => {
      if (document.visibilityState === 'visible') {
        refreshSupportUnread(userId)
      }
    }

    window.addEventListener('focus', handleVisibility)
    document.addEventListener('visibilitychange', handleVisibility)

    return () => {
      window.removeEventListener('focus', handleVisibility)
      document.removeEventListener('visibilitychange', handleVisibility)
    }
  }, [userId])

  const refresh = useCallback(() => {
    refreshSupportUnread(userId)
  }, [userId])

  return { count, refresh }
}
