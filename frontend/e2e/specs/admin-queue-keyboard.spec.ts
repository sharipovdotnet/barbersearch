import { expect, test } from '../fixtures/test'

import { storageStatePath } from '../fixtures/accounts'
import { AdminReviewsPage } from '../pages/admin-reviews-page'

/**
 * Клавиатура очереди отзывов (§4.4).
 *
 * Строки очереди — настоящие ссылки, поэтому отдельного roving tabindex нет:
 * Tab проходит по строкам, Enter открывает карточку в модальном диалоге, Escape
 * закрывает её и возвращает фокус на ту же строку.
 */
test.use({ storageState: storageStatePath('admin') })

test.describe('очередь отзывов: клавиатура', () => {
  test('Tab доводит до строки-ссылки, Enter открывает диалог, Escape возвращает фокус', async ({
    page,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto()
    await expect(adminReviews.heading).toBeVisible()
    await expect(adminReviews.rows.first()).toBeVisible()

    // Настоящий обход по Tab: фокус не выставляется программно.
    let reached = false

    for (let i = 0; i < 80; i += 1) {
      await page.keyboard.press('Tab')

      const onRow = await page.evaluate(
        () =>
          document.activeElement?.matches('#reviews-list li > a') ?? false
      )

      if (onRow) {
        reached = true
        break
      }
    }

    expect(reached, 'Tab доводит до строки очереди').toBe(true)

    const firstRow = adminReviews.rows.first()

    await expect(firstRow).toBeFocused()

    const focusVisible = await firstRow.evaluate((element) =>
      element.matches(':focus-visible')
    )

    expect(focusVisible, 'на строке видно фокус-кольцо').toBe(true)

    const reviewId = await adminReviews.reviewId(firstRow)

    await page.keyboard.press('Enter')

    await expect(page).toHaveURL(new RegExp(`/admin/reviews/${reviewId}$`))
    await expect(firstRow).toHaveAttribute('aria-current', 'true')
    await expect(adminReviews.dialog).toBeVisible()
    await expect(adminReviews.detail).toBeVisible()

    await page.keyboard.press('Escape')

    await expect(adminReviews.dialog).toHaveCount(0)
    await expect(page).toHaveURL(/\/admin\/reviews$/)
    await expect(
      firstRow,
      'Escape возвращает фокус на ту же строку'
    ).toBeFocused()
  })

  test('прямой заход в карточку: Escape закрывает и возвращает фокус на заголовок', async ({
    page,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto()
    await expect(adminReviews.rows.first()).toBeVisible()

    const reviewId = await adminReviews.reviewId(adminReviews.rows.first())

    await page.goto(`/admin/reviews/${reviewId}`)

    await expect(adminReviews.dialog).toBeVisible()

    await page.keyboard.press('Escape')

    await expect(adminReviews.dialog).toHaveCount(0)
    await expect(page).toHaveURL(/\/admin\/reviews$/)
    await expect(adminReviews.heading).toBeFocused()
  })
})
