import { expect, test } from '../fixtures/test'

import { fixtures, storageStatePath } from '../fixtures/accounts'
import { BarberProfilePage } from '../pages/barber-profile-page'

/**
 * `/barber/profile` — чтение (§5.9).
 *
 * Отдельный барбер `profileBarber`: его профиль подтверждён, но прайс пуст.
 * Витринного барбера здесь не трогаем — на нём держатся брони, отзывы и
 * счётчики других спек.
 */
test.use({ storageState: storageStatePath('profileBarber') })

test.describe('профиль барбера', () => {
  test('форма заполнена из API, прайс пуст', async ({ page }) => {
    const profile = new BarberProfilePage(page)

    await profile.goto()
    await profile.waitForReady()

    await expect(
      page.getByRole('heading', { name: 'Профиль', level: 1 })
    ).toBeVisible()
    await expect(
      page.getByText('Карточка, которую видят клиенты: услуги и цены.')
    ).toBeVisible()

    // Поля приходят из `GET /api/v1/barber-profiles/{id}`, а не из кэша публичной
    // карточки: она отдаёт и скрытые услуги, и неподтверждённый профиль.
    await expect(profile.displayName).toHaveValue('E2E Барбер Кабинета')
    await expect(profile.experience).toHaveValue('7')
    await expect(profile.bio).toHaveValue(
      'E2E-профиль: карточка, услуги и специализации.'
    )
    await expect(profile.latePolicy).toHaveValue('10 minutes')

    // Форма dirty-only: без правок сохранять нечего.
    await expect(profile.saveProfile).toBeDisabled()

    await expect(profile.emptyServices).toBeVisible()
    await expect(profile.servicesList).toHaveCount(0)
    // Блок «Специализации» убран: теги ведутся по прайсу, вручную их не добавить.
    await expect(profile.specializationsSection).toHaveCount(0)

    // Подтверждённый и активный профиль: клиентская ссылка ведёт на публичную карточку.
    await expect(profile.publicLink).toHaveAttribute(
      'href',
      `/barbers/${fixtures.profileBarber.profileId}`
    )

    // Шесть разделов кабинета: записи, статистика, расписание, салоны, профиль
    // и поддержка.
    await expect(profile.nav.getByRole('link')).toHaveCount(6)
    await expect(profile.navLink('Статистика')).toHaveAttribute(
      'href',
      '/barber/statistics'
    )
    await expect(profile.navLink('Профиль')).toHaveAttribute(
      'aria-current',
      'page'
    )
    await expect(
      profile.nav.getByRole('link', { name: /^Поддержка/ })
    ).toHaveAttribute(
      'href',
      '/barber/support'
    )
  })

  test('пятый пункт навигации ведёт на /barber/profile', async ({ page }) => {
    // Начинаем с соседнего раздела: ссылка должна быть настоящим переходом,
    // а не подменой заголовка на текущей странице.
    await page.goto('/barber/schedule')
    await expect(
      page.getByRole('heading', { name: 'Расписание', level: 1 })
    ).toBeVisible()

    const profile = new BarberProfilePage(page)

    await profile.navLink('Профиль').click()

    await expect(page).toHaveURL(/\/barber\/profile$/)
    await profile.waitForReady()
    await expect(profile.navLink('Профиль')).toHaveAttribute(
      'aria-current',
      'page'
    )
    await expect(profile.navLink('Расписание')).not.toHaveAttribute(
      'aria-current',
      'page'
    )
  })
})
