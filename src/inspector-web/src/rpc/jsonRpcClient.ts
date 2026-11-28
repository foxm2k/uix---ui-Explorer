import { ClientErrorCodes, JsonRpcErrorCodes, RpcError } from './errors.ts';

/** Shape of a request method map: `{ 'method.name': { params; result } }` (see `UixMethodMap`). */
export type MethodMapShape<M> = { [K in keyof M]: { params: unknown; result: unknown } };

export type ParamsOf<M extends MethodMapShape<M>, K extends keyof M> = M[K]['params'];
export type ResultOf<M extends MethodMapShape<M>, K extends keyof M> = M[K]['result'];

export interface RequestOptions {
  /** Aborting sends `$/cancelRequest` to the server and rejects with `RequestCancelled` right away. */
  signal?: AbortSignal;
  /** Client-side deadline; on expiry the request is cancelled like an abort and rejects with `ClientTimeout`. */
  timeoutMs?: number;
}

/** Problems with incoming messages that are not tied to a pending request (malformed JSON, unknown ids, …). */
export type ProtocolProblemHandler = (problem: string) => void;

interface PendingRequest {
  readonly method: string;
  resolve(result: unknown): void;
  reject(error: RpcError): void;
  cleanup(): void;
}

type NotificationHandler = (params: unknown) => void;

/** The StreamJsonRpc cancellation notification (LSP convention). */
export const CANCEL_METHOD = '$/cancelRequest';

/**
 * Typed JSON-RPC 2.0 client over a line transport (one JSON message per string, no newlines).
 * Transport-agnostic: the owner feeds incoming lines into {@link handleMessage} and calls {@link handleClose}
 * when the connection ends; outgoing lines go to the `send` function.
 */
export class JsonRpcClient<M extends MethodMapShape<M>, N extends { [K in keyof N]: unknown }> {
  private readonly pending = new Map<number, PendingRequest>();
  private readonly handlers = new Map<string, Set<NotificationHandler>>();
  private nextId = 1;
  private closedReason: string | undefined;
  private readonly sendLine: (line: string) => void;
  private readonly onProblem: ProtocolProblemHandler;

  constructor(sendLine: (line: string) => void, onProblem: ProtocolProblemHandler = () => undefined) {
    this.sendLine = sendLine;
    this.onProblem = onProblem;
  }

  /** Number of requests still waiting for a response. */
  get pendingCount(): number {
    return this.pending.size;
  }

  get isClosed(): boolean {
    return this.closedReason !== undefined;
  }

  request<K extends keyof M & string>(method: K, params: ParamsOf<M, K>, options: RequestOptions = {}): Promise<ResultOf<M, K>> {
    if (this.closedReason !== undefined) {
      return Promise.reject(new RpcError(ClientErrorCodes.ConnectionClosed, `Connection closed: ${this.closedReason}`, { method }));
    }
    const { signal, timeoutMs } = options;
    if (signal?.aborted) {
      return Promise.reject(new RpcError(ClientErrorCodes.RequestCancelled, 'Request cancelled', { method, cause: signal.reason }));
    }

    const id = this.nextId++;
    return new Promise<ResultOf<M, K>>((resolve, reject) => {
      let timer: ReturnType<typeof setTimeout> | undefined;
      const onAbort = (): void => {
        this.cancel(id, new RpcError(ClientErrorCodes.RequestCancelled, 'Request cancelled', { method, cause: signal?.reason }));
      };
      const entry: PendingRequest = {
        method,
        resolve: (result) => {
          resolve(result);
        },
        reject,
        cleanup: () => {
          if (timer !== undefined) {
            clearTimeout(timer);
          }
          signal?.removeEventListener('abort', onAbort);
        },
      };
      this.pending.set(id, entry);
      signal?.addEventListener('abort', onAbort, { once: true });
      if (timeoutMs !== undefined && timeoutMs > 0) {
        timer = setTimeout(() => {
          this.cancel(id, new RpcError(ClientErrorCodes.ClientTimeout, `No response to ${method} within ${timeoutMs} ms`, { method }));
        }, timeoutMs);
      }

      try {
        this.sendLine(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
      } catch (error) {
        this.settle(id, (p) => {
          p.reject(new RpcError(ClientErrorCodes.ConnectionClosed, `Sending ${method} failed`, { method, cause: error }));
        });
      }
    });
  }

  /** Subscribes to a server notification; returns the unsubscribe function. */
  onNotification<K extends keyof N & string>(method: K, handler: (params: N[K]) => void): () => void {
    let set = this.handlers.get(method);
    if (!set) {
      set = new Set();
      this.handlers.set(method, set);
    }
    const wrapped = handler as NotificationHandler;
    set.add(wrapped);
    return () => {
      set.delete(wrapped);
    };
  }

  /** Feeds one incoming line (one JSON-RPC message) into the client. */
  handleMessage(line: string): void {
    let message: unknown;
    try {
      message = JSON.parse(line);
    } catch {
      this.onProblem(`Ignoring a message that is not JSON: ${truncate(line)}`);
      return;
    }
    if (!isObject(message) || message.jsonrpc !== '2.0') {
      this.onProblem(`Ignoring a message that is not a JSON-RPC 2.0 object: ${truncate(line)}`);
      return;
    }

    const hasId = 'id' in message && message.id !== null && message.id !== undefined;
    if (typeof message.method === 'string') {
      if (hasId) {
        // The daemon does not call methods on its clients; answer properly so the server does not wait.
        this.sendLine(
          JSON.stringify({
            jsonrpc: '2.0',
            id: message.id,
            error: { code: JsonRpcErrorCodes.MethodNotFound, message: `The client does not implement '${message.method}'` },
          }),
        );
        return;
      }
      this.dispatchNotification(message.method, message.params);
      return;
    }

    if (typeof message.id !== 'number') {
      this.onProblem(`Ignoring a response without a numeric id: ${truncate(line)}`);
      return;
    }
    const id = message.id;
    if (!this.pending.has(id)) {
      // Typical after a cancellation or client-side timeout: the late answer is dropped.
      return;
    }

    if ('error' in message && message.error !== undefined) {
      const error = message.error;
      const code = isObject(error) && typeof error.code === 'number' ? error.code : JsonRpcErrorCodes.InternalError;
      const text = isObject(error) && typeof error.message === 'string' ? error.message : 'Unknown error';
      const data = isObject(error) ? error.data : undefined;
      this.settle(id, (p) => {
        p.reject(new RpcError(code, text, { data, method: p.method }));
      });
      return;
    }
    if (!('result' in message)) {
      this.settle(id, (p) => {
        p.reject(new RpcError(JsonRpcErrorCodes.InvalidRequest, 'Response has neither result nor error', { method: p.method }));
      });
      return;
    }
    const result = message.result;
    this.settle(id, (p) => {
      p.resolve(result);
    });
  }

  /** The connection ended: every pending and future request fails with `ConnectionClosed`. */
  handleClose(reason: string): void {
    if (this.closedReason !== undefined) {
      return;
    }
    this.closedReason = reason;
    for (const id of [...this.pending.keys()]) {
      this.settle(id, (p) => {
        p.reject(new RpcError(ClientErrorCodes.ConnectionClosed, `Connection closed: ${reason}`, { method: p.method }));
      });
    }
  }

  private cancel(id: number, error: RpcError): void {
    if (!this.pending.has(id)) {
      return;
    }
    this.settle(id, (p) => {
      p.reject(error);
    });
    if (this.closedReason === undefined) {
      try {
        this.sendLine(JSON.stringify({ jsonrpc: '2.0', method: CANCEL_METHOD, params: { id } }));
      } catch {
        // The connection is going away; nothing left to cancel.
      }
    }
  }

  private settle(id: number, action: (pending: PendingRequest) => void): void {
    const entry = this.pending.get(id);
    if (!entry) {
      return;
    }
    this.pending.delete(id);
    entry.cleanup();
    action(entry);
  }

  private dispatchNotification(method: string, params: unknown): void {
    const set = this.handlers.get(method);
    if (!set || set.size === 0) {
      return;
    }
    for (const handler of [...set]) {
      try {
        handler(params);
      } catch (error) {
        this.onProblem(`Handler for ${method} threw: ${error instanceof Error ? error.message : String(error)}`);
      }
    }
  }
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function truncate(text: string): string {
  return text.length > 200 ? `${text.slice(0, 200)}…` : text;
}
