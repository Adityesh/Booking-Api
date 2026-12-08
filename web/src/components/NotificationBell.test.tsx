import { QueryClientProvider, type QueryClient } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { NotificationItem } from '@/api/notifications'
import { unreadNotificationCountQuery } from '@/api/queries'
import { createAppQueryClient } from '@/api/queryClient'
import { server } from '@/test/server'
import { NotificationBell } from './NotificationBell'

vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }))

let queryClient: QueryClient

beforeEach(() => {
  queryClient = createAppQueryClient()
  vi.clearAllMocks()
})

function notification(overrides: Partial<NotificationItem> = {}): NotificationItem {
  return {
    id: 1,
    type: 'BookingCancelledByAdmin',
    message: 'Your booking of Room A was cancelled by an administrator.',
    createdAt: '2026-12-01T09:00:00Z',
    readAt: null,
    ...overrides,
  }
}

function page(data: NotificationItem[]) {
  return { page: 1, pageSize: 8, count: data.length, data }
}

// The count is mutable so a test can change what the next poll returns; `requests` records what the bell asked for.
function useApi({ count = 0, list = [] as NotificationItem[] } = {}) {
  const api = { count, list, listRequests: [] as URL[], readIds: [] as string[], readAllCalls: 0 }
  server.use(
    http.get('*/api/Notification/me/unread-count', () => HttpResponse.json({ count: api.count })),
    http.get('*/api/Notification/me', ({ request }) => {
      api.listRequests.push(new URL(request.url))
      return HttpResponse.json(page(api.list))
    }),
    http.post('*/api/Notification/:id/read', ({ params }) => {
      api.readIds.push(String(params.id))
      return new HttpResponse(null, { status: 204 })
    }),
    http.post('*/api/Notification/read-all', () => {
      api.readAllCalls++
      return new HttpResponse(null, { status: 204 })
    }),
  )
  return api
}

function renderBell() {
  // A router because the dropdown has a <Link> to /notifications.
  const router = createMemoryRouter([{ path: '/', element: <NotificationBell /> }])
  return render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
}

async function openBell() {
  const user = userEvent.setup()
  await user.click(screen.getByRole('button', { name: /^Notifications/ }))
  await screen.findByRole('menu')
  return user
}

describe('NotificationBell badge', () => {
  it('shows no badge and a plain label when nothing is unread', async () => {
    useApi({ count: 0 })
    renderBell()

    // Wait for the count to load, then check nothing appeared.
    await waitFor(() => expect(queryClient.getQueryData(unreadNotificationCountQuery().queryKey)).toEqual({ count: 0 }))
    const button = screen.getByRole('button', { name: 'Notifications' })
    expect(button).toHaveTextContent('')
  })

  it('shows the unread count in the badge and in the accessible name', async () => {
    useApi({ count: 3 })
    renderBell()

    const button = await screen.findByRole('button', { name: 'Notifications, 3 unread' })
    expect(button).toHaveTextContent('3')
  })

  it('caps the badge at 99+ but keeps the real number in the label', async () => {
    useApi({ count: 150 })
    renderBell()

    const button = await screen.findByRole('button', { name: 'Notifications, 150 unread' })
    expect(button).toHaveTextContent('99+')
  })
})

describe('NotificationBell dropdown', () => {
  it('does not fetch the list until the menu is opened, then asks for the newest page', async () => {
    const api = useApi({ count: 1, list: [notification()] })
    renderBell()
    await screen.findByRole('button', { name: 'Notifications, 1 unread' })

    expect(api.listRequests).toHaveLength(0)

    await openBell()

    expect(await screen.findByRole('menuitem', { name: /^Unread: Your booking of Room A/ })).toBeInTheDocument()
    expect(api.listRequests).toHaveLength(1)
    expect(api.listRequests[0].searchParams.get('Page')).toBe('1')
    expect(api.listRequests[0].searchParams.get('PageSize')).toBe('8')
  })

  it('marks read and unread notifications differently', async () => {
    useApi({
      count: 1,
      list: [
        notification({ id: 2, message: 'New one' }),
        notification({ id: 1, message: 'Old one', readAt: '2026-12-01T10:00:00Z' }),
      ],
    })
    renderBell()
    await openBell()

    expect(await screen.findByRole('menuitem', { name: 'Unread: New one' })).toBeInTheDocument()
    expect(screen.getByRole('menuitem', { name: 'Old one' })).toBeInTheDocument()
  })

  it('says so when there are no notifications', async () => {
    useApi({ count: 0, list: [] })
    renderBell()
    await openBell()

    expect(await screen.findByText('You have no notifications yet.')).toBeInTheDocument()
  })

  it('shows an error inside the menu when the list fails to load', async () => {
    useApi({ count: 1 })
    server.use(http.get('*/api/Notification/me', () => HttpResponse.json({ title: 'Bad' }, { status: 400 })))
    renderBell()
    await openBell()

    expect(await screen.findByRole('alert')).toBeInTheDocument()
  })

  it('links to the full notifications page', async () => {
    useApi({ count: 0 })
    renderBell()
    await openBell()

    expect(screen.getByRole('menuitem', { name: 'View all notifications' })).toHaveAttribute('href', '/notifications')
  })
})

describe('NotificationBell marking as read', () => {
  it('marks an unread notification read on click, keeps the menu open and refetches the count', async () => {
    const api = useApi({ count: 1, list: [notification({ id: 42, message: 'Promoted!' })] })
    renderBell()
    const user = await openBell()
    const item = await screen.findByRole('menuitem', { name: 'Unread: Promoted!' })

    // The server's state after the POST, which the refetch should pick up.
    api.count = 0
    api.list = [notification({ id: 42, message: 'Promoted!', readAt: '2026-12-01T10:00:00Z' })]
    await user.click(item)

    await waitFor(() => expect(api.readIds).toEqual(['42']))
    expect(screen.getByRole('menu')).toBeInTheDocument()
    expect(await screen.findByRole('menuitem', { name: 'Promoted!' })).toBeInTheDocument()
    // The open (modal) menu sets aria-hidden on everything outside it, the trigger included.
    expect(await screen.findByRole('button', { name: 'Notifications', hidden: true })).toBeInTheDocument()
  })

  it('sends nothing when an already-read notification is clicked', async () => {
    const api = useApi({ count: 0, list: [notification({ id: 7, message: 'Seen', readAt: '2026-12-01T10:00:00Z' })] })
    renderBell()
    const user = await openBell()

    await user.click(await screen.findByRole('menuitem', { name: 'Seen' }))

    expect(screen.getByRole('menu')).toBeInTheDocument()
    expect(api.readIds).toEqual([])
  })

  it('disables "Mark all as read" when nothing is unread', async () => {
    useApi({ count: 0 })
    renderBell()
    await waitFor(() => expect(queryClient.getQueryData(unreadNotificationCountQuery().queryKey)).toEqual({ count: 0 }))
    await openBell()

    expect(screen.getByRole('button', { name: 'Mark all as read' })).toBeDisabled()
  })

  it('"Mark all as read" posts read-all and refetches the count and the list', async () => {
    const api = useApi({ count: 2, list: [notification({ id: 1, message: 'A' }), notification({ id: 2, message: 'B' })] })
    renderBell()
    await screen.findByRole('button', { name: 'Notifications, 2 unread' })
    const user = await openBell()
    await screen.findByRole('menuitem', { name: 'Unread: A' })

    api.count = 0
    api.list = api.list.map((n) => ({ ...n, readAt: '2026-12-01T10:00:00Z' }))
    await user.click(screen.getByRole('button', { name: 'Mark all as read' }))

    await waitFor(() => expect(api.readAllCalls).toBe(1))
    expect(await screen.findByRole('menuitem', { name: 'A' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Mark all as read' })).toBeDisabled()
    expect(api.listRequests).toHaveLength(2)
  })
})

describe('NotificationBell refreshing other data', () => {
  const bookingsKey = ['bookings', 'list', 'me', { Page: 1 }]
  const waitlistKey = ['waitlist', 'me']

  // Cached data from other pages, standing in for an open My bookings / My waitlist.
  function seedOtherPages() {
    queryClient.setQueryData(bookingsKey, { data: [] })
    queryClient.setQueryData(waitlistKey, [])
  }

  const invalidated = (key: unknown[]) => queryClient.getQueryState(key)?.isInvalidated

  async function pollCount() {
    await queryClient.refetchQueries({ queryKey: unreadNotificationCountQuery().queryKey })
  }

  it('does not treat the first load as new notifications', async () => {
    useApi({ count: 2 })
    seedOtherPages()
    renderBell()

    await screen.findByRole('button', { name: 'Notifications, 2 unread' })

    expect(invalidated(bookingsKey)).toBe(false)
    expect(invalidated(waitlistKey)).toBe(false)
  })

  it('refetches bookings and waitlist when the polled count goes up', async () => {
    const api = useApi({ count: 1 })
    seedOtherPages()
    renderBell()
    await screen.findByRole('button', { name: 'Notifications, 1 unread' })

    api.count = 2
    await pollCount()

    await screen.findByRole('button', { name: 'Notifications, 2 unread' })
    await waitFor(() => expect(invalidated(bookingsKey)).toBe(true))
    expect(invalidated(waitlistKey)).toBe(true)
  })

  it('leaves bookings and waitlist alone when the count goes down (the user read something)', async () => {
    const api = useApi({ count: 2 })
    seedOtherPages()
    renderBell()
    await screen.findByRole('button', { name: 'Notifications, 2 unread' })

    api.count = 1
    await pollCount()

    await screen.findByRole('button', { name: 'Notifications, 1 unread' })
    expect(invalidated(bookingsKey)).toBe(false)
    expect(invalidated(waitlistKey)).toBe(false)
  })
})
