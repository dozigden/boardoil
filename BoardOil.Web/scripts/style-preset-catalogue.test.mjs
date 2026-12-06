import { expect, it } from 'vitest';
import { createStylePresetCatalogue } from './style-preset-catalogue.mjs';

it('publishes canonical uppercase hex for mixed-case master swatches', () => {
  const [preset] = createStylePresetCatalogue([
    { presetIndex: 0, label: 'Example', light: '#aBcDeF', dark: '#ab12Cd' }
  ]);

  expect(preset.backgrounds.cardAndTag).toEqual({ light: '#ABCDEF', dark: '#AB12CD' });
  expect(preset.backgrounds.slick.light).toMatch(/^#[0-9A-F]{6}$/);
  expect(preset.backgrounds.slick.dark).toMatch(/^#[0-9A-F]{6}$/);
});
