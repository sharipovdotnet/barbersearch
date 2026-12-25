import { expect, test } from '../fixtures/test'

import { storageStatePath } from '../fixtures/accounts'
import { hidePublishedReview } from '../fixtures/api'
import { AdminReviewsPage } from '../pages/admin-reviews-page'

/**
 * Фокус после действия в очереди (§4.4).
 *
 * Карточка открыта модальным диалогом, а публикация убирает строку из очереди и
 * переводит диалог на следующий отзыв. Фокус обязан остаться внутри диалога (или
 * уйти на заголовок списка, если очередь опустела), а не в `<body>`.
 *
 * Спека меняет фикстуры, поэтому живёт в `mutations-chromium` и запускается
 * последней. В `finally` отзыв возвращается в очередь тем же админским API,
 * чтобы следующий прогон видел исходные счётчики (§5 README, «Notes»).
 */
test.use({ storageState: storageStatePath('admin') })

// Обе сцены читают и публикуют первую строку одной очереди и сверяют её счётчик в рейле:
// параллельный запуск внутри файла (`fullyParallel: true`) делает их гонкой — одна сцена
// публикует строку, которую вторая уже запомнила, и `finally` возвращает в очередь чужой id
// (404). Файл обязан быть последовательным, как и остальные мутационные сцены.
test.describe.serial('очередь отзывов: фокус после действия', () => {
  test('после публикации фокус остаётся в диалоге', async ({
    page,
    request,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto()
    await expect(adminReviews.heading).toBeVisible()
    await expect(adminReviews.rows.first()).toBeVisible()

    const row = adminReviews.rows.first()
    const reviewId = await adminReviews.reviewId(row)
    const hasNext = (await adminReviews.rows.count()) > 1

    // Auto-open нет: карточка открывается только строкой.
    await expect(adminReviews.dialog).toHaveCount(0)
    await row.click()
    await expect(adminReviews.dialog).toBeVisible()
    await expect(adminReviews.detail).toBeVisible()

    try {
      await adminReviews.detail
        .getByRole('button', { name: 'Опубликовать' })
        .click()

      // Сначала действие должно завершиться: объявление появляется после ответа API.
      const announcement = hasNext
        ? adminReviews.dialog.getByRole('status')
        : page.getByRole('status').filter({ hasText: 'Отзыв опубликован' })

      await expect(announcement).toContainText('Отзыв опубликован')

      if (hasNext) {
        // Пока в очереди есть следующий отзыв, диалог остаётся открытым и
        // переключается на него; фокус не улетает на скрытую строку списка.
        await expect(adminReviews.dialog).toBeVisible()
        await expect(page).toHaveURL(/\/admin\/reviews\/[0-9a-f-]{36}$/)
        await expect(page).not.toHaveURL(new RegExp(reviewId))

        await expect
          .poll(() =>
            page.evaluate(
              () =>
                document.activeElement?.closest('[role="dialog"]') !== null
            )
          )
          .toBe(true)
      } else {
        // Очередь опустела: диалог закрывается, фокус уходит на заголовок.
        await expect(adminReviews.dialog).toHaveCount(0)
        await expect(page).toHaveURL(/\/admin\/reviews$/)
        await expect(adminReviews.heading).toBeFocused()
      }
    } finally {
      await hidePublishedReview(request, reviewId)
    }
  })

  /**
   * Счётчик рейла — без перезагрузки (#93).
   *
   * Публикация убирает отзыв из очереди, значит бейдж «Отзывы» в рейле обязан
   * уменьшиться сам: раздел шлёт `admin:queues-changed`, провайдер делает тихий
   * `refresh()` сводки. Тридцатисекундного тика тест не ждёт — иначе проверялся
   * бы таймер, а не событие. В `finally` отзыв возвращается в очередь, чтобы
   * счётчики следующего прогона остались исходными.
   */
  test('бейдж «Отзывы» уменьшается после публикации без перезагрузки', async ({
    page,
    request,
  }) => {
    const adminReviews = new AdminReviewsPage(page)

    await adminReviews.goto()
    await expect(adminReviews.heading).toBeVisible()
    await expect(adminReviews.rows.first()).toBeVisible()

    const badge = adminReviews.reviewsBadge

    await expect(badge).toBeVisible()

    const before = Number(await badge.textContent())

    expect(before).toBeGreaterThan(0)

    const row = adminReviews.rows.first()
    const reviewId = await adminReviews.reviewId(row)

    // Auto-open нет: карточка открывается только строкой.
    await expect(adminReviews.dialog).toHaveCount(0)
    await row.click()
    await expect(adminReviews.dialog).toBeVisible()

    try {
      await adminReviews.detail
        .getByRole('button', { name: 'Опубликовать' })
        .click()

      if (before === 1) {
        // Очередь опустела: «0» не рисуется, бейдж исчезает совсем, а диалог
        // закрывается, потому что следующего отзыва нет.
        await expect(
          page.getByRole('status').filter({ hasText: 'Отзыв опубликован' })
        ).toBeVisible()
        await expect(badge).toHaveCount(0)
        await expect(adminReviews.dialog).toHaveCount(0)
        // Очередь опустела: раздел остался, заголовок снова доступен.
        await expect(adminReviews.heading).toBeVisible()
      } else {
        await expect(adminReviews.dialog.getByRole('status')).toContainText(
          'Отзыв опубликован'
        )
        // Диалог сам перешёл на следующий отзыв и остался открытым.
        await expect(adminReviews.dialog).toBeVisible()

        // Рейл — фон под модалкой, поэтому его ссылки недоступны по роли, пока
        // диалог открыт. Закрываем карточку и только потом читаем бейдж.
        await page.keyboard.press('Escape')
        await expect(adminReviews.dialog).toHaveCount(0)
        await expect(badge).toHaveText(String(before - 1))
        await expect(adminReviews.heading).toBeVisible()
      }

      // В обоих исходах карточка закрыта и адрес — очередь без id.
      await expect(page).toHaveURL(/\/admin\/reviews$/)
    } finally {
      await hidePublishedReview(request, reviewId)
    }
  })
})
