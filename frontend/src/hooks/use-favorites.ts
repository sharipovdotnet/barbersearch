import { useCallback, useEffect, useSyncExternalStore } from 'react'

import { t } from '@/i18n'
import {
  addFavorite,
  describeFavoriteFailure,
  FAVORITES_LOAD_FALLBACK,
  FAVORITE_TOGGLE_FALLBACK,
  fetchFavorites,
  removeFavorite,
  type FavoriteBarber,
} from '@/lib/favorites'

/**
 * Один магазин избранного на всё приложение.
 *
 * Карточка барбера и блок на `/account` подписаны на одно состояние: сердце и
 * список не могут разойтись, а сеть тратится один раз на сессию. Данные живут на
 * уровне модуля, а не в контексте, поэтому хук не нужно поднимать в провайдеры и
 * он переживает переход между страницами, перезапрашивая список только если он
 * помечен устаревшим после `toggle`.
 *
 * Сессией владеет `SessionProvider`: хук получает `userId` и при его смене (вход,
 * выход, другой аккаунт) сбрасывает чужой кэш и читает список заново. `401`
 * выставляется как `requiresSignIn`, а не как ошибка: гейты и кнопка входа уже
 * объясняют, что делать.
 */

export type FavoritesStatus = 'idle' | 'loading' | 'ready' | 'error'

export type FavoriteToggleResult =
  | { ok: true; isFavorite: boolean }
  | { ok: false; message: string; requiresSignIn: boolean }

export type FavoritesController = {
  items: readonly FavoriteBarber[]
  status: FavoritesStatus
  error: string | null
  /** `401` на чтение: контент прячется за существующим гейтом входа. */
  requiresSignIn: boolean
  isFavorite: (barberProfileId: string) => boolean
  /** Переключает состояние и возвращает новое либо русскую причину отказа. */
  toggle: (barberProfileId: string) => Promise<FavoriteToggleResult>
  reload: () => void
}

type FavoritesSnapshot = {
  /** Какому пользователю принадлежит кэш: при смене данные не показываются. */
  userId: string | null
  status: FavoritesStatus
  items: readonly FavoriteBarber[]
  ids: ReadonlySet<string>
  error: string | null
  requiresSignIn: boolean
}

const EMPTY_ITEMS: readonly FavoriteBarber[] = []
const EMPTY_IDS: ReadonlySet<string> = new Set<string>()

const INITIAL: FavoritesSnapshot = {
  userId: null,
  status: 'idle',
  items: EMPTY_ITEMS,
  ids: EMPTY_IDS,
  error: null,
  requiresSignIn: false,
}

let snapshot: FavoritesSnapshot = INITIAL
/** Поколение отсекает поздний ответ прошлого пользователя. */
let generation = 0
/** Single-flight на текущего пользователя: два подписчика дают один `GET`. */
let loadPromise: Promise<void> | null = null
/**
 * После `toggle` список помечен устаревшим: DTO добавленной строки клиент собрать
 * не может, поэтому кабинет тихо догонит список при следующем монтировании.
 * Сердце при этом уже показывает новое состояние — оно живёт на `ids`.
 */
let isStale = false

const listeners = new Set<() => void>()

function notify(): void {
  for (const listener of listeners) {
    listener()
  }
}

function publish(next: FavoritesSnapshot): void {
  snapshot = next
  notify()
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener)

  return () => {
    listeners.delete(listener)
  }
}

function getSnapshot(): FavoritesSnapshot {
  return snapshot
}

/** Сброс модульного кэша между тестами (как `resetSessionRefresh` в `test/setup`). */
export function resetFavoritesStore(): void {
  generation += 1
  loadPromise = null
  isStale = false
  snapshot = INITIAL
  notify()
}

/** Смена пользователя: чужой список не показывается даже на время загрузки. */
function switchUser(userId: string | null): void {
  if (snapshot.userId === userId) {
    return
  }

  generation += 1
  loadPromise = null
  isStale = false
  publish({
    userId,
    // Анонимному посетителю список не нужен вовсе: запроса не будет.
    status: userId === null ? 'idle' : 'loading',
    items: EMPTY_ITEMS,
    ids: EMPTY_IDS,
    error: null,
    requiresSignIn: false,
  })
}

/**
 * Чтение списка.
 *
 * `quiet` не переводит экран в `loading` и не прячет уже показанные строки: так
 * догоняется список после добавления с карточки барбера. Ошибка тихого чтения
 * тоже остаётся незаметной — показанный список важнее.
 */
function load(userId: string, quiet: boolean): Promise<void> {
  if (loadPromise) {
    return loadPromise
  }

  const currentGeneration = generation
  const expectedUser = userId

  if (!quiet) {
    publish({ ...snapshot, status: 'loading', error: null, requiresSignIn: false })
  }

  const request: Promise<void> = fetchFavorites()
    .then((items) => {
      if (generation !== currentGeneration) {
        return
      }

      isStale = false
      publish({
        userId: expectedUser,
        status: 'ready',
        items,
        ids: new Set(items.map((item) => item.barberProfileId)),
        error: null,
        requiresSignIn: false,
      })
    })
    .catch((error: unknown) => {
      if (generation !== currentGeneration || quiet) {
        return
      }

      const failure = describeFavoriteFailure(error, FAVORITES_LOAD_FALLBACK)

      publish({
        userId: expectedUser,
        status: 'error',
        items: EMPTY_ITEMS,
        ids: EMPTY_IDS,
        error: failure.message,
        requiresSignIn: failure.requiresSignIn,
      })
    })
    .finally(() => {
      if (loadPromise === request) {
        loadPromise = null
      }
    })

  loadPromise = request
  return request
}

/** Загружает список для пользователя, если он ещё не загружен. */
function ensureLoaded(userId: string | null): Promise<void> {
  switchUser(userId)

  if (userId === null) {
    return Promise.resolve()
  }

  if (snapshot.status === 'ready') {
    return Promise.resolve()
  }

  return load(userId, false)
}

/**
 * Гидратация поверхности: список нужен готовым, а после добавления с карточки он
 * может быть помечен устаревшим. Тихое обновление запускается только здесь, на
 * монтировании, и никогда перед `toggle`: иначе ответ старого GET вернул бы
 * id-набор к состоянию до клика.
 */
function hydrate(userId: string | null): Promise<void> {
  switchUser(userId)

  if (userId === null) {
    return Promise.resolve()
  }

  if (snapshot.status !== 'ready') {
    return load(userId, false)
  }

  return isStale ? load(userId, true) : Promise.resolve()
}

/** Принудительное чтение для «Повторить» и для поверхностей с устаревшим списком. */
function reloadFor(userId: string | null): void {
  if (userId === null) {
    return
  }

  switchUser(userId)
  isStale = true
  void load(userId, snapshot.status === 'ready')
}

/**
 * Переключение избранного.
 *
 * Сначала ждём загрузку: иначе на холодном кэше гость добавил бы барбера, который
 * уже в избранном, и `DELETE` заменился бы `POST`. Серверная идемпотентность
 * (`409 duplicate` / `404 notFound`) уже обработана в `lib/favorites.ts`.
 */
async function toggleFor(
  userId: string | null,
  barberProfileId: string
): Promise<FavoriteToggleResult> {
  if (userId === null) {
    return {
      ok: false,
      message: t('Сессия истекла — войдите снова.'),
      requiresSignIn: true,
    }
  }

  await ensureLoaded(userId)

  if (snapshot.userId !== userId) {
    return {
      ok: false,
      message: t('Сессия истекла — войдите снова.'),
      requiresSignIn: true,
    }
  }

  const wasFavorite = snapshot.ids.has(barberProfileId)

  try {
    if (wasFavorite) {
      await removeFavorite(userId, barberProfileId)
    } else {
      await addFavorite(userId, barberProfileId)
    }
  } catch (error) {
    const failure = describeFavoriteFailure(error, FAVORITE_TOGGLE_FALLBACK)

    return {
      ok: false,
      message: failure.message,
      requiresSignIn: failure.requiresSignIn,
    }
  }

  if (snapshot.userId === userId) {
    const ids = new Set(snapshot.ids)

    if (wasFavorite) {
      ids.delete(barberProfileId)
    } else {
      ids.add(barberProfileId)
    }

    // Ответ GET, отправленного до клика, не должен вернуть прежний id-набор:
    // отсекаем его поколением. Добавленная строка есть только в `ids` — имя и
    // место клиент не выдумывает, кабинет догонит список при следующем монтировании.
    generation += 1
    loadPromise = null
    isStale = !wasFavorite
    publish({ ...snapshot, ids })
  }

  return { ok: true, isFavorite: !wasFavorite }
}

/** Состояние для пользователя, чей кэш ещё не подхвачен эффектом. */
function stateFor(
  current: FavoritesSnapshot,
  userId: string | null
): FavoritesSnapshot {
  if (current.userId === userId) {
    return current
  }

  return {
    userId,
    status: userId === null ? 'idle' : 'loading',
    items: EMPTY_ITEMS,
    ids: EMPTY_IDS,
    error: null,
    requiresSignIn: false,
  }
}

/**
 * Подписка на общий список избранного.
 *
 * `userId` — `null` для гостя (запроса нет) и id вошедшего пользователя иначе.
 * Один `GET` на сессию: повторный монтаж видит готовый кэш, а после `toggle`
 * список догоняется тихо только там, где нужны имена.
 */
export function useFavorites(userId: string | null): FavoritesController {
  const store = useSyncExternalStore(subscribe, getSnapshot, getSnapshot)
  const current = stateFor(store, userId)

  useEffect(() => {
    void hydrate(userId)
  }, [userId])

  const toggle = useCallback(
    (barberProfileId: string) => toggleFor(userId, barberProfileId),
    [userId]
  )

  const reload = useCallback(() => {
    reloadFor(userId)
  }, [userId])

  const isFavorite = useCallback(
    (barberProfileId: string) => current.ids.has(barberProfileId),
    [current]
  )

  return {
    items: current.items,
    status: current.status,
    error: current.error,
    requiresSignIn: current.requiresSignIn,
    isFavorite,
    toggle,
    reload,
  }
}
