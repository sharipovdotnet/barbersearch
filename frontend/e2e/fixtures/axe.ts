import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, type TestInfo } from '@playwright/test'

/**
 * Общий axe-гейт (§11, §15).
 *
 * Правило одно на все экраны и ширины: блокируют только `critical` и `serious`,
 * `moderate`/`minor` попадают в аннотации отчёта. Allow-list'а нет: любая
 * критичная находка — падающий тест, а не запись в списке исключений
 * (исключение допустимо только с номером долга в `AGENT.md` §14).
 *
 * `scope` сужает скан до одного узла. Это не allow-list: открытый модальный диалог
 * затемняет фон под собой, и `color-contrast` честно считает контраст текста,
 * оказавшегося под оверлеем. Такой фон — намеренное состояние диалога, а не текст,
 * который читают, поэтому сцена с открытым диалогом проверяет сам диалог.
 * Для вложенных модалок (`alertdialog` поверх `dialog`) передавайте только
 * активный слой: внешний диалог под ним уже инертен, а его hover-состояния
 * относятся к фону сцены.
 */
const BLOCKING_IMPACTS = new Set(['critical', 'serious'])

/**
 * Доводит анимации до конечного состояния до сканирования.
 *
 * axe читает вычисленные стили в момент `analyze()`. Диалог и подложка появляются
 * с CSS-переходом, и на промежуточном кадре цвет текста ещё не финальный: один и
 * тот же прогон видел контраст 4.34 (`#787878` на `#fdfdfd`), следующий — 3.42
 * (`#888888` на `#fbfbfb`). Это не дефект контраста, а замер посреди перехода,
 * поэтому переходы гасятся явно: `reducedMotion: 'reduce'` в конфиге работает,
 * только если приложение само объявляет `@media (prefers-reduced-motion)`.
 * Два кадра нужны, чтобы новые стили применились и попали в расчёт.
 */
async function settleStyles(page: Page): Promise<void> {
  await page.addStyleTag({
    content:
      '*, *::before, *::after {' +
      ' transition: none !important;' +
      ' animation-duration: 0.001s !important;' +
      ' animation-delay: 0s !important;' +
      ' animation-iteration-count: 1 !important;' +
      ' }',
  })

  await page.evaluate(
    () =>
      new Promise<void>((resolve) => {
        requestAnimationFrame(() => requestAnimationFrame(() => resolve()))
      })
  )
}

export async function expectNoBlockingViolations(
  page: Page,
  screen: string,
  testInfo: TestInfo,
  scope?: string
): Promise<void> {
  await settleStyles(page)

  const builder = new AxeBuilder({ page })

  if (scope !== undefined) {
    builder.include(scope)
  }

  const results = await builder.analyze()

  const blocking = results.violations.filter(
    (violation) =>
      violation.impact !== null &&
      violation.impact !== undefined &&
      BLOCKING_IMPACTS.has(violation.impact)
  )
  const advisory = results.violations.filter(
    (violation) => !blocking.includes(violation)
  )

  testInfo.annotations.push({
    type: 'axe-summary',
    description:
      advisory.length === 0
        ? `${screen}: находок нет`
        : `${screen}: ${advisory.map((violation) => `${violation.id} (${violation.impact})`).join(', ')}`,
  })

  for (const violation of advisory) {
    testInfo.annotations.push({
      type: 'axe-advisory',
      description: `${screen}: ${violation.id} (${violation.impact}), ${violation.nodes.length} узл. — ${violation.help}`,
    })
  }

  const summary = blocking
    .map(
      (violation) =>
        `${violation.id} (${violation.impact}): ${violation.help} — ${violation.nodes
          .map((node) => node.target.join(' '))
          .slice(0, 3)
          .join(', ')}`
    )
    .join('\n')

  expect(blocking, `${screen}: axe critical/serious\n${summary}`).toEqual([])
}
