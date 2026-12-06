import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

function mixSrgb(base, tint, baseWeight) {
  const channels = [1, 3, 5].map(offset => {
    const baseChannel = Number.parseInt(base.slice(offset, offset + 2), 16);
    const tintChannel = Number.parseInt(tint.slice(offset, offset + 2), 16);
    const mixed = baseChannel * baseWeight / 255 + tintChannel * (1 - baseWeight) / 255;
    return Math.round(mixed * 255).toString(16).padStart(2, '0');
  });
  return '#' + channels.join('').toUpperCase();
}

/**
 * @param {{ presetIndex: number, label: string, light: string, dark: string }[]} presets
 */
export function createStylePresetCatalogue(presets) {
  return presets.map(({ presetIndex, label, light, dark }, index) => {
    if (presetIndex !== index || !label.trim() || ![light, dark].every(colour => /^#[\da-f]{6}$/i.test(colour))) {
      throw new Error(`Invalid style preset at index ${index}.`);
    }
    return {
      presetIndex,
      label,
      backgrounds: {
        cardAndTag: { light: light.toUpperCase(), dark: dark.toUpperCase() },
        slick: { light: mixSrgb(light, '#FFFFFF', 0.90), dark: mixSrgb(dark, '#1E2633', 0.88) }
      }
    };
  });
}

export function catalogueJson(presets) {
  return JSON.stringify({ presets }, null, 2) + '\n';
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const master = new URL('../src/shared/styles/style-presets.json', import.meta.url);
  const presets = createStylePresetCatalogue(JSON.parse(readFileSync(master, 'utf8')));
  writeFileSync(process.argv[2], catalogueJson(presets));
}
