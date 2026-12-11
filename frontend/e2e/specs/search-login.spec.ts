import { expect, test } from '../fixtures/test'

import { fixtures, pageSize } from '../fixtures/accounts'
import {
  expectOpenSuggestionList,
  mockAddressSuggestions,
  type CitySuggestionMock,
} from '../fixtures/suggestions'
import { LandingPage } from '../pages/landing-page'
import { LoginDialog } from '../pages/login-dialog'

/**
 * Витрина и вход (§4.2).
 *
 * Копия проверок русская и может меняться: тексты вынесены рядом с проверками,
 * чтобы правку было видно в диффе.
 */
test.use({ storageState: { cookies: [], origins: [] } })

/**
 * Подсказка города для витрины: провайдер в тестовой среде выключен,
 * поэтому ответ подменяется через `page.route` (`e2e/fixtures/suggestions.ts`).
 * Город — тот же, что в сиде, иначе после выбора нечего показать.
 */
const MOSCOW_SUGGESTION: CitySuggestionMock = {
  providerId: 'e2e-city-msk',
  display: 'г. Москва',
  city: 'Москва',
  region: 'Москва',
  country: 'Россия',
  latitude: 55.7558,
  longitude: 37.6173,
}

test.describe('витрина и вход', () => {
  test('поиск по городу: карточки, счётчик и «Показать ещё» добавляет страницу', async ({
    page,
  }) => {
    const landing = new LandingPage(page)
    await landing.goto()
    await expect(landing.heading).toBeVisible()

    await landing.search(fixtures.city)
    await landing.expectCardCount(pageSize.search)

    // Русская копия счётчика: «Показаны 12 мастеров».
    await expect(landing.counter).toHaveText('Показаны 12 мастеров')
    await expect(landing.showMore).toBeVisible()

    const firstPage = await landing.cardTexts()
    await landing.showMore.click()

    // «Показать ещё» — осознанный append, а не замена страницы: фиксируем это,
    // чтобы поведение не «починили» пагинатором (§4.2).
    //
    // 14, а не 13: к витринным профилям добавлен изолированный подтверждённый
    // барбер `/barber/profile` (seed §4.2). У него нет услуг, поэтому счётчик
    // каталога остаётся 13, но в поиске по городу он — последняя карточка.
    await landing.expectCardCount(14)
    await expect(landing.counter).toHaveText('Показаны 14 мастеров')
    await expect(landing.showMore).toBeHidden()

    const appended = await landing.cardTexts()
    expect(appended.slice(0, pageSize.search)).toEqual(firstPage)
    expect(appended).toHaveLength(firstPage.length + 2)
  })

  test('поиск по несуществующему городу показывает пустое состояние', async ({ page }) => {
    const landing = new LandingPage(page)
    await landing.goto()

    await landing.search('Канзас-Сити')
    await expect(page.getByText('В этом городе никого не нашли')).toBeVisible()
    await expect(landing.cards).toHaveCount(0)
  })

  test('подсказки города: выбор подставляет город, Enter не отправляет форму', async ({
    page,
  }) => {
    const landing = new LandingPage(page)
    const searchRequests: string[] = []

    await mockAddressSuggestions(page, { cities: [MOSCOW_SUGGESTION] })

    // Витрина ищет без фильтров сразу при монтировании: интересны только запросы,
    // которые случатся после того, как форма уже отрисована.
    page.on('request', (request) => {
      const url = new URL(request.url())

      if (url.pathname === '/api/v1/barbers') {
        searchRequests.push(request.url())
      }
    })

    await landing.goto()
    await expect(landing.counter).toHaveText('Показаны 12 мастеров')
    searchRequests.length = 0

    const input = landing.cityInput

    await input.fill('Мос')

    const listbox = await expectOpenSuggestionList(
      page,
      input,
      'Подсказки города'
    )
    await expect(
      listbox.getByRole('option', { name: 'г. Москва' })
    ).toBeVisible()

    await page.keyboard.press('ArrowDown')
    await page.keyboard.press('Enter')

    // В поле — голое имя города: сервер сравнивает `salon.City` точно.
    await expect(input).toHaveValue('Москва')
    await expect(listbox).toBeHidden()
    // Enter выбрал пункт, а не отправил форму: иначе поиск пошёл бы раньше кнопки.
    expect(searchRequests).toStrictEqual([])

    const request = page.waitForRequest(
      (candidate) => new URL(candidate.url()).pathname === '/api/v1/barbers'
    )

    await landing.submit.click()

    expect(
      new URL((await request).url()).searchParams.get('city')
    ).toBe('Москва')
    await expect(landing.counter).toHaveText('Показаны 12 мастеров')
  })

  test('пустая отправка: клиентские ошибки, без запроса на сервер', async ({ page }) => {
    const dialog = new LoginDialog(page)
    await page.goto('/')
    await dialog.open()

    await dialog.submit.click()

    await expect(dialog.error('Введите email.')).toBeVisible()
    await expect(dialog.error('Введите пароль.')).toBeVisible()
    await expect(dialog.heading).toBeVisible()
  })

  test('неверные учётные данные: «Неверный email или пароль.»', async ({ page }) => {
    const dialog = new LoginDialog(page)
    await page.goto('/')
    await dialog.open()

    // Неизвестный email: бэкенд отвечает тем же кодом, что и на неверный пароль,
    // поэтому тест не исчерпывает попытки реальной фикстуры (§9.5).
    await dialog.submitWith('unknown-e2e@barbersearch.test', 'e2e-password')

    await expect(dialog.error('Неверный email или пароль.')).toBeVisible()
  })

  test('успешный вход: шапка показывает пользователя, reload сохраняет сессию', async ({
    page,
  }) => {
    const dialog = new LoginDialog(page)
    await page.goto('/')
    await dialog.open()

    await dialog.signInAs('customer')
    await dialog.expectClosed()

    // Шапка аутентифицированного пользователя: меню аккаунта вместо «Войти».
    // «Выйти» — пункт этого меню, поэтому сначала открываем его; панель меню
    // рендерится в портал и лежит вне <header>.
    const banner = page.getByRole('banner')
    const accountMenu = banner.getByRole('button', { name: 'Меню аккаунта' })

    await expect(accountMenu).toBeVisible()
    await expect(banner.getByRole('button', { name: 'Войти' })).toHaveCount(0)

    await accountMenu.click()
    await expect(page.getByRole('menuitem', { name: 'Выйти' })).toBeVisible()
    await page.keyboard.press('Escape')

    await page.reload()

    await expect(accountMenu).toBeVisible()
  })
})
