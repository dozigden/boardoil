import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { expect, type Page } from '@playwright/test';

async function loadPreviewHtml(page: Page) {
  const externalUrl = process.env.BOARDOIL_E2E_EXTERNAL_PREVIEW_URL;
  if (externalUrl) {
    const response = await page.request.get(externalUrl);
    await expect(response).toBeOK();
    return response.text();
  }

  const webRoot = new URL('../../', import.meta.url);
  const script = fileURLToPath(new URL('scripts/build-mcp-card-preview.mjs', webRoot));
  await promisify(execFile)(process.execPath, [script], { cwd: webRoot });
  return readFile(new URL('dist/mcp-card-preview.html', webRoot), 'utf8');
}

export async function openCardPreview(page: Page) {
  const html = await loadPreviewHtml(page);
  await page.setContent('<iframe title="BoardOil card preview" sandbox="allow-scripts"></iframe>');
  const iframe = page.getByTitle('BoardOil card preview');
  await iframe.evaluate((element: HTMLIFrameElement, html) => new Promise<void>(resolve => {
    function handleMessage(event: MessageEvent) {
      if (event.source !== element.contentWindow || event.data?.jsonrpc !== '2.0') return;
      if (event.data.method === 'ui/initialize') {
        element.contentWindow!.postMessage({ jsonrpc: '2.0', id: event.data.id, result: {} }, '*');
      }
      if (event.data.method === 'ui/notifications/initialized') {
        window.removeEventListener('message', handleMessage);
        resolve();
      }
    }
    window.addEventListener('message', handleMessage);
    element.srcdoc = html;
  }), html);

  return {
    card: iframe.contentFrame().getByRole('article'),
    async showCard(snapshot: Record<string, unknown>) {
      await iframe.evaluate((element: HTMLIFrameElement, structuredContent) => {
        element.contentWindow!.postMessage({
          jsonrpc: '2.0',
          method: 'ui/notifications/tool-result',
          params: { structuredContent }
        }, '*');
      }, snapshot);
    }
  };
}
