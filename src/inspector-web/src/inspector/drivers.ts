import type { DriverStatus, HelloResult } from '../generated/protocol.ts';

/** `driverStatus` of `system.hello` (SPEC-PHASE3 §9); a daemon before Phase 3 lists only its ready drivers in `drivers`. */
export function driverStatusesOf(hello: Pick<HelloResult, 'drivers' | 'driverStatus'>): readonly DriverStatus[] {
  return hello.driverStatus ?? hello.drivers.map((tech): DriverStatus => ({ tech, state: 'ready' }));
}

/**
 * What the user can do about a driver beyond the daemon's reason (S29b): the browser extension (`web`) needs `uix ext install`
 * and the extension in the browser while it is not connected, and – once ready – a site permission per site in its popup.
 */
export function driverHint(status: DriverStatus): string | undefined {
  if (status.tech !== 'web') {
    return undefined;
  }

  switch (status.state) {
    case 'ready':
      return 'Pages of sites without access stay empty: allow the site in the Uix extension popup (“this site” or “all sites”).';
    case 'unavailable':
      return 'Install the Uix extension in Edge/Chrome and register its native host with `uix ext install`; `uix ext status` shows what is missing.';
    default:
      return undefined;
  }
}
