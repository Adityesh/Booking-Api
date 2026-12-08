import { QueryClientProvider, type QueryClient } from '@tanstack/react-query'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { createMemoryRouter, RouterProvider } from 'react-router'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { NotificationItem } from '@/api/notifications'
import { createAppQueryClient } from '@/api/queryClient'
import { server } from '@/test/server'
import { NotificationsPage } from './NotificationsPage'

vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }))

let queryClient: QueryClient

beforeEach(() => {
  queryClient = createAppQueryClient()
  vi.clearAllMocks()
})

function notification(overrides: Partial<NotificationItem> = {}): NotificationItem {
  return {
    id: 1,
    type: 'WaitlistEntryPromoted',
    message: 'A place became free',
    createdAt: '2026-12-01T09:00:00Z',
    readAt: null,
    ...overrides,
  }
}

// `count` defaults to the list length; set it higher to simulate more pages.
function useApi({ list = [] as NotificationItem[], count, unread = 0 }: { list?: NotificationItem[]; count?: number; unread?: number } = {}) {
  const api = { list, count, unread, listRequests: [] as URL[], readIds: [] as string[], readAllCalls: 0 }
  server.use(
    http.get('*/api/Notification/me/unread-count', () => HttpResponse.json({ count: api.unread })),
    http.get('*/api/Notification/me', ({ request }) => {
      const url = new URL(request.url)
      api.listRequests.push(url)
      return HttpResponse.json({
        page: Number(url.searchParams.get('Page')),
        pageSize: Number(url.searchParams.get('PageSize')),
        count: api.count ?? api.list.length,
        data: api.list,
      })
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

function renderAt(url: string) {
  const router = createMemoryRouter([{ path: '/notifications', element: <NotificationsPage /> }], {
    initialEntries: [url],
  })
  render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  )
  return router
}

const lastQuery = (api: { listRequests: URL[] }) => api.listRequests.at(-1)!.searchParams

describe('NotificationsPage URL state', () => {
  it('requests the first page of everything by default', async () => {
    const api = useApi({ list: [notification()] })
    renderAt('/notifications')

    await screen.findByText('A place became free')
    expect(lastQuery(api).get('UnreadOnly')).toBe('false')
    expect(lastQuery(api).get('Page')).toBe('1')
    expect(lastQuery(api).get('PageSize')).toBe('20')
  })

  it('turns ?unread=1&page=2&pageSize=50 into the API query', async () => {
    const api = useApi({ list: [notification()], count: 60 })
    renderAt('/notifications?unread=1&page=2&pageSize=50')

    await screen.findByText('A place became free')
    expect(lastQuery(api).get('UnreadOnly')).toBe('true')
    expect(lastQuery(api).get('Page')).toBe('2')
    expect(lastQuery(api).get('PageSize')).toBe('50')
    expect(screen.getByRole('link', { name: 'Unread' })).toHaveAttribute('aria-current', 'page')
  })

  it('switching tabs goes back to page 1 and keeps the page size', async () => {
    const api = useApi({ list: [notification()], count: 60 })
    const router = renderAt('/notifications?page=2&pageSize=50')
    await screen.findByText('A place became free')

    await userEvent.setup().click(screen.getByRole('link', { name: 'Unread' }))

    await waitFor(() => expect(router.state.location.search).toBe('?unread=1&pageSize=50'))
    await waitFor(() => expect(lastQuery(api).get('UnreadOnly')).toBe('true'))
    expect(lastQuery(api).get('Page')).toBe('1')
  })

  it('"Next" moves to the next page in the URL', async () => {
    useApi({ list: [notification()], count: 45 })
    const router = renderAt('/notifications')
    await screen.findByText('A place became free')

    await userEvent.setup().click(screen.getByRole('button', { name: 'Next' }))

    await waitFor(() => expect(router.state.location.search).toBe('?page=2'))
  })
})

describe('NotificationsPage contents', () => {
  it('shows unread rows with a mark-as-read button and read rows without one', async () => {
    useApi({
      list: [
        notification({ id: 2, message: 'Unread one' }),
        notification({ id: 1, message: 'Read one', readAt: '2026-12-01T10:00:00Z' }),
      ],
      unread: 1,
    })
    renderAt('/notifications')

    const unreadRow = (await screen.findByText('Unread one')).closest('li')!
    const readRow = screen.getByText('Read one').closest('li')!
    expect(within(unreadRow).getByText('(unread)')).toBeInTheDocument()
    expect(within(unreadRow).getByRole('button', { name: 'Mark as read' })).toBeEnabled()
    expect(within(readRow).queryByRole('button')).not.toBeInTheDocument()
    expect(within(readRow).getByText(/read /)).toBeInTheDocument()
  })

  it('says "no notifications yet" for an empty inbox', async () => {
    useApi()
    renderAt('/notifications')

    expect(await screen.findByText('You have no notifications yet.')).toBeInTheDocument()
  })

  it('says "all caught up" when the Unread filter is empty', async () => {
    useApi()
    renderAt('/notifications?unread=1')

    expect(await screen.findByText("You're all caught up.")).toBeInTheDocument()
  })

  it('offers a way back from a page past the end', async () => {
    useApi({ list: [], count: 3 })
    renderAt('/notifications?page=9')

    expect(await screen.findByRole('link', { name: 'Go to the first page' })).toHaveAttribute('href', '/notifications')
  })

  it('shows an error when the list fails to load', async () => {
    useApi()
    server.use(http.get('*/api/Notification/me', () => HttpResponse.json({ title: 'Bad' }, { status: 400 })))
    renderAt('/notifications')

    expect(await screen.findByRole('alert')).toBeInTheDocument()
  })
})

describe('NotificationsPage marking as read', () => {
  it('"Mark as read" posts for that row and refetches the list', async () => {
    const api = useApi({ list: [notification({ id: 42, message: 'Promoted' })], unread: 1 })
    renderAt('/notifications')
    const row = (await screen.findByText('Promoted')).closest('li')!

    api.list = [notification({ id: 42, message: 'Promoted', readAt: '2026-12-01T10:00:00Z' })]
    api.unread = 0
    await userEvent.setup().click(within(row).getByRole('button', { name: 'Mark as read' }))

    await waitFor(() => expect(api.readIds).toEqual(['42']))
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Mark as read' })).not.toBeInTheDocument())
    expect(api.listRequests).toHaveLength(2)
  })

  it('"Mark all as read" is disabled with nothing unread and posts read-all otherwise', async () => {
    const api = useApi({ list: [notification()], unread: 1 })
    renderAt('/notifications')
    const button = await screen.findByRole('button', { name: 'Mark all as read' })
    await waitFor(() => expect(button).toBeEnabled())

    api.unread = 0
    api.list = [notification({ readAt: '2026-12-01T10:00:00Z' })]
    await userEvent.setup().click(button)

    await waitFor(() => expect(api.readAllCalls).toBe(1))
    await waitFor(() => expect(button).toBeDisabled())
  })
})
