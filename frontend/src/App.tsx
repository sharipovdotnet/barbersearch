import { lazy, Suspense, useEffect } from 'react'

import { CookieNotice } from '@/components/cookie-notice'
import { AppErrorBoundary } from '@/components/error-boundary'
import { SiteFooter } from '@/components/site-footer'
import { SiteHeader } from '@/components/site-header'
import { Skeleton } from '@/components/ui/skeleton'
import {
  isAccountFavoritesPath,
  isAccountMessagesPath,
  isAccountProfilePath,
  isAccountReviewsPath,
  isAccountSecurityPath,
  isAccountSupportPath,
} from '@/lib/account-path'
import { isAdminPath } from '@/lib/admin-path'
import { isBecomeABarberPath } from '@/lib/barber-request-path'
import {
  isBarberCabinetPath,
  isBarberImportPath,
  isBarberNotificationsPath,
  isBarberOnboardingPath,
  isBarberProfilePath,
  isBarberSalonsPath,
  isBarberSchedulePath,
  isBarberStatisticsPath,
  isBarberSupportPath,
} from '@/lib/barber-cabinet-path'
import { matchBarberPath } from '@/lib/barber-path'
import { isConfirmEmailChangePath } from '@/lib/email-change-path'
import { isPrivacyPath } from '@/lib/legal'
import {
  isForgotPasswordPath,
  isResetPasswordPath,
} from '@/lib/password-reset-path'
import { isRegisterPath } from '@/lib/register-path'
import { usePathname } from '@/lib/router'
import { isVerifyEmailPath } from '@/lib/verify-email-path'
import { useI18n } from '@/i18n'
import { HomePage } from '@/pages/home-page'

// Админка, кабинет, уведомления, отзывы автора, карточка барбера, регистрация,
// «Стать барбером» и Политика — отдельные чанки: витрине не нужен код экранов,
// закрытых ролью, а профиль, регистрация и юридический текст не должны удорожать
// первую загрузку (§12.2).
const AdminPage = lazy(() =>
  import('@/pages/admin-page').then((module) => ({ default: module.AdminPage })),
)

const AccountPage = lazy(() =>
  import('@/pages/account-page').then((module) => ({
    default: module.AccountPage,
  })),
)

const AccountFavoritesPage = lazy(() =>
  import('@/pages/account-favorites-page').then((module) => ({
    default: module.AccountFavoritesPage,
  })),
)

const AccountReviewsPage = lazy(() =>
  import('@/pages/account-reviews-page').then((module) => ({
    default: module.AccountReviewsPage,
  })),
)

const AccountProfilePage = lazy(() =>
  import('@/pages/account-profile-page').then((module) => ({
    default: module.AccountProfilePage,
  })),
)

const AccountMessagesPage = lazy(() =>
  import('@/pages/account-messages-page').then((module) => ({
    default: module.AccountMessagesPage,
  })),
)

const AccountSupportPage = lazy(() =>
  import('@/pages/account-support-page').then((module) => ({
    default: module.AccountSupportPage,
  })),
)

const AccountSecurityPage = lazy(() =>
  import('@/pages/account-security-page').then((module) => ({
    default: module.AccountSecurityPage,
  })),
)

const BarberPage = lazy(() =>
  import('@/pages/barber-page').then((module) => ({
    default: module.BarberPage,
  })),
)

const BarberCabinetPage = lazy(() =>
  import('@/pages/barber-cabinet-page').then((module) => ({
    default: module.BarberCabinetPage,
  })),
)

const BarberSchedulePage = lazy(() =>
  import('@/pages/barber-schedule-page').then((module) => ({
    default: module.BarberSchedulePage,
  })),
)

const BarberSalonsPage = lazy(() =>
  import('@/pages/barber-salons-page').then((module) => ({
    default: module.BarberSalonsPage,
  })),
)

const BarberProfilePage = lazy(() =>
  import('@/pages/barber-profile-page').then((module) => ({
    default: module.BarberProfilePage,
  })),
)

const BarberStatisticsPage = lazy(() =>
  import('@/pages/barber-statistics-page').then((module) => ({
    default: module.BarberStatisticsPage,
  })),
)

const BarberSupportPage = lazy(() =>
  import('@/pages/barber-support-page').then((module) => ({
    default: module.BarberSupportPage,
  })),
)

const BarberOnboardingPage = lazy(() =>
  import('@/pages/barber-onboarding-page').then((module) => ({
    default: module.BarberOnboardingPage,
  })),
)

const BarberImportPage = lazy(() =>
  import('@/pages/barber-import-page').then((module) => ({
    default: module.BarberImportPage,
  })),
)

const BarberNotificationsPage = lazy(() =>
  import('@/pages/barber-notifications-page').then((module) => ({
    default: module.BarberNotificationsPage,
  })),
)

const RegisterPage = lazy(() =>
  import('@/pages/register-page').then((module) => ({
    default: module.RegisterPage,
  })),
)

const ForgotPasswordPage = lazy(() =>
  import('@/pages/forgot-password-page').then((module) => ({
    default: module.ForgotPasswordPage,
  })),
)

const ResetPasswordPage = lazy(() =>
  import('@/pages/reset-password-page').then((module) => ({
    default: module.ResetPasswordPage,
  })),
)

const ConfirmEmailChangePage = lazy(() =>
  import('@/pages/confirm-email-change-page').then((module) => ({
    default: module.ConfirmEmailChangePage,
  })),
)

const VerifyEmailPage = lazy(() =>
  import('@/pages/verify-email-page').then((module) => ({
    default: module.VerifyEmailPage,
  })),
)

const PrivacyPage = lazy(() =>
  import('@/pages/privacy-page').then((module) => ({
    default: module.PrivacyPage,
  })),
)

const BecomeABarberPage = lazy(() =>
  import('@/pages/become-a-barber-page').then((module) => ({
    default: module.BecomeABarberPage,
  })),
)

/**
 * Оболочка приложения: общая шапка и подвал, между ними — страница по адресу.
 *
 * Маршрутов меньше десятка, поэтому вместо роутера хватает `usePathname`. Неизвестный
 * адрес показывает витрину: отдельная страница 404 на таком числе маршрутов была бы
 * шумом.
 *
 * `key` на границе ошибок сбрасывает её состояние при смене страницы: после падения
 * админки ссылка на витрину снова показывает рабочий экран. Для профиля в ключ входит
 * id — иначе падение одного барбера «залипало» бы на следующем.
 */
function App() {
  // Подписка на язык: смена локали перерисовывает всё дерево, поэтому модульный
  // `t()` в дочерних компонентах и библиотеках не остаётся со старым языком.
  const { t } = useI18n()
  const pathname = usePathname()
  const isRegister = isRegisterPath(pathname)
  const isVerifyEmail = isVerifyEmailPath(pathname)
  const isForgotPassword = isForgotPasswordPath(pathname)
  const isResetPassword = isResetPasswordPath(pathname)
  const isConfirmEmailChange = isConfirmEmailChangePath(pathname)
  const isPrivacy = isPrivacyPath(pathname)
  const isBecomeABarber = isBecomeABarberPath(pathname)
  const barberId = matchBarberPath(pathname)
  const isAdmin = isAdminPath(pathname)
  const isAccountFavorites = isAccountFavoritesPath(pathname)
  const isAccountReviews = isAccountReviewsPath(pathname)
  const isAccountProfile = isAccountProfilePath(pathname)
  const isAccountMessages = isAccountMessagesPath(pathname)
  const isAccountSupport = isAccountSupportPath(pathname)
  const isAccountSecurity = isAccountSecurityPath(pathname)
  const isBarberCabinet = isBarberCabinetPath(pathname)
  const isBarberSchedule = isBarberSchedulePath(pathname)
  const isBarberSalons = isBarberSalonsPath(pathname)
  const isBarberProfile = isBarberProfilePath(pathname)
  const isBarberOnboarding = isBarberOnboardingPath(pathname)
  const isBarberImport = isBarberImportPath(pathname)
  const isBarberNotifications = isBarberNotificationsPath(pathname)
  const isBarberStatistics = isBarberStatisticsPath(pathname)
  const isBarberSupport = isBarberSupportPath(pathname)
  const pageKey = isRegister
    ? 'register'
    : isPrivacy
      ? 'privacy'
      : isBecomeABarber
        ? 'become-a-barber'
        : isAdmin
          ? 'admin'
          : isAccountReviews
            ? 'account-reviews'
            : isAccountProfile
              ? 'account-profile'
              : isAccountSupport
                ? 'account-support'
                : isAccountMessages
                  ? 'account-messages'
                  : isAccountSecurity
                    ? 'account-security'
                    : isBarberOnboarding
                      ? 'barber-onboarding'
                      : isBarberImport
                        ? 'barber-import'
                        : isBarberNotifications
                          ? 'barber-notifications'
                          : isBarberStatistics
                            ? 'barber-statistics'
                            : isBarberSupport
                              ? 'barber-support'
                              : isBarberSchedule
                                ? 'barber-schedule'
                                : isBarberSalons
                                  ? 'barber-salons'
                                  : isBarberProfile
                                    ? 'barber-profile'
                                    : isBarberCabinet
                                      ? 'barber-cabinet'
                                      : isVerifyEmail
                                        ? 'verify-email'
                                        : isForgotPassword
                                          ? 'forgot-password'
                                          : isResetPassword
                                            ? 'reset-password'
                                            : isConfirmEmailChange
                                              ? 'confirm-email-change'
                                              : isAccountFavorites
                                                ? 'account-favorites'
                                                : pathname === '/account'
                                                  ? 'account'
                                                  : barberId !== null
                                                    ? `barber:${barberId}`
                                                    : 'home'

  useEffect(() => {
    // Смена верхнеуровневой страницы начинается сверху; выбор отзыва в админке
    // меняет только вложенный путь и не должен прокручивать очередь.
    if (!window.location.hash) {
      window.scrollTo({ top: 0 })
    }
  }, [pageKey])

  return (
    <div className="flex min-h-svh flex-col bg-background">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:fixed focus:top-2 focus:left-2 focus:z-50 focus:rounded-md focus:bg-background focus:px-3 focus:py-2 focus:text-sm focus:ring-1 focus:ring-border"
      >
        {t('К содержимому')}
      </a>

      <SiteHeader />

      {/* Уведомление живёт вне страницы — в потоке под шапкой: оно показывается на любом
          адресе, включая админку, не перемонтируется при переходах и не перекрывает
          содержимое. */}
      <CookieNotice />

      <main id="main" className="flex-1">
        <AppErrorBoundary key={pageKey}>
          <Suspense fallback={<RouteFallback />}>
            {isRegister ? (
              <RegisterPage />
            ) : isForgotPassword ? (
              <ForgotPasswordPage />
            ) : isResetPassword ? (
              <ResetPasswordPage />
            ) : isConfirmEmailChange ? (
              <ConfirmEmailChangePage />
            ) : isVerifyEmail ? (
              <VerifyEmailPage />
            ) : isPrivacy ? (
              <PrivacyPage />
            ) : isBecomeABarber ? (
              <BecomeABarberPage />
            ) : isAdmin ? (
              <AdminPage />
            ) : isAccountReviews ? (
              <AccountReviewsPage />
            ) : isAccountFavorites ? (
              <AccountFavoritesPage />
            ) : isAccountProfile ? (
              <AccountProfilePage />
            ) : isAccountSupport ? (
              <AccountSupportPage />
            ) : isAccountMessages ? (
              <AccountMessagesPage />
            ) : isAccountSecurity ? (
              <AccountSecurityPage />
            ) : isBarberOnboarding ? (
              <BarberOnboardingPage />
            ) : isBarberImport ? (
              <BarberImportPage />
            ) : isBarberNotifications ? (
              <BarberNotificationsPage />
            ) : isBarberStatistics ? (
              <BarberStatisticsPage />
            ) : isBarberSupport ? (
              <BarberSupportPage />
            ) : isBarberSchedule ? (
              <BarberSchedulePage />
            ) : isBarberSalons ? (
              <BarberSalonsPage />
            ) : isBarberProfile ? (
              <BarberProfilePage />
            ) : isBarberCabinet ? (
              <BarberCabinetPage />
            ) : pathname === '/account' ? (
              <AccountPage />
            ) : barberId !== null ? (
              <BarberPage id={barberId} />
            ) : (
              <HomePage />
            )}
          </Suspense>
        </AppErrorBoundary>
      </main>

      {!isAdmin && <SiteFooter />}
    </div>
  )
}

/**
 * Заглушка на время загрузки чанка.
 *
 * Тот же ритм, что у скелетонов страниц, и текстовое объявление для скринридера:
 * без него переход по ссылке на медленной сети выглядит как «ничего не произошло».
 */
function RouteFallback() {
  const { t } = useI18n()

  return (
    <div
      role="status"
      aria-live="polite"
      className="mx-auto w-full max-w-5xl px-4 py-8 sm:py-10"
    >
      <span className="sr-only">{t('Загрузка страницы')}</span>
      <Skeleton className="h-8 w-56" />
      <Skeleton className="mt-6 h-4 w-full max-w-md" />
      <Skeleton className="mt-3 h-4 w-full max-w-sm" />
      <Skeleton className="mt-8 h-40 w-full" />
    </div>
  )
}

export default App
