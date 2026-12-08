import { expect, test } from '@playwright/test';
import { openCardPreview } from '../support/cardPreviewHost';

function solidStyle(backgroundColor: string) {
  return {
    styleName: 'solid',
    stylePropertiesJson: JSON.stringify({ backgroundColor, textColorMode: 'auto', borderMode: 'auto' })
  };
}

test('card preview shows the archived slick and clears the outline and checklist on reuse', async ({ page }) => {
  const preview = await openCardPreview(page);
  await preview.showCard({
    id: 1, title: 'Archived card', tags: [],
    archivedAtUtc: '2026-12-01T12:00:00Z',
    slickId: 7, slick: { id: 7, name: 'Current slick', ...solidStyle('#008000') },
    archivedSlickName: 'Original slick', archivedSlickStyle: solidStyle('#800080'),
    completedChecklistItemCount: 2, totalChecklistItemCount: 5
  });

  const { card } = preview;
  await expect(card).toHaveCSS('outline-style', 'solid');
  await expect(card).toHaveCSS('outline-color', 'rgb(128, 0, 128)');
  const checklist = card.getByRole('img', { name: '2 of 5 checklist items complete' });
  await expect(checklist).toHaveText('2/5');
  await expect(checklist).toBeVisible();

  await preview.showCard({
    id: 2, title: 'Next card', tags: [], slickId: null, slick: null,
    completedChecklistItemCount: 0, totalChecklistItemCount: 0
  });
  await expect(card.getByRole('heading', { name: 'Next card' })).toBeVisible();
  await expect(card).toHaveCSS('outline-style', 'none');
  await expect(card.getByRole('img')).toHaveCount(0);
  await expect(card.getByText('2/5', { exact: true })).toBeHidden();
});
