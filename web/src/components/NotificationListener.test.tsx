import { QueryClientProvider, type QueryClient } from '@tanstack/react-query'
import { render } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { connectNotificationHub } from '@/api/notificationHub'
import { createAppQueryClient } from '@/api/queryClient'
import { AuthContext, type AuthUser } from '@/auth/authContext'
import { NotificationListener } from './NotificationListener'

// The connection itself is tested in notificationHub.test.ts. Here: when it is opened and closed, and what a push
// refetches.
vi.mock('@/api/notificationHub', () => ({ connectNotificationHub: vi.fn() }))

const connect = vi.mocked(connectNotificationHub)
const disconnect = vi.fn()
let queryClient: QueryClient

beforeEach(() => {
  queryClient = createAppQueryClient()
  disconnect.mockReset()
  connect.mockReset().mockReturnValue(disconnect)
})

const user = (username: string, expiresAt = '2026-12-16T10:00:00Z'): AuthUser => ({ username, role: 'User', expiresAt })

function tree(current: AuthUser | null) {
  return (
    <QueryClientProvider client={queryClient}>
      <AuthContext
        value={{ isRestoring: false, user: current, lastSignOut: null, signIn: vi.fn(), signOut: vi.fn() }}
      >
        <NotificationListener />
      </AuthContext>
    </QueryClientProvider>
  )
}

describe('the connection follows the session', () => {
  it('stays closed while signed out, opens at sign-in and closes at sign-out', () => {
    const { rerender } = render(tree(null))
    expect(connect).not.toHaveBeenCalled()

    rerender(tree(user('alice')))
    expect(connect).toHaveBeenCalledOnce()
    expect(disconnect).not.toHaveBeenCalled()

    rerender(tree(null))
    expect(disconnect).toHaveBeenCalledOnce()
    expect(connect).toHaveBeenCalledOnce()
  })

  it('stays open through a token refresh, which replaces the user object', () => {
    const { rerender } = render(tree(user('alice')))

    rerender(tree(user('alice', '2026-12-16T10:15:00Z')))

    expect(connect).toHaveBeenCalledOnce()
    expect(disconnect).not.toHaveBeenCalled()
  })

  it('reconnects as the new user when the session changes hands', () => {
    const { rerender } = render(tree(user('alice')))

    rerender(tree(user('bob')))

    expect(disconnect).toHaveBeenCalledOnce()
    expect(connect).toHaveBeenCalledTimes(2)
  })
})

it('a push marks notifications, bookings and waitlist stale, and nothing else', () => {
  const affected = [
    ['notifications', 'unread-count'],
    ['notifications', 'list', { Page: 1 }],
    ['bookings', 'list', 'me', { Page: 1 }],
    ['bookings', 7],
    ['waitlist', 'me'],
  ]
  const unaffected = ['resources']
  for (const key of [...affected, unaffected]) queryClient.setQueryData(key, {})
  render(tree(user('alice')))

  const push = connect.mock.calls[0][0]
  push()

  const isStale = (key: unknown[]) => queryClient.getQueryState(key)?.isInvalidated
  expect(affected.map(isStale)).toEqual(affected.map(() => true))
  expect(isStale(unaffected)).toBe(false)
})
