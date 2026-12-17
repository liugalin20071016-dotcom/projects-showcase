// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Galin — TSW 路书
import { createPanel } from './panel.js';

const host = window.chrome?.webview;
if (host) {
  const panel = createPanel(input => host.postMessage(input));
  let drawn = false;
  host.addEventListener('message', ({ data }) => {
    panel.render(data);
    if (!drawn) {
      drawn = true;
      host.postMessage({ action: 'drawn' });
    }
  });
  host.postMessage({ action: 'ready' });
}
