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

test('a card touch scrolls, opens or drags according to the gesture', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Touch gestures');
  const title = 'Touch card';
  for (let index = 1; index <= 14; index++) {
    await api.createCard(board, 'Todo', `Scrollable card ${index}`);
  }
  await api.createCard(board, 'Todo', title);
  const boardPage = new BoardPage(page);
  await boardPage.open(board.id);

  const card = boardPage.card('Todo', title);
  const preview = page.getByTestId('board-touch-drag-preview');
  const dialog = page.getByRole('dialog');
  const touch = await page.context().newCDPSession(page);
  const box = (await card.boundingBox())!;
  const x = Math.round(box.x + box.width / 2);
  const y = Math.round(box.y + box.height / 2);

  await test.step('Swipe from the card to scroll the board', async () => {
    const startingPosition = (await boardPage.column('Todo').boundingBox())!.x;
    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: x - 50, y }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: x - 100, y }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await expect.poll(async () => (await boardPage.column('Todo').boundingBox())!.x).toBeLessThan(startingPosition);
    await expect(dialog).toBeHidden();
    await boardPage.open(board.id);
  });

  await test.step('Swipe from the card to scroll within its column', async () => {
    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y: y - 50 }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y: y - 100 }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await expect.poll(async () => (await card.boundingBox())!.y).toBeLessThan(box.y - 15);
    await expect(dialog).toBeHidden();
    await boardPage.open(board.id);
  });

  await test.step('Tap the card to open details', async () => {
    await card.tap();
    await expect(dialog).toBeVisible();
    await dialog.getByTitle('Cancel editing', { exact: true }).tap();
    await expect(dialog).toBeHidden();
  });

  await test.step('Let go after a hold to leave the card where it was', async () => {
    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await expect(preview).toBeVisible();
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await expect(preview).toBeHidden();
    await expect(card).toBeVisible();
    await expect(dialog).toBeHidden();
  });

  await test.step('Release outside the board to cancel the drag', async () => {
    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await expect(preview).toBeVisible();
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y: 12 }] });
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await expect(preview).toBeHidden();
    await expect(card).toBeVisible();
    await expect(dialog).toBeHidden();
  });

  await test.step('Hold and drag to a column that starts off-screen', async () => {
    const destination = boardPage.column('Done');
    await expect(destination).not.toBeInViewport();
    const edgeX = page.viewportSize()!.width - 12;

    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
    await expect(preview).toBeVisible();
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: edgeX, y }] });
    await expect.poll(async () => (await destination.boundingBox())!.x).toBeLessThan(edgeX - 30);
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await expect(boardPage.card('Done', title)).toBeVisible();
    await expect(dialog).toBeHidden();
    await page.reload();
    await expect(boardPage.card('Done', title)).toBeAttached();
    await expect(card).toHaveCount(0);
  });
});

for (const input of ['mouse', 'touch'] as const) {
  test(`dragging with ${input} scrolls a long column at its edges`, async ({ api, authenticatedPage: page }) => {
    const board = await api.createBoard(`Edge scrolling with ${input}`);
    for (let index = 1; index <= 18; index++) {
      await api.createCard(board, 'Todo', `Tall column card ${index}`);
    }
    const title = 'Card to drag in a long column';
    await api.createCard(board, 'Todo', title);
    const boardPage = new BoardPage(page);
    await boardPage.open(board.id);

    const column = boardPage.column('Todo');
    const card = boardPage.card('Todo', title);
    const first = (await card.boundingBox())!;
    const bounds = (await column.boundingBox())!;
    const x = Math.round(first.x + first.width / 2);
    const y = Math.round(first.y + first.height / 2);
    const bottomEdge = Math.round(bounds.y + bounds.height - 24);
    const topEdge = Math.round(first.y + 8);
    const scrollPosition = () => column.locator('[data-column-id]').evaluate(list => list.scrollTop);

    if (input === 'touch') {
      const touch = await page.context().newCDPSession(page);
      await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] });
      await expect(page.getByTestId('board-touch-drag-preview')).toBeVisible();
      await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y: bottomEdge }] });
      await expect.poll(scrollPosition, { timeout: 1500 }).toBeGreaterThan(100);
      await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y: topEdge }] });
      await expect.poll(scrollPosition, { timeout: 1500 }).toBe(0);
      await touch.send('Input.dispatchTouchEvent', { type: 'touchCancel', touchPoints: [] });
    } else {
      await page.mouse.move(x, y);
      await page.mouse.down();
      await page.mouse.move(x, bottomEdge, { steps: 6 });
      await expect.poll(scrollPosition, { timeout: 1500 }).toBeGreaterThan(100);
      await page.mouse.move(x, topEdge, { steps: 6 });
      await expect.poll(scrollPosition, { timeout: 1500 }).toBe(0);
      await page.mouse.move(x, 12);
      await page.mouse.up();
    }

    await expect(card).toBeInViewport();
    await expect(page.getByRole('dialog')).toBeHidden();
  });
}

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
