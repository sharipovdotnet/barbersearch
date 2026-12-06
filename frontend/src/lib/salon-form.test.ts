import { describe, expect, it } from 'vitest'

import { ApiError } from '@/lib/api'
import { FIELD_LIMITS } from '@/lib/field-limits'
import {
  emptySalonForm,
  isWebsiteAddress,
  normalizeWebsiteUrl,
  salonContactInput,
  salonCreateInput,
  salonFieldErrors,
  salonFormValues,
  salonLocationInput,
  validateSalonForm,
  describeSalonSaveError,
  type SalonFormValues,
} from '@/lib/salon-form'
import type { SalonType } from '@/lib/salon-type'
import { problemDetails } from '@/test/msw/handlers'

/**
 * Общая форма салона: правила полей и сборка тел запросов.
 *
 * Проверяем то, что одинаково важно обоим входам — админскому каталогу и кабинету
 * барбера: обязательные поля, диапазоны координат, пределы длины строк, доменная зона
 * сайта, телефон до 32 символов.
 */

function validForm(overrides: Partial<SalonFormValues> = {}): SalonFormValues {
  return {
    ...emptySalonForm(),
    name: 'Барбершоп на Ленина',
    address: 'ул. Ленина, 1',
    city: 'Екатеринбург',
    country: 'Россия',
    timeZoneId: 'Asia/Yekaterinburg',
    latitude: '56.8389',
    longitude: '60.6057',
    ...overrides,
  }
}

describe('validateSalonForm', () => {
  it('пустая форма требует название, адрес, город, страну, пояс и координаты', () => {
    const errors = validateSalonForm(emptySalonForm())

    expect(errors).toMatchObject({
      name: 'Введите название.',
      address: 'Введите адрес.',
      city: 'Введите город.',
      country: 'Введите страну.',
      latitude: 'От -90 до 90.',
      longitude: 'От -180 до 180.',
    })
  })

  it('корректная форма ошибок не даёт', () => {
    expect(validateSalonForm(validForm())).toStrictEqual({})
  })

  it('принимает значения ровно по серверному пределу', () => {
    expect(
      validateSalonForm(
        validForm({
          name: 'Н'.repeat(FIELD_LIMITS.salonName),
          address: 'А'.repeat(FIELD_LIMITS.salonAddress),
          city: 'Г'.repeat(FIELD_LIMITS.salonCity),
          country: 'С'.repeat(FIELD_LIMITS.salonCountry),
          postalCode: '1'.repeat(FIELD_LIMITS.salonPostalCode),
        })
      )
    ).toStrictEqual({})
  })

  it('не пропускает значения длиннее серверного предела', () => {
    expect(
      validateSalonForm(
        validForm({ name: 'Н'.repeat(FIELD_LIMITS.salonName + 1) })
      ).name
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonName} символов.`)
    expect(
      validateSalonForm(
        validForm({ address: 'А'.repeat(FIELD_LIMITS.salonAddress + 1) })
      ).address
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonAddress} символов.`)
    expect(
      validateSalonForm(
        validForm({ city: 'Г'.repeat(FIELD_LIMITS.salonCity + 1) })
      ).city
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonCity} символов.`)
    expect(
      validateSalonForm(
        validForm({ country: 'С'.repeat(FIELD_LIMITS.salonCountry + 1) })
      ).country
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonCountry} символов.`)
    expect(
      validateSalonForm(
        validForm({ postalCode: '1'.repeat(FIELD_LIMITS.salonPostalCode + 1) })
      ).postalCode
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonPostalCode} символов.`)
    expect(
      validateSalonForm(
        validForm({ timeZoneId: 'Z'.repeat(FIELD_LIMITS.salonTimeZoneId + 1) })
      ).timeZoneId
    ).toBe(`Не длиннее ${FIELD_LIMITS.salonTimeZoneId} символов.`)
  })

  it('пустой необязательный индекс не считается слишком длинным', () => {
    expect(
      validateSalonForm(validForm({ postalCode: '  ' })).postalCode
    ).toBeUndefined()
  })

  it('проверяет диапазоны координат', () => {
    expect(
      validateSalonForm(validForm({ latitude: '90.1' })).latitude
    ).toBe('От -90 до 90.')
    expect(
      validateSalonForm(validForm({ longitude: '-180.1' })).longitude
    ).toBe('От -180 до 180.')
    expect(
      validateSalonForm(validForm({ latitude: 'не число' })).latitude
    ).toBe('От -90 до 90.')
  })

  it('принимает сайт с доменной зоной и объясняет её отсутствие', () => {
    for (const website of [
      'example.ru',
      'www.example.com',
      'https://example.ru',
      'http://example.ru/path',
      'пример.рф',
    ]) {
      expect(
        validateSalonForm(validForm({ websiteUrl: website }))
      ).toStrictEqual({})
    }

    for (const website of [
      'example',
      'example.',
      '.ru',
      'example.c',
      'ftp://example.ru',
      'example .ru',
      'https://user@example.ru',
    ]) {
      expect(
        validateSalonForm(validForm({ websiteUrl: website })).websiteUrl
      ).toBe('Укажите сайт с доменной зоной, например example.ru.')
    }

    expect(
      validateSalonForm(validForm({ phoneNumber: '1'.repeat(33) }))
    ).toMatchObject({ phoneNumber: 'Не длиннее 32 символов.' })
  })

  it('проверяет доменную зону без схемы и с http(s)', () => {
    for (const website of [
      'example.ru',
      'www.example.com',
      'https://example.ru',
      'http://example.ru/path',
      'пример.рф',
    ]) {
      expect(isWebsiteAddress(website)).toBe(true)
    }

    for (const website of [
      'example',
      'example.',
      '.ru',
      'example.c',
      'ftp://example.ru',
      'example .ru',
      'https://user@example.ru',
    ]) {
      expect(isWebsiteAddress(website)).toBe(false)
    }
  })

  it('дописывает https:// сайту без схемы и не трогает готовый адрес', () => {
    expect(normalizeWebsiteUrl('example.ru')).toBe('https://example.ru')
    expect(normalizeWebsiteUrl('  example.ru  ')).toBe('https://example.ru')
    expect(normalizeWebsiteUrl('https://example.ru')).toBe(
      'https://example.ru'
    )
    expect(normalizeWebsiteUrl('http://example.ru/path')).toBe(
      'http://example.ru/path'
    )
    expect(normalizeWebsiteUrl('   ')).toBe('')
  })

  it('требует российский мобильный, если номер начат, и пропускает только +7', () => {
    expect(
      validateSalonForm(validForm({ phoneNumber: '+7999123' })).phoneNumber
    ).toBe(
      'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.'
    )
    expect(
      validateSalonForm(validForm({ phoneNumber: '+73430000000' })).phoneNumber
    ).toBeDefined()
    // Один префикс — пустое поле: телефон необязателен.
    expect(
      validateSalonForm(validForm({ phoneNumber: '+7' })).phoneNumber
    ).toBeUndefined()
    // «+79» — уже начатый номер, которого не хватает: это опечатка.
    expect(
      validateSalonForm(validForm({ phoneNumber: '+79' })).phoneNumber
    ).toBe(
      'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.'
    )
    expect(
      validateSalonForm(validForm({ phoneNumber: '+7 999 123-45-67' }))
        .phoneNumber
    ).toBeUndefined()
  })

  it('не даёт скрыть салон и показать дом в каталоге', () => {
    expect(
      validateSalonForm(validForm({ kind: 'Salon', isListed: false }))
    ).toMatchObject({
      isListed: 'Салон и студию нельзя скрыть из каталога.',
    })
    expect(
      validateSalonForm(validForm({ kind: 'RentalStudio', isListed: false }))
    ).toMatchObject({
      isListed: 'Салон и студию нельзя скрыть из каталога.',
    })
    expect(
      validateSalonForm(validForm({ kind: 'Home', isListed: true }))
    ).toMatchObject({ isListed: 'Для этого типа места каталог недоступен.' })
    expect(
      validateSalonForm(validForm({ kind: 'SoloStudio', isListed: false }))
    ).toStrictEqual({})
  })
})

describe('salonFormValues', () => {
  it('по умолчанию создаёт барбершоп', () => {
    expect(emptySalonForm().type).toBe('Barbershop')
  })

  it('оставляет необязательные поля пустыми, если источник их не прислал', () => {
    const values = salonFormValues({
      name: 'E2E Studio',
      address: 'ул. Тестовая, 1',
      city: 'Москва',
      timeZoneId: 'Europe/Moscow',
    })

    expect(values).toMatchObject({
      name: 'E2E Studio',
      address: 'ул. Тестовая, 1',
      city: 'Москва',
      timeZoneId: 'Europe/Moscow',
      country: '',
      postalCode: '',
      latitude: '',
      longitude: '',
      phoneNumber: '',
      websiteUrl: '',
      kind: 'Salon',
      isListed: true,
    })
  })

  it('берёт координаты и контакты, если они пришли', () => {
    const values = salonFormValues({
      name: 'E2E Studio',
      address: 'ул. Тестовая, 1',
      city: 'Москва',
      timeZoneId: 'Europe/Moscow',
      country: 'Russia',
      postalCode: '101000',
      latitude: 55.7,
      longitude: 37.6,
      phoneNumber: '+70000000009',
      websiteUrl: null,
    })

    expect(values).toMatchObject({
      country: 'Russia',
      postalCode: '101000',
      latitude: '55.7',
      longitude: '37.6',
      phoneNumber: '+70000000009',
      websiteUrl: '',
    })
  })

  it('берёт тип и видимость из источника и не показывает скрытое место', () => {
    expect(
      salonFormValues({
        name: 'Кабинет',
        address: 'ул. Мира, 2',
        city: 'Москва',
        timeZoneId: 'Europe/Moscow',
        kind: 'SoloStudio',
        isListed: false,
      })
    ).toMatchObject({ kind: 'SoloStudio', isListed: false })

    // Дом в каталоге не показывается даже при ошибочном флаге в ответе.
    expect(
      salonFormValues({
        name: 'Дом',
        address: 'ул. Мира, 2',
        city: 'Москва',
        timeZoneId: 'Europe/Moscow',
        kind: 'Home',
        isListed: true,
      })
    ).toMatchObject({ kind: 'Home', isListed: false })
  })

  it('берёт торговый формат и падает на барбершоп для null или неизвестного', () => {
    const base = {
      name: 'Салон',
      address: 'ул. Мира, 2',
      city: 'Москва',
      timeZoneId: 'Europe/Moscow',
    }
    const unknownType: string = 'Penthouse'

    expect(
      salonFormValues({ ...base, type: 'ColorStudio' })
    ).toMatchObject({ type: 'ColorStudio' })
    expect(
      salonFormValues({ ...base, type: null })
    ).toMatchObject({ type: 'Barbershop' })
    expect(
      salonFormValues({ ...base, type: unknownType as SalonType })
    ).toMatchObject({ type: 'Barbershop' })
  })
})

describe('тела запросов', () => {
  it('тримят значения и отправляют пустые необязательные поля как null', () => {
    const values = validForm({
      name: '  Новый салон  ',
      address: '  ул. Мира, 2  ',
      city: '  Москва  ',
      country: '  Россия  ',
      postalCode: '  ',
      phoneNumber: '  +79990000000  ',
      websiteUrl: '  ',
    })

    expect(salonLocationInput(values)).toStrictEqual({
      address: 'ул. Мира, 2',
      city: 'Москва',
      country: 'Россия',
      timeZoneId: 'Asia/Yekaterinburg',
      latitude: 56.8389,
      longitude: 60.6057,
      postalCode: null,
    })

    expect(salonContactInput(values)).toStrictEqual({
      phoneNumber: '+79990000000',
      websiteUrl: null,
    })

    expect(salonCreateInput(values)).toStrictEqual({
      name: 'Новый салон',
      kind: 'Salon',
      type: 'Barbershop',
      isListed: true,
      address: 'ул. Мира, 2',
      city: 'Москва',
      country: 'Россия',
      timeZoneId: 'Asia/Yekaterinburg',
      latitude: 56.8389,
      longitude: 60.6057,
      postalCode: null,
      phoneNumber: '+79990000000',
      websiteUrl: null,
    })
  })

  it('не отправляет один префикс +7 как телефон', () => {
    expect(
      salonContactInput(validForm({ phoneNumber: '+7' }))
    ).toStrictEqual({ phoneNumber: null, websiteUrl: null })
  })

  it('отправляет сайт без схемы с https://, а готовый адрес не меняет', () => {
    expect(
      salonContactInput(validForm({ websiteUrl: 'example.ru' }))
    ).toStrictEqual({ phoneNumber: null, websiteUrl: 'https://example.ru' })
    expect(
      salonContactInput(validForm({ websiteUrl: 'https://example.ru' }))
    ).toStrictEqual({ phoneNumber: null, websiteUrl: 'https://example.ru' })
  })

  it('отправляет тип места и флаг каталога, нормализуя Home/Mobile', () => {
    expect(
      salonCreateInput(
        validForm({ kind: 'SoloStudio', isListed: false })
      )
    ).toMatchObject({ kind: 'SoloStudio', isListed: false })

    expect(
      salonCreateInput(validForm({ kind: 'Home', isListed: true }))
    ).toMatchObject({ kind: 'Home', isListed: false })

    expect(
      salonCreateInput(validForm({ kind: 'Mobile', isListed: true }))
    ).toMatchObject({ kind: 'Mobile', isListed: false })
  })

  it('отправляет выбранный торговый формат', () => {
    expect(
      salonCreateInput(validForm({ type: 'HairdressingSalon' }))
    ).toMatchObject({ type: 'HairdressingSalon' })
    expect(
      salonCreateInput(validForm({ type: 'BeautySalon' }))
    ).toMatchObject({ type: 'BeautySalon' })
  })
})

describe('describeSalonSaveError', () => {
  it('у владельца объясняет чужой салон, у админа — закрытый раздел', () => {
    const forbidden = new ApiError(403, problemDetails(403), 'Forbidden.')

    expect(describeSalonSaveError(forbidden, 'owner', 'edit')).toBe(
      'Это чужой салон — править его может только владелец.'
    )
    expect(describeSalonSaveError(forbidden, 'admin', 'edit')).toBe(
      'Раздел доступен только администратору.'
    )
  })

  it('у владельца отдельный текст для бара без профиля', () => {
    const error = new ApiError(
      403,
      problemDetails(403, { errorCodes: ['barberProfile.notFound'] }),
      'Forbidden.'
    )

    expect(describeSalonSaveError(error, 'owner', 'create')).toBe(
      'Профиль мастера не найден. Создайте профиль и повторите.'
    )
  })

  it('переводит конфликт правки и неизвестный пояс, остальное — запасной текст', () => {
    const conflict = new ApiError(
      409,
      problemDetails(409, {
        errorCodes: ['salon.update.concurrencyConflict'],
      }),
      'Conflict.'
    )
    const zone = new ApiError(
      400,
      problemDetails(400, { errorCodes: ['salon.timeZoneId.unknown'] }),
      'Invalid.'
    )
    const salonType = new ApiError(
      400,
      problemDetails(400, { errorCodes: ['salon.type.unknown'] }),
      'Invalid.'
    )

    expect(describeSalonSaveError(conflict, 'admin', 'edit')).toBe(
      'Запись изменили одновременно. Обновите список.'
    )
    expect(describeSalonSaveError(zone, 'owner', 'edit')).toBe(
      'Неизвестный часовой пояс. Выберите зону из списка.'
    )
    expect(describeSalonSaveError(salonType, 'owner', 'create')).toBe(
      'Неизвестный формат заведения. Обновите страницу и попробуйте ещё раз.'
    )
    expect(describeSalonSaveError(new Error('сеть'), 'owner', 'create')).toBe(
      'Не удалось создать салон. Попробуйте ещё раз.'
    )
  })
})

describe('salonFieldErrors', () => {
  it('показывает серверные коды у полей, включая город и телефон домена', () => {
    const error = new ApiError(
      400,
      problemDetails(400, {
        errorCodes: ['salon.city', 'salon.websiteUrl', 'salon.phoneNumber'],
      }),
      'Invalid.'
    )

    expect(salonFieldErrors(error)).toStrictEqual({
      city: 'Город не может быть пустым.',
      websiteUrl: 'Сайт должен быть адресом http(s) не длиннее 2048 символов.',
      phoneNumber:
        'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.',
    })
  })
})
