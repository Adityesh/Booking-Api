import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { setAccessToken } from './client'
import { connectNotificationHub } from './notificationHub'

// SignalR itself is replaced by a fake connection: these tests are about our rules on top of it (when to start, retry,
// refetch and stop). The real client against the real hub is covered by NotificationHubTests in the backend suite.

type RetryPolicy = { nextRetryDelayInMilliseconds: (context: { previousRetryCount: number }) => number | null }

const hub = vi.hoisted(() => ({
  start: vi.fn<() => Promise<void>>(),
  stop: vi.fn<() => Promise<void>>(),
  url: '',
  accessTokenFactory: undefined as undefined | (() => Promise<string>),
  retryPolicy: undefined as unknown,
  handlers: {} as Record<string, () => void>,
  reconnected: () => {},
  closed: () => {},
}))

vi.mock('@microsoft/signalr', () => ({
  LogLevel: { None: 6 },
  HubConnectionBuilder: class {
    withUrl(url: string, options: { accessTokenFactory: () => Promise<string> }) {
      hub.url = url
      hub.accessTokenFactory = options.accessTokenFactory
      return this
    }
    withAutomaticReconnect(policy: unknown) {
      hub.retryPolicy = policy
      return this
    }
    configureLogging() {
      return this
    }
    build() {
      return {
        start: hub.start,
        stop: hub.stop,
        on: (name: string, handler: () => void) => (hub.handlers[name] = handler),
        onreconnected: (handler: () => void) => (hub.reconnected = handler),
        onclose: (handler: () => void) => (hub.closed = handler),
      }
    }
  },
}))

let disconnect: (() => void) | undefined

function connect() {
  const onChange = vi.fn()
  disconnect = connectNotificationHub(onChange)
  return onChange
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.spyOn(Math, 'random').mockReturnValue(0) // no jitter, so the delays below are exact
  hub.start.mockReset().mockResolvedValue()
  hub.stop.mockReset().mockResolvedValue()
  hub.handlers = {}
})

afterEach(() => {
  disconnect?.()
  disconnect = undefined
  setAccessToken(null)
  vi.useRealTimers()
})

describe('connecting', () => {
  it('opens one connection to the hub, without a refetch: the page has only just loaded its data', async () => {
    const onChange = connect()
    await vi.advanceTimersByTimeAsync(0)

    expect(hub.url).toBe('/api/hubs/notifications')
    expect(hub.start).toHaveBeenCalledOnce()
    expect(onChange).not.toHaveBeenCalled()
  })

  it('opens nothing when it is stopped straight away (StrictMode mounts twice)', async () => {
    connect()
    disconnect!()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(hub.start).not.toHaveBeenCalled()
  })

  it('asks for the current token on every connect, not the one it started with', async () => {
    setAccessToken('first')
    connect()
    await expect(hub.accessTokenFactory!()).resolves.toBe('first')

    setAccessToken('second')
    await expect(hub.accessTokenFactory!()).resolves.toBe('second')
  })
})

describe('refetching', () => {
  it('runs on a push', async () => {
    const onChange = connect()
    await vi.advanceTimersByTimeAsync(0)

    hub.handlers.notificationCreated()

    expect(onChange).toHaveBeenCalledOnce()
  })

  it('runs after a reconnect, because pushes sent in between are lost', async () => {
    const onChange = connect()
    await vi.advanceTimersByTimeAsync(0)

    hub.reconnected()

    expect(onChange).toHaveBeenCalledOnce()
  })
})

describe('retrying', () => {
  it('keeps trying when the first connect fails, and refetches once it gets through', async () => {
    hub.start.mockRejectedValueOnce(new Error('down')).mockRejectedValueOnce(new Error('down'))
    const onChange = connect()

    await vi.advanceTimersByTimeAsync(0)
    expect(hub.start).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1_999)
    expect(hub.start).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(hub.start).toHaveBeenCalledTimes(2)
    expect(onChange).not.toHaveBeenCalled()

    await vi.advanceTimersByTimeAsync(10_000)
    expect(hub.start).toHaveBeenCalledTimes(3)
    expect(onChange).toHaveBeenCalledOnce()
  })

  it('never gives up on a dropped connection: at once, then slower, then every 30 s', () => {
    connect()
    const policy = hub.retryPolicy as RetryPolicy

    const delays = [0, 1, 2, 3, 4, 500].map((previousRetryCount) =>
      policy.nextRetryDelayInMilliseconds({ previousRetryCount }),
    )

    expect(delays).toEqual([0, 2_000, 10_000, 30_000, 30_000, 30_000])
  })

  it('starts again when the server closes the connection for good', async () => {
    const onChange = connect()
    await vi.advanceTimersByTimeAsync(0)

    hub.closed()
    await vi.advanceTimersByTimeAsync(2_000)

    expect(hub.start).toHaveBeenCalledTimes(2)
    expect(onChange).toHaveBeenCalledOnce()
  })
})

describe('stopping', () => {
  it('closes the connection and does not reopen it when the close event follows', async () => {
    connect()
    await vi.advanceTimersByTimeAsync(0)

    disconnect!()
    hub.closed()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(hub.stop).toHaveBeenCalledOnce()
    expect(hub.start).toHaveBeenCalledOnce()
  })

  it('cancels a pending retry', async () => {
    hub.start.mockRejectedValue(new Error('down'))
    connect()
    await vi.advanceTimersByTimeAsync(0)

    disconnect!()
    await vi.advanceTimersByTimeAsync(60_000)

    expect(hub.start).toHaveBeenCalledOnce()
  })
})
