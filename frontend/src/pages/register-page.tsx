import { useEffect } from 'react'
import { CircleCheck } from 'lucide-react'

import { RegisterForm } from '@/components/register-form'
import { LoginDialog } from '@/components/login-dialog'
import { SessionUnavailable } from '@/components/session-unavailable'
import { Button } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
} from '@/components/ui/card'
import { Skeleton } from '@/components/ui/skeleton'
import { useSession } from '@/hooks/use-session'
import { useI18n } from '@/i18n'
import { ACCOUNT_PATH } from '@/lib/account-path'
import { BARBER_CABINET_PATH } from '@/lib/barber-cabinet-path'
import { BECOME_A_BARBER_PATH } from '@/lib/barber-request-path'
import { hasMasterIntent } from '@/lib/register-path'
import { navigate, useLocation } from '@/lib/router'

/**
 * Самостоятельная регистрация клиента или мастера.
 *
 * Поток, а не раздел: в шапке ссылки нет, вход — из диалога входа и гейтов. Форма
 * монтируется только после проверки сессии, поэтому `/register` не делает запросов
 * данных; вошедшему пользователю показывается гейт, а не форма. Флаг `?master=1`
 * переключает копию и ведёт после регистрации в заявку мастера, а не в кабинет клиента.
 */
export function RegisterPage() {
  const { locale, t } = useI18n()
  const { status, user } = useSession()
  const location = useLocation()
  const masterIntent = hasMasterIntent(location)

  useEffect(() => {
    document.title = t(
      masterIntent ? 'Регистрация мастера — Klipp' : 'Регистрация — Klipp'
    )
  }, [locale, masterIntent, t])

  return (
    <div className="mx-auto w-full max-w-md px-4 py-8 sm:py-10">
      {status === 'loading' && <RegisterSkeleton />}

      {/* Пока неизвестно, есть ли сессия, форму показывать нельзя: регистрация поверх аккаунта. */}
      {status === 'unavailable' && <SessionUnavailable />}

      {status === 'anonymous' && (
        <div className="flex flex-col gap-4">
          <Card>
            <CardHeader>
              <h1 className="font-heading text-2xl font-semibold tracking-tight">
                {t(masterIntent ? 'Регистрация мастера' : 'Регистрация')}
              </h1>
              <CardDescription>
                {t(
                  masterIntent
                    ? 'Создайте аккаунт Klipp, чтобы подать заявку мастера. После регистрации сразу откроется анкета, а после проверки — кабинет мастера.'
                    : 'Создайте аккаунт, чтобы записываться к мастерам.'
                )}
              </CardDescription>
            </CardHeader>
            <CardContent>
              <RegisterForm intent={masterIntent ? 'master' : 'client'} />
            </CardContent>
          </Card>

          <div className="flex flex-wrap items-center justify-center gap-1 text-sm text-muted-foreground">
            <span>{t('Уже есть аккаунт?')}</span>
            <LoginDialog
              trigger={t('Войти')}
              variant="ghost"
              size="sm"
              className="h-11 px-2 sm:h-8"
              redirectTo={masterIntent ? BECOME_A_BARBER_PATH : '/account'}
              intent={masterIntent ? 'master' : 'client'}
            />
          </div>
        </div>
      )}

      {status === 'authenticated' && user && (
        <AlreadySignedInGate role={user.role} masterIntent={masterIntent} />
      )}
    </div>
  )
}

/**
 * Вошедшему регистрация не нужна: второй аккаунт создавать нечего, честнее увести
 * в его раздел, чем показывать форму, которая всё равно создаст чужой аккаунт.
 */
function AlreadySignedInGate({
  role,
  masterIntent,
}: {
  role: string
  masterIntent: boolean
}) {
  const { t } = useI18n()
  const action =
    masterIntent && role === 'Customer'
      ? { label: t('Продолжить заявку мастера'), path: BECOME_A_BARBER_PATH }
      : role === 'Barber'
        ? { label: t('Кабинет мастера'), path: BARBER_CABINET_PATH }
        : role === 'Admin'
          ? { label: t('Администрирование'), path: '/admin' }
          : { label: t('Мои записи'), path: ACCOUNT_PATH }
  const description =
    masterIntent && role === 'Customer'
      ? t(
          'Вы уже вошли. Продолжите заявку мастера — создавать второй аккаунт не нужно.'
        )
      : t(
          'Регистрация нужна только тем, у кого нет аккаунта. Продолжите в своём разделе — создавать второй аккаунт не нужно.'
        )

  return (
    <Card>
      <CardHeader>
        <div className="flex size-10 items-center justify-center rounded-full bg-muted">
          <CircleCheck className="size-5 text-muted-foreground" aria-hidden />
        </div>
        <h1 className="font-heading text-2xl font-semibold tracking-tight">
          {t('Вы уже вошли')}
        </h1>
        <CardDescription>{description}</CardDescription>
      </CardHeader>
      <CardContent>
        <Button
          className="h-11 sm:h-8"
          onClick={() => {
            navigate(action.path)
          }}
        >
          {action.label}
        </Button>
      </CardContent>
    </Card>
  )
}

/** Скелетон повторяет силуэт карточки, чтобы загрузка не прыгала вёрсткой. */
function RegisterSkeleton() {
  const { t } = useI18n()

  return (
    <div role="status" aria-live="polite">
      <span className="sr-only">{t('Загружаем страницу…')}</span>
      <Card className="gap-6" aria-hidden>
        <CardContent className="space-y-2">
          <Skeleton className="h-8 w-40" />
          <Skeleton className="h-4 w-full" />
        </CardContent>
        <CardContent className="space-y-4">
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-11 w-full" />
        </CardContent>
      </Card>
    </div>
  )
}
