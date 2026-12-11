import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'

import { SpecializationDialog } from '@/components/admin/specialization-dialog'
import { FIELD_LIMITS } from '@/lib/field-limits'
import {
  adminCatalogueSpecialization,
  adminDisabledSpecialization,
  problemDetails,
} from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Диалог специализации: обязательная категория при создании и правке.
 *
 * Категория задаёт фильтр витрины и категорию услуг специализации, поэтому уходит
 * в теле каждого запроса. Имя по-прежнему уникально и проверяется сервером.
 */

function renderDialog(
  overrides: Partial<Parameters<typeof SpecializationDialog>[0]> = {}
) {
  const onSaved = vi.fn()
  const onClose = vi.fn()

  render(
    <SpecializationDialog
      mode="create"
      specialization={null}
      onClose={onClose}
      onSaved={onSaved}
      {...overrides}
    />
  )

  return { onSaved, onClose }
}

function dialog(): HTMLElement {
  return screen.getByRole('dialog')
}

describe('SpecializationDialog: категория', () => {
  it('создание: категория по умолчанию и выбранная уходят в теле', async () => {
    const bodies: unknown[] = []
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/specializations', async ({ request }) => {
        bodies.push(await request.json())

        return HttpResponse.json({ id: 'created-id' }, { status: 201 })
      })
    )

    const { onSaved } = renderDialog()
    const form = dialog()

    expect(within(form).getByLabelText('Категория')).toHaveValue('Haircut')

    await user.type(within(form).getByLabelText('Название'), 'Массаж')
    await user.selectOptions(within(form).getByLabelText('Категория'), 'Other')
    await user.click(within(form).getByRole('button', { name: 'Создать' }))

    await waitFor(() => {
      expect(bodies).toStrictEqual([
        { name: 'Массаж', category: 'Other', description: null },
      ])
    })
    expect(onSaved).toHaveBeenCalledWith('Специализация создана')
  })

  it('правка: категория заполнена текущей и меняется вместе с названием', async () => {
    const bodies: unknown[] = []
    const user = userEvent.setup()

    server.use(
      http.put('/api/v1/specializations/:id', async ({ request }) => {
        bodies.push(await request.json())

        return new HttpResponse(null, { status: 204 })
      })
    )

    const { onSaved } = renderDialog({
      mode: 'edit',
      specialization: adminDisabledSpecialization,
    })
    const form = dialog()

    expect(within(form).getByLabelText('Категория')).toHaveValue('Beard')

    await user.selectOptions(within(form).getByLabelText('Категория'), 'Styling')
    await user.click(within(form).getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(bodies).toStrictEqual([
        {
          name: adminDisabledSpecialization.name,
          category: 'Styling',
          description: null,
        },
      ])
    })
    expect(onSaved).toHaveBeenCalledWith('Специализация переименована')
  })

  it('неизвестная категория от сервера показывается у поля', async () => {
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/specializations', () =>
        HttpResponse.json(
          problemDetails(400, { errorCodes: ['specialization.category'] }),
          { status: 400 }
        )
      )
    )

    renderDialog()
    const form = dialog()

    await user.type(within(form).getByLabelText('Название'), 'Массаж')
    await user.click(within(form).getByRole('button', { name: 'Создать' }))

    expect(
      (await within(form).findAllByText(
        'Неизвестная категория. Выберите категорию из списка.'
      )).length
    ).toBeGreaterThan(0)
  })

  it('пустое название не отправляет запрос, даже если категория выбрана', async () => {
    const posts = vi.fn()
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/specializations', () => {
        posts()

        return HttpResponse.json({ id: 'created-id' }, { status: 201 })
      })
    )

    renderDialog()
    const form = dialog()

    await user.selectOptions(within(form).getByLabelText('Категория'), 'Beard')
    await user.click(within(form).getByRole('button', { name: 'Создать' }))

    expect(
      within(form).getByText('Введите название специализации.')
    ).toBeInTheDocument()
    expect(posts).not.toHaveBeenCalled()
  })

  it('подсказка объясняет связь категории и витрины', () => {
    renderDialog()

    expect(
      screen.getByText(
        'Категория специализации определяет фильтр витрины и категорию её услуг.'
      )
    ).toBeInTheDocument()
  })
})

describe('данные для правки', () => {
  it('активная специализация приходит со своей категорией', () => {
    renderDialog({
      mode: 'edit',
      specialization: adminCatalogueSpecialization,
    })

    expect(screen.getByLabelText('Категория')).toHaveValue('Haircut')
  })
})

const LENGTH_FIELDS = [
  ['Название', FIELD_LIMITS.specializationName],
  ['Описание', FIELD_LIMITS.specializationDescription],
] as const

/**
 * Пределы специализации повторяют домен: длиннее поле не вводится, а вставленное в
 * обход `maxLength` значение ловит валидация до запроса.
 */
describe('SpecializationDialog: пределы длины', () => {
  it('ограничивает название и описание длиной домена', () => {
    renderDialog()

    const form = dialog()

    expect(within(form).getByLabelText('Название')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.specializationName)
    )
    expect(within(form).getByLabelText('Описание')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.specializationDescription)
    )
  })

  it('принимает значения ровно по пределу', async () => {
    const bodies: unknown[] = []
    const user = userEvent.setup()

    server.use(
      http.post('/api/v1/specializations', async ({ request }) => {
        bodies.push(await request.json())

        return HttpResponse.json({ id: 'created-id' }, { status: 201 })
      })
    )

    renderDialog()
    const form = dialog()

    fireEvent.change(within(form).getByLabelText('Название'), {
      target: { value: 'Н'.repeat(FIELD_LIMITS.specializationName) },
    })
    fireEvent.change(within(form).getByLabelText('Описание'), {
      target: { value: 'О'.repeat(FIELD_LIMITS.specializationDescription) },
    })
    await user.click(within(form).getByRole('button', { name: 'Создать' }))

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      name: 'Н'.repeat(FIELD_LIMITS.specializationName),
      description: 'О'.repeat(FIELD_LIMITS.specializationDescription),
    })
  })

  it.each(LENGTH_FIELDS)(
    '%s: значение длиннее предела показывает ошибку и не отправляет запрос',
    async (label, max) => {
      const posts = vi.fn()
      const user = userEvent.setup()

      server.use(
        http.post('/api/v1/specializations', () => {
          posts()

          return HttpResponse.json({ id: 'created-id' }, { status: 201 })
        })
      )

      renderDialog()
      const form = dialog()
      const field = within(form).getByLabelText(label)

      if (label !== 'Название') {
        fireEvent.change(within(form).getByLabelText('Название'), {
          target: { value: 'Массаж' },
        })
      }

      fireEvent.change(field, {
        target: { value: 'Я'.repeat(max + 1) },
      })
      await user.click(within(form).getByRole('button', { name: 'Создать' }))

      expect(
        within(form).getByText(`Не длиннее ${max} символов.`)
      ).toBeInTheDocument()
      expect(posts).not.toHaveBeenCalled()
    }
  )
})
