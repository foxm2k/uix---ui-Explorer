import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App.tsx';
import { ConnectionManager } from './connection/connectionManager.ts';
import { createTransport } from './connection/createTransport.ts';
import { bindWorkspace } from './inspector/bindWorkspace.ts';
import './index.css';

const manager = new ConnectionManager(createTransport(), {
  onProblem: (problem) => {
    console.warn(`[uix] ${problem}`);
  },
});
const { workspace, unbind } = bindWorkspace(manager);
manager.start();
window.addEventListener('pagehide', () => {
  unbind();
  workspace.pick.dispose();
  workspace.editor.dispose();
  workspace.actions.dispose();
  manager.dispose();
});

const root = document.getElementById('root');
if (!root) {
  throw new Error('#root missing in index.html');
}
createRoot(root).render(
  <StrictMode>
    <App manager={manager} workspace={workspace} />
  </StrictMode>,
);
