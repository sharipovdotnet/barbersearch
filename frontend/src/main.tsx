import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'
import { ProfileProvider } from '@/components/profile-provider'
import { SessionProvider } from '@/components/session-provider'
import { I18nProvider, readStoredLocale, setCurrentLocale, translate } from '@/i18n'

/**
 * Язык ставится до первого рендера: иначе у пользователя с сохранённым английским
 * на мгновение мелькают русские `<title>` и meta description из `index.html`.
 */
const initialLocale = readStoredLocale()
setCurrentLocale(initialLocale)
document.documentElement.lang = initialLocale
document.title = translate(
  initialLocale,
  'Klipp — онлайн-запись к мастерам по волосам'
)
document
  .querySelector('meta[name="description"]')
  ?.setAttribute(
    'content',
    translate(
      initialLocale,
      'Klipp — онлайн-запись к барберам, парикмахерам и колористам. Выберите город, дату и время — мастер подтвердит запись, без звонков и переписок.'
    )
  )

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <I18nProvider>
      <SessionProvider>
        <ProfileProvider>
          <App />
        </ProfileProvider>
      </SessionProvider>
    </I18nProvider>
  </StrictMode>,
)
