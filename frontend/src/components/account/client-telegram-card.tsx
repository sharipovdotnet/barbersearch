import { useCallback, useEffect, useRef, useState } from 'react'
import { Loader2, Send } from 'lucide-react'

import { Button, buttonVariants } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card'
import { Skeleton } from '@/components/ui/skeleton'
import { useI18n } from '@/i18n'
import {
  createClientTelegramLink,
  describeClientTelegramLinkError,
  describeClientTelegramLoadError,
  describeClientTelegramUnlinkError,
  fetchClientTelegramSettings,
  unlinkClientTelegram,
  type ClientTelegramSettings,
  type TelegramLink,
} from '@/lib/client-telegram'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'

type LoadStatus = 'loading' | 'ready' | 'error'

/**
 * Карточка «Уведомления в Telegram» на `/account/security`.
 *
 * Привязка — это чат, а не Telegram-username: сервер выдаёт одноразовый код
 * `C…`, пользователь открывает deep link и подтверждает чат в боте, а карточка
 * перечитывает состояние по «Проверить». `chatId` сервер не присылает, и здесь
 * его нет: экрану достаточно факта привязки, даты и доступности канала.
 *
 * Свои ограничения показываются честно: без настроенного бота и при выключенном
 * глобальном канале кнопка «Подключить» неактивна — код всё равно не доедет до
 * доставки. Контракт `api/v1/users/me/telegram` описан в плане Telegram-уведомлений.
 */
export function ClientTelegramCard() {
  const { t } = useI18n()
  const [status, setStatus] = useState<LoadStatus>('loading')
  const [settings, setSettings] = useState<ClientTelegramSettings | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [announcement, setAnnouncement] = useState<string | null>(null)
  const [telegramLink, setTelegramLink] = useState<TelegramLink | null>(null)
  const [isActionPending, setIsActionPending] = useState(false)
  const [isChecking, setIsChecking] = useState(false)
  const controllerRef = useRef<AbortController | null>(null)
  const mountedRef = useRef(true)

  const load = useCallback(
    async (): Promise<ClientTelegramSettings | null> => {
      controllerRef.current?.abort()
      const controller = new AbortController()
      controllerRef.current = controller

      try {
        const next = await fetchClientTelegramSettings(controller.signal)

        if (!mountedRef.current || controllerRef.current !== controller) {
          return null
        }

        setSettings(next)
        setStatus('ready')
        setLoadError(null)

        return next
      } catch (cause) {
        if (!mountedRef.current || controller.signal.aborted) {
          return null
        }

        // Уже показанные настройки не прячутся: ошибка перечитывания — это баннер,
        // а не скелетон вместо карточки.
        setLoadError(describeClientTelegramLoadError(cause))
        setStatus((current) => (current === 'ready' ? 'ready' : 'error'))

        return null
      } finally {
        if (controllerRef.current === controller) {
          setIsChecking(false)
        }
      }
    },
    []
  )

  useEffect(() => {
    mountedRef.current = true
    const controller = new AbortController()
    controllerRef.current = controller

    fetchClientTelegramSettings(controller.signal)
      .then((next) => {
        if (!mountedRef.current || controllerRef.current !== controller) {
          return
        }

        setSettings(next)
        setStatus('ready')
        setLoadError(null)
      })
      .catch((cause: unknown) => {
        if (!mountedRef.current || controller.signal.aborted) {
          return
        }

        setLoadError(describeClientTelegramLoadError(cause))
        setStatus('error')
      })

    return () => {
      mountedRef.current = false
      controllerRef.current?.abort()
    }
  }, [])

  async function handleLink() {
    setActionError(null)
    setAnnouncement(null)
    setIsActionPending(true)

    try {
      const next = await createClientTelegramLink()

      if (!mountedRef.current) {
        return
      }

      setTelegramLink(next)
      setAnnouncement(
        t('Код готов. Откройте Telegram и нажмите «Запустить».')
      )
    } catch (cause) {
      if (mountedRef.current) {
        setActionError(describeClientTelegramLinkError(cause))
      }
    } finally {
      if (mountedRef.current) {
        setIsActionPending(false)
      }
    }
  }

  async function handleUnlink() {
    setActionError(null)
    setAnnouncement(null)
    setIsActionPending(true)

    try {
      await unlinkClientTelegram()

      if (!mountedRef.current) {
        return
      }

      setTelegramLink(null)
      setAnnouncement(t('Telegram отключён.'))
      await load()
    } catch (cause) {
      if (mountedRef.current) {
        setActionError(describeClientTelegramUnlinkError(cause))
      }
    } finally {
      if (mountedRef.current) {
        setIsActionPending(false)
      }
    }
  }

  async function handleCheck() {
    setActionError(null)
    setAnnouncement(null)
    setIsChecking(true)

    const next = await load()

    if (mountedRef.current && next?.telegramLinked) {
      setAnnouncement(t('Telegram подключён.'))
    }
  }

  function retryAfterError() {
    setStatus('loading')
    setLoadError(null)
    void load()
  }

  function retryRefresh() {
    setIsChecking(true)
    void load()
  }

  const canConnect =
    settings !== null &&
    settings.botConfigured &&
    settings.notificationsEnabled
  const isBusy = status === 'loading' || isActionPending || isChecking

  return (
    <section
      aria-labelledby="account-telegram-heading"
      aria-busy={isBusy || undefined}
    >
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2">
            <Send className="size-4 text-muted-foreground" aria-hidden />
            <h2
              id="account-telegram-heading"
              className="font-heading text-base leading-snug font-medium tracking-tight"
            >
              {t('Уведомления в Telegram')}
            </h2>
          </CardTitle>
          <CardDescription>
            {t('Напоминания о визите и изменения записи приходят в Telegram.')}
          </CardDescription>
        </CardHeader>

        <CardContent className="space-y-3 text-sm">
          <p className="text-xs text-muted-foreground">
            {t(
              'В сообщении — время, услуга, салон и мастер. Телефон, заметки и причина отмены не отправляются.'
            )}
          </p>

          {status === 'loading' && (
            <div aria-busy="true" className="space-y-2">
              <span className="sr-only">
                {t('Загружаем настройки Telegram…')}
              </span>
              <Skeleton className="h-16 w-full rounded-lg" aria-hidden />
            </div>
          )}

          {status === 'error' && (
            <div className="space-y-3">
              <p role="alert" className="text-destructive">
                {loadError ?? t('Не удалось загрузить настройки Telegram.')}
              </p>
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-11 sm:h-8"
                onClick={() => {
                  retryAfterError()
                }}
              >
                {t('Повторить')}
              </Button>
            </div>
          )}

          {status === 'ready' && settings && (
            <div className="space-y-3">
              {!settings.notificationsEnabled && (
                <p className="rounded-lg border bg-muted/50 px-3 py-2">
                  {t('Уведомления в Telegram временно отключены.')}
                </p>
              )}

              {!settings.botConfigured && (
                <p className="text-muted-foreground">
                  {t('Telegram не настроен на сервере.')}
                </p>
              )}

              {announcement && (
                <p role="status" className="text-success">
                  {announcement}
                </p>
              )}

              {settings.telegramLinked ? (
                <div className="space-y-2">
                  <p>
                    Telegram:{' '}
                    <span className="font-medium">{t('Подключён')}</span>
                  </p>
                  {settings.telegramLinkedAt && (
                    <p className="text-xs text-muted-foreground">
                      {t('Подключён {date}', {
                        date: formatDateTime(settings.telegramLinkedAt),
                      })}
                    </p>
                  )}
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-11 sm:h-8"
                    disabled={isActionPending}
                    aria-busy={isActionPending || undefined}
                    onClick={() => {
                      void handleUnlink()
                    }}
                  >
                    {isActionPending && (
                      <Loader2
                        data-icon="inline-start"
                        aria-hidden
                        className="animate-spin"
                      />
                    )}
                    {t('Отключить')}
                  </Button>
                </div>
              ) : (
                <div className="space-y-2">
                  <p>
                    Telegram:{' '}
                    <span className="text-muted-foreground">
                      {t('не подключён')}
                    </span>
                  </p>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-11 sm:h-8"
                    disabled={isActionPending || !canConnect}
                    aria-busy={isActionPending || undefined}
                    onClick={() => {
                      void handleLink()
                    }}
                  >
                    {isActionPending && (
                      <Loader2
                        data-icon="inline-start"
                        aria-hidden
                        className="animate-spin"
                      />
                    )}
                    {t('Подключить')}
                  </Button>
                </div>
              )}

              {telegramLink && !settings.telegramLinked && (
                <div className="space-y-2 rounded-lg border bg-muted/40 p-3">
                  <p className="break-words">
                    {t('Код:')}{' '}
                    <span className="font-mono text-xs break-all">
                      {telegramLink.code}
                    </span>
                  </p>
                  <div className="flex flex-wrap items-center gap-2">
                    <a
                      href={telegramLink.deepLink}
                      target="_blank"
                      rel="noreferrer noopener"
                      className={cn(
                        buttonVariants({ variant: 'outline' }),
                        'h-11 sm:h-8'
                      )}
                    >
                      {t('Открыть Telegram')}
                    </a>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-11 sm:h-8"
                      disabled={isChecking}
                      aria-busy={isChecking || undefined}
                      onClick={() => {
                        void handleCheck()
                      }}
                    >
                      {isChecking && (
                        <Loader2
                          data-icon="inline-start"
                          aria-hidden
                          className="animate-spin"
                        />
                      )}
                      {t('Проверить')}
                    </Button>
                  </div>
                </div>
              )}

              {actionError && (
                <p role="alert" className="text-destructive">
                  {actionError}
                </p>
              )}

              {loadError && (
                <div className="space-y-2">
                  <p role="alert" className="text-destructive">
                    {loadError}
                  </p>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-11 sm:h-8"
                    onClick={() => {
                      retryRefresh()
                    }}
                  >
                    {t('Повторить')}
                  </Button>
                </div>
              )}
            </div>
          )}
        </CardContent>
      </Card>
    </section>
  )
}
