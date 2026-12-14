/**
 * Правовые данные Сервиса: адрес Политики и реквизиты Оператора.
 *
 * Политика обработки персональных данных — документ Оператора (часть 2 статьи 18.1
 * 152-ФЗ), а не текст интерфейса. Поэтому её данные собраны в одном месте.
 *
 * Реквизиты Оператора заполнены и публикуются как есть; дата редакции меняется вместе
 * с любым изменением текста Политики.
 */

import { navigate } from '@/lib/router'

/** Адрес Политики: на него ссылаются подвал, форма регистрации и уведомление о cookie. */
export const PRIVACY_PATH = '/privacy'

/** Якорь раздела о cookie внутри Политики. */
export const COOKIES_SECTION_ID = 'cookies'

/** Дата редакции Политики: ISO — для `<time>`, подпись форматируется на странице. */
export const PRIVACY_POLICY_DATE = '2026-12-14'

/**
 * Редакция Политики, которую подписывает форма регистрации.
 *
 * Совпадает с датой редакции и с `PrivacyPolicy.Version` на сервере. Компилятор разные
 * языки не сверит, поэтому равенство даты и версии держит `legal.test.ts`, литерал —
 * тест клиента и тест сервера, а живой E2E-запрос ловит расхождение на API.
 * Правка содержания Политики поднимает обе константы и серверную версию.
 */
export const PRIVACY_POLICY_VERSION = '2026-12-14'

/**
 * Реквизиты Оператора.
 *
 * Закон требует указать в Политике наименование, адрес и контакт для обращений;
 * данные заполнены владельцем Сервиса и публикуются дословно. Оператор — самозанятый,
 * поэтому ОГРН/ОГРНИП не присваивается.
 */
export const LEGAL_ENTITY = {
  name: 'Шарипов Рустам Раисович (самозанятый)',
  inn: '723014301189',
  ogrn: 'не присваивается',
  address: 'г. Тюмень, ул. Газовиков, 29',
  email: 'rustamshar@inbox.ru',
  phone: '+79292690429',
} as const

export const LEGAL_ENTITY_FIELDS = [
  { label: 'Наименование', value: LEGAL_ENTITY.name },
  { label: 'ИНН', value: LEGAL_ENTITY.inn },
  { label: 'ОГРН / ОГРНИП', value: LEGAL_ENTITY.ogrn },
  { label: 'Адрес', value: LEGAL_ENTITY.address },
  { label: 'Email', value: LEGAL_ENTITY.email },
  { label: 'Телефон', value: LEGAL_ENTITY.phone },
] as const

/** Ровно `/privacy`; вложенные адреса остаются витрине, как и прочий неизвестный путь. */
export function isPrivacyPath(pathname: string): boolean {
  return pathname === PRIVACY_PATH
}

/**
 * Переход к разделу о cookie из уведомления.
 *
 * `navigate` меняет адрес, но не прокручивает страницу: если Политика уже открыта,
 * раздел приходится прокручивать вручную, иначе клик по ссылке ничего не делает.
 * Когда страница ещё не смонтирована (переход с витрины), элемента нет — прокрутку
 * выполнит `PrivacyPage` по якорю из адреса.
 */
export function openCookiesSection(): void {
  navigate(`${PRIVACY_PATH}#${COOKIES_SECTION_ID}`)
  document.getElementById(COOKIES_SECTION_ID)?.scrollIntoView({ block: 'start' })
}
