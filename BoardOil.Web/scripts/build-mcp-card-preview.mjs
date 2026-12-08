import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { build } from 'vite';
import presets from '../src/shared/styles/style-presets.json' with { type: 'json' };
import { createStylePresetCatalogue } from './style-preset-catalogue.mjs';

const source = new URL('../src/mcp/card-preview/', import.meta.url);
const dist = new URL('../dist/', import.meta.url);
const [output] = await build({
  configFile: false,
  logLevel: 'warn',
  build: {
    write: false,
    lib: {
      entry: fileURLToPath(new URL('cardPreview.ts', source)),
      name: 'BoardOilCardPreview',
      formats: ['iife']
    }
  }
});

const [script] = output.output;
const template = await readFile(new URL('index.html', source), 'utf8');
const palette = createStylePresetCatalogue(presets).flatMap(({ presetIndex, backgrounds }) => [
  `  --bo-preset-${presetIndex}: light-dark(${backgrounds.cardAndTag.light}, ${backgrounds.cardAndTag.dark});`,
  `  --bo-slick-preset-${presetIndex}: light-dark(${backgrounds.slick.light}, ${backgrounds.slick.dark});`
]).join('\n');
const html = template.replace('/* card-preview-palette */', palette).replace('<!-- card-preview-script -->', () =>
  '<script>\n' + script.code.replaceAll(/<\/script/giu, '<\\/script') + '\n</script>');
await mkdir(dist, { recursive: true });
await writeFile(new URL('mcp-card-preview.html', dist), html);
