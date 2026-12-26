import { expect, test } from '../fixtures/test'

import { storageStatePath } from '../fixtures/accounts'
import { AdminReviewsPage } from '../pages/admin-reviews-page'

/**
 * `/admin/reviews` — очередь модерации (§4.5).
 *
 * Опубликованных отзывов 24: две страницы по 20. Total сервер не отдаёт,
 * поэтому диапазон проверяется без «из N».
 */
test.use({ storageState: storageStatePath('admin') })

test.describe('админка: отзывы', () => {
  test('вкладка «Опубликованные»: страницы «1–20» и «21–N», без «Показать ещё»', async ({
    page,
  }) => {
    const adminReviews = new AdminReviewsPage(page)
    const requests: string[] = []

    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/api/v1/admin/reviews') {
        requests.push(request.url())
      }
    })

    await adminReviews.goto()
    await adminReviews.openTab('Опубликованные')

    await adminReviews.waitForFirstPage()
    const firstBounds = await adminReviews.pager.expectRangeFrom(1)

    expect(firstBounds).toEqual({ from: 1, to: 20 })
    await expect(adminReviews.heading).toBeVisible()

    await adminReviews.pager.clickNext()
    const secondBounds = await adminReviews.pager.expectRangeFrom(21)

    expect(secondBounds.from).toBe(21)
    expect(secondBounds.to).toBeGreaterThan(21)
    await expect(adminReviews.rows).toHaveCount(secondBounds.to - 20)

    const beforeBack = requests.length
    await adminReviews.pager.clickPrevious()
    const backBounds = await adminReviews.pager.expectRangeFrom(1)

    expect(backBounds).toEqual({ from: 1, to: 20 })
    expect(requests.length - beforeBack, '«Назад» не ходит в сеть').toBe(0)

    // Регрессия #31: в админских списках нет «Показать ещё».
    await expect(page.getByRole('button', { name: 'Показать ещё' })).toHaveCount(0)
  })

  test('список не открывает карточку сам; строка-ссылка открывает диалог и возвращает фокус', async ({
    page,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto('published')
    await adminReviews.waitForFirstPage()

    // Без auto-open: на обычном списке нет ни диалога, ни детали, ни выбора.
    await expect(adminReviews.dialog).toHaveCount(0)
    await expect(adminReviews.detail).toHaveCount(0)
    await expect(adminReviews.selectedRow).toHaveCount(0)

    const firstRow = adminReviews.rows.first()
    const href = await firstRow.getAttribute('href')
    const reviewId = await adminReviews.reviewId(firstRow)

    expect(href, 'строка ведёт на отзыв в своей вкладке').toMatch(
      /^\/admin\/reviews\/[0-9a-f-]{36}\?tab=published$/
    )

    // Строка в фокусе до открытия: закрытие обязано вернуть фокус именно на неё.
    await firstRow.focus()
    await page.keyboard.press('Enter')

    await expect(page).toHaveURL(
      new RegExp(`/admin/reviews/${reviewId}\\?tab=published$`)
    )
    await expect(adminReviews.dialog).toBeVisible()
    await expect(adminReviews.detail).toBeVisible()
    await expect(adminReviews.selectedRow).toHaveCount(1)
    await expect(adminReviews.selectedRow).toHaveAttribute('href', href ?? '')

    await adminReviews.closeDialog()

    await expect(page).toHaveURL(/\/admin\/reviews\?tab=published$/)
    await expect(adminReviews.selectedRow).toHaveCount(0)
    await expect(firstRow, 'фокус вернулся на строку-триггер').toBeFocused()
  })

  test('Escape закрывает карточку и сохраняет вкладку в адресе', async ({ page }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto('published')
    await adminReviews.waitForFirstPage()

    await adminReviews.rows.first().click()
    await expect(adminReviews.dialog).toBeVisible()
    await expect(adminReviews.detail).toBeVisible()
    await expect(page).toHaveURL(
      /\/admin\/reviews\/[0-9a-f-]{36}\?tab=published$/
    )

    await page.keyboard.press('Escape')

    await expect(adminReviews.dialog).toHaveCount(0)
    await expect(adminReviews.selectedRow).toHaveCount(0)
    await expect(page).toHaveURL(/\/admin\/reviews\?tab=published$/)
  })

  test('прямая ссылка открывает карточку; закрытие возвращает фокус на заголовок', async ({
    page,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto('published')
    await adminReviews.waitForFirstPage()

    const reviewId = await adminReviews.reviewId(adminReviews.rows.first())

    await page.goto(`/admin/reviews/${reviewId}?tab=published`)

    await expect(adminReviews.dialog).toBeVisible()
    await expect(adminReviews.detail).toBeVisible()
    await expect(adminReviews.selectedRow).toHaveAttribute(
      'aria-current',
      'true'
    )

    await adminReviews.closeDialog()

    await expect(page).toHaveURL(/\/admin\/reviews\?tab=published$/)
    await expect(
      adminReviews.heading,
      'без строки-триггера фокус уходит на заголовок страницы'
    ).toBeFocused()
  })

  test('«Обновить» не сбрасывает страницу и не показывает скелетон', async ({ page }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto('published')
    await adminReviews.waitForFirstPage()
    await adminReviews.pager.clickNext()

    const bounds = await adminReviews.pager.expectRangeFrom(21)
    const rowCount = bounds.to - 20

    await expect(adminReviews.rows).toHaveCount(rowCount)
    await adminReviews.refresh.click()

    // Строки остаются на месте — скелетон на время обновления не подменяет список.
    await expect(adminReviews.rows).toHaveCount(rowCount)
    const afterRefresh = await adminReviews.pager.expectRangeFrom(21)

    expect(afterRefresh).toEqual(bounds)
    await expect(page.getByText(/^Обновлено в /)).toBeVisible()
  })

  test('смена вкладки не открывает отзыв из прошлой очереди', async ({ page }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto()
    await expect(adminReviews.rows.first()).toBeVisible()
    // На обычном списке карточка не выбирается сама.
    await expect(adminReviews.dialog).toHaveCount(0)

    const pendingRow = adminReviews.rows.first()
    const pendingId = await adminReviews.reviewId(pendingRow)

    await pendingRow.click()
    await expect(page).toHaveURL(new RegExp(`/admin/reviews/${pendingId}$`))
    await expect(adminReviews.dialog).toBeVisible()

    // Вкладки под модалкой инертны: сначала закрываем карточку.
    await page.keyboard.press('Escape')
    await expect(adminReviews.dialog).toHaveCount(0)

    await adminReviews.openTab('Опубликованные')
    await adminReviews.waitForFirstPage()

    // Ни auto-открытия, ни выбора из прошлой очереди: адрес — только вкладка.
    await expect(adminReviews.dialog).toHaveCount(0)
    await expect(adminReviews.selectedRow).toHaveCount(0)
    await expect(page).toHaveURL(/\/admin\/reviews\?tab=published$/)
    await expect(page, 'id прошлой очереди не переехал во вкладку').not.toHaveURL(
      new RegExp(pendingId)
    )
  })

  test('возврат из карточки оставляет ту же страницу', async ({ page }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto('published')
    await adminReviews.waitForFirstPage()
    await adminReviews.pager.clickNext()

    const bounds = await adminReviews.pager.expectRangeFrom(21)

    await adminReviews.rows.first().click()
    await expect(adminReviews.dialog).toBeVisible()
    await expect(page).toHaveURL(
      /\/admin\/reviews\/[0-9a-f-]{36}\?tab=published$/
    )

    await page.goBack()

    await expect(adminReviews.dialog).toHaveCount(0)
    const afterBack = await adminReviews.pager.expectRangeFrom(21)
    expect(afterBack).toEqual(bounds)
  })
})
