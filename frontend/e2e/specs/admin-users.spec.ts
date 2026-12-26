import { expect, test } from '../fixtures/test'

import { storageStatePath } from '../fixtures/accounts'
import { AdminUsersPage } from '../pages/admin-users-page'

/**
 * `/admin/users` — список, фильтры и модальная карточка с id в адресе (§4.5).
 *
 * Строка списка — ссылка `/admin/users/{id}`; обычная загрузка списка карточку
 * не открывает, а закрытие диалога возвращает адрес к списку.
 */
test.use({ storageState: storageStatePath('admin') })

test.describe('админка: пользователи', () => {
  test('20 строк, «Дальше» → «21–N», «Назад» без запросов', async ({ page }) => {
    const adminUsers = new AdminUsersPage(page)
    const requests: string[] = []

    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/api/v1/admin/users') {
        requests.push(request.url())
      }
    })

    await adminUsers.goto()
    await adminUsers.waitForFirstPage()
    await expect(adminUsers.pager.range).toHaveText('1–20')

    await adminUsers.pager.clickNext()
    const bounds = await adminUsers.pager.expectRangeFrom(21)

    expect(bounds.from).toBe(21)
    expect(bounds.to).toBeGreaterThan(21)
    await expect(adminUsers.rows).toHaveCount(bounds.to - 20)

    const beforeBack = requests.length
    await adminUsers.pager.clickPrevious()
    await expect(adminUsers.pager.range).toHaveText('1–20')

    expect(requests.length - beforeBack, '«Назад» не ходит в сеть').toBe(0)
    await expect(page.getByRole('button', { name: 'Показать ещё' })).toHaveCount(0)
  })

  test('смена фильтра статуса сбрасывает на первую страницу', async ({ page }) => {
    const adminUsers = new AdminUsersPage(page)

    await adminUsers.goto()
    await adminUsers.waitForFirstPage()
    await adminUsers.pager.clickNext()
    await expect(adminUsers.pager.range).not.toHaveText('1–20')

    // Заблокированных двое: одна страница, пагинатор исчезает (§2.1).
    await adminUsers.selectStatus('Заблокированные')

    await expect(adminUsers.rows).toHaveCount(2)
    await expect(adminUsers.pager.root).toHaveCount(0)
  })

  test('поиск сбрасывает на первую страницу', async ({ page }) => {
    const adminUsers = new AdminUsersPage(page)

    await adminUsers.goto()
    await adminUsers.waitForFirstPage()
    await adminUsers.pager.clickNext()
    await expect(adminUsers.pager.range).not.toHaveText('1–20')

    // Запрос совпадает со всеми фикстурами: страниц по-прежнему две,
    // поэтому сброс виден по диапазону.
    await adminUsers.search.fill('barbersearch.test')

    await expect(adminUsers.pager.range).toHaveText('1–20')
  })

  test('список не открывает карточку сам; строка-ссылка открывает диалог и возвращает фокус', async ({
    page,
  }) => {
    const adminUsers = new AdminUsersPage(page)

    await adminUsers.goto()
    await adminUsers.waitForFirstPage()

    // Без auto-open: на обычном списке нет ни диалога, ни детали, ни выбора.
    await expect(adminUsers.dialog).toHaveCount(0)
    await expect(adminUsers.detail).toHaveCount(0)
    await expect(adminUsers.selectedRow).toHaveCount(0)

    const firstRow = adminUsers.rows.first()
    const href = await firstRow.getAttribute('href')
    const match = href?.match(/^\/admin\/users\/([0-9a-f-]{36})$/)

    expect(
      match,
      `строка ведёт на карточку пользователя, получено «${href}»`
    ).not.toBeNull()

    const userId = (match as RegExpExecArray)[1]

    // Строка в фокусе до открытия: закрытие обязано вернуть фокус именно на неё.
    await firstRow.focus()
    await page.keyboard.press('Enter')

    await expect(page).toHaveURL(new RegExp(`/admin/users/${userId}$`))
    await expect(adminUsers.dialog).toBeVisible()
    await expect(adminUsers.detail).toBeVisible()
    await expect(adminUsers.selectedRow).toHaveCount(1)
    await expect(adminUsers.selectedRow).toHaveAttribute('aria-current', 'page')
    // Список остаётся отрисованным под модалкой.
    await expect(adminUsers.rows.first()).toBeVisible()

    await adminUsers.closeDialog()

    await expect(page).toHaveURL(/\/admin\/users$/)
    await expect(adminUsers.selectedRow).toHaveCount(0)
    await expect(firstRow, 'фокус вернулся на строку-триггер').toBeFocused()

    // После закрытия пейджер снова доступен и не тащит id в адрес.
    await adminUsers.pager.clickNext()
    const bounds = await adminUsers.pager.expectRangeFrom(21)

    expect(bounds.from).toBe(21)
    await expect(page).toHaveURL(/\/admin\/users$/)
  })

  test('прямая ссылка открывает карточку; закрытие возвращает фокус на заголовок', async ({
    page,
  }) => {
    const adminUsers = new AdminUsersPage(page)

    await adminUsers.goto()
    await adminUsers.waitForFirstPage()

    const href = await adminUsers.rows.first().getAttribute('href')

    expect(href, 'строка ведёт на карточку пользователя').toMatch(
      /^\/admin\/users\/[0-9a-f-]{36}$/
    )

    await page.goto(href ?? '')

    await expect(adminUsers.dialog).toBeVisible()
    await expect(adminUsers.detail).toBeVisible()
    await expect(adminUsers.selectedRow).toHaveCount(1)

    await page.keyboard.press('Escape')

    await expect(adminUsers.dialog).toHaveCount(0)
    await expect(page).toHaveURL(/\/admin\/users$/)
    await expect(
      adminUsers.heading,
      'без строки-триггера фокус уходит на заголовок страницы'
    ).toBeFocused()
  })
})
