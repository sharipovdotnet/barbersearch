/**
 * Адрес самостоятельной регистрации.
 *
 * Отдельный модуль, потому что вход и гейты ссылаются на один и тот же путь, а роутер
 * самодельный: сравнение строк в JSX разошлось бы между ними.
 */

export const REGISTER_PATH = '/register'

/**
 * Регистрация по мастер-сценарию: после создания аккаунта открывается заявка
 * мастера, а не кабинет клиента. Флаг живёт в адресе, поэтому сценарий переживает
 * перезагрузку и переходы между страницами.
 */
export const REGISTER_MASTER_PATH = '/register?master=1'

/** Намерение будущего аккаунта: клиентское или мастерское. */
export type AuthIntent = 'client' | 'master'

/** Ровно `/register`; вложенные пути остаются витрине, как и прочий неизвестный адрес. */
export function isRegisterPath(pathname: string): boolean {
  return pathname === REGISTER_PATH
}

/**
 * Есть ли в адресе мастер-намерение `?master=1`.
 *
 * Принимает и query string (`?master=1`), и полный адрес (`/register?master=1`):
 * страница получает его из `useLocation`, а тесты и утилиты — из `location.search`.
 */
export function hasMasterIntent(search: string): boolean {
  const queryStart = search.indexOf('?')
  const query = queryStart === -1 ? search : search.slice(queryStart)

  return new URLSearchParams(query).get('master') === '1'
}
