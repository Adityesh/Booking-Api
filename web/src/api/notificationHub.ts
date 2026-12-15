import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { getFreshAccessToken } from './client'

const HUB_URL = '/api/hubs/notifications'
// Must match NotificationHub.NotificationCreated in the API.
const NOTIFICATION_CREATED = 'notificationCreated'

// The first retry is immediate: the usual reason for a drop is the server closing the socket because its access token
// expired, and a fresh token fixes that. After the last step it keeps trying at that interval for as long as the user
// is signed in; SignalR's default policy gives up after four attempts.
const RETRY_DELAYS_MS = [0, 2_000, 10_000, 30_000]

function retryDelay(previousAttempts: number): number {
  const delay = RETRY_DELAYS_MS[Math.min(previousAttempts, RETRY_DELAYS_MS.length - 1)]
  // Up to 20% extra, so an API restart doesn't bring every browser back in the same instant.
  return delay * (1 + Math.random() * 0.2)
}

// Opens the hub connection and keeps it open until the returned function is called.
// `onChange` means "refetch": the push carries only an id, and it also runs after every gap in the connection, because
// the server doesn't store pushes for a client that is away.
export function connectNotificationHub(onChange: () => void): () => void {
  let stopped = false
  let startTimer: ReturnType<typeof setTimeout>

  const connection = new HubConnectionBuilder()
    .withUrl(HUB_URL, {
      // Asked again on every (re)connect, so a reconnect never reuses the token that just expired.
      accessTokenFactory: async () => (await getFreshAccessToken()) ?? '',
    })
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount }) => retryDelay(previousRetryCount),
    })
    // Dropped connections are expected and handled here; polling covers the time in between.
    .configureLogging(LogLevel.None)
    .build()

  connection.on(NOTIFICATION_CREATED, onChange)
  connection.onreconnected(onChange)
  // Automatic reconnect never gives up, so this runs only after stop() below, or when the server closes the connection
  // and tells the client not to reconnect.
  connection.onclose(() => scheduleStart(1))

  // withAutomaticReconnect only covers a connection that was open before. The first start() needs its own retry.
  function scheduleStart(previousAttempts: number) {
    if (stopped) return
    startTimer = setTimeout(async () => {
      try {
        await connection.start()
        if (previousAttempts > 0) onChange()
      } catch {
        scheduleStart(previousAttempts + 1)
      }
    }, retryDelay(previousAttempts))
  }

  // Even the first start goes through the timer: StrictMode mounts, unmounts and mounts again in development, and the
  // cleanup then cancels the first one before it opens anything.
  scheduleStart(0)

  return () => {
    stopped = true
    clearTimeout(startTimer)
    void connection.stop()
  }
}
