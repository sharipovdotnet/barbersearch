import { describe, expect, it } from 'vitest'

import {
  ACCOUNT_FAVORITES_PATH,
  ACCOUNT_MESSAGES_PATH,
  ACCOUNT_PATH,
  ACCOUNT_PROFILE_PATH,
  ACCOUNT_REVIEWS_PATH,
  ACCOUNT_SECURITY_PATH,
  ACCOUNT_SUPPORT_PATH,
  accountSection,
  isAccountFavoritesPath,
  isAccountMessagesPath,
  isAccountPath,
  isAccountProfilePath,
  isAccountReviewsPath,
  isAccountSecurityPath,
  isAccountSupportPath,
} from '@/lib/account-path'

/**
 * Разделы кабинета: один префикс `/account`, шесть разделов и вложенная
 * страница «Поддержки» внутри «Сообщений».
 *
 * Неизвестный вложенный путь не должен открывать кабинет: иначе `/account/foo`
 * показывал бы записи под чужим заголовком.
 */
describe('accountSection', () => {
  it.each([
    [ACCOUNT_PATH, 'bookings'],
    [ACCOUNT_FAVORITES_PATH, 'favorites'],
    [ACCOUNT_REVIEWS_PATH, 'reviews'],
    [ACCOUNT_PROFILE_PATH, 'profile'],
    [ACCOUNT_MESSAGES_PATH, 'messages'],
    [ACCOUNT_SUPPORT_PATH, 'messages'],
    [ACCOUNT_SECURITY_PATH, 'security'],
  ] as const)('%s — раздел %s', (path, section) => {
    expect(accountSection(path)).toBe(section)
  })

  it('неизвестный вложенный путь — не кабинет', () => {
    expect(accountSection('/account/unknown')).toBeNull()
    expect(accountSection('/account/profile/extra')).toBeNull()
    expect(accountSection('/account/messages/support/extra')).toBeNull()
    expect(accountSection('/accounting')).toBeNull()
  })
})

describe('предикаты кабинета', () => {
  it('все шесть разделов и вложенная «Поддержка» считаются кабинетом', () => {
    for (const path of [
      ACCOUNT_PATH,
      ACCOUNT_FAVORITES_PATH,
      ACCOUNT_REVIEWS_PATH,
      ACCOUNT_PROFILE_PATH,
      ACCOUNT_MESSAGES_PATH,
      ACCOUNT_SUPPORT_PATH,
      ACCOUNT_SECURITY_PATH,
    ]) {
      expect(isAccountPath(path)).toBe(true)
    }
  })

  it('точечный предикат избранного срабатывает только на своём адресе', () => {
    expect(isAccountFavoritesPath(ACCOUNT_FAVORITES_PATH)).toBe(true)
    expect(isAccountFavoritesPath(ACCOUNT_PATH)).toBe(false)
    expect(isAccountFavoritesPath(ACCOUNT_REVIEWS_PATH)).toBe(false)
    expect(isAccountFavoritesPath(ACCOUNT_MESSAGES_PATH)).toBe(false)
  })

  it('точечные предикаты не пересекаются', () => {
    expect(isAccountFavoritesPath(ACCOUNT_FAVORITES_PATH)).toBe(true)
    expect(isAccountFavoritesPath(ACCOUNT_PROFILE_PATH)).toBe(false)

    expect(isAccountReviewsPath(ACCOUNT_REVIEWS_PATH)).toBe(true)
    expect(isAccountReviewsPath(ACCOUNT_FAVORITES_PATH)).toBe(false)

    expect(isAccountProfilePath(ACCOUNT_PROFILE_PATH)).toBe(true)
    expect(isAccountProfilePath(ACCOUNT_SECURITY_PATH)).toBe(false)

    expect(isAccountMessagesPath(ACCOUNT_MESSAGES_PATH)).toBe(true)
    expect(isAccountMessagesPath(ACCOUNT_SECURITY_PATH)).toBe(false)
    expect(isAccountMessagesPath(ACCOUNT_PROFILE_PATH)).toBe(false)
    expect(isAccountMessagesPath(ACCOUNT_SUPPORT_PATH)).toBe(false)

    expect(isAccountSupportPath(ACCOUNT_SUPPORT_PATH)).toBe(true)
    expect(isAccountSupportPath(ACCOUNT_MESSAGES_PATH)).toBe(false)
    expect(isAccountSupportPath(ACCOUNT_SECURITY_PATH)).toBe(false)
    expect(isAccountSupportPath(ACCOUNT_PATH)).toBe(false)

    expect(isAccountSecurityPath(ACCOUNT_SECURITY_PATH)).toBe(true)
    expect(isAccountSecurityPath(ACCOUNT_PATH)).toBe(false)
    expect(isAccountSecurityPath(ACCOUNT_MESSAGES_PATH)).toBe(false)
  })
})
