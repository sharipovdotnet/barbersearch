import { t } from '@/i18n'

/**
 * Обязательное ровно одно из двух имён мессенджеров в формах правки профиля.
 *
 * Заполненными считаются непустые после обрезки имена. Ошибка — когда оба имени
 * пусты или оба заполнены: Telegram и Max взаимоисключающие в правке профиля.
 * Правило действует только при правке существующего профиля; регистрация и
 * создание профиля мастера по-прежнему принимают оба пустых имени.
 */

/** Одна формулировка для клиентской проверки и серверных кодов `usernameRequired`. */
export const MESSENGER_USERNAMES_REQUIRED_MESSAGE =
  'Укажите ровно одно из полей: Telegram или Max.'

/** Ошибка формы или `null`, если непустым задано ровно одно из имён. */
export function messengerUsernamesError(
  telegramUsername: string,
  maxUsername: string
): string | null {
  const hasTelegram = telegramUsername.trim() !== ''
  const hasMax = maxUsername.trim() !== ''

  return hasTelegram === hasMax ? t(MESSENGER_USERNAMES_REQUIRED_MESSAGE) : null
}
