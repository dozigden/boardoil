import presets from '../styles/style-presets.json' with { type: 'json' };

export const PRESET_TOKEN_COUNT = presets.length;
export const DEFAULT_PRESET_INDEX = 2;

export type PresetToken = {
  index: number;
  cssVar: string;
  cssValue: string;
};

export const PRESET_TOKENS: PresetToken[] = createPresetTokens('--bo-preset');
export const SLICK_PRESET_TOKENS: PresetToken[] = createPresetTokens('--bo-slick-preset');

export function resolvePresetIndex(value: unknown): number {
  const rawValue = typeof value === 'number' ? value : Number.parseInt(String(value ?? ''), 10);
  if (!Number.isFinite(rawValue)) {
    return DEFAULT_PRESET_INDEX;
  }

  if (rawValue < 0 || rawValue >= PRESET_TOKEN_COUNT) {
    return DEFAULT_PRESET_INDEX;
  }

  return Math.floor(rawValue);
}

export function getPresetCssValue(index: unknown): string {
  return PRESET_TOKENS[resolvePresetIndex(index)].cssValue;
}

export function getSlickPresetCssValue(index: unknown): string {
  return SLICK_PRESET_TOKENS[resolvePresetIndex(index)].cssValue;
}

function createPresetTokens(cssVarPrefix: string): PresetToken[] {
  return presets.map(({ presetIndex: index }) => ({
    index,
    cssVar: `${cssVarPrefix}-${index}`,
    cssValue: `var(${cssVarPrefix}-${index})`
  }));
}
