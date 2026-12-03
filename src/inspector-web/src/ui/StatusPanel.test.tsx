import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { StatusPanel } from './StatusPanel.tsx';

const noop = (): void => undefined;

describe('StatusPanel', () => {
  it('shows server version, protocol, drivers and capabilities from system.hello', () => {
    const html = renderToStaticMarkup(
      <StatusPanel
        state={{
          status: 'connected',
          transport: 'WebView2 bridge',
          daemonStarted: true,
          hostProcessIds: [],
          hello: { serverVersion: '0.1.0', protocolVersion: 1, drivers: ['uia'], capabilities: ['picker', 'generator'] },
        }}
        onReconnect={noop}
      />,
    );
    expect(html).toContain('Connected');
    expect(html).toContain('0.1.0');
    expect(html).toContain('v1');
    expect(html).toContain('WebView2 bridge');
    expect(html).toContain('daemon started by the Inspector');
    expect(html).toMatch(/<li class="chip"[^>]*>uia<\/li>/);
    expect(html).toContain('<li class="chip">generator</li>');
    expect(html).not.toContain('Reconnect');
  });

  it('shows the reason, the retry countdown and a reconnect button when disconnected', () => {
    const html = renderToStaticMarkup(
      <StatusPanel
        state={{ status: 'disconnected', reason: 'daemon exited', attempt: 2, nextRetryAt: 10_000 }}
        onReconnect={noop}
        now={7_200}
      />,
    );
    expect(html).toContain('Disconnected');
    expect(html).toContain('daemon exited');
    expect(html).toContain('Retrying in 3 s');
    expect(html).toContain('Reconnect</button>');
  });

  it('explains an incompatible daemon and a missing bridge', () => {
    const incompatible = renderToStaticMarkup(
      <StatusPanel
        state={{
          status: 'incompatible',
          reason: 'The daemon speaks protocol v2',
          hello: { serverVersion: '9.0.0', protocolVersion: 2, drivers: [], capabilities: [] },
        }}
        onReconnect={noop}
      />,
    );
    expect(incompatible).toContain('protocol v2');
    expect(incompatible).toContain('9.0.0');

    const unavailable = renderToStaticMarkup(
      <StatusPanel state={{ status: 'unavailable', reason: 'No bridge to the daemon' }} onReconnect={noop} />,
    );
    expect(unavailable).toContain('No bridge');
    expect(unavailable).not.toContain('Reconnect');
  });
});
