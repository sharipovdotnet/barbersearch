import { act, renderHook, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { beforeEach, describe, expect, it } from 'vitest'

import {
  resetSupportUnreadStore,
  useSupportUnread,
} from '@/hooks/use-support-unread'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const USER_ID = '11111111-1111-4111-8111-111111111111'

let visibility: DocumentVisibilityState = 'visible'

Object.defineProperty(document, 'visibilityState', {
  configurable: true,
  get: () => visibility,
})

beforeEach(() => {
  visibility = 'visible'
  resetSupportUnreadStore()
})

describe('useSupportUnread', () => {
  it('читает лёгкий счётчик непрочитанных при монтировании', async () => {
    const urls: string[] = []

    server.use(
      http.get('/api/v1/support/unread-count', ({ request }) => {
        urls.push(request.url)

        return HttpResponse.json({ unreadCount: 3 })
      })
    )

    const { result } = renderHook(() => useSupportUnread(USER_ID))

    expect(result.current.count).toBeNull()

    await waitFor(() => {
      expect(result.current.count).toBe(3)
    })

    expect(urls).toHaveLength(1)
    expect(new URL(urls[0]).pathname).toBe('/api/v1/support/unread-count')
  })

  it('обновляет счётчик при возврате в окно и на вкладку', async () => {
    let count = 3

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: count })
      )
    )

    const { result } = renderHook(() => useSupportUnread(USER_ID))

    await waitFor(() => {
      expect(result.current.count).toBe(3)
    })

    count = 5

    act(() => {
      window.dispatchEvent(new Event('focus'))
    })

    await waitFor(() => {
      expect(result.current.count).toBe(5)
    })

    count = 7

    act(() => {
      document.dispatchEvent(new Event('visibilitychange'))
    })

    await waitFor(() => {
      expect(result.current.count).toBe(7)
    })
  })

  it('обновляет счётчик по явному refresh (после прочтения)', async () => {
    let count = 2

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: count })
      )
    )

    const { result } = renderHook(() => useSupportUnread(USER_ID))

    await waitFor(() => {
      expect(result.current.count).toBe(2)
    })

    count = 0

    act(() => {
      result.current.refresh()
    })

    await waitFor(() => {
      expect(result.current.count).toBe(0)
    })
  })

  it('молча скрывает счётчик при ошибке сервера', async () => {
    let calls = 0

    server.use(
      http.get('/api/v1/support/unread-count', () => {
        calls += 1

        return HttpResponse.json(problemDetails(500), { status: 500 })
      })
    )

    const { result } = renderHook(() => useSupportUnread(USER_ID))

    await waitFor(() => {
      expect(calls).toBe(1)
    })

    expect(result.current.count).toBeNull()
  })

  it('молча скрывает счётчик при 401', async () => {
    let calls = 0

    server.use(
      http.get('/api/v1/support/unread-count', () => {
        calls += 1

        return HttpResponse.json(
          problemDetails(401, { errorCodes: ['auth.required'] }),
          { status: 401 }
        )
      })
    )

    const { result } = renderHook(() => useSupportUnread(USER_ID))

    await waitFor(() => {
      expect(calls).toBe(1)
    })

    expect(result.current.count).toBeNull()
  })

  it('после смены пользователя не показывает чужой счётчик', async () => {
    const OTHER_USER = '99999999-9999-4999-8999-999999999999'

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 4 })
      )
    )

    const { result, rerender } = renderHook(
      ({ userId }: { userId: string }) => useSupportUnread(userId),
      { initialProps: { userId: USER_ID } }
    )

    await waitFor(() => {
      expect(result.current.count).toBe(4)
    })

    server.use(
      http.get('/api/v1/support/unread-count', () =>
        HttpResponse.json({ unreadCount: 1 })
      )
    )

    rerender({ userId: OTHER_USER })

    expect(result.current.count).toBeNull()

    await waitFor(() => {
      expect(result.current.count).toBe(1)
    })
  })
})
