import { expect, test } from '../fixtures/boardOilTest';
import { CardEditorPage } from '../ui/CardEditorPage';

test('shared Markdown toolbar formats only the focused description or comment', async ({ api, authenticatedPage: page }) => {
  const board = await api.createBoard('Regression shared Markdown toolbar');
  const cardTitle = 'Shared toolbar card';
  const descriptionDraft = 'Description draft';
  const commentDraft = 'Comment draft';
  const card = await api.createCard(board, 'Todo', cardTitle, descriptionDraft);

  const cardEditor = new CardEditorPage(page);
  await page.goto(`/boards/${board.id}/card/${card.id}`);

  const descriptionEditor = cardEditor.descriptionEditor();
  const commentEditor = cardEditor.commentEditor();
  await expect(descriptionEditor).toHaveText(descriptionDraft);
  await commentEditor.fill(commentDraft);

  await test.step('format only the focused description', async () => {
    await cardEditor.formatAllText(descriptionEditor, 'Bold');
    await expect(descriptionEditor.locator('strong')).toHaveText(descriptionDraft);
    await expect(descriptionEditor.locator('em')).toHaveCount(0);
    await expect(commentEditor).toHaveText(commentDraft);
    await expect(commentEditor.locator('strong')).toHaveCount(0);
  });

  await test.step('format only the focused comment', async () => {
    await cardEditor.formatAllText(commentEditor, 'Italic');
    await expect(commentEditor.locator('em')).toHaveText(commentDraft);
    await expect(commentEditor.locator('strong')).toHaveCount(0);
    await expect(descriptionEditor.locator('strong')).toHaveText(descriptionDraft);
    await expect(descriptionEditor.locator('em')).toHaveCount(0);
  });

  await test.step('persist both formatted values independently', async () => {
    await cardEditor.addComment();
    await expect(cardEditor.commentContent().locator('em')).toHaveText(commentDraft);
    await expect(descriptionEditor.locator('strong')).toHaveText(descriptionDraft);
    await cardEditor.saveCard();

    await page.goto(`/boards/${board.id}/card/${card.id}`);
    await expect(cardEditor.descriptionEditor().locator('strong')).toHaveText(descriptionDraft);
    await expect(cardEditor.commentContent().locator('em')).toHaveText(commentDraft);
  });
});

test.describe('compact toolbar at phone width', () => {
  test.use({ viewport: { width: 320, height: 470 }, isMobile: true, hasTouch: true });

  test('keeps one row and applies menu actions to the current editor', async ({ api, authenticatedPage: page }) => {
    const board = await api.createBoard('Compact Markdown toolbar');
    const description = 'Description heading';
    const comment = 'Comment list item';
    const card = await api.createCard(board, 'Todo', 'Compact toolbar card', description);
    await page.goto(`/boards/${board.id}/card/${card.id}`);

    const editor = new CardEditorPage(page);
    const toolbar = page.getByRole('toolbar', { name: 'Markdown formatting' });
    await expect(toolbar.getByRole('button')).toHaveCount(6);

    const controls = await toolbar.getByRole('button').evaluateAll(buttons => buttons.map(button => {
      const bounds = button.getBoundingClientRect();
      return { top: bounds.top, right: bounds.right };
    }));
    const toolbarBounds = (await toolbar.boundingBox())!;
    expect(new Set(controls.map(control => control.top)).size).toBe(1);
    expect(controls.every(control => control.right <= toolbarBounds.x + toolbarBounds.width + 1)).toBe(true);

    const more = toolbar.getByRole('button', { name: 'More formatting' });
    const moreMenu = page.getByRole('menu', { name: 'More formatting' });
    await editor.descriptionEditor().tap();
    await more.tap();
    await moreMenu.getByRole('menuitem', { name: 'Heading 2', exact: true }).tap();
    await expect(editor.descriptionEditor().getByRole('heading', { level: 2 })).toHaveText(description);

    await editor.commentEditor().fill(comment);
    await toolbar.getByRole('button', { name: 'List styles' }).tap();
    await page.getByRole('menu', { name: 'List styles' }).getByRole('menuitem', { name: 'Bullet list' }).tap();
    await expect(editor.commentEditor().getByRole('listitem')).toHaveText(comment);
    await expect(editor.descriptionEditor().getByRole('heading', { level: 2 })).toHaveText(description);

    await editor.descriptionEditor().getByRole('heading', { level: 2 }).tap();
    await more.tap();
    await moreMenu.getByRole('menuitem', { name: 'Switch to markdown text editor' }).tap();
    const markdown = page.getByRole('textbox', { name: 'Card description markdown', exact: true });
    await expect(markdown).toHaveValue(new RegExp(`^## ${description}\\s*$`));
    await more.tap();
    await moreMenu.getByRole('menuitem', { name: 'Switch to rich editor' }).tap();
    await expect(editor.descriptionEditor().getByRole('heading', { level: 2 })).toHaveText(description);
  });
});
