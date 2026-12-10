import { useEffect, useState } from 'react'
import { Loader2, Search, Users } from 'lucide-react'

import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { Field, FieldLabel } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Separator } from '@/components/ui/separator'
import { Skeleton } from '@/components/ui/skeleton'
import { useI18n } from '@/i18n'
import type { BarberSalonSummary } from '@/lib/barber-salons'
import { describeApiFailure } from '@/lib/errors'
import {
  SALON_BARBER_SEARCH_MAX_LENGTH,
  SALON_BARBER_SEARCH_MIN_LENGTH,
  attachSalonBarber,
  attachSalonBarberByEmail,
  describeSalonBarberError,
  detachSalonBarber,
  fetchSalonBarbers,
  isEmailQuery,
  isSalonBarberActionStale,
  searchSalonBarberCandidates,
  type SalonBarber,
} from '@/lib/salon-barbers'

const DEBOUNCE_MS = 300
const LOAD_FALLBACK = 'Не удалось загрузить мастеров салона.'
const SEARCH_FALLBACK = 'Не удалось найти мастеров.'

type LoadStatus = 'loading' | 'ready' | 'error'
type SearchStatus = 'idle' | 'loading' | 'ready' | 'error'

/**
 * «Барберы салона»: владелец видит прикреплённых мастеров, ищет и добавляет новых,
 * убирает ошибочно добавленных.
 *
 * Список и подсказка поиска — два независимых чтения. Поиск идёт только с трёх
 * символов, с задержкой 300 мс и отменой предыдущего запроса: ответ на старую строку
 * не должен перетереть свежий. Владелец салона помечен бейджем и не имеет кнопки
 * «Убрать» — сервер всё равно отвечает `409`, но мёртвую кнопку UI не показывает.
 * После привязки или открепления список перечитывается: ответ `204` не несёт строк.
 * Поиск и добавление стоят первыми: при длинном составе блок не прячется под списком.
 * Если поиск по полному email пуст, предлагаем добавить по email: сервер находит
 * мастера без профиля и создаёт минимальный профиль сам.
 */
export function SalonBarbersDialog({
  salon,
  onClose,
}: {
  salon: BarberSalonSummary
  onClose: () => void
}) {
  const { t } = useI18n()
  const [status, setStatus] = useState<LoadStatus>('loading')
  const [barbers, setBarbers] = useState<SalonBarber[]>([])
  const [loadError, setLoadError] = useState<string | null>(null)
  const [isRefreshing, setIsRefreshing] = useState(false)
  const [reloadKey, setReloadKey] = useState(0)

  const [search, setSearch] = useState('')
  const [searchStatus, setSearchStatus] = useState<SearchStatus>('idle')
  const [searchError, setSearchError] = useState<string | null>(null)
  const [candidates, setCandidates] = useState<SalonBarber[]>([])
  const [loadedQuery, setLoadedQuery] = useState<string | null>(null)
  const [searchAttempt, setSearchAttempt] = useState(0)

  const [addingId, setAddingId] = useState<string | null>(null)
  const [addingEmail, setAddingEmail] = useState(false)
  const [removingId, setRemovingId] = useState<string | null>(null)
  const [pendingRemovalId, setPendingRemovalId] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [announcement, setAnnouncement] = useState<string | null>(null)

  const isBusy = addingId !== null || addingEmail || removingId !== null

  const trimmedSearch = search.trim()
  const canSearch =
    trimmedSearch.length >= SALON_BARBER_SEARCH_MIN_LENGTH &&
    trimmedSearch.length <= SALON_BARBER_SEARCH_MAX_LENGTH
  const isEmailSearch = canSearch && isEmailQuery(trimmedSearch)
  const effectiveSearchStatus: SearchStatus = !canSearch
    ? 'idle'
    : loadedQuery === trimmedSearch
      ? searchStatus
      : 'loading'

  useEffect(() => {
    const controller = new AbortController()

    fetchSalonBarbers(salon.salonId, controller.signal)
      .then((rows) => {
        if (controller.signal.aborted) {
          return
        }

        setBarbers(rows)
        setStatus('ready')
        setIsRefreshing(false)
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted) {
          return
        }

        setLoadError(describeApiFailure(cause, LOAD_FALLBACK))
        setStatus((current) => (current === 'loading' ? 'error' : 'ready'))
        setIsRefreshing(false)
      })

    return () => {
      controller.abort()
    }
  }, [salon.salonId, reloadKey])

  useEffect(() => {
    if (!canSearch) {
      return
    }

    const controller = new AbortController()

    const timer = setTimeout(() => {
      setSearchStatus('loading')
      setSearchError(null)

      searchSalonBarberCandidates(salon.salonId, trimmedSearch, controller.signal)
        .then((rows) => {
          if (controller.signal.aborted) {
            return
          }

          setCandidates(rows)
          setSearchStatus('ready')
          setLoadedQuery(trimmedSearch)
        })
        .catch((cause: unknown) => {
          if (controller.signal.aborted) {
            return
          }

          setCandidates([])
          setSearchError(describeApiFailure(cause, SEARCH_FALLBACK))
          setSearchStatus('error')
          setLoadedQuery(trimmedSearch)
        })
    }, DEBOUNCE_MS)

    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [salon.salonId, canSearch, trimmedSearch, searchAttempt])

  function reload() {
    setLoadError(null)
    setIsRefreshing(true)
    setReloadKey((current) => current + 1)
  }

  function retryLoad() {
    setLoadError(null)
    setStatus('loading')
    setIsRefreshing(false)
    setReloadKey((current) => current + 1)
  }

  function resetSearch() {
    setSearch('')
    setCandidates([])
    setSearchError(null)
    setSearchStatus('idle')
    setLoadedQuery(null)
  }

  async function handleAdd(barber: SalonBarber) {
    if (addingId !== null) {
      return
    }

    setAddingId(barber.barberProfileId)
    setActionError(null)
    setAnnouncement(null)

    try {
      await attachSalonBarber(salon.salonId, barber.barberProfileId)
      setAnnouncement(
        t('Мастер добавлен: {name}.', { name: barber.displayName })
      )
      resetSearch()
      reload()
    } catch (cause) {
      setActionError(
        describeSalonBarberError(
          cause,
          t('Не удалось прикрепить мастера. Попробуйте ещё раз.')
        )
      )

      if (isSalonBarberActionStale(cause)) {
        reload()
        setSearchAttempt((current) => current + 1)
      }
    } finally {
      setAddingId(null)
    }
  }

  async function handleAddByEmail(email: string) {
    if (addingEmail) {
      return
    }

    setAddingEmail(true)
    setActionError(null)
    setAnnouncement(null)

    try {
      await attachSalonBarberByEmail(salon.salonId, email)
      setAnnouncement(t('Мастер добавлен по email: {email}.', { email }))
      resetSearch()
      reload()
    } catch (cause) {
      setActionError(
        describeSalonBarberError(
          cause,
          t('Не удалось добавить мастера по email. Попробуйте ещё раз.')
        )
      )

      if (isSalonBarberActionStale(cause)) {
        reload()
        setSearchAttempt((current) => current + 1)
      }
    } finally {
      setAddingEmail(false)
    }
  }

  async function handleRemove(barber: SalonBarber) {
    if (removingId !== null) {
      return
    }

    setRemovingId(barber.barberProfileId)
    setActionError(null)
    setAnnouncement(null)

    try {
      await detachSalonBarber(salon.salonId, barber.barberProfileId)
      setAnnouncement(
        t('Мастер убран из салона: {name}.', { name: barber.displayName })
      )
      setPendingRemovalId(null)
      reload()

      if (canSearch) {
        setSearchAttempt((current) => current + 1)
      }
    } catch (cause) {
      setActionError(
        describeSalonBarberError(
          cause,
          t('Не удалось убрать мастера. Попробуйте ещё раз.')
        )
      )

      if (isSalonBarberActionStale(cause)) {
        reload()
      }
    } finally {
      setRemovingId(null)
    }
  }

  const searchAnnouncement =
    effectiveSearchStatus === 'loading'
      ? t('Ищем мастеров…')
      : effectiveSearchStatus === 'ready'
        ? candidates.length === 0
          ? t('Ничего не найдено')
          : t('Найдено мастеров: {count}', { count: candidates.length })
        : ''

  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open && !isBusy) {
          onClose()
        }
      }}
    >
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{t('Мастера салона')}</DialogTitle>
          <DialogDescription>
            {t(
              '{name}. Добавьте мастера, который работает в этом салоне, или уберите его из состава.',
              { name: salon.name }
            )}
          </DialogDescription>
        </DialogHeader>

        <div className="flex flex-col gap-4">
          <section aria-labelledby="salon-barbers-add-heading" className="min-w-0">
            <h3 id="salon-barbers-add-heading" className="text-sm font-medium">
              {t('Добавить мастера')}
            </h3>
            <p className="mt-1 text-sm text-muted-foreground">
              {t(
                'Найдите мастера по имени или email. Минимум {count} символа.',
                { count: SALON_BARBER_SEARCH_MIN_LENGTH }
              )}
            </p>

            <div className="mt-3 flex flex-col gap-3">
              <Field>
                <FieldLabel htmlFor="salon-barbers-search">
                  {t('Поиск мастера')}
                </FieldLabel>
                <div className="relative">
                  <Search
                    className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground"
                    aria-hidden
                  />
                  <Input
                    id="salon-barbers-search"
                    value={search}
                    maxLength={SALON_BARBER_SEARCH_MAX_LENGTH}
                    placeholder={t('Имя или email')}
                    className="h-11 pl-9 sm:h-8"
                    onChange={(event) => {
                      setSearch(event.target.value)
                      setActionError(null)
                    }}
                  />
                </div>
              </Field>

              <p role="status" aria-live="polite" className="sr-only">
                {searchAnnouncement}
              </p>

              {!canSearch && (
                <p className="text-sm text-muted-foreground">
                  {t('Введите хотя бы {count} символа.', {
                    count: SALON_BARBER_SEARCH_MIN_LENGTH,
                  })}
                </p>
              )}

              {effectiveSearchStatus === 'loading' && (
                <div aria-busy="true">
                  <span className="sr-only">
                    {t('Загружаем результаты…')}
                  </span>
                  <ul className="space-y-2">
                    {['salon-barber-search-1', 'salon-barber-search-2'].map(
                      (key) => (
                        <li key={key} aria-hidden className="rounded-lg border p-3">
                          <Skeleton className="h-4 w-40" />
                          <Skeleton className="mt-2 h-3 w-56" />
                        </li>
                      )
                    )}
                  </ul>
                </div>
              )}

              {effectiveSearchStatus === 'error' && (
                <div className="space-y-2">
                  <p role="alert" className="text-sm text-destructive">
                    {searchError ?? t(SEARCH_FALLBACK)}
                  </p>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-11 sm:h-8"
                    onClick={() => {
                      setLoadedQuery(null)
                      setSearchAttempt((current) => current + 1)
                    }}
                  >
                    {t('Повторить')}
                  </Button>
                </div>
              )}

              {effectiveSearchStatus === 'ready' &&
                candidates.length === 0 &&
                (isEmailSearch ? (
                  <div className="space-y-3 rounded-lg border p-3">
                    <div className="min-w-0">
                      <p className="text-sm font-medium break-words">
                        {t('Добавить по email: {email}', {
                          email: trimmedSearch,
                        })}
                      </p>
                      <p className="mt-1 text-sm text-muted-foreground">
                        {t(
                          'Если профиль мастера ещё не заполнен, он создастся автоматически, и мастер появится в салоне.'
                        )}
                      </p>
                    </div>
                    <Button
                      type="button"
                      size="sm"
                      className="h-11 sm:h-8"
                      disabled={isBusy}
                      aria-label={t('Добавить по email {email}', {
                        email: trimmedSearch,
                      })}
                      onClick={() => {
                        void handleAddByEmail(trimmedSearch)
                      }}
                    >
                      {addingEmail && (
                        <Loader2
                          data-icon="inline-start"
                          aria-hidden
                          className="animate-spin"
                        />
                      )}
                      {addingEmail
                        ? t('Добавляем…')
                        : t('Добавить по email')}
                    </Button>
                  </div>
                ) : (
                  <p className="text-sm text-muted-foreground">
                    {t('Ничего не найдено. Уточните имя или email.')}
                  </p>
                ))}

              {effectiveSearchStatus === 'ready' && candidates.length > 0 && (
                <ul className="space-y-2">
                  {candidates.map((barber) => (
                    <li
                      key={barber.barberProfileId}
                      className="flex flex-wrap items-start justify-between gap-3 rounded-lg border p-3"
                    >
                      <BarberSummary barber={barber} />
                      <Button
                        type="button"
                        size="sm"
                        className="h-11 sm:h-8"
                        disabled={isBusy}
                        aria-label={t('Добавить мастера {name}', {
                          name: barber.displayName,
                        })}
                        onClick={() => {
                          void handleAdd(barber)
                        }}
                      >
                        {addingId === barber.barberProfileId && (
                          <Loader2
                            data-icon="inline-start"
                            aria-hidden
                            className="animate-spin"
                          />
                        )}
                        {addingId === barber.barberProfileId
                          ? t('Добавляем…')
                          : t('Добавить')}
                      </Button>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </section>

          {actionError && (
            <p role="alert" className="text-sm text-destructive">
              {actionError}
            </p>
          )}

          {announcement && (
            <p role="status" className="text-sm text-muted-foreground">
              {announcement}
            </p>
          )}

          <Separator />

          <section aria-labelledby="salon-barbers-current-heading" className="min-w-0">
            <h3
              id="salon-barbers-current-heading"
              className="text-sm font-medium"
            >
              {t('Работают в салоне')}
            </h3>

            {status === 'loading' && (
              <div aria-busy="true" className="mt-2">
                <span className="sr-only">{t('Загружаем мастеров…')}</span>
                <ul className="space-y-2">
                  {['salon-barbers-skeleton-1', 'salon-barbers-skeleton-2'].map(
                    (key) => (
                      <li key={key} aria-hidden className="rounded-lg border p-3">
                        <Skeleton className="h-4 w-40" />
                        <Skeleton className="mt-2 h-3 w-56" />
                      </li>
                    )
                  )}
                </ul>
              </div>
            )}

            {status === 'error' && (
              <div className="mt-2 space-y-3">
                <p role="alert" className="text-sm text-destructive">
                  {loadError ?? t(LOAD_FALLBACK)}
                </p>
                <Button
                  type="button"
                  variant="outline"
                  className="h-11 sm:h-8"
                  onClick={retryLoad}
                >
                  {t('Повторить')}
                </Button>
              </div>
            )}

            {status === 'ready' && (
              <>
                {isRefreshing && (
                  <p
                    role="status"
                    className="mt-2 flex items-center gap-2 text-sm text-muted-foreground"
                  >
                    <Loader2 className="size-4 animate-spin" aria-hidden />
                    {t('Обновляем список…')}
                  </p>
                )}

                {loadError && (
                  <p role="alert" className="mt-2 text-sm text-destructive">
                    {loadError}
                  </p>
                )}

                {barbers.length === 0 ? (
                  <p className="mt-2 text-sm text-muted-foreground">
                    {t('В салоне пока нет мастеров.')}
                  </p>
                ) : (
                  <ul className="mt-2 space-y-2">
                    {barbers.map((barber) => (
                      <li
                        key={barber.barberProfileId}
                        className="rounded-lg border p-3"
                      >
                        <BarberSummary
                          barber={barber}
                          isOwner={
                            salon.ownerUserId !== null &&
                            barber.userId === salon.ownerUserId
                          }
                        />

                        {salon.ownerUserId !== null &&
                          barber.userId !== salon.ownerUserId &&
                          (pendingRemovalId === barber.barberProfileId ? (
                            <div
                              role="alert"
                              className="mt-3 rounded-lg bg-destructive/10 p-3"
                            >
                              <p className="text-sm">
                                {t(
                                  'Убрать {name} из салона? Его расписание в этом салоне останется историей, но новые записи станут недоступны.',
                                  { name: barber.displayName }
                                )}
                              </p>
                              <div className="mt-2 flex flex-wrap gap-2">
                                <Button
                                  type="button"
                                  variant="destructive"
                                  size="sm"
                                  className="h-11 sm:h-8"
                                  disabled={isBusy}
                                  onClick={() => {
                                    void handleRemove(barber)
                                  }}
                                >
                                  {removingId === barber.barberProfileId && (
                                    <Loader2
                                      data-icon="inline-start"
                                      aria-hidden
                                      className="animate-spin"
                                    />
                                  )}
                                  {t('Убрать')}
                                </Button>
                                <Button
                                  type="button"
                                  variant="outline"
                                  size="sm"
                                  className="h-11 sm:h-8"
                                  disabled={isBusy}
                                  onClick={() => {
                                    setPendingRemovalId(null)
                                  }}
                                >
                                  {t('Отмена')}
                                </Button>
                              </div>
                            </div>
                          ) : (
                            <Button
                              type="button"
                              variant="outline"
                              size="sm"
                              className="mt-3 h-11 sm:h-8"
                              disabled={isBusy}
                              aria-label={t('Убрать {name} из салона', {
                                name: barber.displayName,
                              })}
                              onClick={() => {
                                setPendingRemovalId(barber.barberProfileId)
                                setActionError(null)
                              }}
                            >
                              {t('Убрать')}
                            </Button>
                          ))}
                      </li>
                    ))}
                  </ul>
                )}
              </>
            )}
          </section>
        </div>

        <DialogFooter>
          <Button
            type="button"
            variant="outline"
            className="h-11 sm:h-8"
            disabled={isBusy}
            onClick={onClose}
          >
            {t('Готово')}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

function BarberSummary({
  barber,
  isOwner = false,
}: {
  barber: SalonBarber
  isOwner?: boolean
}) {
  const { t } = useI18n()

  return (
    <div className="min-w-0">
      <div className="flex flex-wrap items-center gap-2">
        <Users className="size-4 shrink-0 text-muted-foreground" aria-hidden />
        <span className="font-medium break-words">{barber.displayName}</span>
        {isOwner && <Badge variant="secondary">{t('Владелец')}</Badge>}
        {!barber.isVerified && (
          <Badge variant="outline">{t('На проверке')}</Badge>
        )}
        {!barber.isActive && (
          <Badge variant="destructive">{t('Выключен')}</Badge>
        )}
      </div>
      <p className="mt-0.5 text-sm break-words text-muted-foreground">
        {barber.email}
      </p>
    </div>
  )
}
