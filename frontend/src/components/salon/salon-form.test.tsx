import {
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { SalonDialogForm } from '@/components/salon/salon-form'
import type { AdminSalon } from '@/lib/admin-catalogue'
import type { AddressSuggestion, CitySuggestion } from '@/lib/address-suggestions'
import { FIELD_LIMITS } from '@/lib/field-limits'
import type { SalonFormSalon } from '@/lib/salon-form'
import { problemDetails } from '@/test/msw/handlers'
import { recordRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const ADMIN_SALON: AdminSalon = {
  id: '9e400000-0000-4000-8000-000000000001',
  name: 'E2E Studio',
  address: 'ул. Тестовая, 1',
  city: 'Москва',
  postalCode: '101000',
  country: 'Russia',
  timeZoneId: 'Europe/Moscow',
  latitude: 55.7558,
  longitude: 37.6173,
  phoneNumber: '+70000000009',
  websiteUrl: null,
  isActive: true,
  moderationStatus: 'Active',
  kind: 'Salon',
  type: 'ColorStudio',
  isListed: true,
  rejectionReason: null,
  reviewedAt: null,
  ownerEmail: null,
  usageCount: 13,
}

function renderForm(
  scope: 'admin' | 'owner',
  mode: 'create' | 'edit',
  salon: (SalonFormSalon & { id?: string }) | null = null,
  onSaved: (message: string) => void = () => {}
) {
  return render(
    <SalonDialogForm
      scope={scope}
      mode={mode}
      salon={salon}
      salonId={salon?.id ?? null}
      onClose={() => {}}
      onSaved={onSaved}
    />
  )
}

/**
 * Общая форма в двух режимах: админский каталог и кабинет барбера.
 *
 * Проверяем различия, которые нельзя вынести в чистую валидацию: подсказка о
 * неизменном названии, координаты вместо карты, скрытый почтовый индекс у барбера
 * и клиентские ошибки до запроса.
 */
describe('SalonDialogForm: режимы', () => {
  it('админское создание показывает все поля, включая почтовый индекс', async () => {
    const user = userEvent.setup()
    const requests = recordRequests()

    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    expect(within(dialog).getByLabelText('Название')).toBeEnabled()
    expect(within(dialog).getByLabelText('Почтовый индекс')).toBeInTheDocument()

    await user.click(within(dialog).getByRole('button', { name: 'Создать' }))

    expect(within(dialog).getByText('Введите название.')).toBeInTheDocument()
    expect(within(dialog).getByText('Введите адрес.')).toBeInTheDocument()
    expect(requests).toStrictEqual([])
  })

  it('правка: название read-only и объяснено, почтовый индекс на месте', () => {
    renderForm('admin', 'edit', ADMIN_SALON)

    const dialog = screen.getByRole('dialog')
    const name = within(dialog).getByLabelText('Название')

    expect(name).toBeDisabled()
    expect(name).toHaveValue(ADMIN_SALON.name)
    expect(
      within(dialog).getByText('Название задаётся при создании.')
    ).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue(
      '101000'
    )
    expect(
      within(dialog).getByRole('button', { name: 'Сохранить' })
    ).toBeInTheDocument()
  })

  it('барбер: предупреждение о названии, подсказка о координатах и нет индекса', () => {
    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    expect(
      within(dialog).getByText(
        'Название нельзя изменить после создания салона.'
      )
    ).toBeInTheDocument()
    expect(
      within(dialog).getByText(/Скопируйте координаты из карт/)
    ).toBeInTheDocument()
    expect(
      within(dialog).queryByLabelText('Почтовый индекс')
    ).not.toBeInTheDocument()
    expect(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    ).toBeInTheDocument()
  })

  it('барбер: правка предзаполняет страну, индекс, координаты и контакты', () => {
    renderForm('owner', 'edit', ADMIN_SALON)

    const dialog = screen.getByRole('dialog')

    expect(within(dialog).getByLabelText('Страна')).toHaveValue(
      ADMIN_SALON.country
    )
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue(
      ADMIN_SALON.postalCode
    )
    expect(within(dialog).getByLabelText('Широта')).toHaveValue(
      String(ADMIN_SALON.latitude)
    )
    expect(within(dialog).getByLabelText('Долгота')).toHaveValue(
      String(ADMIN_SALON.longitude)
    )
    expect(within(dialog).getByLabelText('Телефон')).toHaveValue(
      ADMIN_SALON.phoneNumber
    )
    expect(within(dialog).getByLabelText('Сайт')).toHaveValue('')
    // Никакого предупреждения о повторном вводе: значения пришли из DTO.
    expect(within(dialog).queryByText(/не отдаёт/)).not.toBeInTheDocument()
    expect(
      within(dialog).getByRole('button', { name: 'Сохранить' })
    ).toBeInTheDocument()
  })

  it('пустая форма барбера не отправляет запрос', async () => {
    const user = userEvent.setup()
    const requests = recordRequests()

    renderForm('owner', 'create')

    await user.click(
      within(screen.getByRole('dialog')).getByRole('button', {
        name: 'Отправить на проверку',
      })
    )

    expect(requests).toStrictEqual([])
  })
})

/** Заполнить обязательные поля формы, не трогая тип места. */
async function fillMinimalSalonForm(
  user: ReturnType<typeof userEvent.setup>,
  dialog: HTMLElement
) {
  await user.type(within(dialog).getByLabelText('Название'), 'Место приёма')
  await user.type(within(dialog).getByLabelText('Адрес'), 'ул. Ленина, 1')
  await user.type(within(dialog).getByLabelText('Город'), 'Екатеринбург')
  await user.type(within(dialog).getByLabelText('Страна'), 'Россия')
  await user.type(within(dialog).getByLabelText('Широта'), '56.8389')
  await user.type(within(dialog).getByLabelText('Долгота'), '60.6057')
}

describe('SalonDialogForm: тип места', () => {
  it('по умолчанию барбершоп, а показ в каталоге включён', () => {
    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')
    const typeGroup = within(dialog).getByRole('group', {
      name: 'Тип заведения',
    })
    const kindGroup = within(dialog).getByRole('group', {
      name: 'Как устроен приём?',
    })
    const barbershop = within(typeGroup).getByRole('radio', {
      name: /Барбершоп/,
    })
    const salon = within(kindGroup).getByRole('radio', { name: /^Салон/ })
    const listed = within(dialog).getByRole('checkbox', {
      name: 'Показывать в каталоге',
    })

    expect(barbershop).toBeChecked()
    expect(salon).toBeChecked()
    expect(listed).toBeChecked()
    expect(listed).toBeEnabled()
  })

  it('группа формата: четыре варианта в порядке и барбершоп по умолчанию', () => {
    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')
    const typeGroup = within(dialog).getByRole('group', {
      name: 'Тип заведения',
    })
    const kindGroup = within(dialog).getByRole('group', {
      name: 'Как устроен приём?',
    })
    const typeRadios = within(typeGroup).getAllByRole('radio')

    expect(typeRadios.map((radio) => (radio as HTMLInputElement).value)).toEqual(
      ['Barbershop', 'HairdressingSalon', 'ColorStudio', 'BeautySalon']
    )
    expect(
      within(typeGroup).getByRole('radio', { name: /Барбершоп/ })
    ).toBeChecked()
    // Формат не трогает тип места: «Салон» выбран независимо от «Барбершопа».
    expect(within(kindGroup).getByRole('radio', { name: /^Салон/ })).toBeChecked()
  })

  it('выбор «Парикмахерская» уходит в тело создания', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await user.click(
      within(
        within(dialog).getByRole('group', { name: 'Тип заведения' })
      ).getByRole('radio', { name: /Парикмахерская/ })
    )
    await fillMinimalSalonForm(user, dialog)
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      type: 'HairdressingSalon',
      kind: 'Salon',
      isListed: true,
    })
  })

  it('формат по умолчанию уходит в тело создания', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({ type: 'Barbershop' })
  })

  it('админская правка показывает формат только для чтения', () => {
    renderForm('admin', 'edit', ADMIN_SALON)

    const dialog = screen.getByRole('dialog')

    expect(
      within(dialog).getByText(
        'Студия колористики. Формат задаётся при создании.'
      )
    ).toBeInTheDocument()
    expect(within(dialog).queryByRole('radio')).not.toBeInTheDocument()
    expect(within(dialog).getByText('Тип места')).toBeInTheDocument()
  })

  it('правка владельца без type не выдумывает формат', () => {
    const summary: SalonFormSalon = { ...ADMIN_SALON, type: undefined }

    renderForm('owner', 'edit', summary)

    const dialog = screen.getByRole('dialog')

    expect(within(dialog).queryByText('Тип заведения')).not.toBeInTheDocument()
    expect(
      within(dialog).queryByText(/Формат задаётся при создании/)
    ).not.toBeInTheDocument()
    expect(within(dialog).getByText('Тип места')).toBeInTheDocument()
  })

  it('выбор «На дому» выключает и блокирует каталог, не теряя поля', async () => {
    const user = userEvent.setup()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await user.type(within(dialog).getByLabelText('Название'), 'Дом на Ленина')
    await user.click(within(dialog).getByRole('radio', { name: /На дому/ }))

    expect(within(dialog).getByLabelText('Название')).toHaveValue(
      'Дом на Ленина'
    )

    const listed = within(dialog).getByRole('checkbox', {
      name: 'Показывать в каталоге',
    })

    expect(listed).not.toBeChecked()
    expect(listed).toHaveAttribute('aria-disabled', 'true')
    expect(
      within(dialog).getByText(/Скрытое место не попадает в каталог/)
    ).toBeInTheDocument()
  })

  it('скрытое место уходит с kind и isListed=false и без проверки', async () => {
    const user = userEvent.setup()
    const bodies: unknown[] = []

    server.use(
      http.post('/api/v1/salons/own', async ({ request }) => {
        bodies.push(await request.json())

        return HttpResponse.json(
          { id: '22222222-2222-4222-8222-222222222222' },
          { status: 201 }
        )
      })
    )

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    await user.click(within(dialog).getByRole('radio', { name: /На дому/ }))
    await user.click(
      within(dialog).getByRole('button', { name: 'Создать место' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({ kind: 'Home', isListed: false })
  })

  it('кабинет можно оставить в каталоге, студию — тоже', async () => {
    const user = userEvent.setup()
    const bodies: unknown[] = []

    server.use(
      http.post('/api/v1/salons/own', async ({ request }) => {
        bodies.push(await request.json())

        return HttpResponse.json(
          { id: '22222222-2222-4222-8222-222222222222' },
          { status: 201 }
        )
      })
    )

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    await user.click(within(dialog).getByRole('radio', { name: /Кабинет/ }))

    const listed = within(dialog).getByRole('checkbox', {
      name: 'Показывать в каталоге',
    })

    expect(listed).not.toBeChecked()
    await user.click(listed)

    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      kind: 'SoloStudio',
      isListed: true,
    })
  })
})

const INVALID_PHONE =
  'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.'

/**
 * Телефон в форме салона ведёт себя как в профиле и мобильном приложении:
 * подсказка-пример, нестираемое начало `+7` и проверка российского мобильного.
 */
describe('SalonDialogForm: телефон', () => {
  it('показывает пример номера и начало +7 в пустом поле', async () => {
    const user = userEvent.setup()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')
    const phone = within(dialog).getByLabelText('Телефон')

    expect(phone).toHaveAttribute('placeholder', '+7 900 000-00-00')
    expect(phone).toHaveValue('')

    await user.click(phone)
    expect(phone).toHaveValue('+7')

    await user.click(within(dialog).getByLabelText('Сайт'))
    expect(phone).toHaveValue('')
  })

  it('нормализует вставленный номер и отправляет его каноническим', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)

    const phone = within(dialog).getByLabelText('Телефон')

    fireEvent.change(phone, { target: { value: '8 (999) 111-22-33' } })
    expect(phone).toHaveValue('+79991112233')

    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({ phoneNumber: '+79991112233' })
  })

  it('не дублирует код страны, если полный номер вставили после +7', async () => {
    const user = userEvent.setup()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')
    const phone = within(dialog).getByLabelText('Телефон')

    // Так ведёт себя автозаполнение и `fill` Playwright: фокус уже подставил +7,
    // а полный номер вставляется в конец значения.
    await user.click(phone)
    fireEvent.change(phone, {
      target: { value: `${(phone as HTMLInputElement).value}+79991234555` },
    })

    expect(phone).toHaveValue('+79991234555')
  })

  it('не отправляет неполный номер и показывает ошибку у поля', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)

    const phone = within(dialog).getByLabelText('Телефон')

    await user.click(phone)
    await user.type(phone, '123')

    expect(phone).toHaveValue('+7123')

    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    expect(within(dialog).getByText(INVALID_PHONE)).toBeInTheDocument()
    expect(bodies).toHaveLength(0)
  })

  it('показывает серверную ошибку телефона у поля', async () => {
    const user = userEvent.setup()

    server.use(
      http.post(
        '/api/v1/salons/own',
        () =>
          HttpResponse.json(
            problemDetails(400, { errorCodes: ['salon.phoneNumber'] }),
            { status: 400 }
          )
      )
    )

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    fireEvent.change(within(dialog).getByLabelText('Телефон'), {
      target: { value: '+79991112233' },
    })
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    expect(await within(dialog).findByText(INVALID_PHONE)).toBeInTheDocument()
  })
})

const INVALID_WEBSITE =
  'Укажите сайт с доменной зоной, например example.ru.'

/**
 * Сайт в форме салона проверяется тем же правилом, что и в мобильном клиенте:
 * доменная зона обязательна, а схему можно не писать — её дописывает отправка.
 */
describe('SalonDialogForm: сайт', () => {
  it('не отправляет сайт без доменной зоны и показывает ошибку у поля', async () => {
    const user = userEvent.setup()
    const requests = recordRequests()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    fireEvent.change(within(dialog).getByLabelText('Сайт'), {
      target: { value: 'klipp' },
    })
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    expect(within(dialog).getByText(INVALID_WEBSITE)).toBeInTheDocument()
    expect(requests).not.toContain('/api/v1/salons/own')
  })

  it('отправляет сайт без схемы с дописанным https://', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await fillMinimalSalonForm(user, dialog)
    await user.type(within(dialog).getByLabelText('Сайт'), 'example.ru')
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({ websiteUrl: 'https://example.ru' })
  })
})

const CITY_SUGGESTION: CitySuggestion = {
  providerId: 'p-1',
  display: 'г. Екатеринбург',
  city: 'Екатеринбург',
  region: 'Свердловская обл.',
  country: 'Россия',
  latitude: 56.8389,
  longitude: 60.5975,
}

const ADDRESS_SUGGESTION: AddressSuggestion = {
  providerId: 'a-1',
  display: 'г. Екатеринбург, ул. Ленина, д. 1',
  address: 'ул. Ленина, 1',
  city: 'Екатеринбург',
  region: 'Свердловская обл.',
  country: 'Россия',
  postalCode: '620000',
  latitude: 56.8389,
  longitude: 60.5975,
  timeZoneId: null,
}

function serveSuggestions(
  addresses: readonly AddressSuggestion[] = [ADDRESS_SUGGESTION]
): void {
  server.use(
    http.get('/api/v1/addresses/cities', () =>
      HttpResponse.json([CITY_SUGGESTION])
    ),
    http.get('/api/v1/addresses/suggest', () => HttpResponse.json(addresses))
  )
}

type User = ReturnType<typeof userEvent.setup>

async function pickCity(user: User, dialog: HTMLElement): Promise<void> {
  await user.type(within(dialog).getByLabelText('Город'), 'Екат')
  await user.click(await screen.findByRole('option', { name: 'г. Екатеринбург' }))
}

async function pickAddress(
  user: User,
  dialog: HTMLElement,
  option = 'г. Екатеринбург, ул. Ленина, д. 1'
): Promise<void> {
  await user.type(
    within(dialog).getByLabelText('Адрес', { exact: true }),
    'ул. Лен'
  )
  await user.click(await screen.findByRole('option', { name: option }))
}

function captureCreatedSalon(): unknown[] {
  const bodies: unknown[] = []

  server.use(
    http.post('/api/v1/salons', async ({ request }) => {
      bodies.push(await request.json())

      return HttpResponse.json(
        { id: '22222222-2222-4222-8222-222222222222' },
        { status: 201 }
      )
    }),
    http.post('/api/v1/salons/own', async ({ request }) => {
      bodies.push(await request.json())

      return HttpResponse.json(
        { id: '33333333-3333-4333-8333-333333333333' },
        { status: 201 }
      )
    })
  )

  return bodies
}

/**
 * Подсказки города и адреса в живой форме.
 *
 * `providerId` подсказки — токен провайдера: он живёт в состоянии диалога и не должен
 * попадать ни в `POST`, ни в `PUT`. Снимок подсказанных значений решает, что стирать
 * при смене города и правке адреса.
 */
describe('SalonDialogForm: подсказки адреса', () => {
  it('выбор города и адреса заполняет поля и не отправляет providerId', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    serveSuggestions()
    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await user.type(within(dialog).getByLabelText('Название'), 'Место приёма')
    await pickCity(user, dialog)

    expect(within(dialog).getByLabelText('Город')).toHaveValue('Екатеринбург')
    expect(within(dialog).getByLabelText('Страна')).toHaveValue('Россия')

    await pickAddress(user, dialog)

    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      city: 'Екатеринбург',
      country: 'Россия',
      address: 'ул. Ленина, 1',
      latitude: 56.8389,
      longitude: 60.5975,
      // У барбера при создании индекс скрыт — он не должен появиться в теле.
      postalCode: null,
    })
    expect(JSON.stringify(bodies[0])).not.toContain('p-1')
    expect(JSON.stringify(bodies[0])).not.toContain('a-1')
  })

  it('ввод города без выбора: город уходит в город, а адрес ищется без providerId', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()
    const suggestUrls: string[] = []

    server.use(
      http.get('/api/v1/addresses/cities', () => HttpResponse.json([])),
      http.get('/api/v1/addresses/suggest', ({ request }) => {
        suggestUrls.push(request.url)

        return HttpResponse.json([])
      })
    )

    renderForm('owner', 'create')

    const dialog = screen.getByRole('dialog')

    await user.type(within(dialog).getByLabelText('Название'), 'Место приёма')
    await user.type(within(dialog).getByLabelText('Город'), 'Екат')
    await user.type(
      within(dialog).getByLabelText('Адрес', { exact: true }),
      'ул. Ленина, 1'
    )

    await waitFor(() => {
      expect(suggestUrls).toHaveLength(1)
    })

    const suggestUrl = new URL(suggestUrls[0] ?? '', 'http://localhost')

    expect(suggestUrl.searchParams.get('cityProviderId')).toBeNull()
    expect(suggestUrl.searchParams.get('city')).toBe('Екат')

    await user.type(within(dialog).getByLabelText('Страна'), 'Россия')
    await user.type(within(dialog).getByLabelText('Широта'), '56.8389')
    await user.type(within(dialog).getByLabelText('Долгота'), '60.5975')
    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      city: 'Екат',
      address: 'ул. Ленина, 1',
    })
  })

  it('выбор адреса заполняет индекс и координаты, часовой пояс остаётся ручным', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    serveSuggestions()
    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')
    const timeZone = within(dialog).getByLabelText('Часовой пояс')

    expect(timeZone).toBeInstanceOf(HTMLSelectElement)

    const timeZoneBefore = (timeZone as HTMLSelectElement).value

    await user.type(within(dialog).getByLabelText('Название'), 'Салон')
    await pickCity(user, dialog)
    await pickAddress(user, dialog)

    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue(
      '620000'
    )
    expect(within(dialog).getByLabelText('Широта')).toHaveValue('56.8389')
    expect(within(dialog).getByLabelText('Долгота')).toHaveValue('60.5975')
    expect(timeZone).toHaveValue(timeZoneBefore)

    await user.click(within(dialog).getByRole('button', { name: 'Создать' }))

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      address: 'ул. Ленина, 1',
      postalCode: '620000',
      latitude: 56.8389,
      longitude: 60.5975,
      timeZoneId: timeZoneBefore,
    })
    expect(Object.keys(bodies[0] as Record<string, unknown>)).not.toContain(
      'providerId'
    )
  })

  it('правка адреса после выбора очищает индекс и координаты', async () => {
    const user = userEvent.setup()

    serveSuggestions()
    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    await pickCity(user, dialog)
    await pickAddress(user, dialog)

    const address = within(dialog).getByLabelText('Адрес', { exact: true })

    await user.clear(address)
    await user.type(address, 'ул. Другая, 5')

    expect(address).toHaveValue('ул. Другая, 5')
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue('')
    expect(within(dialog).getByLabelText('Широта')).toHaveValue('')
    expect(within(dialog).getByLabelText('Долгота')).toHaveValue('')
  })

  it('ручные координаты не затираются подсказкой без координат', async () => {
    const user = userEvent.setup()

    serveSuggestions([
      { ...ADDRESS_SUGGESTION, latitude: null, longitude: null },
    ])
    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    await pickCity(user, dialog)
    await user.type(within(dialog).getByLabelText('Широта'), '56.1')
    await user.type(within(dialog).getByLabelText('Долгота'), '60.1')
    await pickAddress(user, dialog)

    expect(within(dialog).getByLabelText('Широта')).toHaveValue('56.1')
    expect(within(dialog).getByLabelText('Долгота')).toHaveValue('60.1')
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue(
      '620000'
    )
  })

  it('смена города очищает подсказанные адресные поля', async () => {
    const user = userEvent.setup()

    serveSuggestions()
    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    await pickCity(user, dialog)
    await pickAddress(user, dialog)

    const city = within(dialog).getByLabelText('Город')

    await user.clear(city)
    await user.type(city, 'Москва')

    expect(within(dialog).getByLabelText('Адрес', { exact: true })).toHaveValue(
      ''
    )
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue('')
    expect(within(dialog).getByLabelText('Широта')).toHaveValue('')
    expect(within(dialog).getByLabelText('Долгота')).toHaveValue('')
  })

  it('правка салона: предзаполненные город и адрес снова предлагают подсказки', async () => {
    const user = userEvent.setup()

    serveSuggestions()
    renderForm('admin', 'edit', ADMIN_SALON)

    const dialog = screen.getByRole('dialog')
    const city = within(dialog).getByLabelText('Город')
    const address = within(dialog).getByLabelText('Адрес', { exact: true })

    // «Правка салона» приходит с заполненными полями, но это те же combobox.
    expect(city).toBeEnabled()
    expect(address).toBeEnabled()
    expect(city).toHaveValue(ADMIN_SALON.city)
    expect(address).toHaveValue(ADMIN_SALON.address)

    // Дописываем к предзаполненному значению, а не очищаем поле: так проверяется
    // именно ввод в «Правке салона», без гонки очистки и короткого запроса.
    await user.type(city, 'а')
    await user.click(
      await screen.findByRole(
        'option',
        { name: 'г. Екатеринбург' },
        { timeout: 5000 }
      )
    )

    expect(city).toHaveValue('Екатеринбург')

    await user.type(address, 'а')
    await user.click(
      await screen.findByRole(
        'option',
        { name: 'г. Екатеринбург, ул. Ленина, д. 1' },
        { timeout: 5000 }
      )
    )

    expect(address).toHaveValue('ул. Ленина, 1')
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveValue(
      '620000'
    )
  })

  it('409 от подсказок: форма сохраняется без ошибок полей и общего alert', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()
    const saved: string[] = []

    server.use(
      http.get('/api/v1/addresses/cities', () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['addressSuggestions.unavailable'],
          }),
          { status: 409 }
        )
      ),
      http.get('/api/v1/addresses/suggest', () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['addressSuggestions.unavailable'],
          }),
          { status: 409 }
        )
      )
    )

    renderForm('owner', 'create', null, (message) => saved.push(message))

    const dialog = screen.getByRole('dialog')

    await user.type(within(dialog).getByLabelText('Название'), 'Место приёма')
    await user.type(within(dialog).getByLabelText('Город'), 'Екатеринбург')
    await user.type(
      within(dialog).getByLabelText('Адрес', { exact: true }),
      'ул. Ленина, 1'
    )
    await user.type(within(dialog).getByLabelText('Страна'), 'Россия')
    await user.type(within(dialog).getByLabelText('Широта'), '56.8389')
    await user.type(within(dialog).getByLabelText('Долгота'), '60.5975')

    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()

    await user.click(
      within(dialog).getByRole('button', { name: 'Отправить на проверку' })
    )

    await waitFor(() => {
      expect(saved).toHaveLength(1)
    })

    expect(bodies).toHaveLength(1)
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(within(dialog).queryByText('Введите город.')).not.toBeInTheDocument()
  })
})

const MAX_LENGTH_FIELDS = [
  ['Название', FIELD_LIMITS.salonName],
  ['Адрес', FIELD_LIMITS.salonAddress],
  ['Город', FIELD_LIMITS.salonCity],
  ['Почтовый индекс', FIELD_LIMITS.salonPostalCode],
  ['Страна', FIELD_LIMITS.salonCountry],
] as const

/** Короткие валидные значения: на их фоне видна ошибка только одного поля. */
function fillValidSalonForm(dialog: HTMLElement): void {
  fireEvent.change(within(dialog).getByLabelText('Название'), {
    target: { value: 'Место приёма' },
  })
  fireEvent.change(within(dialog).getByLabelText('Адрес', { exact: true }), {
    target: { value: 'ул. Ленина, 1' },
  })
  fireEvent.change(within(dialog).getByLabelText('Город'), {
    target: { value: 'Екатеринбург' },
  })
  fireEvent.change(within(dialog).getByLabelText('Почтовый индекс'), {
    target: { value: '620000' },
  })
  fireEvent.change(within(dialog).getByLabelText('Страна'), {
    target: { value: 'Россия' },
  })
  fireEvent.change(within(dialog).getByLabelText('Широта'), {
    target: { value: '56.8389' },
  })
  fireEvent.change(within(dialog).getByLabelText('Долгота'), {
    target: { value: '60.6057' },
  })
}

/**
 * Пределы длины повторяют домен: поле не принимает длиннее, а вставленное в обход
 * `maxLength` значение ловит валидация до запроса.
 */
describe('SalonDialogForm: пределы длины', () => {
  it('ограничивает ввод длиной серверных полей', () => {
    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    expect(within(dialog).getByLabelText('Название')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.salonName)
    )
    expect(
      within(dialog).getByLabelText('Адрес', { exact: true })
    ).toHaveAttribute('maxlength', String(FIELD_LIMITS.salonAddress))
    expect(within(dialog).getByLabelText('Город')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.salonCity)
    )
    expect(within(dialog).getByLabelText('Почтовый индекс')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.salonPostalCode)
    )
    expect(within(dialog).getByLabelText('Страна')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.salonCountry)
    )
    expect(within(dialog).getByLabelText('Сайт')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.salonWebsiteUrl)
    )
  })

  it('отправляет значения ровно по пределу сервера', async () => {
    const user = userEvent.setup()
    const bodies = captureCreatedSalon()

    renderForm('admin', 'create')

    const dialog = screen.getByRole('dialog')

    fillValidSalonForm(dialog)
    fireEvent.change(within(dialog).getByLabelText('Название'), {
      target: { value: 'Н'.repeat(FIELD_LIMITS.salonName) },
    })
    fireEvent.change(within(dialog).getByLabelText('Адрес', { exact: true }), {
      target: { value: 'А'.repeat(FIELD_LIMITS.salonAddress) },
    })
    fireEvent.change(within(dialog).getByLabelText('Город'), {
      target: { value: 'Г'.repeat(FIELD_LIMITS.salonCity) },
    })
    fireEvent.change(within(dialog).getByLabelText('Почтовый индекс'), {
      target: { value: '1'.repeat(FIELD_LIMITS.salonPostalCode) },
    })
    fireEvent.change(within(dialog).getByLabelText('Страна'), {
      target: { value: 'С'.repeat(FIELD_LIMITS.salonCountry) },
    })

    await user.click(within(dialog).getByRole('button', { name: 'Создать' }))

    await waitFor(() => {
      expect(bodies).toHaveLength(1)
    })

    expect(bodies[0]).toMatchObject({
      name: 'Н'.repeat(FIELD_LIMITS.salonName),
      address: 'А'.repeat(FIELD_LIMITS.salonAddress),
      city: 'Г'.repeat(FIELD_LIMITS.salonCity),
      postalCode: '1'.repeat(FIELD_LIMITS.salonPostalCode),
      country: 'С'.repeat(FIELD_LIMITS.salonCountry),
    })
  })

  it.each(MAX_LENGTH_FIELDS)(
    '%s: значение длиннее предела показывает ошибку и не отправляет запрос',
    async (label, max) => {
      const user = userEvent.setup()
      const requests = recordRequests()

      renderForm('admin', 'create')

      const dialog = screen.getByRole('dialog')

      fillValidSalonForm(dialog)
      fireEvent.change(
        within(dialog).getByLabelText(label, { exact: true }),
        { target: { value: 'Я'.repeat(max + 1) } }
      )
      await user.click(within(dialog).getByRole('button', { name: 'Создать' }))

      expect(
        within(dialog).getByText(`Не длиннее ${max} символов.`)
      ).toBeInTheDocument()
      expect(requests).not.toContain('/api/v1/salons')
      expect(requests).not.toContain('/api/v1/salons/own')
    }
  )
})
