import type { DriverStatus, HelloResult } from '../generated/protocol.ts';

/** `driverStatus` of `system.hello` (SPEC-PHASE3 §9); a daemon before Phase 3 lists only its ready drivers in `drivers`. */
export function driverStatusesOf(hello: Pick<HelloResult, 'drivers' | 'driverStatus'>): readonly DriverStatus[] {
  return hello.driverStatus ?? hello.drivers.map((tech): DriverStatus => ({ tech, state: 'ready' }));
}

/**
 * What the user can do about a driver beyond the daemon's reason (S29b): the browser extension (`web`) needs `uix ext install`
 * and the extension in the browser while it is not connected, and – once ready – a site permission per site in its popup. SAP
 * GUI (`sap`, S30) is used only on request; its first access may make SAP GUI ask the user.
 */
export function driverHint(status: DriverStatus): string | undefined {
  if (status.tech === 'sap') {
    return status.state === 'ready'
      ? 'Used only on request (“Inspect with sap”, sap:: selectors). SAP GUI may ask whether a script may attach – answer in SAP GUI.'
      : status.state === 'unavailable'
        ? 'Enable scripting in the SAP GUI options (Accessibility & Scripting → Scripting) and start SAP Logon; the server must allow it (sapgui/user_scripting).'
        : undefined;
  }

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
