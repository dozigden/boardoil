import type { Page } from '@playwright/test';
import { expect, test } from '../fixtures/boardOilTest';
import { BoardPage } from '../ui/BoardPage';

test.use({ viewport: { width: 402, height: 654 }, isMobile: true, hasTouch: true });

test('mobile browser chrome leaves the board controls in view while cards scroll', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Mobile board viewport');
  for (let index = 1; index <= 12; index++) {
    await api.createCard(board, 'Todo', `Viewport card ${index}`);
  }
  const boardPage = new BoardPage(page);
  await boardPage.open(board.id);
  await simulateExpandedBrowserChrome(page);

  await page.evaluate(() => window.scrollTo(0, 200));
  await expect(page.getByRole('region', { name: 'Card controls' })).toBeInViewport();
  expect(await page.evaluate(() => window.scrollY)).toBe(0);

  const lastCard = boardPage.card('Todo', 'Viewport card').last();
  await expect(lastCard).not.toBeInViewport();
  await lastCard.focus();
  await expect(lastCard).toBeInViewport();
  await expect(page.getByRole('region', { name: 'Card controls' })).toBeInViewport();
  expect(await page.evaluate(() => window.scrollY)).toBe(0);
});

async function simulateExpandedBrowserChrome(page: Page) {
  // Headless browsers have no retractable toolbar. Model the extra height of
  // the large viewport in active shell declarations that still use vh.
  await page.evaluate(() => {
    const shell = [document.documentElement, document.body, document.getElementById('app')!];
    for (const sheet of document.styleSheets) {
      for (const rule of sheet.cssRules) {
        if (!(rule instanceof CSSStyleRule) || !shell.some(element => element.matches(rule.selectorText))) continue;
        for (const property of ['height', 'min-height']) {
          if (rule.style.getPropertyValue(property) === '100vh') {
            rule.style.setProperty(property, 'calc(100dvh + 104px)');
          }
        }
      }
    }
  });
}
