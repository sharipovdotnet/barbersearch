import type { MouseEvent } from 'react'

import { useI18n } from '@/i18n'
import { isAccountPath } from '@/lib/account-path'
import { isAdminPath } from '@/lib/admin-path'
import {
  isBarberCabinetPath,
  isBarberImportPath,
  isBarberNotificationsPath,
  isBarberOnboardingPath,
  isBarberProfilePath,
  isBarberSalonsPath,
  isBarberStatisticsPath,
  isBarberSupportPath,
} from '@/lib/barber-cabinet-path'
import {
  BECOME_A_BARBER_PATH,
  isBecomeABarberPath,
} from '@/lib/barber-request-path'
import { PRIVACY_PATH } from '@/lib/legal'
import { isPlainClick, navigate, usePathname } from '@/lib/router'

/**
 * Год копирайта считается один раз при загрузке модуля: `new Date()` внутри рендера —
 * нечистая функция, и React не может её оптимизировать (`react(purity)`).
 */
const CURRENT_YEAR = new Date().getFullYear()

const LINK_CLASS =
  'rounded-sm underline underline-offset-4 hover:text-foreground focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:outline-none'

/**
 * Подвал витрины и кабинета.
 *
 * Несёт правовую информацию: Политика обработки персональных данных должна быть
 * доступна с любой страницы (часть 2 статьи 18.1 152-ФЗ), поэтому ссылка на неё
 * стоит здесь, а не только в форме регистрации. Адрес dev-прокси показывается лишь
 * в разработке: в production он только путал бы.
 *
 * Ссылка «Принимайте клиентов» видна только на публичных страницах: в кабинете клиента,
 * рабочей зоне мастера, админке и на самой заявке она не нужна.
 */
export function SiteFooter() {
  const { t } = useI18n()
  const pathname = usePathname()
  const isMastersLinkVisible = showsMastersLink(pathname)

  return (
    <footer className="border-t">
      <div className="mx-auto flex max-w-5xl flex-col gap-3 px-4 py-6 text-sm text-muted-foreground sm:flex-row sm:items-center sm:justify-between">
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <nav aria-label={t('Правовая информация')}>
            <a
              href={PRIVACY_PATH}
              className={LINK_CLASS}
              onClick={handlePolicyLink}
            >
              {t('Политика обработки данных')}
            </a>
          </nav>
          {isMastersLinkVisible && (
            <a
              href={BECOME_A_BARBER_PATH}
              className={LINK_CLASS}
              onClick={handleMastersLink}
            >
              {t('Принимайте клиентов')}
            </a>
          )}
        </div>

        <div className="flex flex-col gap-1 text-xs sm:items-end">
          <p>© {CURRENT_YEAR} Klipp</p>
          {import.meta.env.DEV && (
            <p>
              API:{' '}
              <code className="rounded bg-muted px-1 py-0.5 text-xs">/api</code> →
              localhost:5243
            </p>
          )}
        </div>
      </div>
    </footer>
  )
}

/**
 * Заявка нужна только публичному посетителю: в кабинете клиента она вела бы в
 * чужую роль, в рабочей зоне мастера дублировала бы её, а на самой странице
 * заявки стояла бы рядом с формой.
 */
function showsMastersLink(pathname: string): boolean {
  return (
    !isAccountPath(pathname) &&
    !isBarberWorkspacePath(pathname) &&
    !isAdminPath(pathname) &&
    !isBecomeABarberPath(pathname)
  )
}

/**
 * Вся рабочая зона мастера, а не только общий кабинет: у салонов, профиля,
 * статистики, онбординга, импорта и уведомлений свои предикаты, поэтому
 * `isBarberCabinetPath` их не покрывает.
 */
function isBarberWorkspacePath(pathname: string): boolean {
  return (
    isBarberCabinetPath(pathname) ||
    isBarberSalonsPath(pathname) ||
    isBarberProfilePath(pathname) ||
    isBarberStatisticsPath(pathname) ||
    isBarberOnboardingPath(pathname) ||
    isBarberImportPath(pathname) ||
    isBarberNotificationsPath(pathname) ||
    isBarberSupportPath(pathname)
  )
}

/** Обычный клик ведёт внутри SPA; Ctrl/Cmd-клик оставляем браузеру. */
function handlePolicyLink(event: MouseEvent<HTMLAnchorElement>) {
  navigateInternally(event, PRIVACY_PATH)
}

function handleMastersLink(event: MouseEvent<HTMLAnchorElement>) {
  navigateInternally(event, BECOME_A_BARBER_PATH)
}

function navigateInternally(
  event: MouseEvent<HTMLAnchorElement>,
  to: string
) {
  if (!isPlainClick(event)) {
    return
  }

  event.preventDefault()
  navigate(to)
}
