import type { DriverStatus, HelloResult } from '../generated/protocol.ts';

/** `driverStatus` of `system.hello` (SPEC-PHASE3 §9); a daemon before Phase 3 lists only its ready drivers in `drivers`. */
export function driverStatusesOf(hello: Pick<HelloResult, 'drivers' | 'driverStatus'>): readonly DriverStatus[] {
  return hello.driverStatus ?? hello.drivers.map((tech): DriverStatus => ({ tech, state: 'ready' }));
}
