import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import {
  AccountProfileContext,
  type AccountProfileValue,
} from '@/components/account/account-profile-context'
import { ProfileForm } from '@/components/account/profile-form'
import { ApiError } from '@/lib/api'
import { FIELD_LIMITS } from '@/lib/field-limits'
import {
  MAX_USERNAME_HINT,
  MAX_USERNAME_INVALID_MESSAGE,
} from '@/lib/max-username'
import { MESSENGER_USERNAMES_REQUIRED_MESSAGE } from '@/lib/messenger-usernames'
import type { MyProfile, UpdateMyProfileInput } from '@/lib/my-profile'
import {
  TELEGRAM_USERNAME_HINT,
  TELEGRAM_USERNAME_INVALID_MESSAGE,
} from '@/lib/telegram-username'

/**
 * Форма профиля: сохранение только изменённого, клиентская проверка имён и
 * телефона, начало `+7` в поле телефона, пределы длины и привязка серверных
 * кодов к полям.
 */

const INVALID_PHONE =
  'Похоже, в номере опечатка. Нужен российский мобильный номер, например +7 900 000-00-00.'

const PROFILE: MyProfile = {
  id: '9e000000-0000-4000-8000-000000000003',
  email: 'e2e-customer@barbersearch.test',
  firstName: 'Мария',
  lastName: 'Кузнецова',
  phoneNumber: '+79991234567',
  avatarUrl: null,
  isAvatarBlocked: false,
  avatarModerationStatus: 'Approved',
  avatarRejectionReason: null,
  telegramUsername: 'eva_tg',
  isTelegramUsernameVerified: true,
  maxUsername: 'eva_max',
  role: 'Customer',
  barberProfileId: null,
  isEmailVerified: true,
  isPhoneVerified: false,
  createdAt: '2026-09-01T10:02:00+00:00',
  lastLoginAt: '2026-11-02T14:00:00+00:00',
}

/** Ровно одно сохранённое имя: базовое состояние, при котором правка разрешена. */
const SINGLE_USERNAME_PROFILE: MyProfile = {
  ...PROFILE,
  maxUsername: null,
}

function renderForm(profile: MyProfile = SINGLE_USERNAME_PROFILE) {
  const save = vi.fn(
    async (input: UpdateMyProfileInput): Promise<MyProfile> => ({
      ...profile,
      ...input,
      telegramUsername: applyUsernameUpdate(
        profile.telegramUsername,
        input.telegramUsername
      ),
      maxUsername: applyUsernameUpdate(profile.maxUsername, input.maxUsername),
    })
  )

  const value: AccountProfileValue = {
    status: 'ready',
    profile,
    error: null,
    requiresSignIn: false,
    reload: vi.fn(async () => {}),
    save,
    setAvatar: vi.fn(),
  }

  render(
    <AccountProfileContext.Provider value={value}>
      <ProfileForm profile={profile} />
    </AccountProfileContext.Provider>
  )

  return { save }
}

/** Ответ мока повторяет домен: `null` — не менять, `''` — очистить. */
function applyUsernameUpdate(
  current: string | null,
  update: string | null | undefined
): string | null {
  if (update === undefined || update === null) {
    return current
  }

  return update === '' ? null : update
}

describe('ProfileForm', () => {
  it('не предлагает сохранить неизменённую форму', () => {
    renderForm()

    expect(screen.getByRole('button', { name: 'Сохранить' })).toBeDisabled()
  })

  it('не показывает email: он меняется в отдельной карточке', () => {
    renderForm()

    expect(screen.queryByText(PROFILE.email)).not.toBeInTheDocument()
    expect(
      screen.queryByText(
        'Email используется для входа; его смена появится отдельным сценарием с подтверждением.'
      )
    ).not.toBeInTheDocument()
  })

  it('не отправляет пустое имя', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    await user.clear(screen.getByLabelText('Имя'))
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(screen.getByText('Введите имя.')).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('показывает +7 в пустом поле и убирает его, если цифр нет', async () => {
    const user = userEvent.setup()
    renderForm({ ...PROFILE, phoneNumber: null })
    const phone = screen.getByLabelText('Телефон')

    await user.click(phone)
    expect(phone).toHaveValue('+7')

    await user.click(screen.getByLabelText('Имя'))
    expect(phone).toHaveValue('')
    expect(screen.getByRole('button', { name: 'Сохранить' })).toBeDisabled()
  })

  it('нормализует вставленный номер и сохраняет его', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()
    const phone = screen.getByLabelText('Телефон')

    await user.clear(phone)
    fireEvent.change(phone, { target: { value: '8 (999) 111-22-33' } })

    expect(phone).toHaveValue('+79991112233')

    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991112233',
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: null,
    })
    expect(await screen.findByRole('status')).toHaveTextContent(
      'Изменения сохранены.'
    )
  })

  it('дописывает набранные цифры после начала +7', async () => {
    const user = userEvent.setup()
    renderForm({ ...PROFILE, phoneNumber: null })
    const phone = screen.getByLabelText('Телефон')

    await user.click(phone)
    await user.type(phone, '9991234567')

    expect(phone).toHaveValue('+79991234567')
  })

  it('не стирает начало +7', async () => {
    const user = userEvent.setup()
    renderForm()
    const phone = screen.getByLabelText('Телефон')

    await user.click(phone)
    fireEvent.change(phone, { target: { value: '+7' } })
    expect(phone).toHaveValue('+7')

    fireEvent.change(phone, { target: { value: '' } })
    expect(phone).toHaveValue('+7')
  })

  it('ограничивает телефон пределом серверного поля', () => {
    renderForm()

    expect(screen.getByLabelText('Телефон')).toHaveAttribute(
      'maxlength',
      String(FIELD_LIMITS.userPhone)
    )
  })

  it('отклоняет неполный номер и не отправляет его', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()
    const phone = screen.getByLabelText('Телефон')

    fireEvent.change(phone, { target: { value: '123' } })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(screen.getByText(INVALID_PHONE)).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('снимает телефон, если после +7 не осталось цифр', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    fireEvent.change(screen.getByLabelText('Телефон'), {
      target: { value: '' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: null,
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: null,
    })
  })

  it('считает один префикс +7 пустым полем и сохраняет null', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    fireEvent.change(screen.getByLabelText('Телефон'), {
      target: { value: '+7' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: null,
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: null,
    })
  })

  it('показывает необязательные поля Telegram и Max из профиля', () => {
    renderForm(PROFILE)

    expect(screen.getByLabelText('Telegram')).toHaveValue('eva_tg')
    expect(screen.getByLabelText('Telegram')).toHaveAttribute(
      'placeholder',
      '@username'
    )
    expect(screen.getByText(TELEGRAM_USERNAME_HINT)).toBeInTheDocument()
    expect(screen.getByLabelText('Max')).toHaveValue('eva_max')
    expect(screen.getByLabelText('Max')).toHaveAttribute(
      'placeholder',
      '@username'
    )
    expect(screen.getByText(MAX_USERNAME_HINT)).toBeInTheDocument()
  })

  it('включает сохранение при правке имени Telegram или Max и отменяет правку', async () => {
    const user = userEvent.setup()
    renderForm()
    const submit = screen.getByRole('button', { name: 'Сохранить' })

    await user.type(screen.getByLabelText('Telegram'), '_new')
    expect(submit).toBeEnabled()

    await user.click(screen.getByRole('button', { name: 'Отменить' }))
    expect(screen.getByLabelText('Telegram')).toHaveValue('eva_tg')
    expect(submit).toBeDisabled()

    await user.type(screen.getByLabelText('Max'), '_new')
    expect(submit).toBeEnabled()
  })

  it('неверные имена Telegram и Max: ошибки у полей, запросов нет', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    fireEvent.change(screen.getByLabelText('Telegram'), {
      target: { value: 'тим' },
    })
    fireEvent.change(screen.getByLabelText('Max'), {
      target: { value: 'макс' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(screen.getByText(TELEGRAM_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'profile-telegram-username-error'
    )
    expect(screen.getByText(MAX_USERNAME_INVALID_MESSAGE)).toHaveAttribute(
      'id',
      'profile-max-username-error'
    )
    expect(save).not.toHaveBeenCalled()
  })

  it('нормализует новое имя Telegram, когда Max очищен', async () => {
    const user = userEvent.setup()
    const { save } = renderForm(PROFILE)

    fireEvent.change(screen.getByLabelText('Telegram'), {
      target: { value: '  @New_Tg  ' },
    })
    fireEvent.change(screen.getByLabelText('Max'), { target: { value: '' } })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: 'new_tg',
      maxUsername: '',
    })
  })

  it('нормализует новое имя Max, когда Telegram очищен', async () => {
    const user = userEvent.setup()
    const { save } = renderForm(PROFILE)

    fireEvent.change(screen.getByLabelText('Telegram'), {
      target: { value: '' },
    })
    fireEvent.change(screen.getByLabelText('Max'), {
      target: { value: 'New_Max' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: '',
      maxUsername: 'new_max',
    })
  })

  it('намеренно очищенное имя Telegram уходит пустой строкой, Max остаётся сохранённым', async () => {
    const user = userEvent.setup()
    const { save } = renderForm(PROFILE)
    const telegram = screen.getByLabelText('Telegram')

    fireEvent.change(telegram, { target: { value: '' } })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: '',
      maxUsername: null,
    })
    await screen.findByRole('status')
    expect(telegram).toHaveValue('')
  })

  it('намеренно очищенное имя Max уходит пустой строкой, Telegram остаётся сохранённым', async () => {
    const user = userEvent.setup()
    const { save } = renderForm(PROFILE)
    const max = screen.getByLabelText('Max')

    fireEvent.change(max, { target: { value: '' } })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: '',
    })
    await screen.findByRole('status')
    expect(max).toHaveValue('')
  })

  it('блокирует сохранение, если оба имени пусты, и объясняет почему', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: null,
      maxUsername: null,
    })

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('сохраняет профиль, когда заполнен только Telegram', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: null,
      maxUsername: null,
    })

    await user.type(screen.getByLabelText('Telegram'), 'tg_only')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: 'tg_only',
      maxUsername: null,
    })
  })

  it('сохраняет профиль, когда заполнен только Max', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: null,
      maxUsername: null,
    })

    await user.type(screen.getByLabelText('Max'), 'max_only')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: 'max_only',
    })
  })

  it('блокирует сохранение, если заполнены оба имени, и объясняет почему', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: null,
      maxUsername: null,
    })

    await user.type(screen.getByLabelText('Telegram'), 'both_tg')
    await user.type(screen.getByLabelText('Max'), 'both_max')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('блокирует правку другого поля, пока сохранены оба имени', async () => {
    const user = userEvent.setup()
    const { save } = renderForm(PROFILE)

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('блокирует очистку единственного сохранённого имени', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: 'only_tg',
      maxUsername: null,
    })

    fireEvent.change(screen.getByLabelText('Telegram'), { target: { value: '' } })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(save).not.toHaveBeenCalled()
  })

  it('нетронутое сохранённое имя считается заполненным при правке другого поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({
      ...PROFILE,
      telegramUsername: 'only_tg',
      maxUsername: null,
    })

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save).toHaveBeenCalledWith({
      firstName: 'Мария!',
      lastName: 'Кузнецова',
      phoneNumber: '+79991234567',
      avatarUrl: null,
      telegramUsername: null,
      maxUsername: null,
    })
  })

  it('показывает серверную ошибку Telegram у поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    save.mockRejectedValueOnce(
      new ApiError(
        400,
        { errorCodes: ['user.updateProfile.telegramUsername'] },
        'Invalid telegram username.'
      )
    )

    fireEvent.change(screen.getByLabelText('Telegram'), {
      target: { value: '@new_tg' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(TELEGRAM_USERNAME_INVALID_MESSAGE)
    ).toHaveAttribute('id', 'profile-telegram-username-error')
  })

  it('показывает серверную ошибку Max у поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm({ ...PROFILE, telegramUsername: null })

    save.mockRejectedValueOnce(
      new ApiError(
        400,
        { errorCodes: ['user.updateProfile.maxUsername'] },
        'Invalid max username.'
      )
    )

    fireEvent.change(screen.getByLabelText('Max'), {
      target: { value: '@new_max' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MAX_USERNAME_INVALID_MESSAGE)
    ).toHaveAttribute('id', 'profile-max-username-error')
  })

  it('показывает серверную ошибку об обязательном имени формой', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    save.mockRejectedValueOnce(
      new ApiError(
        400,
        { errorCodes: ['user.updateProfile.usernameRequired'] },
        'Exactly one messenger username is required.'
      )
    )

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toBeVisible()
    expect(
      screen.getAllByText(MESSENGER_USERNAMES_REQUIRED_MESSAGE)
    ).toHaveLength(1)
    expect(save).toHaveBeenCalledTimes(1)
  })

  it('показывает серверную ошибку имени у поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    save.mockRejectedValueOnce(
      new ApiError(
        400,
        { errorCodes: ['user.updateProfile.firstName'] },
        'Invalid first name.'
      )
    )

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(await screen.findByText('Введите имя.')).toBeVisible()
  })

  it('показывает серверную ошибку телефона у поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    save.mockRejectedValueOnce(
      new ApiError(
        400,
        { errorCodes: ['user.updateProfile.phoneNumber'] },
        'Invalid phone.'
      )
    )

    fireEvent.change(screen.getByLabelText('Телефон'), {
      target: { value: '+79991112233' },
    })
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(await screen.findByText(INVALID_PHONE)).toBeVisible()
  })

  it('показывает сетевую ошибку формой, а не у поля', async () => {
    const user = userEvent.setup()
    const { save } = renderForm()

    save.mockRejectedValueOnce(new ApiError(0, null, 'Network error'))

    await user.type(screen.getByLabelText('Имя'), '!')
    await user.click(screen.getByRole('button', { name: 'Сохранить' }))

    expect(
      await screen.findByText(
        'Нет связи с сервером. Проверьте подключение и повторите попытку.'
      )
    ).toBeVisible()
  })
})
