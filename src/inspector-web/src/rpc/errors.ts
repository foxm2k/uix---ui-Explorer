import { UixErrorCodes, type SelectorSyntaxErrorData, type UixErrorName } from '../generated/protocol.ts';

/**
 * Error codes raised by this client itself (never sent by the daemon). `RequestCancelled` is the code StreamJsonRpc
 * uses as well; the others lie outside the range JSON-RPC reserves (-32768 to -32000), so they cannot clash.
 */
export const ClientErrorCodes = {
  /** The request was aborted via its `AbortSignal` (same code StreamJsonRpc uses for cancelled requests). */
  RequestCancelled: -32800,
  /** No response within the client-side `timeoutMs`. */
  ClientTimeout: -31901,
  /** The connection ended before the response arrived, or there is no connection. */
  ConnectionClosed: -31902,
} as const;

export type ClientErrorName = keyof typeof ClientErrorCodes;

/** Standard JSON-RPC 2.0 codes that can come back from the server. */
export const JsonRpcErrorCodes = {
  ParseError: -32700,
  InvalidRequest: -32600,
  MethodNotFound: -32601,
  InternalError: -32603,
} as const;

export type ErrorName = UixErrorName | ClientErrorName | keyof typeof JsonRpcErrorCodes;

const namesByCode = new Map<number, ErrorName>();
for (const table of [JsonRpcErrorCodes, UixErrorCodes, ClientErrorCodes]) {
  for (const [name, code] of Object.entries(table)) {
    namesByCode.set(code, name as ErrorName);
  }
}

/** A JSON-RPC error response (or a client-side failure) with its protocol code. */
export class RpcError extends Error {
  readonly code: number;
  readonly data: unknown;
  readonly method: string | undefined;

  constructor(code: number, message: string, options?: { data?: unknown; method?: string; cause?: unknown }) {
    super(message, options?.cause === undefined ? undefined : { cause: options.cause });
    this.name = 'RpcError';
    this.code = code;
    this.data = options?.data;
    this.method = options?.method;
  }

  /** Symbolic name of {@link code}, e.g. `ElementStale`; `undefined` for unknown codes. */
  get codeName(): ErrorName | undefined {
    return namesByCode.get(this.code);
  }
}

/** True if `error` is an {@link RpcError} with the given symbolic code. */
export function isRpcError(error: unknown, name?: ErrorName): error is RpcError {
  return error instanceof RpcError && (name === undefined || error.codeName === name);
}

/** The `error.data` of a `SelectorSyntax` error, if `error` is one and the data has the documented shape. */
export function selectorSyntaxData(error: unknown): SelectorSyntaxErrorData | undefined {
  if (!isRpcError(error, 'SelectorSyntax') || typeof error.data !== 'object' || error.data === null) {
    return undefined;
  }
  const data = error.data as Record<string, unknown>;
  const { start, end, expected } = data;
  if (typeof start !== 'number' || typeof end !== 'number' || !Array.isArray(expected)) {
    return undefined;
  }
  return { start, end, expected: expected.filter((e): e is string => typeof e === 'string') };
}
