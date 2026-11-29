import { expect, test } from '../fixtures/boardOilTest';
import { CardEditorPage } from '../ui/CardEditorPage';

test('description undo stops at the saved card content', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Card description undo');
  const savedDescription = 'Original description';
  const editedDescription = 'Edited description';
  const card = await api.createCard(board, 'Todo', 'Card with a saved description', `**${savedDescription}**`);
  const description = new CardEditorPage(page).descriptionEditor();

  await page.goto(`/boards/${board.id}/card/${card.id}`);
  await expect(description.locator('strong')).toHaveText(savedDescription);
  await description.fill(editedDescription);
  await expect(description).toHaveText(editedDescription);

  await description.press('ControlOrMeta+z');
  await expect(description).toHaveText(savedDescription);
  await description.press('ControlOrMeta+z');
  await expect(description).toHaveText(savedDescription);

  await description.press('ControlOrMeta+Shift+z');
  await expect(description).toHaveText(editedDescription);
});

test('opening another card in the mini map starts a fresh description history', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Card description undo after navigation');
  const slick = await api.createSlick(board, 'Related cards');
  const first = await api.createCard(board, 'Todo', 'First card', 'First saved description', [], slick.name);
  const secondDescription = 'Second saved description';
  const second = await api.createCard(board, 'Todo', 'Second card', secondDescription, [], slick.name);
  const description = new CardEditorPage(page).descriptionEditor();

  await page.goto(`/boards/${board.id}/card/${first.id}`);
  const miniMap = page.getByRole('region', { name: 'Slick mini map', exact: true });
  await miniMap.getByRole('button', { name: `#${second.id}: ${second.title}`, exact: true }).click();
  await expect(description).toHaveText(secondDescription);

  await description.press('ControlOrMeta+z');
  await expect(description).toHaveText(secondDescription);
});

test('duplicate description undo stops at the copied content after an in-place save', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Duplicate description undo');
  const card = await api.createCard(board, 'Todo', 'Card to save and duplicate');
  const savedDescription = 'Description saved before duplicating';
  const editedDescription = 'Edited duplicate description';
  const description = new CardEditorPage(page).descriptionEditor();

  await page.goto(`/boards/${board.id}/card/${card.id}`);
  await description.fill(savedDescription);
  await description.press('ControlOrMeta+s');
  await expect(page.getByRole('status').filter({ hasText: 'Saved successfully.' })).toBeVisible();

  await page.getByRole('button', { name: 'Card actions' }).click();
  await page.getByRole('menu', { name: 'Card actions' }).getByRole('button', { name: 'Duplicate', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Create duplicate card' })).toBeVisible();
  await expect(description).toHaveCount(1);
  await expect(description).toHaveText(savedDescription);

  await description.fill(editedDescription);
  await expect(description).toHaveText(editedDescription);
  await description.press('ControlOrMeta+z');
  await expect(description).toHaveText(savedDescription);
  await description.press('ControlOrMeta+z');
  await expect(description).toHaveText(savedDescription);
});
