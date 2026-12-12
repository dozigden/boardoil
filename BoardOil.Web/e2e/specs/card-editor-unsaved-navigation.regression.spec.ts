import { expect, test } from '../fixtures/boardOilTest';
import { BoardPage } from '../ui/BoardPage';

test('card navigation asks before discarding an edited description', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Regression unsaved card navigation');
  const cardTitle = 'Guarded card draft';
  const originalDescription = 'Persisted description';
  const unsavedDescription = 'Unsaved description';
  const card = await api.createCard(board, 'Todo', cardTitle, originalDescription);
  const boardPage = new BoardPage(page);

  await boardPage.open(board.id);
  await boardPage.openCard('Todo', cardTitle);
  const cardDialog = page.getByRole('dialog').filter({
    has: page.getByRole('heading', { name: new RegExp(`#${card.id}`) })
  });
  const descriptionEditor = cardDialog.getByLabel('Card description', { exact: true });
  await descriptionEditor.fill(unsavedDescription);

  await test.step('keep the draft when discard is cancelled', async () => {
    await page.evaluate(() => window.history.back());
    const confirmDialog = page.getByRole('dialog').filter({
      has: page.getByRole('heading', { name: 'Discard unsaved changes' })
    });
    await expect(confirmDialog).toBeVisible();
    await confirmDialog.getByRole('button', { name: 'Keep editing', exact: true }).click();

    await expect(confirmDialog).toBeHidden();
    await expect(page).toHaveURL(`/boards/${board.id}/card/${card.id}`);
    await expect(descriptionEditor).toHaveText(unsavedDescription);
  });

  await test.step('leave without changing the persisted card when discard is accepted', async () => {
    await page.evaluate(() => window.history.back());
    const confirmDialog = page.getByRole('dialog').filter({
      has: page.getByRole('heading', { name: 'Discard unsaved changes' })
    });
    await expect(confirmDialog).toBeVisible();
    await confirmDialog.getByRole('button', { name: 'Discard', exact: true }).click();

    await expect(page).toHaveURL(`/boards/${board.id}`);
    await boardPage.openCard('Todo', cardTitle);
    await expect(page.getByRole('dialog').getByLabel('Card description', { exact: true }))
      .toHaveText(originalDescription);
  });
});

test.describe('mobile confirmation dialog', () => {
  test.use({ viewport: { width: 320, height: 470 }, isMobile: true, hasTouch: true });

  test('card deletion uses the compact confirmation and can be cancelled', async ({ api, authenticatedPage: page }) => {
    const board = await api.createBoard('Mobile confirmation');
    const cardTitle = 'Card to keep';
    await api.createCard(board, 'Todo', cardTitle);
    const boardPage = new BoardPage(page);

    await boardPage.open(board.id);
    await boardPage.openCard('Todo', cardTitle);
    await page.getByRole('button', { name: 'Card actions' }).tap();
    await page.getByRole('menu', { name: 'Card actions' }).getByRole('button', { name: 'Delete', exact: true }).tap();

    const confirmation = page.getByRole('dialog', { name: 'Delete card', exact: true });
    await expect(confirmation).toBeVisible();
    const bounds = (await confirmation.boundingBox())!;
    expect(bounds.x).toBeGreaterThan(0);
    expect(bounds.height).toBeLessThan(235);

    await confirmation.getByRole('button', { name: 'Cancel', exact: true }).tap();
    await expect(confirmation).toBeHidden();
    await expect(page.getByRole('dialog').getByRole('button', { name: 'Save card', exact: true })).toBeVisible();
  });
});
