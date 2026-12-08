import { describe, expect, it } from 'vitest';
import { FrameLinks, randomToken, tokenFromParent } from './frames.ts';
import { clickSequence } from './actions.ts';

// Plain objects stand in for elements and windows (the handshake only compares identities).
const element = (name: string) => ({ name }) as unknown as Element;

describe('frame handshake, content side', () => {
  it('creates 128-bit tokens that differ every time', () => {
    const tokens = new Set(Array.from({ length: 100 }, randomToken));
    expect(tokens.size).toBe(100);
    expect([...tokens].every((t) => /^[0-9a-f]{32}$/.test(t))).toBe(true);
  });

  it('binds only tokens it issued in this handshake, and only once', () => {
    const links = new FrameLinks();
    const a = element('a');
    const b = element('b');
    const tokens = links.begin('h1', [a, b], () => true);
    expect(tokens).toHaveLength(2);
    expect(links.bind('h1', [{ token: tokens[0] ?? '', frameId: 4 }, { token: 'f'.repeat(32), frameId: 9 }])).toBe(1);
    expect(links.frameIdOf(a)).toBe(4);
    expect(links.frameIdOf(b)).toBeUndefined();

    // Replaying the same bind (or a bind for an unknown handshake) changes nothing.
    expect(links.bind('h1', [{ token: tokens[1] ?? '', frameId: 7 }])).toBe(0);
    expect(links.frameIdOf(b)).toBeUndefined();
    expect(links.frameIdOf(a)).toBe(4);
  });

  it('rejects frame ids that are not positive integers and skips elements without a child window', () => {
    const links = new FrameLinks();
    const a = element('a');
    const b = element('b');
    const tokens = links.begin('h', [a, b], (e) => e === a);
    expect(tokens).toHaveLength(1);
    expect(links.bind('h', [{ token: tokens[0] ?? '', frameId: 0 }])).toBe(0);
  });

  it('accepts a token only from the parent window itself, in the issued format', () => {
    const parent = { w: 'parent' };
    const self = { w: 'self' };
    const sibling = { w: 'sibling' };
    const token = randomToken();
    expect(tokenFromParent({ source: parent, data: { uixLinkToken: token } }, parent, self)).toBe(token);
    expect(tokenFromParent({ source: sibling, data: { uixLinkToken: token } }, parent, self)).toBeUndefined();
    expect(tokenFromParent({ source: self, data: { uixLinkToken: token } }, parent, self)).toBeUndefined();
    expect(tokenFromParent({ source: null, data: { uixLinkToken: token } }, parent, self)).toBeUndefined();
    expect(tokenFromParent({ source: parent, data: { uixLinkToken: 'x' } }, parent, self)).toBeUndefined();
    expect(tokenFromParent({ source: parent, data: { uixLinkToken: token.toUpperCase() } }, parent, self)).toBeUndefined();
    // The top frame has no parent: nothing to accept.
    expect(tokenFromParent({ source: self, data: { uixLinkToken: token } }, self, self)).toBeUndefined();
  });
});

describe('click sequence', () => {
  it('follows the order of a real mouse click', () => {
    expect(clickSequence('left', 1)).toEqual(['pointerover', 'mouseover', 'pointermove', 'mousemove', 'pointerdown', 'mousedown', 'focus', 'pointerup', 'mouseup', 'click']);
    expect(clickSequence('left', 2).slice(-1)).toEqual(['dblclick']);
    expect(clickSequence('left', 2).filter((e) => e === 'click')).toHaveLength(2);
    expect(clickSequence('right', 1).slice(-1)).toEqual(['contextmenu']);
    expect(clickSequence('middle', 1)).not.toContain('click');
    expect(clickSequence('middle', 1).slice(-1)).toEqual(['auxclick']);
  });
});
