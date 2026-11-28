/** Callbacks of one transport connection. */
export interface TransportEvents {
  /** One incoming JSON-RPC message (a single NDJSON line without the newline). */
  message(line: string): void;
  /** The connection ended (daemon gone, shell closed the pipe, socket closed). Called at most once per connection. */
  close(reason: string): void;
}

export interface ConnectOptions {
  /** Let the shell start the daemon if none is running (initial connect and manual reconnect; not for background retries). */
  autoStart: boolean;
}

/**
 * A line-oriented link to the daemon. The shell relays the lines unchanged to the daemon pipe, so the page speaks
 * JSON-RPC itself. One transport object can be connected again after a close (reconnect).
 */
export interface Transport {
  /** Human-readable kind for the status display, e.g. `WebView2 bridge`. */
  readonly kind: string;
  /** Set by transports that know it: the shell started the daemon for the current connection. */
  readonly daemonStarted?: boolean;
  /** Process ids of the hosting shell and its WebView2 (empty when unknown, e.g. in a normal browser). */
  readonly hostProcessIds?: readonly number[];
  /** Asks the hosting window to come to the front (no-op where there is no host window). */
  activateHost?(): void;
  /**
   * Resolves once messages can be sent; rejects with a readable `Error` otherwise. The WebView2 bridge resolves after the
   * daemon pipe is connected; the dev WebSocket resolves on open and the shell connects the pipe right after (a failure
   * then arrives as `close`). Either way, the first request (`system.hello`) confirms the daemon.
   */
  connect(events: TransportEvents, options: ConnectOptions): Promise<void>;
  /** Sends one JSON-RPC message. Throws if not connected. */
  send(line: string): void;
  /** Closes the current connection (no `close` event for an intentional close). */
  disconnect(): void;
}
