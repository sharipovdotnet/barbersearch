/**
 * Адреса личного кабинета.
 *
 * Отдельный модуль, потому что роутер самодельный: шапке и страницам нужен один
 * источник истины о том, что считается кабинетом, а не сравнение строк в JSX.
 * Кабинет один для всех ролей, поэтому разделы отличаются только адресом.
 * Разделов шесть: записи, избранное, отзывы, профиль, сообщения и безопасность.
 * «Сообщения» — хаб раздела, а «Поддержка» (`/account/messages/support`) —
 * вложенная страница под тем же разделом.
 */

export const ACCOUNT_PATH = '/account'
export const ACCOUNT_FAVORITES_PATH = '/account/favorites'
export const ACCOUNT_REVIEWS_PATH = '/account/reviews'
export const ACCOUNT_PROFILE_PATH = '/account/profile'
export const ACCOUNT_MESSAGES_PATH = '/account/messages'
export const ACCOUNT_SUPPORT_PATH = '/account/messages/support'
export const ACCOUNT_SECURITY_PATH = '/account/security'

export type AccountSection =
  | 'bookings'
  | 'favorites'
  | 'reviews'
  | 'profile'
  | 'messages'
  | 'security'

/** Раздел кабинета по адресу; `null` — это не кабинет. */
export function accountSection(pathname: string): AccountSection | null {
  switch (pathname) {
    case ACCOUNT_PATH:
      return 'bookings'
    case ACCOUNT_FAVORITES_PATH:
      return 'favorites'
    case ACCOUNT_REVIEWS_PATH:
      return 'reviews'
    case ACCOUNT_PROFILE_PATH:
      return 'profile'
    case ACCOUNT_MESSAGES_PATH:
      return 'messages'
    case ACCOUNT_SUPPORT_PATH:
      return 'messages'
    case ACCOUNT_SECURITY_PATH:
      return 'security'
    default:
      return null
  }
}

/** Любой экран кабинета: записи, избранное, отзывы, профиль, сообщения или безопасность. */
export function isAccountPath(pathname: string): boolean {
  return accountSection(pathname) !== null
}

/** Избранное; проверяется до `/account`. */
export function isAccountFavoritesPath(pathname: string): boolean {
  return pathname === ACCOUNT_FAVORITES_PATH
}

/** Отдельный экран отзывов; проверяется до `/account`. */
export function isAccountReviewsPath(pathname: string): boolean {
  return pathname === ACCOUNT_REVIEWS_PATH
}

/** Профиль; проверяется до `/account`. */
export function isAccountProfilePath(pathname: string): boolean {
  return pathname === ACCOUNT_PROFILE_PATH
}

/**
 * Хаб «Сообщений»; проверяется до `/account`. Это только точный адрес хаба:
 * вложенная «Поддержка» сюда не попадает.
 */
export function isAccountMessagesPath(pathname: string): boolean {
  return pathname === ACCOUNT_MESSAGES_PATH
}

/**
 * Вложенная страница «Поддержки»; проверяется до хаба «Сообщений» и до `/account`.
 */
export function isAccountSupportPath(pathname: string): boolean {
  return pathname === ACCOUNT_SUPPORT_PATH
}

/** Безопасность; проверяется до `/account`. */
export function isAccountSecurityPath(pathname: string): boolean {
  return pathname === ACCOUNT_SECURITY_PATH
}
