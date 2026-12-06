import { expect, getBaseUrl, test } from '../fixtures/boardOilTest';
import { PRESET_TOKENS } from '../../src/shared/utils/presetTheme';

function readPresetBackgrounds(cardPreview: Element, index: number) {
  const canvas = document.createElement('canvas');
  canvas.width = 1;
  canvas.height = 1;
  const context = canvas.getContext('2d', { willReadFrequently: true });
  if (!context) {
    throw new Error('Could not create a canvas for comparing preset colours.');
  }

  const readColour = (element: Element) => {
    context.clearRect(0, 0, 1, 1);
    context.fillStyle = getComputedStyle(element).backgroundColor;
    context.fillRect(0, 0, 1, 1);
    const rgba = context.getImageData(0, 0, 1, 1).data;
    if (rgba[3] !== 255) {
      throw new Error(`Expected an opaque background for preset ${index} on ${element.className}.`);
    }
    const hex = Array.from(rgba.slice(0, 3), value => value.toString(16).padStart(2, '0')).join('');
    return `#${hex.toUpperCase()}`;
  };

  const swatch = document.createElement('div');
  document.body.append(swatch);
  const readSwatch = (surface: 'tag' | 'slick') => {
    const presetClass = `bo-${surface}-style-presets`;
    swatch.className = `${presetClass} ${presetClass}-${index}`;
    return readColour(swatch);
  };
  const backgrounds = { card: readColour(cardPreview), tag: readSwatch('tag'), slick: readSwatch('slick') };
  swatch.remove();
  return backgrounds;
}

for (const theme of ['light', 'dark'] as const) {
  test(`published preset backgrounds match the ${theme} UI palette`, async ({ api, authenticatedPage: page }) => {
    const response = await fetch(new URL('/style-presets.json', getBaseUrl()));
    expect(response.status).toBe(200);
    expect(response.headers.get('content-type')).toContain('application/json');
    const catalogue = await response.json();
    expect(catalogue.presets).toHaveLength(PRESET_TOKENS.length);

    const board = await api.createBoard(`Preset palette ${theme}`);
    await page.emulateMedia({ colorScheme: theme });
    await page.goto(`/boards/${board.id}/admin/card-types/new`);
    await expect(page.locator('html')).toHaveAttribute('data-theme', theme);

    const dialog = page.getByRole('dialog', { name: 'Add Card Type', exact: true });
    await dialog.getByRole('combobox', { name: 'Style', exact: true }).selectOption('presets');
    const preview = dialog.getByRole('article', { name: 'Card type preview', exact: true });

    for (const { index: presetIndex } of PRESET_TOKENS) {
      const { label, backgrounds } = catalogue.presets[presetIndex];
      expect(catalogue.presets[presetIndex].presetIndex).toBe(presetIndex);
      expect(label, `Preset ${presetIndex} label`).toMatch(/\S/);
      await dialog.getByRole('button', { name: `Preset ${presetIndex + 1}`, exact: true }).click();
      expect(await preview.evaluate(readPresetBackgrounds, presetIndex), `Preset ${presetIndex} backgrounds`).toEqual({
        card: backgrounds.cardAndTag[theme],
        tag: backgrounds.cardAndTag[theme],
        slick: backgrounds.slick[theme]
      });
    }
  });
}
