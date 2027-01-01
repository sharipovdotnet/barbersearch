import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'

import { BarberProfileForm } from '@/components/barber/barber-profile-form'
import type { BarberProfilePrefill } from '@/components/barber/barber-profile-form'
import type { BarberProfile } from '@/lib/catalog'
import {
  MAX_USERNAME_HINT,
  MAX_USERNAME_INVALID_MESSAGE,
} from '@/lib/max-username'
import { MESSENGER_USERNAMES_REQUIRED_MESSAGE } from '@/lib/messenger-usernames'
import {
  TELEGRAM_USERNAME_HINT,
  TELEGRAM_USERNAME_INVALID_MESSAGE,
} from '@/lib/telegram-username'
import {
  noContent,
  problemDetails,
  testBarberProfile,
} from '@/test/msw/handlers'
import { countRequests, recordRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

const CREATE_URL = '/api/v1/barber-profiles'
const CREATED_ID = '77777777-7777-4777-8777-777777777777'
const PROFILE_URL = `/api/v1/barber-profiles/${testBarberProfile.id}`

/** Тело создания профиля целиком: экран не вправе придумывать лишние поля. */
const EXPECTED_BODY = {
  displayName: 'Тимур Барберов',
  phoneNumber: '+79991234567',
  telegramUsername: 'timur_barber',
  maxUsername: 'timur_max',
  yearsOfExperience: 8,
  grade: 'SeniorBarber',
  bio: 'Стрижки и борода.',
  languages: ['Ru', 'En'],
  certificatesAndTraining: ['Курс барберинга', 'Обучение колористике'],
  achievements: ['Топ-10 в районе'],
  paymentMethods: ['Card', 'Sbp'],
  communicationFormat: ['Люблю поболтать'],
  goodies: ['Кофе'],
  additionalServices: ['Бритьё головы', 'Камуфляж седины'],
  latePolicy: 'Жду максимум 10 минут',
}

function renderForm(prefill?: BarberProfilePrefill) {
  const onCreated = vi.fn()
  const onAlreadyExists = vi.fn()

  render(
    <BarberProfileForm
      onCreated={onCreated}
      onAlreadyExists={onAlreadyExists}
      prefill={prefill}
    />
  )

  return { onCreated, onAlreadyExists }
}

/** Значение поля: `fireEvent.change` быстрее посимвольного ввода и тот же `onChange`. */
function change(label: string, value: string) {
  fireEvent.change(screen.getByLabelText(label), { target: { value } })
}

async function clickOption(name: string) {
  await userEvent.click(screen.getByRole('checkbox', { name }))
}

async function fillValidForm() {
  change('Как вас представить', 'Тимур Барберов')
  change('Рабочий телефон', '+7 999 123-45-67')
  change('Telegram', '  @Timur_Barber  ')
  change('Max', '  @Timur_Max  ')
  change('Опыт, лет', '8')
  change('Грейд', 'SeniorBarber')
  change('О себе', 'Стрижки и борода.')
  await clickOption('Русский')
  await clickOption('English')
  await clickOption('Карта')
  await clickOption('СБП')
  // Пустая строка и пробелы по краям не должны попасть в тело запроса.
  change(
    'Сертификаты и обучение',
    'Курс барберинга\n\n  Обучение колористике  '
  )
  change('Достижения', 'Топ-10 в районе')
  change('Формат общения', 'Люблю поболтать')
  change('Комфорт в кресле', 'Кофе')
  change('Дополнительные услуги', 'Бритьё головы\n\n  Камуфляж седины  ')
  change('Опоздания', 'Жду максимум 10 минут')
}

async function submit() {
  await userEvent.click(
    screen.getByRole('button', { name: 'Создать профиль' })
  )
}

describe('BarberProfileForm', () => {
  it('пустая форма: ошибки у имени, опыта и языков, запросов нет', async () => {
    const requests = recordRequests()

    renderForm()
    await submit()

    expect(
      screen.getByText('Укажите, как вас представить.')
    ).toBeInTheDocument()
    expect(screen.getByText('Укажите рабочий телефон.')).toBeInTheDocument()
    expect(screen.getByText('Укажите опыт работы в годах.')).toBeInTheDocument()
    expect(screen.getByText('Выберите грейд.')).toBeInTheDocument()
    expect(screen.getByText('Выберите хотя бы один язык.')).toBeInTheDocument()
    expect(requests.filter((path) => path.startsWith('/api/v1/barber'))).toEqual([])
  })

  it('невалидный рабочий телефон: ошибка у поля, запросов нет', async () => {
    const createCalls = countRequests(CREATE_URL)

    renderForm()
    change('Как вас представить', 'Тимур')
    change('Рабочий телефон', '4951234567')
    change('Опыт, лет', '5')
    change('Грейд', 'Intern')
    await clickOption('Русский')
    await submit()

    expect(
      screen.getByText(
        'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 999 123-45-67.'
      )
    ).toBeInTheDocument()
    expect(createCalls()).toBe(0)
  })

  it('поле Telegram с подсказкой: пустое значение допустимо', () => {
    renderForm()

    expect(screen.getByLabelText('Telegram')).toHaveValue('')
    expect(screen.getByText(TELEGRAM_USERNAME_HINT)).toBeInTheDocument()
  })

  it('неверное имя Telegram: ошибка у поля, запросов нет', async () => {
    const createCalls = countRequests(CREATE_URL)

    renderForm()
    change('Как вас представить', 'Тимур')
    change('Рабочий телефон', '+7 999 123-45-67')
    change('Опыт, лет', '5')
    change('Грейд', 'Intern')
    change('Telegram', 'тим')
    await clickOption('Русский')
    await submit()

    expect(screen.getByText(TELEGRAM_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'barber-profile-telegram-username-error'
    )
    expect(createCalls()).toBe(0)
  })

  it('поле Max с подсказкой: пустое значение допустимо', () => {
    renderForm()

    expect(screen.getByLabelText('Max')).toHaveValue('')
    expect(screen.getByText(MAX_USERNAME_HINT)).toBeInTheDocument()
  })

  it('неверное имя Max: ошибка у поля, запросов нет', async () => {
    const createCalls = countRequests(CREATE_URL)

    renderForm()
    change('Как вас представить', 'Тимур')
    change('Рабочий телефон', '+7 999 123-45-67')
    change('Опыт, лет', '5')
    change('Грейд', 'Intern')
    change('Max', 'макс')
    await clickOption('Русский')
    await submit()

    expect(screen.getByText(MAX_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'barber-profile-max-username-error'
    )
    expect(createCalls()).toBe(0)
  })

  it('грейд обязателен и «Без грейда» в выборе нет', () => {
    renderForm()

    expect(screen.getByLabelText('Грейд')).toHaveValue('')
    expect(
      screen.queryByRole('option', { name: 'Без грейда' })
    ).not.toBeInTheDocument()
    expect(
      screen.getByRole('option', { name: 'Старший мастер' })
    ).toBeInTheDocument()
  })

  it('опыт 0 и 71: ошибка диапазона, запросов нет', async () => {    const createCalls = countRequests(CREATE_URL)

    renderForm()
    change('Как вас представить', 'Тимур')
    await clickOption('Русский')

    change('Опыт, лет', '0')
    await submit()
    expect(screen.getByText('Опыт — от 1 до 70 лет.')).toBeInTheDocument()

    change('Опыт, лет', '71')
    await submit()
    expect(screen.getByText('Опыт — от 1 до 70 лет.')).toBeInTheDocument()

    expect(createCalls()).toBe(0)
  })

  it('валидная форма: одно POST с телом по контракту', async () => {
    let body: unknown = null

    server.use(
      http.post(CREATE_URL, async ({ request }) => {
        body = await request.json()

        return HttpResponse.json({ id: CREATED_ID }, { status: 201 })
      })
    )

    const { onCreated, onAlreadyExists } = renderForm()

    await fillValidForm()
    await submit()

    await waitFor(() => {
      expect(onCreated).toHaveBeenCalledWith(CREATED_ID)
    })

    expect(body).toStrictEqual(EXPECTED_BODY)
    expect(onAlreadyExists).not.toHaveBeenCalled()
  })

  it('409 «профиль уже есть» отдаётся экрану, а не показывается ошибкой', async () => {
    server.use(
      http.post(CREATE_URL, () =>
        HttpResponse.json(
          problemDetails(409, {
            errorCodes: ['barberProfile.create.alreadyExists'],
          }),
          { status: 409 }
        )
      )
    )

    const { onCreated, onAlreadyExists } = renderForm()

    await fillValidForm()
    await submit()

    await waitFor(() => {
      expect(onAlreadyExists).toHaveBeenCalledTimes(1)
    })

    expect(onCreated).not.toHaveBeenCalled()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('400 «слишком длинное имя» показывается у поля, форма остаётся живой', async () => {
    server.use(
      http.post(CREATE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.displayName.tooLong'],
          }),
          { status: 400 }
        )
      )
    )

    const { onCreated } = renderForm()

    await fillValidForm()
    await submit()

    expect(
      await screen.findByText('Не длиннее 120 символов.')
    ).toBeInTheDocument()
    expect(onCreated).not.toHaveBeenCalled()
    expect(
      screen.getByRole('button', { name: 'Создать профиль' })
    ).toBeEnabled()
  })

  it('429: русский текст с повтором, повтор шлёт ровно один запрос', async () => {
    const createCalls = countRequests(CREATE_URL)

    server.use(
      http.post(CREATE_URL, () =>
        HttpResponse.json(problemDetails(429), { status: 429 })
      )
    )

    renderForm()
    await fillValidForm()
    await submit()

    expect(
      await screen.findByText(
        'Слишком много запросов. Подождите минуту и повторите.'
      )
    ).toBeInTheDocument()
    expect(createCalls()).toBe(1)

    await userEvent.click(screen.getByRole('button', { name: 'Повторить' }))

    await waitFor(() => {
      expect(createCalls()).toBe(2)
    })
  })

  it('сетевая ошибка: «Нет связи с сервером» и повтор', async () => {
    server.use(http.post(CREATE_URL, () => HttpResponse.error()))

    renderForm()
    await fillValidForm()
    await submit()

    expect(
      await screen.findByText(
        'Нет связи с сервером. Проверьте подключение и повторите попытку.'
      )
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Повторить' })).toBeInTheDocument()
  })

  it('двойной клик по кнопке отправляет один запрос', async () => {
    const createCalls = countRequests(CREATE_URL)

    server.use(
      http.post(CREATE_URL, async () => {
        await new Promise((resolve) => {
          setTimeout(resolve, 50)
        })

        return HttpResponse.json({ id: CREATED_ID }, { status: 201 })
      })
    )

    renderForm()
    await fillValidForm()

    const button = screen.getByRole('button', { name: 'Создать профиль' })

    fireEvent.click(button)
    fireEvent.click(button)

    await waitFor(() => {
      expect(createCalls()).toBe(1)
    })
  })

  it('валидная форма без необязательных полей: пустые строки null, списки []', async () => {
    let body: unknown = null

    server.use(
      http.post(CREATE_URL, async ({ request }) => {
        body = await request.json()

        return HttpResponse.json({ id: CREATED_ID }, { status: 201 })
      })
    )

    renderForm()
    change('Как вас представить', 'Тимур')
    change('Рабочий телефон', '+7 999 123-45-67')
    change('Опыт, лет', '1')
    change('Грейд', 'Intern')
    await clickOption('Русский')
    await submit()

    await waitFor(() => {
      expect(body).not.toBeNull()
    })

    expect(body).toStrictEqual({
      displayName: 'Тимур',
      phoneNumber: '+79991234567',
      telegramUsername: null,
      maxUsername: null,
      yearsOfExperience: 1,
      grade: 'Intern',
      bio: null,
      languages: ['Ru'],
      certificatesAndTraining: [],
      achievements: [],
      paymentMethods: [],
      communicationFormat: [],
      goodies: [],
      additionalServices: [],
      latePolicy: null,
    })
  })

  it('заявка: имя, телефон, опыт и «О себе» заполнены и только для чтения', () => {
    renderForm({
      displayName: 'Тимур Барберов',
      phoneNumber: '+79991234567',
      yearsOfExperience: 8,
      bio: 'Стрижки и борода.',
    })

    expect(screen.getByLabelText('Как вас представить')).toHaveValue(
      'Тимур Барберов'
    )
    expect(screen.getByLabelText('Рабочий телефон')).toHaveValue('+79991234567')
    expect(screen.getByLabelText('Опыт, лет')).toHaveValue(8)
    expect(screen.getByLabelText('О себе')).toHaveValue('Стрижки и борода.')

    for (const label of [
      'Как вас представить',
      'Рабочий телефон',
      'Опыт, лет',
      'О себе',
    ]) {
      expect(screen.getByLabelText(label)).toHaveAttribute('readonly')
    }

    expect(
      screen.getAllByText('Перенесено из заявки — изменить нельзя.')
    ).toHaveLength(4)
  })

  it('заявка без «О себе»: описание остаётся редактируемым', () => {
    renderForm({
      displayName: 'Тимур Барберов',
      phoneNumber: '+79991234567',
      yearsOfExperience: 8,
      bio: null,
    })

    expect(screen.getByLabelText('Как вас представить')).toHaveAttribute(
      'readonly'
    )
    expect(screen.getByLabelText('Рабочий телефон')).toHaveAttribute('readonly')
    expect(screen.getByLabelText('Опыт, лет')).toHaveAttribute('readonly')
    expect(screen.getByLabelText('О себе')).not.toHaveAttribute('readonly')
    expect(
      screen.getAllByText('Перенесено из заявки — изменить нельзя.')
    ).toHaveLength(3)
  })

  it('заявка без телефона: поле обязательно и редактируемо', () => {
    renderForm({
      displayName: 'Тимур Барберов',
      phoneNumber: null,
      yearsOfExperience: 8,
      bio: null,
    })

    const phone = screen.getByLabelText('Рабочий телефон')

    expect(phone).toHaveValue('')
    expect(phone).not.toHaveAttribute('readonly')
    expect(
      screen.getAllByText('Перенесено из заявки — изменить нельзя.')
    ).toHaveLength(2)
  })

  it('профиль уходит с данными заявки: POST повторяет её значения', async () => {
    let body: unknown = null

    server.use(
      http.post(CREATE_URL, async ({ request }) => {
        body = await request.json()

        return HttpResponse.json({ id: CREATED_ID }, { status: 201 })
      })
    )

    renderForm({
      displayName: 'Тимур Барберов',
      phoneNumber: '+79991234567',
      yearsOfExperience: 8,
      bio: null,
    })

    change('Грейд', 'ArtDirector')
    await clickOption('Русский')
    await submit()

    await waitFor(() => {
      expect(body).not.toBeNull()
    })

    expect(body).toStrictEqual({
      displayName: 'Тимур Барберов',
      phoneNumber: '+79991234567',
      telegramUsername: null,
      maxUsername: null,
      yearsOfExperience: 8,
      grade: 'ArtDirector',
      bio: null,
      languages: ['Ru'],
      certificatesAndTraining: [],
      achievements: [],
      paymentMethods: [],
      communicationFormat: [],
      goodies: [],
      additionalServices: [],
      latePolicy: null,
    })
  })
})

describe('BarberProfileForm: рабочий телефон', () => {
  it('фокус на пустом поле ставит начало +7 и курсор за ним', () => {
    renderForm()

    const phone = screen.getByLabelText<HTMLInputElement>('Рабочий телефон')

    expect(phone).toHaveValue('')

    fireEvent.focus(phone)

    expect(phone).toHaveValue('+7')
    expect(phone.selectionStart).toBe(2)
    expect(phone.selectionEnd).toBe(2)
  })

  it('разделители и буквы отбрасываются, местная восьмёрка сворачивается в +7', () => {
    renderForm()

    const phone = screen.getByLabelText('Рабочий телефон')

    change('Рабочий телефон', '+7 (999) 123-45-67')
    expect(phone).toHaveValue('+79991234567')

    change('Рабочий телефон', '8 (999) 000-11-22')
    expect(phone).toHaveValue('+79990001122')

    // Буквы не цифры: после начала +7 национальной части нет.
    change('Рабочий телефон', 'abc')
    expect(phone).toHaveValue('+7')
  })

  it('blur без цифр после +7 снова очищает поле и возвращает подсказку', () => {
    renderForm()

    const phone = screen.getByLabelText('Рабочий телефон')

    fireEvent.focus(phone)
    expect(phone).toHaveValue('+7')

    fireEvent.blur(phone)

    expect(phone).toHaveValue('')
    expect(phone).toHaveAttribute('placeholder', '+7 999 123-45-67')
  })
})

describe('BarberProfileForm: правка профиля', () => {
  const NO_USERNAMES: BarberProfile = {
    ...testBarberProfile,
    telegramUsername: null,
    maxUsername: null,
  }

  /** Ровно одно сохранённое имя: базовое состояние, при котором правка разрешена. */
  const ONLY_TELEGRAM: BarberProfile = {
    ...testBarberProfile,
    maxUsername: null,
  }

  const ONLY_MAX: BarberProfile = {
    ...testBarberProfile,
    telegramUsername: null,
  }

  function renderEdit(
    onSaved = vi.fn(),
    initial: BarberProfile = ONLY_TELEGRAM
  ) {
    render(
      <BarberProfileForm mode="edit" initial={initial} onSaved={onSaved} />
    )

    return { onSaved }
  }

  it('заполняет поля из профиля, грейда-выбора нет, есть строка грейда', () => {
    renderEdit(undefined, testBarberProfile)

    expect(screen.getByLabelText('Как вас представить')).toHaveValue(
      'Иван Петров'
    )
    expect(screen.getByLabelText('Рабочий телефон')).toHaveValue('+79991234567')
    expect(screen.getByLabelText('Опыт, лет')).toHaveValue(10)
    expect(screen.getByLabelText('О себе')).toHaveValue('Стригу с 2015 года.')
    expect(screen.getByLabelText('Telegram')).toHaveValue('ivan_barber')
    expect(screen.getByLabelText('Max')).toHaveValue('ivan_max')
    expect(screen.getByLabelText('Опоздания')).toHaveValue(
      'Жду максимум 10 минут.'
    )
    expect(screen.getByLabelText('Сертификаты и обучение')).toHaveValue(
      'Курс барберинга'
    )

    expect(screen.queryByLabelText('Грейд')).not.toBeInTheDocument()
    expect(screen.getByText('Грейд: Старший мастер')).toBeInTheDocument()
    expect(
      screen.getByText('Грейд назначает администратор')
    ).toBeInTheDocument()
  })

  it('«Сохранить» заблокирована без изменений и включается после правки', () => {
    renderEdit()

    const save = screen.getByRole('button', { name: 'Сохранить' })

    expect(save).toBeDisabled()

    change('О себе', 'Новое описание')

    expect(save).toBeEnabled()

    change('О себе', 'Стригу с 2015 года.')

    expect(save).toBeDisabled()
  })

  it('фокус на пустом телефоне не включает «Сохранить»: +7 — тот же пустой номер', () => {
    // `phoneNumber` в контракте nullable: у профиля без телефона baseline — `''`,
    // а фокус подставляет сравнимый с ним префикс `+7`.
    renderEdit(undefined, { ...testBarberProfile, phoneNumber: null })

    const phone = screen.getByLabelText('Рабочий телефон')
    const save = screen.getByRole('button', { name: 'Сохранить' })

    expect(phone).toHaveValue('')
    expect(save).toBeDisabled()

    fireEvent.focus(phone)

    expect(phone).toHaveValue('+7')
    expect(save).toBeDisabled()

    fireEvent.blur(phone)

    expect(phone).toHaveValue('')
    expect(save).toBeDisabled()
  })

  it('отправляет один PUT без grade, latePolicy пустой — строка, а не null', async () => {
    const putCalls = countRequests(PROFILE_URL)
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit()

    change('О себе', 'Стрижки, борода и укладка.')
    change('Опоздания', '')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(putCalls()).toBe(1)
    expect(body).not.toHaveProperty('grade')
    expect(body).toMatchObject({
      displayName: 'Иван Петров',
      phoneNumber: '+79991234567',
      yearsOfExperience: 10,
      bio: 'Стрижки, борода и укладка.',
      latePolicy: '',
      telegramUsername: null,
      maxUsername: null,
    })
  })

  it('намеренно очищенное имя Telegram уходит пустой строкой', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit(undefined, testBarberProfile)

    change('Telegram', '')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('telegramUsername', '')
  })

  it('новое имя Telegram уходит в PUT в каноническом виде', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit()

    change('Telegram', ' @New_Barber ')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('telegramUsername', 'new_barber')
  })

  it('намеренно очищенное имя Max уходит пустой строкой', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit(undefined, testBarberProfile)

    change('Max', '')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('maxUsername', '')
  })

  it('новое имя Max уходит в PUT в каноническом виде', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit(undefined, ONLY_MAX)

    change('Max', ' @New_Max ')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('maxUsername', 'new_max')
  })

  it('400 barberProfile.updateProfile.maxUsername показывается у поля Max', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.updateProfile.maxUsername'],
          }),
          { status: 400 }
        )
      )
    )

    const { onSaved } = renderEdit(undefined, ONLY_MAX)

    change('Max', '@New_Max')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MAX_USERNAME_INVALID_MESSAGE)
    ).toHaveAttribute('id', 'barber-profile-max-username-error')
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('оба имени пусты: сообщение формы, PUT не уходит', async () => {
    const putCalls = countRequests(PROFILE_URL)
    const { onSaved } = renderEdit(undefined, NO_USERNAMES)

    change('О себе', 'Новое описание')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(putCalls()).toBe(0)
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('заполнен только Telegram: PUT уходит с ним', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit(undefined, NO_USERNAMES)

    change('Telegram', ' @Only_Tg ')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toMatchObject({
      telegramUsername: 'only_tg',
      maxUsername: null,
    })
  })

  it('заполнен только Max: PUT уходит с ним', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit(undefined, NO_USERNAMES)

    change('Max', ' @Only_Max ')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toMatchObject({
      telegramUsername: null,
      maxUsername: 'only_max',
    })
  })

  it('заполнены оба имени: сообщение формы, PUT не уходит', async () => {
    const putCalls = countRequests(PROFILE_URL)
    const { onSaved } = renderEdit(undefined, NO_USERNAMES)

    change('Telegram', 'both_tg')
    change('Max', 'both_max')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(putCalls()).toBe(0)
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('блокирует правку другого поля, пока сохранены оба имени', async () => {
    const putCalls = countRequests(PROFILE_URL)
    const { onSaved } = renderEdit(undefined, testBarberProfile)

    change('О себе', 'Новое описание')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(putCalls()).toBe(0)
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('очистка единственного сохранённого имени блокируется', async () => {
    const putCalls = countRequests(PROFILE_URL)

    renderEdit(undefined, {
      ...NO_USERNAMES,
      telegramUsername: 'only_tg',
    })

    change('Telegram', '')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(putCalls()).toBe(0)
  })

  it('400 barberProfile.updateProfile.usernameRequired показывается формой', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.updateProfile.usernameRequired'],
          }),
          { status: 400 }
        )
      )
    )

    const { onSaved } = renderEdit()

    change('О себе', 'Новое описание')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(
      screen.getAllByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toHaveLength(1)
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('400 barberProfile.telegramUsername показывается у поля Telegram', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.telegramUsername'],
          }),
          { status: 400 }
        )
      )
    )

    const { onSaved } = renderEdit()

    change('Telegram', '@New_Barber')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(TELEGRAM_USERNAME_INVALID_MESSAGE)
    ).toHaveAttribute('id', 'barber-profile-telegram-username-error')
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('правка телефона: каноническое значение уходит в PUT', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit()

    change('Рабочий телефон', '8 (999) 000-11-22')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('phoneNumber', '+79990001122')
  })

  it('400 barberProfile.phoneNumber показывается у поля', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.phoneNumber'],
          }),
          { status: 400 }
        )
      )
    )

    const { onSaved } = renderEdit()

    change('О себе', 'Новое описание')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(
        'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 999 123-45-67.'
      )
    ).toBeInTheDocument()
    expect(onSaved).not.toHaveBeenCalled()
  })

  it('400 «слишком длинное имя» показывается у поля, форма остаётся живой', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.displayName.tooLong'],
          }),
          { status: 400 }
        )
      )
    )

    renderEdit()

    change('О себе', 'Новое описание')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText('Не длиннее 120 символов.')
    ).toBeInTheDocument()
    expect(
      screen.getByRole('button', { name: 'Сохранить' })
    ).toBeEnabled()
  })

  it('показывает перерыв из профиля, границы и подсказку', () => {
    renderEdit()

    const input = screen.getByLabelText('Перерыв между клиентами, мин')

    expect(input).toHaveValue(10)
    expect(input).toHaveAttribute('min', '0')
    expect(input).toHaveAttribute('max', '60')
    expect(input).toHaveAttribute('step', '5')
    expect(input).toHaveAttribute('inputmode', 'numeric')
    expect(
      screen.getByText(
        'Не показывается клиенту; сдвигает следующее свободное время'
      )
    ).toBeInTheDocument()
  })

  it('сохраняет новое значение перерыва в update-запросе', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    const { onSaved } = renderEdit()

    change('Перерыв между клиентами, мин', '15')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1)
    })

    expect(body).toHaveProperty('bufferMinutes', 15)
  })

  it('0 допустим и уходит в update-запросе как 0', async () => {
    let body: unknown = null

    server.use(
      http.put(PROFILE_URL, async ({ request }) => {
        body = await request.json()

        return noContent()
      })
    )

    renderEdit()

    change('Перерыв между клиентами, мин', '0')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => {
      expect(body).not.toBeNull()
    })

    expect(body).toHaveProperty('bufferMinutes', 0)
  })

  it('61 отклоняется сервером, сообщение видно у поля', async () => {
    server.use(
      http.put(PROFILE_URL, () =>
        HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barberProfile.bufferMinutes.range'],
          }),
          { status: 400 }
        )
      )
    )

    const { onSaved } = renderEdit()

    change('Перерыв между клиентами, мин', '61')
    await userEvent.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText('Перерыв — от 0 до 60 минут.')
    ).toBeInTheDocument()
    expect(onSaved).not.toHaveBeenCalled()
    expect(
      screen.getByLabelText('Перерыв между клиентами, мин')
    ).toHaveAttribute('aria-invalid', 'true')
    expect(
      screen.getByRole('button', { name: 'Сохранить' })
    ).toBeEnabled()
  })
})
