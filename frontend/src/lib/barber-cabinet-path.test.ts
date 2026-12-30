import { describe, expect, it } from 'vitest'

import {
  BARBER_CABINET_PATH,
  BARBER_IMPORT_PATH,
  BARBER_NOTIFICATIONS_PATH,
  BARBER_ONBOARDING_PATH,
  BARBER_PROFILE_PATH,
  BARBER_SALONS_PATH,
  BARBER_SCHEDULE_PATH,
  BARBER_STATISTICS_PATH,
  BARBER_SUPPORT_PATH,
  isBarberCabinetPath,
  isBarberImportPath,
  isBarberNotificationsPath,
  isBarberOnboardingPath,
  isBarberProfilePath,
  isBarberSalonsPath,
  isBarberSchedulePath,
  isBarberStatisticsPath,
  isBarberSupportPath,
} from '@/lib/barber-cabinet-path'

describe('адреса кабинета барбера', () => {
  it('не меняет прежние разделы и адреса-шаги', () => {
    expect(BARBER_CABINET_PATH).toBe('/barber')
    expect(BARBER_SCHEDULE_PATH).toBe('/barber/schedule')
    expect(BARBER_SALONS_PATH).toBe('/barber/salons')
    expect(BARBER_ONBOARDING_PATH).toBe('/barber/onboarding')
    expect(BARBER_IMPORT_PATH).toBe('/barber/import')
  })

  it('уведомления — отдельный адрес, а не четвёртый раздел навигации', () => {
    expect(BARBER_NOTIFICATIONS_PATH).toBe('/barber/notifications')
    expect(isBarberNotificationsPath('/barber/notifications')).toBe(true)
    expect(isBarberNotificationsPath('/barber/notifications/')).toBe(false)
    expect(isBarberNotificationsPath('/barber')).toBe(false)
    expect(isBarberNotificationsPath('/barber/notifications/42')).toBe(false)
  })

  it('профиль — отдельный адрес, а не общий предикат кабинета', () => {
    expect(BARBER_PROFILE_PATH).toBe('/barber/profile')
    expect(isBarberProfilePath('/barber/profile')).toBe(true)
    expect(isBarberProfilePath('/barber/profile/')).toBe(false)
    expect(isBarberProfilePath('/barber/profile/x')).toBe(false)
    expect(isBarberProfilePath('/barber/profile/42')).toBe(false)
    expect(isBarberProfilePath('/barber')).toBe(false)
  })

  it('общий предикат кабинета по-прежнему знает только два раздела', () => {
    expect(isBarberCabinetPath('/barber')).toBe(true)
    expect(isBarberCabinetPath('/barber/schedule')).toBe(true)
    expect(isBarberCabinetPath('/barber/notifications')).toBe(false)
    expect(isBarberCabinetPath('/barber/salons')).toBe(false)
    expect(isBarberCabinetPath('/barber/profile')).toBe(false)
    expect(isBarberCabinetPath('/barber/statistics')).toBe(false)
    expect(isBarberCabinetPath('/barber/support')).toBe(false)
  })

  it('статистика — пятый раздел с точным адресом', () => {
    expect(BARBER_STATISTICS_PATH).toBe('/barber/statistics')
    expect(isBarberStatisticsPath('/barber/statistics')).toBe(true)
    expect(isBarberStatisticsPath('/barber/statistics/x')).toBe(false)
    expect(isBarberStatisticsPath('/barber/statistics2')).toBe(false)
    expect(isBarberStatisticsPath('/barber')).toBe(false)
  })

  it('поддержка — шестой раздел с точным адресом', () => {
    expect(BARBER_SUPPORT_PATH).toBe('/barber/support')
    expect(isBarberSupportPath('/barber/support')).toBe(true)
    expect(isBarberSupportPath('/barber/support/')).toBe(false)
    expect(isBarberSupportPath('/barber/support/x')).toBe(false)
    expect(isBarberSupportPath('/barber/support2')).toBe(false)
    expect(isBarberSupportPath('/barber')).toBe(false)
  })

  it('остальные предикаты не перехватывают профиль', () => {
    expect(isBarberSchedulePath('/barber/profile')).toBe(false)
    expect(isBarberSalonsPath('/barber/profile')).toBe(false)
    expect(isBarberOnboardingPath('/barber/profile')).toBe(false)
    expect(isBarberImportPath('/barber/profile')).toBe(false)
    expect(isBarberNotificationsPath('/barber/profile')).toBe(false)
    expect(isBarberSupportPath('/barber/profile')).toBe(false)
  })

  it('остальные предикаты не перехватывают уведомления', () => {
    expect(isBarberSchedulePath('/barber/notifications')).toBe(false)
    expect(isBarberSalonsPath('/barber/notifications')).toBe(false)
    expect(isBarberOnboardingPath('/barber/notifications')).toBe(false)
    expect(isBarberImportPath('/barber/notifications')).toBe(false)
    expect(isBarberSupportPath('/barber/notifications')).toBe(false)
  })
})
