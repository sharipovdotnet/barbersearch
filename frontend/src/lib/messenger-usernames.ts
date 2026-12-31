import { t } from '@/i18n'

/**
 * Обязательное хотя бы одно из двух имён мессенджеров в формах правки профиля.
 *
 * Сами имена остаются независимыми: Telegram и Max можно заполнить по отдельности
 * или оба. Правило действует только при правке существующего профиля; регистрация
 * и создание профиля мастера по-прежнему принимают оба пустых имени.
 */

/** Одна формулировка для клиентской проверки и серверных кодов `usernameRequired`. */
export const MESSENGER_USERNAMES_REQUIRED_MESSAGE =
  'Укажите хотя бы одно из полей: Telegram или Max.'

/** Ошибка формы или `null`, если хотя бы одно имя задано непустым значением. */
export function messengerUsernamesError(
  telegramUsername: string,
  maxUsername: string
): string | null {
  return telegramUsername.trim() === '' && maxUsername.trim() === ''
    ? t(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    : null
}
