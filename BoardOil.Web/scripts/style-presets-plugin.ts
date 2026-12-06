import type { Plugin } from 'vite';
import presets from '../src/shared/styles/style-presets.json' with { type: 'json' };

import { createStylePresetCatalogue, catalogueJson } from './style-preset-catalogue.mjs';

const stylesheetId = 'virtual:boardoil-style-presets.css';
const catalogueFilename = 'style-presets.json';

export function stylePresetsPlugin({ serveCatalogue = false } = {}): Plugin {
  const catalogue = createStylePresetCatalogue(presets);
  const json = catalogueJson(catalogue);

  function themeCss(theme: 'light' | 'dark', selector: string) {
    const variables = catalogue.flatMap(({ presetIndex, backgrounds }) => [
      `  --bo-preset-${presetIndex}: ${backgrounds.cardAndTag[theme]};`,
      `  --bo-slick-preset-${presetIndex}: ${backgrounds.slick[theme]};`
    ]);
    return `${selector} {\n${variables.join('\n')}\n}`;
  }
  const css = [
    themeCss('light', ':root, .bo-theme-scope[data-theme]'),
    themeCss('dark', ":root[data-theme='dark'], .bo-theme-scope[data-theme='dark']")
  ].join('\n');

  return {
    name: 'boardoil-style-presets',
    resolveId(id) {
      if (id === stylesheetId) return '\0' + stylesheetId;
    },
    load(id) {
      if (id === '\0' + stylesheetId) return css;
    },
    configureServer(server) {
      if (!serveCatalogue) return;
      server.middlewares.use((req, res, next) => {
        if (req.url?.split('?')[0] !== '/' + catalogueFilename) return next();
        res.setHeader('Content-Type', 'application/json');
        res.end(json);
      });
    },
    generateBundle() {
      this.emitFile({ type: 'asset', fileName: catalogueFilename, source: json });
    }
  };
}
